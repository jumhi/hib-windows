// H.I.B Space (docs/SPACE.md §3.3): one direct, encrypted link to another computer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;

namespace HIB.Core.Space;

/// <summary>The <c>peerHello</c> payload.</summary>
public sealed record PeerHello(string Id, string Name, string Platform, string Type, int Port, IReadOnlyList<string> Ips, int Version)
{
    public object ToWire() => new Dictionary<string, object?>
    {
        ["id"] = Id,
        ["name"] = Name,
        ["platform"] = Platform,
        ["type"] = Type,
        ["port"] = Port,
        ["ips"] = Ips,
        ["v"] = Version,
        ["agent"] = Agent,
        ["clip"] = Clip,
        ["can"] = Can,
    };

    /// <summary>What it understands of the newer sections (SPACE.md §32.1); empty from an older H.I.B.</summary>
    public IReadOnlyList<string> Can { get; init; } = [];

    /// <summary>1: it takes copies straight from here (SPACE.md §26) and knows <c>nowAsk</c> (§27).</summary>
    public int Clip { get; init; }
    /// <summary>1 when that computer lets an assistant ask it things (SPACE.md §20.1 <c>agentDo</c>); 0 from an older H.I.B.</summary>
    public int Agent { get; init; }

    public static PeerHello? Parse(JsonElement d)
    {
        var id = d.Str("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        return new PeerHello(id, d.Str("name") ?? id, (d.Str("platform") ?? "mac").ToLowerInvariant(), d.Str("type") ?? "",
            d.Int("port") ?? 0, d.StrList("ips"), d.Int("v") ?? 1) { Agent = d.Int("agent") ?? 0, Clip = d.Int("clip") ?? 0, Can = Abilities.Read(d) };
    }
}

/// <summary>
/// A peer WebSocket (either side) speaking the phone's framing with the space key:
/// text frames of <c>base64(nonce12 ‖ ciphertext ‖ tag16)</c>. It is an <see cref="ILinkSession"/>
/// so the §6.9 <see cref="Phone.FileSender"/>/<see cref="Phone.FileReceiver"/> run over it unchanged.
/// </summary>
public sealed class PeerLink : ILinkSession, IDisposable
{
    public const int CloseDecryptFailed = 4003;
    public const int CloseDuplicate = 4009;

    readonly WebSocket _ws;
    readonly IDisposable? _owner;
    readonly byte[] _key;
    readonly PeerHello _own;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    readonly CancellationTokenSource _cts = new();
    // SPACE.md §12.3 latency: when each of our pings went out (pongs come back in order on one TCP connection).
    readonly System.Collections.Concurrent.ConcurrentQueue<long> _pings = new();
    TaskCompletionSource<(string Version, string Text)>? _diag;
    readonly Func<DateTime> _clock;
    long _lastActivityTicks;
    int _closed;
    bool _helloDone;
    bool _anyDecrypted;

    internal PeerLink(WebSocket ws, IDisposable? owner, byte[] key, PeerHello own, bool isClient, string remoteIp, Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
        _lastActivityTicks = _clock().Ticks;
        _ws = ws;
        _owner = owner;
        _key = (byte[])key.Clone();
        _own = own;
        IsClient = isClient;
        RemoteIp = remoteIp;
    }

    /// <summary>True when this computer dialled (it is the WebSocket client).</summary>
    public bool IsClient { get; }
    public string RemoteIp { get; }
    public DateTime OpenedAt { get; } = DateTime.UtcNow;
    public PeerHello? Hello { get; private set; }
    public string PeerId => Hello?.Id ?? "";
    public string PeerName => Hello?.Name ?? RemoteIp;
    public string PeerPlatform => Hello?.Platform ?? "mac";

    /// <summary>The id of the side that dialled: the duplicate tie-break key (SPACE.md §3.3).</summary>
    public string ClientId => IsClient ? _own.Id : PeerId;

    public DateTime LastActivity => new(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc);
    public bool IsOpen => _helloDone && IsAlive;

