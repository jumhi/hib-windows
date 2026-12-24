// H.I.B (docs/SPACE.md §26): one clipboard for all computers, also without the phone. A copy made here goes straight to the linked computers;
// copied files are only offered, and come when somebody touches the other computer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Phone;

/// <summary>What was copied: names and sizes, never a path.</summary>
public sealed record ClipOffer(string Id, long Ts, string Origin, IReadOnlyList<(string Name, long Size)> Files)
{
    public const int MostFiles = 50, Piece = 96 * 1024;
    public const long MostBytes = 200_000_000, Shows = 5_000_000, Lives = 600_000;
    public long Bytes => Files.Sum(f => f.Size);
    public string Words => Files.Count == 1 ? Files[0].Name : $"{Files.Count} files";

    public static ClipOffer? Of(string id, long ts, string origin, IReadOnlyList<(string Name, long Size)> files)
    {
        if (id.Length is 0 or > 128 || files.Count is 0 or > MostFiles || files.Any(f => f.Size is < 0 or > MostBytes) || files.Sum(f => f.Size) > MostBytes) return null;
        return new ClipOffer(id, ts, origin, Safe(files.Select(f => f.Name)).Zip(files, (n, f) => (n, f.Size)).ToList());
    }

    public static ClipOffer? Parse(JsonElement d, string from, long now)
    {
        if (d.Str("id") is not { } id || !d.TryGetProperty("files", out var l) || l.ValueKind != JsonValueKind.Array || l.GetArrayLength() > MostFiles) return null;
        var files = new List<(string, long)>();
        foreach (var f in l.EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.Object || f.Str("name") is not { } n || f.Long("size") is not { } s) return null;
            files.Add((n, s));
        }
        return Of(id, Math.Min(d.Long("ts") ?? now, now), d.Str("origin") ?? from, files); // the other clock may be ahead
    }

    public JsonObject ToWire() => new()
    {
        ["id"] = Id, ["ts"] = Ts, ["origin"] = Origin,
        ["files"] = new JsonArray(Files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["size"] = f.Size }).ToArray()),
    };

    static readonly HashSet<string> Taken = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    /// <summary>Only the last part of a name, without anything a system trips over; two of the same are told apart.</summary>
    public static IReadOnlyList<string> Safe(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return names.Select(raw =>
        {
            var n = raw.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            n = new string(n.Where(c => c >= 32 && c != 127 && !"<>:\"|?*".Contains(c)).ToArray()).Trim().TrimStart('.').TrimEnd('.', ' ');
            if (n.Length == 0) n = "File";
            var ext = Path.GetExtension(n);
            var body = Path.GetFileNameWithoutExtension(n);
            if (ext.Length > 21) (body, ext) = (n, "");
            if (body.Length > 120) body = body[..120];
            if (Taken.Contains(body.Split('.')[0])) body = "_" + body;
            var o = body + ext;
            for (var i = 2; !seen.Add(o); i++) o = $"{body} {i}{ext}";
            return o;
        }).ToList();
    }
}

public sealed class ClipPeers : IDisposable
{
    sealed class Intake(ClipOffer offer, string peer, string folder)
    {
        public readonly ClipOffer Offer = offer;
        public readonly string Peer = peer, Folder = folder;
        public int File;
        public long At, Done;
        public DateTime Heard = DateTime.UtcNow;
        public FileStream? Out;
        public string Path(int i) => System.IO.Path.Combine(Folder, Offer.Files[i].Name);
    }

    readonly LinkBus _bus;
    readonly SpaceEngine _space;
    readonly Func<ClipboardSync?> _clipboard;
    readonly Func<IClipboardBridge?> _bridge;
    readonly Func<bool> _away;
    readonly Func<string, bool> _phoneHas;
    readonly object _gate = new();
    readonly Timer _watch;
    ClipboardSync? _on;
    (ClipOffer Offer, IReadOnlyList<string> Paths)? _mine;
    (ClipOffer Offer, string Peer, long At)? _theirs;
    Intake? _intake;
    int _looking;

