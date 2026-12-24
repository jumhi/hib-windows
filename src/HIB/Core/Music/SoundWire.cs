// H.I.B (docs/SPACE.md §34.5): the line that carries a computer's sound: `/sound` on the same server as `/screen`, and the call to another
// computer's. What takes, makes, opens and plays the sound is given (Windows: Core Audio and Media Foundation), so both ends can be tested
// against each other anywhere.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;

namespace HIB.Core.Music;

/// <summary>48 000 pairs a second in, frames of AAC-LC out (1024 pairs each, without ADTS).</summary>
public interface ISoundEncoder : IDisposable { IEnumerable<byte[]> Take(float[] pairs); byte[] Config { get; } }
public interface ISoundDecoder : IDisposable { float[] Take(byte[] frame); }

/// <summary>What this computer can do with sound. Windows: the real thing; nothing elsewhere; made-up in tests.</summary>
public interface ISoundSystem
{
    bool IsAvailable { get; }
    /// <summary>All this computer plays, as pairs at 48 000 a second, until disposed. Null: it can't.</summary>
    /// <param name="moved">This computer's sound comes out somewhere else now (headphones were connected), and that is what is taken from here on.</param>
    IDisposable? Listen(Action<float[]> took, Action ended, Action? moved = null);
    /// <summary>Plays what <paramref name="fill"/> puts in, until disposed. Null: nothing to play on.</summary>
    IDisposable? Play(SoundFill fill, Action ended);
    ISoundEncoder? Encoder();
    ISoundDecoder? Decoder(byte[] config);
}
public delegate void SoundFill(Span<float> pairs);

public sealed class NoSoundSystem : ISoundSystem
{
    public bool IsAvailable => false;
    public IDisposable? Listen(Action<float[]> took, Action ended, Action? moved = null) => null;
    public IDisposable? Play(SoundFill fill, Action ended) => null;
    public ISoundEncoder? Encoder() => null;
    public ISoundDecoder? Decoder(byte[] config) => null;
}

static class SoundTalk
{
    public static string Seal(string type, JsonObject d, byte[] key) => LinkCrypto.Encrypt(new JsonObject { ["type"] = type, ["data"] = d }.ToJsonString(), key);
    public static (string Type, JsonElement Data)? Open(string s, byte[] key)
    {
        if (s.Length > 65_536 || LinkCrypto.TryDecrypt(s, key) is not { } plain || LenientJson.TryParse(plain) is not { } doc) return null;
        using (doc) return doc.RootElement.Str("type") is { } t ? (t, doc.RootElement.Obj("data")?.Clone() ?? default) : null;
    }

    public static async Task<(WebSocketMessageType Type, byte[] Data)?> ReadAsync(WebSocket ws, byte[] buffer, CancellationToken ct)
    {
        var n = 0;
        while (true)
        {
            var r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, n, buffer.Length - n), ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            n += r.Count;
            if (r.EndOfMessage) return (r.MessageType, buffer[..n]);
            if (n == buffer.Length) return null; // nothing that large belongs here
        }
    }
    public static async Task CloseAsync(WebSocket ws, int code)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.CloseOutputAsync((WebSocketCloseStatus)code, null, limit.Token).ConfigureAwait(false);
        }
        catch { /* it's gone already */ }
    }
}

/// <summary>The side that is heard elsewhere.</summary>
public sealed class SoundServer(ISoundSystem system, Func<string?, byte[]?> key, Func<double> now)
{
    public static TimeSpan OpenTimeout { get; set; } = TimeSpan.FromSeconds(5);

    sealed class Ear { public required string Who; public required byte[] Key; public required WebSocket Ws; public bool Pcm; public readonly SoundQueue Queue = new(); public readonly SemaphoreSlim Signal = new(0), Send = new(1); public uint Seq; public bool Over; public int? Code; }

    readonly object _gate = new();
    readonly List<Ear> _ears = [];
    readonly Dictionary<string, (string From, double Until)> _expected = new();
    ISoundEncoder? _encoder;
    IDisposable? _listening;
    double _quiet;
    ulong _pts;

    /// <summary>Somebody listens, or nobody any more. Lost: the line broke, nobody hung up. Any thread.</summary>
    public event Action<string>? Began;
    public event Action<string, bool>? Ended;
    /// <summary>How loud what this PC plays is, as it goes out.</summary>
    public event Action<float>? Took;
    /// <summary>This PC plays on other speakers now. While somebody listens; the sound's own thread: be quick.</summary>
    public event Action? Moved;