    /// <summary>Not closed (it may still be finishing its hello).</summary>
    public bool IsAlive => Volatile.Read(ref _closed) == 0 && _ws.State == WebSocketState.Open;

    /// <summary>True once this link completed its hello and was kept (it was "up").</summary>
    public bool WasUp => _helloDone;

    /// <summary>The close code we sent or received, once closed.</summary>
    public int? CloseCode { get; private set; }

    // ---- peerActivity (SPACE.md §3.1) ----
    public bool PeerInUse { get; private set; }
    public int PeerIdleSeconds { get; private set; } = -1;
    public DateTime? PeerActivityAt { get; private set; }

    /// <summary>When the peer last touched its keyboard/mouse (UTC), if it reported activity.</summary>
    public DateTime? PeerLastActiveAt => PeerActivityAt is { } at && PeerIdleSeconds >= 0 ? at - TimeSpan.FromSeconds(PeerIdleSeconds) : null;

    // ---- ILinkSession ----
    public bool IsConnected => IsOpen;
    public PhoneDeviceInfo? Device => null;
    public string DesktopName => _own.Name;
    public int Port => _own.Port;
    public byte[] GetPairingKey() => (byte[])_key.Clone();
    public event EventHandler<LinkMessageEventArgs>? MessageReceived;
    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<PhoneDeviceInfo>? DeviceUpdated { add { } remove { } }

    /// <summary>A <c>pong</c> came back (Roam's safety watchdog listens; SPACE.md §9.1).</summary>
    public event Action<PeerLink>? PongReceived;

    /// <summary>SPACE.md §12.3: the ping round trip of this link (median of the last 20).</summary>
    public HIB.Core.Roam.LatencyMeter Latency { get; } = new();

    internal event Action<PeerLink>? HelloCompleted;
    /// <summary>It said hello once more; with what it could do before.</summary>
    internal event Action<PeerLink, IReadOnlyList<string>>? HelloAgain;
    /// <summary>What this computer says about itself now; without it, what it said at first.</summary>
    internal Func<PeerHello>? OwnNow;
    /// <summary>Decides, when the first hello arrives, whether this link is kept (false → closed 4009).</summary>
    internal Func<PeerLink, bool>? Admit;
    /// <summary>The link this one replaced (closed with 4009 once this one is up).</summary>
    internal PeerLink? Replaced;
    internal event Action<PeerLink>? ActivityChanged;
    internal event Action<PeerLink>? Closed;
    internal Action<string>? Log;
    /// <summary>The log text a <c>peerDiag</c> request gets (SPACE.md §3.3); default: the tail of hib.log.</summary>
    internal Func<string>? DiagnosticsLog;

    /// <summary>The most log text one <c>peerDiagLog</c> carries.</summary>
    public const int DiagnosticsMaxBytes = HIB.Features.HibLog.DiagnosticsTailBytes;

    static string AppVersion => typeof(PeerLink).Assembly.GetName().Version?.ToString(3) ?? "?";

    public Task<bool> SendAsync(string type, object? data = null, CancellationToken cancellationToken = default)
        => SendRawAsync(type, data, cancellationToken, requireHello: true);

