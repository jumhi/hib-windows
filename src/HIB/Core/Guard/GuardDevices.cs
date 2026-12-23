// H.I.B as a device that other PCs' guards allow (SPACE.md §23.3, §23.4): the keys for them, "They match", and the sealed line this
// computer's mouse and keyboard take while the other PC is locked or an administrator's window is in front there. The assistant has no way
// in: nothing here is called by it, and its own door (AssistantHost) never comes here.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Guard;

/// <summary>Small secrets of this user, sealed with DPAPI on Windows, readable only by them elsewhere.</summary>
public sealed class UserVault(string folder) : IGuardVault
{
    static readonly byte[] Salt = Encoding.UTF8.GetBytes("H.I.B guard device v1");
    string PathOf(string name) => Path.Combine(folder, "guard-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)), 0, 8) + ".bin");

    public byte[]? Read(string name)
    {
        try
        {
            if (!File.Exists(PathOf(name))) return null;
            var b = File.ReadAllBytes(PathOf(name));
            return OperatingSystem.IsWindows() ? ProtectedData.Unprotect(b, Salt, DataProtectionScope.CurrentUser) : b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    public void Write(string name, byte[] data)
    {
        var fresh = PathOf(name) + ".new";
        if (OperatingSystem.IsWindows()) File.WriteAllBytes(fresh, ProtectedData.Protect(data, Salt, DataProtectionScope.CurrentUser));
        else using (var f = new FileStream(fresh, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite })) f.Write(data);
        File.Move(fresh, PathOf(name), true);
    }

    public void Delete(string name) { try { File.Delete(PathOf(name)); } catch (IOException) { } }
}

/// <summary>Six digits to compare: <see cref="Answer"/> with true for "They match".</summary>
public sealed record GuardCompare(string Pc, string Name, string Digits, Action<bool> Answer);

public sealed class GuardDevices : IDisposable
{
    sealed class Asked { public required byte[] Commit; public required ECDiffieHellman D; public DateTime Until = DateTime.UtcNow + GuardPairing.Longest; }

    sealed class Line : IDisposable
    {
        public volatile GuardLine? Sealed;
        public volatile GuardState State = GuardState.Unknown;
        public volatile string Drive = "off";
        public volatile bool Asks;
        public long Hand, Asked;
        public readonly CancellationTokenSource Over = new();
        public void Dispose() { Over.Cancel(); Sealed?.Dispose(); }
    }

    readonly LinkBus _bus;
    readonly IGuardVault _vault;
    readonly Func<string> _own;
    readonly Func<string, string?> _address;
    readonly ConcurrentDictionary<string, Asked> _asked = new();
    readonly ConcurrentDictionary<string, (string State, bool Mine, int Port, bool Shut)> _states = new();
    readonly ConcurrentDictionary<string, Line> _lines = new();

    /// <param name="address">Where a linked computer is now.</param>
    public GuardDevices(LinkBus bus, IGuardVault vault, Func<string> own, Func<string, string?> address)
    {
        (_bus, _vault, _own, _address) = (bus, vault, own, address);
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
    }

    /// <summary>The digits are here: a person has to compare them. Any thread.</summary>
    public event Action<GuardCompare>? Compare;
    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>"ready", "off", "managed", or null: it hasn't said.</summary>
    public string? StateOf(string pc) => _states.TryGetValue(pc, out var s) ? s.State : null;
    public bool IsAllowedAt(string pc) => _states.TryGetValue(pc, out var s) && s.Mine && _vault.Read(pc) is not null;

    /// <summary>For tests: a guard that is ready, without its app beside it.</summary>
    internal void Known(string pc, int port, bool shut = false) => _states[pc] = ("ready", true, port, shut);

    void OnLinked(string id, bool on) { if (!on) { _states.TryRemove(id, out _); Close(id); Changed?.Invoke(); } }

    void OnHeard(string from, string type, JsonElement d)
    {
        if (from == SpaceIds.Phone || d.ValueKind != JsonValueKind.Object) return;
        switch (type)
        {
            case "guardState":
                _states[from] = (d.Str("state") ?? "off", d.Bool("device") ?? false, d.Int("port") is { } p and > 0 and < 65536 ? p : GuardServerOptions.DefaultPort, d.Str("desk") is GuardState.AtLock or GuardState.AtSignIn or GuardState.AtUac);
                Changed?.Invoke();
                break;
            case "guardOffer":
                if (LenientJson.Base64(d.Str("commit")) is not { Length: 32 } commit) return;
                var mine = new Asked { Commit = commit, D = GuardCrypto.NewKey() };
                _asked[from] = mine;
                _ = _bus.SendAsync(from, "guardKey", new { device = _own(), name = _own(), key = Convert.ToBase64String(GuardCrypto.Point(mine.D)) });
                break;
            case "guardReveal":
                if (!_asked.TryRemove(from, out var a) || DateTime.UtcNow > a.Until) return;
                if (LenientJson.Base64(d.Str("key")) is not { } g || LenientJson.Base64(d.Str("r")) is not { } r || !GuardCrypto.IsPoint(g) || !GuardCrypto.Kept(a.Commit, g, r))
                {
                    Write($"[guard] {from} didn't keep its promise: nothing was allowed");
                    return;
                }
                var name = _bus.Devices.FirstOrDefault(x => x.Id == from).Name ?? from;
                Compare?.Invoke(new(from, name, GuardCrypto.Digits(g, GuardCrypto.Point(a.D), r), yes => { if (yes) Keep(from, a.D, g); a.D.Dispose(); }));
                break;
        }
    }

    /// <summary>secret ‖ own point ‖ the guard's point.</summary>
    void Keep(string pc, ECDiffieHellman d, byte[] g)
    {
        var p = d.ExportParameters(true);
        var all = new byte[GuardCrypto.SecretSize + 2 * GuardCrypto.PointSize];
        try
        {
            p.D!.CopyTo(all, GuardCrypto.SecretSize - p.D!.Length);
            GuardCrypto.Point(d).CopyTo(all, GuardCrypto.SecretSize);
            g.CopyTo(all, GuardCrypto.SecretSize + GuardCrypto.PointSize);
            _vault.Write(pc, all);
        }
        finally { CryptographicOperations.ZeroMemory(all); CryptographicOperations.ZeroMemory(p.D); }
        Write($"[guard] this computer may use {pc} while it's locked");
        Changed?.Invoke();
    }

    // ---------------- the line ----------------

    /// <summary>The mouse goes there: the line opens beside the ordinary link.</summary>
    public void Open(string pc)
    {
        if (!IsAllowedAt(pc) || _address(pc) is not { } host) return;
        var line = new Line();
        if (!_lines.TryAdd(pc, line)) return;
        var port = _states.TryGetValue(pc, out var s) ? s.Port : GuardServerOptions.DefaultPort;
        _ = Task.Run(() => RunAsync(pc, host, port, line));
    }

    /// <summary>The mouse came home.</summary>
    public void Close(string pc) { if (_lines.TryRemove(pc, out var line)) line.Dispose(); }

    async Task RunAsync(string pc, string host, int port, Line line)
    {
        try
        {
            while (!line.Over.IsCancellationRequested)
            {
                try { await TalkAsync(pc, host, port, line).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or CryptographicException or ObjectDisposedException) { }
                line.Sealed?.Dispose();
                (line.Sealed, line.Asks, line.Drive) = (null, false, "off");
                await Task.Delay(3000, line.Over.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task TalkAsync(string pc, string host, int port, Line line)
    {
        if (_vault.Read(pc) is not { } kept || kept.Length != GuardCrypto.SecretSize + 2 * GuardCrypto.PointSize) { line.Over.Cancel(); return; }
        using var tcp = new TcpClient { NoDelay = true };
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(line.Over.Token);
        soon.CancelAfter(TimeSpan.FromSeconds(5));
        GuardLine to;
        byte[] first;
        try
        {
            await tcp.ConnectAsync(host, port, soon.Token).ConfigureAwait(false);
            using var d = GuardCrypto.Key(kept.AsSpan(0, GuardCrypto.SecretSize), kept.AsSpan(GuardCrypto.SecretSize, GuardCrypto.PointSize));
            (to, first) = await GuardLine.OpenAsync(tcp.GetStream(), _own(), _own(), d, kept[(GuardCrypto.SecretSize + GuardCrypto.PointSize)..], soon.Token).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(kept); }
        Take(line, first);
        line.Sealed = to;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(line.Over.Token);
        var ping = Task.Run(async () => { for (var n = 1; ; n++) { await Task.Delay(5000, end.Token).ConfigureAwait(false); await to.SendAsync(Encoding.ASCII.GetBytes($$"""{"t":"ping","n":{{n}}}"""), end.Token).ConfigureAwait(false); } });
        try
        {
            while (true)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(end.Token);
                quiet.CancelAfter(TimeSpan.FromSeconds(15));
                if (await to.ReceiveAsync(quiet.Token).ConfigureAwait(false) is not { } f) return;
                // Open again: the ordinary link goes on by itself, and the guard lets go of what is still held.
                if (Take(line, f) && !Guarded(line) && line.Asks) { line.Asks = false; await to.SendAsync("""{"t":"drive","on":false}"""u8.ToArray(), end.Token).ConfigureAwait(false); }
            }
        }
        finally { end.Cancel(); try { await ping.ConfigureAwait(false); } catch { } }
    }

    static bool Take(Line line, byte[] frame)
    {
        if (frame.Length == 0 || frame[0] != '{' || GuardLocal.Parse(frame) is not { } o || GuardState.Read(frame) is not { } s) return false;
        (line.State, line.Drive) = (s, GuardLocal.Str(o, "drive") ?? "off");
        return true;
    }

    static bool Guarded(Line line) => line.State.Desk != GuardState.AtUser || line.State.Admin;

    bool IsShut(string pc) => _states.TryGetValue(pc, out var s) && s.Shut;

    static readonly Dictionary<string, string> Orders = new() { ["ctlMove"] = "move", ["ctlRel"] = "rel", ["ctlButton"] = "button", ["ctlWheel"] = "wheel", ["ctlKey"] = "key" };

    /// <summary>
    /// Sends one move or press over the sealed line when that is where it has to go now. False: it goes over the ordinary link, as always.
    /// Called one after the other for a PC.
    /// </summary>
    public async Task<bool> SendAsync(string pc, string ctl, JsonObject data)
    {
        if (!Orders.TryGetValue(ctl, out var t)) return false;
        // Only a PC that allowed this device has another line to wait for.
        if (!_lines.TryGetValue(pc, out var line))
        {
            if (!IsShut(pc) || !IsAllowedAt(pc)) return false;
            Open(pc);
            if (!_lines.TryGetValue(pc, out line)) return false;
        }
        var typed = t is "key" or "button"; // may be part of a password: rather lost than sent another way
        if (line.Sealed is not { } to)
        {
            if (!IsShut(pc)) return false;
            // The PC is locked and the line is still opening: what is typed at once waits for it. It never goes another way.
            for (var i = 0; i < 100 && line.Sealed is null && IsShut(pc) && !line.Over.IsCancellationRequested; i++) await Task.Delay(30).ConfigureAwait(false);
            if ((to = line.Sealed!) is null) return IsShut(pc) && typed;
        }
        // H.I.B there may notice the lock before its guard says so.
        if (!Guarded(line) && !IsShut(pc)) return false;
        if (line.Drive == "stopped") return typed;
        try
        {
            // Another device took over, or Stop is over: asked again by a press, or by a hand that rested, not by each step of the mouse.
            var at = Environment.TickCount64;
            var rested = at - Interlocked.Exchange(ref line.Hand, at) > 1000;
            if (line.Asks && line.Drive == "off" && at - line.Asked > 1000 && (rested || (t is "button" or "key") && data["down"]?.GetValue<bool>() == true)) line.Asks = false;
            if (!line.Asks) { line.Asks = true; line.Asked = at; await to.SendAsync("""{"t":"drive","on":true}"""u8.ToArray()).ConfigureAwait(false); }
            var order = new JsonObject { ["t"] = t };
            foreach (var (k, v) in data) order[k] = v?.DeepClone();
            var body = JsonSerializer.SerializeToUtf8Bytes(order);
            try { await to.SendAsync(body).ConfigureAwait(false); } finally { CryptographicOperations.ZeroMemory(body); }
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { return typed; }
    }

    void Write(string text) { try { Log?.Invoke(text); } catch { } }

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
        foreach (var pc in _lines.Keys.ToList()) Close(pc);
    }
}