    /// <summary>Only a move that was just agreed on may be called for, by the device it was agreed with.</summary>
    public void Expect(string id, string from) { lock (_gate) _expected[id] = (from, now() + 20); }
    public void Forget(string id) { lock (_gate) _expected.Remove(id); }
    public bool Any { get { lock (_gate) return _ears.Count > 0; } }
    /// <summary>This device listens now.</summary>
    public bool Hears(string who) { lock (_gate) return _ears.Any(e => !e.Over && Space.SpaceIds.Same(e.Who, who)); }
    public void Stop() { List<Ear> all; lock (_gate) { all = [.. _ears]; _expected.Clear(); } foreach (var e in all) Close(e, 1000); }

    public async Task HandleAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[128 * 1024];
        var first = SoundTalk.ReadAsync(ws, buffer, ct);
        if (await Task.WhenAny(first, Task.Delay(OpenTimeout, ct)).ConfigureAwait(false) != first || await Safe(first).ConfigureAwait(false) is not { Type: WebSocketMessageType.Text } m || Admit(ws, Encoding.UTF8.GetString(m.Data)) is not { } ear)
        {
            await SoundTalk.CloseAsync(ws, 4003).ConfigureAwait(false);
            return;
        }
        if (ear.Code is { } no) { await SoundTalk.CloseAsync(ws, no).ConfigureAwait(false); return; }
        var lost = true;
        var writer = Task.Run(() => WriteAsync(ear, ct), CancellationToken.None);
        try
        {
            await SayAsync(ear, "soundOpened", new() { ["codec"] = ear.Pcm ? "pcm" : "aac", ["rate"] = 48_000, ["channels"] = 2, ["config"] = Convert.ToBase64String(_encoder?.Config ?? []) }).ConfigureAwait(false);
            Began?.Invoke(ear.Who);
            while (!ear.Over)
            {
                if (await SoundTalk.ReadAsync(ws, buffer, ct).ConfigureAwait(false) is not { } r) { lost = ws.CloseStatus is not WebSocketCloseStatus.NormalClosure; break; }
                if (r.Type == WebSocketMessageType.Text && SoundTalk.Open(Encoding.UTF8.GetString(r.Data), ear.Key) is { Type: "soundClose" }) { lost = false; break; }
            }
        }
        catch { /* the line broke */ }
        finally
        {
            if (ear.Over) lost = false;
            Close(ear, 1000);
            IDisposable? done = null;
            lock (_gate)
            {
                _ears.Remove(ear);
                if (_ears.Count == 0) { (done, _listening) = (_listening, null); _encoder?.Dispose(); _encoder = null; _quiet = 0; }
            }
            done?.Dispose();
            Ended?.Invoke(ear.Who, lost);
            await writer.ConfigureAwait(false);
        }
    }

    static async Task<(WebSocketMessageType Type, byte[] Data)?> Safe(Task<(WebSocketMessageType, byte[])?> t) { try { return await t.ConfigureAwait(false); } catch { return null; } }

    Ear? Admit(WebSocket ws, string text)
    {
        // A computer says who it is beside the sealed box, as with /screen; the phone just has the pairing key.
        string? from = null, box = null;
        if (text.StartsWith('{') && LenientJson.TryParse(text) is { } doc) using (doc) (from, box) = (doc.RootElement.Str("from"), doc.RootElement.Str("box"));
        if (key(from) is not { } k || SoundTalk.Open(box ?? text, k) is not { Type: "soundOpen", Data: var d } || d.Str("id") is not { } id) return null;
        var codecs = d.StrList("codecs");
        lock (_gate)
        {
            if (!_expected.TryGetValue(id, out var x) || x.Until < now() || !x.From.Equals(from ?? Space.SpaceIds.Phone, StringComparison.OrdinalIgnoreCase)) return null;
            if (_ears.Count >= 2 || _ears.Any(e => e.Who == x.From)) return new Ear { Who = x.From, Key = k, Ws = ws, Code = 4013 };
            if (codecs.Contains("aac")) _encoder ??= system.Encoder();
            var pcm = _encoder is null || !codecs.Contains("aac");
            if (pcm && !codecs.Contains("pcm")) return null;
            _expected.Remove(id);
            var ear = new Ear { Who = x.From, Key = k, Ws = ws, Pcm = pcm };
            _ears.Add(ear);
            _listening ??= system.Listen(Take, Stop, () => Moved?.Invoke());
            return _listening is null ? Refuse(ear) : ear;
        }
        Ear Refuse(Ear e) { _ears.Remove(e); return new Ear { Who = e.Who, Key = k, Ws = ws, Code = 1011 }; }
    }

    async Task SayAsync(Ear e, string type, JsonObject d) => await SendAsync(e, Encoding.UTF8.GetBytes(SoundTalk.Seal(type, d, e.Key)), WebSocketMessageType.Text).ConfigureAwait(false);
    public void Tell(string state) { List<Ear> all; lock (_gate) all = [.. _ears]; foreach (var e in all) _ = SayAsync(e, "soundIs", new() { ["state"] = state }); }

    /// <summary>The next bit of what this computer plays.</summary>
    void Take(float[] pairs)
    {
        if (pairs.Length == 0) return;
        var peak = SoundMath.Peak(pairs);
        Took?.Invoke(peak);
        lock (_gate)
        {
            if (_ears.Count == 0) return;
            var seconds = pairs.Length / 2 / 48_000.0;
            _quiet = peak > 0.00001f ? 0 : _quiet + seconds;
            if (_quiet > 1)
            {
                // Nothing to hear: a sign twice a second instead of sound.
                if (_quiet > 1.5) { _quiet = 1.0001; foreach (var e in _ears) Put(e, SoundPacket.Quiet, [], 0); }
                _pts += (ulong)(seconds * 1e6);
                return;
            }
            foreach (var e in _ears.Where(e => e.Pcm))
                foreach (var part in pairs.Chunk(960)) Put(e, SoundPacket.Sound, MemoryMarshal.AsBytes<short>(SoundMath.ToShorts(part)).ToArray(), part.Length / 96.0);
            if (_encoder is { } code && _ears.Any(e => !e.Pcm)) foreach (var f in code.Take(pairs)) foreach (var e in _ears.Where(e => !e.Pcm)) Put(e, SoundPacket.Sound, f, 1024 / 48.0);
            _pts += (ulong)(seconds * 1e6);
        }
    }

    void Put(Ear e, byte kind, byte[] body, double ms)
    {
        e.Queue.Add(LinkCrypto.EncryptBytes(new SoundPacket(kind, e.Seq++, _pts, body).Wire(), e.Key), ms);
        e.Signal.Release();
    }

    async Task WriteAsync(Ear e, CancellationToken ct)
    {
        try
        {
            while (!e.Over)
            {
                await e.Signal.WaitAsync(ct).ConfigureAwait(false);
                byte[]? d;
                lock (_gate) d = e.Queue.Next();
                if (d is not null) await SendAsync(e, d, WebSocketMessageType.Binary).ConfigureAwait(false);
            }
        }
        catch { /* it's over */ }
    }

    static async Task SendAsync(Ear e, byte[] d, WebSocketMessageType type)
    {
        await e.Send.WaitAsync().ConfigureAwait(false);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (!e.Over) await e.Ws.SendAsync(d, type, true, limit.Token).ConfigureAwait(false);
        }
        catch { e.Over = true; }
        finally { e.Send.Release(); }
    }

    static void Close(Ear e, int code)
    {
        if (e.Over && e.Ws.State != WebSocketState.Open) { e.Signal.Release(); return; }
        e.Over = true;
        e.Signal.Release();
        _ = Task.Run(async () => { await SoundTalk.CloseAsync(e.Ws, code).ConfigureAwait(false); await Task.Delay(300).ConfigureAwait(false); try { e.Ws.Abort(); } catch { } });
    }
}