    /// <param name="away">This computer's mouse and keys are on another one: what is touched isn't meant for here.</param>
    public ClipPeers(LinkBus bus, SpaceEngine space, Func<ClipboardSync?> clipboard, Func<IClipboardBridge?> bridge, Func<bool> away, Func<string, bool> phoneHas, string folder)
    {
        (_bus, _space, _clipboard, _bridge, _away, _phoneHas, Folder) = (bus, space, clipboard, bridge, away, phoneHas, folder);
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
        _watch = new Timer(_ => _ = LookAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Files from other clipboards; emptied by <see cref="HIB.Core.Everyday.Care"/>.</summary>
    public string Folder { get; }
    /// <summary>Seconds since somebody touched this computer (tests set it).</summary>
    public Func<double?> Idle { get; set; } = DesktopActivity.Idle;
    public event Action<string>? Log;
    /// <summary>Something large is on its way: what, from whom, how much of it (0…1); null when that is over. The text when it's ready.</summary>
    public event Action<string, string, double?>? Bringing;

    /// <summary>Another clipboard was attached.</summary>
    public void Use(ClipboardSync clipboard)
    {
        if (_on is { } old) Leave(old);
        _on = clipboard;
        clipboard.Copied += OnCopied;
        clipboard.FilesCopied += OnFiles;
        clipboard.Applied += OnApplied;
    }

    IEnumerable<PeerLink> Peers => _space.Network.Links.Where(l => l.Hello is { Clip: > 0 });
    void Say(string s) => Log?.Invoke("[clip] " + s);

    async Task GiveAsync(Clip c, PeerLink l)
    {
        if (SpaceIds.Same(c.Origin, l.PeerId)) return;
        if (await l.SendAsync("clip", c.ToWire()).ConfigureAwait(false)) Say($"sent id={c.ShortId} from={c.Origin} via=direct");
    }

    void OnCopied(Clip c) { foreach (var l in Peers) _ = Task.Run(() => GiveAsync(c, l)); }

    void OnApplied(Clip c, string via)
    {
        if (via == "phone") { foreach (var l in Peers.Where(l => !PhoneHas(l.PeerId))) _ = Task.Run(() => GiveAsync(c, l)); }
        else if (via == "direct" && !SpaceIds.Same(c.Origin, SpaceIds.Phone) && !PhoneHas(c.Origin)) _ = _clipboard()?.PassToPhoneAsync(c);
    }

    /// <summary>That computer has the phone's own link too, so it hears the phone's clips itself.</summary>
    bool PhoneHas(string id) => _bus.Has(SpaceIds.Phone) && (SpaceIds.Same(id, _space.ThisDeviceName) || _phoneHas(id));

    void OnLinked(string id, bool on)
    {
        if (!on) { lock (_gate) if (_theirs?.Peer == id) Drop(); return; }
        if (id == SpaceIds.Phone) return;
        _ = Task.Run(async () =>
        {
            if (_space.Network.Get(id) is { Hello.Clip: > 0 } l && _clipboard() is { } cb && await cb.CatchUpForAsync(id).ConfigureAwait(false) is { } c) await GiveAsync(c, l).ConfigureAwait(false);
        });
    }

    void OnHeard(string from, string type, JsonElement d)
    {
        if (from == SpaceIds.Phone) return;
        switch (type)
        {
            case "clip":
                if (_clipboard() is not { } cb) return;
                var text = d.Str("text");
                var png = string.IsNullOrEmpty(text) ? LenientJson.Base64(d.Str("png")) : null;
                if (string.IsNullOrEmpty(text) && png is not { Length: > 8 }) return;
                if (png is not null && !png.AsSpan(0, 4).SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return;
                _ = cb.ApplyAsync(ClipIdentity.FromWire(d, png is null ? text : null, png, from, ClipIdentity.NowMs()), "direct");
                break;
            case "clipFiles":
                if (ClipOffer.Parse(d, from, ClipIdentity.NowMs()) is { } o) _ = OfferedAsync(o, from);
                break;
            case "clipFilesGet": _ = Task.Run(() => SendFilesAsync(d.Str("id") ?? "", from)); break;
            case "clipFile": Piece(d, from); break;
        }
    }

    // ---------------- files copied here ----------------

    void OnFiles(long ts) => _ = Task.Run(async () =>
    {
        try
        {
            lock (_gate) { _mine = null; Drop(); }
            if (_clipboard() is not { IsOn: true } || _bridge() is not { } b || await b.GetFilesAsync().ConfigureAwait(false) is not { Count: > 0 } paths) return;
            if (paths.Any(p => !File.Exists(p))) return; // a folder: paste would bring half of it
            if (paths.Any(p => p.StartsWith(Folder, StringComparison.OrdinalIgnoreCase))) return;
            if (ClipOffer.Of(ClipIdentity.NewId(), ts, _space.ThisDeviceName, paths.Select(p => (Path.GetFileName(p), new FileInfo(p).Length)).ToList()) is not { } o) { Say("copied files are too many or too big to go along"); return; }
            lock (_gate) _mine = (o, paths);
            foreach (var l in Peers) if (await l.SendAsync("clipFiles", o.ToWire()).ConfigureAwait(false)) Say($"offered {o.Files.Count} files id={ClipIdentity.Short(o.Id)}");
        }
        catch (Exception ex) { Say("copied files couldn't be offered: " + ex.GetType().Name); }
    });

    async Task SendFilesAsync(string id, string to)
    {
        (ClipOffer Offer, IReadOnlyList<string> Paths)? mine;
        lock (_gate) mine = _mine;
        Task Gone() => _bus.SendAsync(to, "clipFile", new JsonObject { ["id"] = id, ["gone"] = true });
        if (mine is not { } m || m.Offer.Id != id || ClipIdentity.NowMs() - m.Offer.Ts > ClipOffer.Lives) { await Gone().ConfigureAwait(false); return; }
        try
        {
            var buffer = new byte[ClipOffer.Piece];
            for (var i = 0; i < m.Paths.Count; i++)
            {
                await using var f = new FileStream(m.Paths[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long at = 0, size = m.Offer.Files[i].Size;
                do
                {
                    var want = (int)Math.Min(ClipOffer.Piece, size - at);
                    var n = await f.ReadAtLeastAsync(buffer.AsMemory(0, want), want, throwOnEndOfStream: false).ConfigureAwait(false);
                    if (n != want) { await Gone().ConfigureAwait(false); return; } // it changed meanwhile
                    // One piece on its way at a time: the mouse goes in between.
                    if (!await _bus.SendAsync(to, "clipFile", new JsonObject { ["id"] = id, ["i"] = i, ["at"] = at, ["b"] = Convert.ToBase64String(buffer, 0, n), ["end"] = at + n == size }).ConfigureAwait(false)) return;
                    at += n;
                } while (at < size);
            }
            Say($"sent {m.Paths.Count} files id={ClipIdentity.Short(id)} via=direct");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Gone().ConfigureAwait(false); }
    }

    // ---------------- files copied there ----------------

    async Task OfferedAsync(ClipOffer o, string from)
    {
        if (_clipboard() is not { IsOn: true } cb || await cb.HasNewerAsync(o.Ts).ConfigureAwait(false)) return;
        lock (_gate) { Drop(); _theirs = (o, from, Environment.TickCount64); }
        _watch.Change(400, 400);
    }

    /// <summary>Somebody touched this computer after the offer came: bring them.</summary>
    public async Task LookAsync()
    {
        if (Interlocked.Exchange(ref _looking, 1) != 0) return;
        try
        {
            (ClipOffer Offer, string Peer, long At)? theirs;
            lock (_gate)
            {
                if (_intake is { } i) { if ((DateTime.UtcNow - i.Heard).TotalSeconds > 20) { Say("the files stopped coming"); Drop(); } return; }
                theirs = _theirs;
            }
            if (theirs is not { } t) { _watch.Change(Timeout.Infinite, Timeout.Infinite); return; }
            var age = (Environment.TickCount64 - t.At) / 1000.0;
            if (age * 1000 > ClipOffer.Lives || _clipboard() is not { } cb || await cb.HasNewerAsync(t.Offer.Ts).ConfigureAwait(false)) { lock (_gate) Drop(); return; }
            if (Idle() is not { } idle || idle >= age - 0.3 || _away()) return;
            var dir = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            lock (_gate) { if (_theirs?.Offer.Id != t.Offer.Id) return; _intake = new Intake(t.Offer, t.Peer, dir); }
            if (t.Offer.Bytes > ClipOffer.Shows) Bringing?.Invoke(t.Offer.Words, t.Peer, 0);
            await _bus.SendAsync(t.Peer, "clipFilesGet", new JsonObject { ["id"] = t.Offer.Id }).ConfigureAwait(false);
        }
        catch (Exception ex) { Say("couldn't bring the files: " + ex.GetType().Name); lock (_gate) Drop(); }
        finally { Volatile.Write(ref _looking, 0); }
    }

    /// <summary>In order, on the link's own thread.</summary>
    void Piece(JsonElement d, string from)
    {
        Intake? ready = null;
        lock (_gate)
        {
            if (_intake is not { } n || n.Peer != from || d.Str("id") != n.Offer.Id) return;
            var o = n.Offer;
            if (d.Bool("gone") == true) { Drop(); return; }
            var b = LenientJson.Base64(d.Str("b")) ?? [];
            var end = d.Bool("end") == true;
            if (n.File >= o.Files.Count || d.Int("i") != n.File || d.Long("at") != n.At || b.Length > ClipOffer.Piece || n.At + b.Length > o.Files[n.File].Size || !end && b.Length == 0 || end && n.At + b.Length != o.Files[n.File].Size)
            {
                Say("a file came broken");
                Drop();
                return;
            }
            try
            {
                n.Out ??= new FileStream(n.Path(n.File), FileMode.CreateNew, FileAccess.Write);
                n.Out.Write(b);
                n.At += b.Length; n.Done += b.Length; n.Heard = DateTime.UtcNow;
                if (end) { n.Out.Dispose(); n.Out = null; n.File++; n.At = 0; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say("a file couldn't be written"); Drop(); return; }
            if (n.File == o.Files.Count) { ready = n; _intake = null; _theirs = null; }
            else if (o.Bytes > ClipOffer.Shows) Bringing?.Invoke(o.Words, from, (double)n.Done / o.Bytes);
        }
        if (ready is null) return;
        _ = Task.Run(async () =>
        {
            var ok = _clipboard() is { } cb && await cb.PutFilesAsync(Enumerable.Range(0, ready.Offer.Files.Count).Select(ready.Path).ToList(), ready.Offer.Ts).ConfigureAwait(false);
            if (ok) Say($"applied {ready.Offer.Files.Count} files id={ClipIdentity.Short(ready.Offer.Id)} via=direct");
            if (ready.Offer.Bytes > ClipOffer.Shows) Bringing?.Invoke(ok ? ready.Offer.Words : "", from, null);
        });
    }

    void Drop()
    {
        if (_intake is { } n)
        {
            n.Out?.Dispose();
            try { Directory.Delete(n.Folder, true); } catch { }
            if (n.Offer.Bytes > ClipOffer.Shows) Bringing?.Invoke("", n.Peer, null);
        }
        (_intake, _theirs) = (null, null);
        try { _watch.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    void Leave(ClipboardSync c) { c.Copied -= OnCopied; c.FilesCopied -= OnFiles; c.Applied -= OnApplied; }

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
        if (_on is { } c) Leave(c);
        lock (_gate) Drop();
        _watch.Dispose();
    }
}