    async Task<bool> SendRawAsync(string type, object? data, CancellationToken ct, bool requireHello)
    {
        if (Volatile.Read(ref _closed) != 0) return false;
        if (requireHello && !_helloDone) return false;
        string frame;
        try { frame = LinkCrypto.Encrypt(LinkServer.BuildEnvelope(type, data), _key); }
        catch { return false; }
        var bytes = Encoding.UTF8.GetBytes(frame);
        try { await _sendLock.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
        try
        {
            if (_ws.State != WebSocketState.Open) return false;
            if (type == "ping")
            {
                while (_pings.Count > 32) _pings.TryDequeue(out _);
                _pings.Enqueue(System.Diagnostics.Stopwatch.GetTimestamp());
            }
            // Once it has begun it goes out whole: a send given up halfway ends the socket, and with it everything else on this link.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            _ = CloseAsync(1006, "send failed");
            return false;
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>Client side: say hello first.</summary>
    internal Task<bool> SendHelloAsync() => SendRawAsync("peerHello", _own.ToWire(), CancellationToken.None, requireHello: false);

    /// <summary>What this computer can do has changed (SPACE.md §32.1).</summary>
    internal Task<bool> SayHelloAgainAsync() => SendAsync("peerHello", (OwnNow?.Invoke() ?? _own).ToWire());

    /// <summary>Receives until the socket closes. <paramref name="firstFrameTimeout"/> applies to the server side.</summary>
    internal async Task RunAsync(TimeSpan firstFrameTimeout, TimeSpan helloTimeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        // Server: a first frame we can decrypt must arrive within 5 s (else 4003). Both: hello within helloTimeout.
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(IsClient ? helloTimeout : firstFrameTimeout, linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (!IsClient && !_anyDecrypted) await CloseAsync(CloseDecryptFailed, "Space key mismatch").ConfigureAwait(false);
            else if (!_helloDone) await CloseAsync(1008, "No hello").ConfigureAwait(false);
        }, CancellationToken.None);

        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (_ws.State == WebSocketState.Open && !linked.IsCancellationRequested)
            {
                message.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer, linked.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        CloseCode ??= (int?)result.CloseStatus;
                        try { await _ws.CloseOutputAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false); } catch { }
                        return;
                    }
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > 96 * 1024 * 1024) throw new IOException("Message too large");
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    Touch();
                    continue;
                }
                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                var plain = LinkCrypto.TryDecrypt(text, _key);
                if (plain is null)
                {
                    if (!IsClient && !_anyDecrypted)
                    {
                        await CloseAsync(CloseDecryptFailed, "Space key mismatch").ConfigureAwait(false);
                        return;
                    }
                    continue; // like the Mac: drop silently, don't refresh activity
                }
                _anyDecrypted = true;
                Touch();
                await HandleAsync(plain).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { Log?.Invoke($"Peer {PeerName}: {ex.Message}"); }
        finally
        {
            await CloseAsync(1000, "").ConfigureAwait(false);
        }
    }

    async Task HandleAsync(string plain)
    {
        using var doc = LenientJson.TryParse(plain);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return;
        var type = doc.RootElement.Str("type");
        if (string.IsNullOrEmpty(type)) return;
        var data = doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
            ? d.Clone()
            : JsonDocument.Parse("{}").RootElement.Clone();

        switch (type)
        {
            case "peerHello":
                var hello = PeerHello.Parse(data);
                if (hello is null) return;
                if (SpaceIds.Same(hello.Id, _own.Id))
                {
                    await CloseAsync(1008, "That's me").ConfigureAwait(false);
                    return;
                }
                if (_helloDone)
                {
                    // A live link re-announcing itself (new IPs or name).
                    if (Hello is not null && !SpaceIds.Same(Hello.Id, hello.Id)) await CloseAsync(1008, "Id changed").ConfigureAwait(false);
                    else
                    {
                        var had = Hello?.Can ?? [];
                        Hello = hello;
                        HelloAgain?.Invoke(this, had);
                    }
                    return;
                }
                Hello = hello;
                // Duplicate rule first: a losing link is closed with 4009 and never gets our hello.
                if (Admit?.Invoke(this) == false)
                {
                    await CloseAsync(CloseDuplicate, "duplicate").ConfigureAwait(false);
                    return;
                }
                if (!IsClient && !await SendHelloAsync().ConfigureAwait(false)) return;
                _helloDone = true;
                HelloCompleted?.Invoke(this);
                return;
            case "ping":
                if (_helloDone) _ = SendAsync("pong");
                return;
            case "pong":
                if (_helloDone)
                {
                    if (_pings.TryDequeue(out var sentAt))
                    {
                        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
                        if (ms < 10_000) Latency.Add(ms);
                    }
                    try { PongReceived?.Invoke(this); } catch { }
                }
                return;
        }

        if (!_helloDone) return; // nothing else before hello

        if (type == "peerDiag")
        {
            // Only here, after a valid peerHello on a link that decrypts with the space key.
            _ = Task.Run(SendDiagnosticsAsync);
            return;
        }

        if (type == "peerDiagLog")
        {
            // SPACE.md §12.2: the answer to our "Get log".
            Interlocked.Exchange(ref _diag, null)?.TrySetResult((data.Str("version") ?? "", data.Str("text") ?? ""));
        }

        if (type == "peerActivity")
        {
            PeerInUse = data.Bool("inUse") ?? false;
            PeerIdleSeconds = data.Int("idleSeconds") ?? -1;
            PeerActivityAt = DateTime.UtcNow;
            ActivityChanged?.Invoke(this);
        }

        var handler = MessageReceived;
        if (handler is null) return;
        var args = new LinkMessageEventArgs(type, data);
        foreach (EventHandler<LinkMessageEventArgs> h in handler.GetInvocationList())
        {
            try { h(this, args); }
            catch (Exception ex) { Log?.Invoke($"Peer handler for {type} threw: {ex.Message}"); }
        }
    }

    /// <summary>Answers <c>peerDiag</c> with <c>peerDiagLog {version, text}</c>: the newest ≤ 256 KB of the log, scrubbed.</summary>
    async Task SendDiagnosticsAsync()
    {
        string text;
        try { text = DiagnosticsLog?.Invoke() ?? HIB.Features.HibLog.Tail(DiagnosticsMaxBytes); }
        catch (Exception ex) { text = "(couldn't read the log: " + ex.Message + ")"; }
        text = HIB.Features.LogScrubber.Scrub(text);
        if (Encoding.UTF8.GetByteCount(text) > DiagnosticsMaxBytes)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            text = Encoding.UTF8.GetString(bytes, bytes.Length - DiagnosticsMaxBytes, DiagnosticsMaxBytes);
            var nl = text.IndexOf('\n');
            if (nl >= 0) text = text[(nl + 1)..];
        }
        Log?.Invoke($"Peer {PeerName} asked for diagnostics; sending {Encoding.UTF8.GetByteCount(text) / 1024} KB of log");
        await SendAsync("peerDiagLog", new { version = AppVersion, text }).ConfigureAwait(false);
    }

    /// <summary>
    /// SPACE.md §12.2 "Get log": asks the other computer for its log (<c>peerDiag</c>) and waits for <c>peerDiagLog</c>.
    /// Null when the link closes, the send fails or nothing comes back in time.
    /// </summary>
    public async Task<(string Version, string Text)?> RequestDiagnosticsAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<(string Version, string Text)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _diag, tcs)?.TrySetCanceled();
        if (!await SendAsync("peerDiag", new { }, ct).ConfigureAwait(false))
        {
            Interlocked.CompareExchange(ref _diag, null, tcs);
            return null;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        try { return await tcs.Task.WaitAsync(timeout, linked.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return null; }
        finally { Interlocked.CompareExchange(ref _diag, null, tcs); }
    }

    void Touch() => Interlocked.Exchange(ref _lastActivityTicks, _clock().Ticks);

    /// <summary>Closes with a WebSocket close code (4009 duplicate, 4003 key mismatch…). Idempotent.</summary>
    public async Task CloseAsync(int code, string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        CloseCode ??= code;
        var wasOpen = _helloDone;
        try
        {
            if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _ws.CloseOutputAsync((WebSocketCloseStatus)code, reason, t.Token).ConfigureAwait(false);
            }
        }
        catch { }
        _cts.Cancel();
        try { _ws.Abort(); } catch { }
        try { _owner?.Dispose(); } catch { }
        if (wasOpen)
        {
            try { ConnectionChanged?.Invoke(this, false); } catch { }
        }
        try { Closed?.Invoke(this); } catch { }
    }

    public void Dispose() => _ = CloseAsync(1001, "Going away");

    public override string ToString() => $"{(IsClient ? "→" : "←")} {PeerName} ({RemoteIp})";
}