/// <summary>The side where it is heard.</summary>
public sealed class SoundCall(ISoundSystem system, string id, string me, byte[] key, IReadOnlyList<string> hosts, int port, Func<double> now) : IDisposable
{
    readonly SoundStore _store = new();
    readonly object _gate = new();
    readonly CancellationTokenSource _cts = new();
    readonly TaskCompletionSource<string?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    IDisposable? _playing;
    int _over;

    /// <summary>Null: it is heard. Else why not.</summary>
    public Task<string?> Result => _result.Task;
    /// <summary>Once, after it was heard: it ended.</summary>
    public event Action? Over;
    public (double Waiting, int Lost, double Target) Stats { get { lock (_gate) return (_store.Waiting, _store.Lost, _store.Target); } }

    public void Start() => _ = Task.Run(RunAsync);

    async Task<ClientWebSocket?> DialAsync()
    {
        var tries = hosts.Take(8).Select(async h =>
        {
            var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(6));
                await ws.ConnectAsync(new Uri($"ws://{(h.Contains(':') ? $"[{h}]" : h)}:{port}/sound"), limit.Token).ConfigureAwait(false);
                return ws;
            }
            catch { ws.Dispose(); return null; }
        }).ToList();
        while (tries.Count > 0)
        {
            var t = await Task.WhenAny(tries).ConfigureAwait(false);
            tries.Remove(t);
            if (await t.ConfigureAwait(false) is not { } got) continue;
            foreach (var late in tries) _ = late.ContinueWith(l => { l.Result?.Abort(); l.Result?.Dispose(); }, TaskScheduler.Default);
            return got;
        }
        return null;
    }

    async Task RunAsync()
    {
        using var ws = await DialAsync().ConfigureAwait(false);
        if (ws is null) { End("unreachable"); return; }
        ISoundDecoder? decoder = null;
        try
        {
            var box = SoundTalk.Seal("soundOpen", new() { ["id"] = id, ["as"] = me, ["codecs"] = new JsonArray("aac", "pcm") }, key);
            await SendAsync(ws, new JsonObject { ["from"] = me, ["box"] = box }.ToJsonString()).ConfigureAwait(false);
            var buffer = new byte[256 * 1024];
            SoundHush? hush = null;
            var pcm = false;
            var stats = now();
            var read = SoundTalk.ReadAsync(ws, buffer, _cts.Token);
            var heard = now();
            while (!_cts.IsCancellationRequested)
            {
                if (await Task.WhenAny(read, Task.Delay(250, _cts.Token)).ConfigureAwait(false) != read)
                {
                    if (now() - heard > 5) { End("unreachable"); return; } // not even the sign that it is quiet
                    if (hush is not null && !_result.Task.IsCompleted && hush.Take(0, now()) == "silent") { End("silent"); return; }
                    if (now() - stats > 5) { stats = now(); var s = Stats; await SendAsync(ws, SoundTalk.Seal("soundStats", new() { ["wait"] = (int)(s.Waiting * 1000), ["lost"] = s.Lost }, key)).ConfigureAwait(false); }
                    continue;
                }
                if (await read.ConfigureAwait(false) is not { } m) { End((int?)ws.CloseStatus switch { 4013 => "busy", 4003 => "off", _ => "gone" }); return; }
                read = SoundTalk.ReadAsync(ws, buffer, _cts.Token);
                heard = now();
                if (m.Type == WebSocketMessageType.Text)
                {
                    if (hush is not null || SoundTalk.Open(Encoding.UTF8.GetString(m.Data), key) is not { Type: "soundOpened", Data: var d }) continue;
                    pcm = d.Str("codec") == "pcm";
                    if (d.Int("rate") is not 48_000 || d.Int("channels") is not 2 || !pcm && (decoder = system.Decoder(LenientJson.Base64(d.Str("config")) ?? [0x11, 0x90])) is null) { End("cant"); return; }
                    hush = new SoundHush(now());
                    _playing = system.Play(Fill, () => End("gone"));
                    if (_playing is null) { End("failed"); return; }
                    continue;
                }
                if (hush is null || SoundPacket.Read(LinkCrypto.TryDecryptBytes(m.Data, key)) is not { } p) continue;
                float[] sound = [];
                lock (_gate) if (!_store.Comes(p.Seq)) continue;
                if (p.Kind == SoundPacket.Quiet) { lock (_gate) _store.Hush(true); }
                else
                {
                    sound = pcm ? SoundMath.ToFloats(MemoryMarshal.Cast<byte, short>(p.Body)) : decoder!.Take(p.Body);
                    lock (_gate) { _store.Hush(false); _store.Add(sound); }
                }
                if (_result.Task.IsCompleted) continue;
                switch (hush.Take(SoundMath.Peak(sound), now())) { case "sound": _result.TrySetResult(null); break; case "silent": End("silent"); return; }
            }
            await SendAsync(ws, SoundTalk.Seal("soundClose", [], key)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { try { await SendAsync(ws, SoundTalk.Seal("soundClose", [], key)).ConfigureAwait(false); await SoundTalk.CloseAsync(ws, 1000).ConfigureAwait(false); } catch { } }
        catch { End("gone"); }
        finally { decoder?.Dispose(); End(null); }
    }

    static async Task SendAsync(WebSocket ws, string text)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, limit.Token).ConfigureAwait(false);
    }

    void Fill(Span<float> to) { lock (_gate) _store.Take(to); }

    void End(string? why)
    {
        if (Interlocked.Exchange(ref _over, 1) != 0) return;
        var played = !_result.TrySetResult(why ?? "gone");
        try { _cts.Cancel(); } catch { }
        _playing?.Dispose();
        if (played) Over?.Invoke();
    }

    public void Dispose() { try { _cts.Cancel(); } catch { } _playing?.Dispose(); }
}
