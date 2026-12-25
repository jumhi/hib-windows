// H.I.B (docs/SPACE.md §35): looks through the files of the person's other devices, one at a time or all at once, and fetches from them. A phone
// whose app doesn't know these questions yet is asked the way it was before (§35.7); this computer's own files answer to the same questions.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Phone;
using HIB.Core.Space;

namespace HIB.Core.Files;

/// <summary>A file or folder on one of the devices.</summary>
public sealed record FileEntry(string Device, string Id, string Name)
{
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Changed { get; init; }
    public string Kind { get; init; } = "other";
    public string Where { get; init; } = "";
    public bool Cloud { get; init; }
    /// <summary>The device waits for its own person's yes before it can look in there.</summary>
    public bool Locked { get; init; }
    public string Icon { get; init; } = "";
    /// <summary>A small picture that came along (an older phone sends it with what it found).</summary>
    public byte[]? Picture { get; init; }

    public static FileEntry? Read(string device, JsonElement o)
    {
        if (o.Str("id") is not { Length: > 0 and <= 40 } id || o.Str("name") is not { Length: > 0 } name) return null;
        name = name.Length > 260 ? name[..260] : name;
        return new(device, id, name)
        {
            IsFolder = o.Bool("dir") ?? false, Size = Math.Max(0, o.Long("size") ?? 0), Changed = FromMs(o.Long("time")), Kind = o.Str("kind") is { } k && FileWords.Kinds.Contains(k) ? k : FileWords.Kind(name),
            Where = o.Str("where") is { Length: <= 400 } w ? w : "", Cloud = o.Bool("cloud") ?? false, Locked = o.Bool("locked") ?? false, Icon = o.Str("icon") ?? "",
        };
    }

    internal static DateTime FromMs(long? ms) => ms is > 0 and < 4102444800000 ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).UtcDateTime : default;
}

/// <summary>One part of an answer, or how it ended. <see cref="Why"/>: a word of §35.6, or "silent" and "gone" when nothing came back.</summary>
public sealed record FileAnswer(bool Ok, string? Why = null)
{
    public IReadOnlyList<FileEntry> Items { get; init; } = [];
    public string? More { get; init; }
    public int? Count { get; init; }
    public bool Cut { get; init; }
    public bool End { get; init; } = true;
    public string? File { get; init; }
    public byte[]? Image { get; init; }
    public int? Making { get; init; }
    public long Bytes { get; init; }
    public IReadOnlyList<string> Missing { get; init; } = [];
    /// <summary>It doesn't know this question at all.</summary>
    public bool Unknown { get; init; }
}

/// <summary>Something on its way here from another device's folders.</summary>
public sealed class FileFetch(string device, IReadOnlyList<FileEntry> files)
{
    public string Id { get; } = Guid.NewGuid().ToString();
    public string Device => device;
    public IReadOnlyList<FileEntry> Files => files;
    /// <summary>What it's called while it comes: the file, or how many.</summary>
    public string Name => files.Count == 1 ? files[0].Name : $"{files.Count} files";
    public int Expected { get; internal set; } = files.Count;
    /// <summary>All of it, in bytes, once that device said so.</summary>
    public long Size { get; internal set; } = files.Sum(f => f.Size);
    /// <summary>The ones here, by their id there.</summary>
    public ConcurrentDictionary<string, string> Here { get; } = new();
    /// <summary>0…1, or null while it isn't known (a folder is being packed there: see <see cref="Making"/>).</summary>
    public double? Done { get; internal set; }
    public int? Making { get; internal set; }
    public string? Why { get; internal set; }
    public bool IsOver { get; internal set; }
    internal readonly CancellationTokenSource Cts = new();
    internal readonly ConcurrentDictionary<string, (long Got, long Size)> Parts = new();
    /// <summary>The transfers that came to nothing.</summary>
    internal readonly ConcurrentDictionary<string, byte> Lost = new();
    internal DateTime Heard = DateTime.UtcNow;
    internal readonly TaskCompletionSource<bool> Over = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>True when everything arrived.</summary>
    public Task<bool> Finished => Over.Task;
    public void Stop() => Cts.Cancel();
}

public sealed class FilesAsk : IDisposable
{
    /// <summary>A phone without these questions names files by their place on it.</summary>
    const string Old = "/storage/emulated/0";

    sealed class Question(string device, Action<FileAnswer>? part)
    {
        public string Device => device;
        public Action<FileAnswer>? Part => part;
        public DateTime Heard = DateTime.UtcNow;
        public readonly TaskCompletionSource<FileAnswer> End = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly LinkBus _bus;
    readonly SpaceEngine _space;
    readonly FilesHost _own;
    readonly FileReceiver _files;
    readonly TimeSpan _silence;
    readonly ConcurrentDictionary<string, Question> _open = new();
    readonly ConcurrentDictionary<string, FileFetch> _fetches = new();
    readonly ConcurrentDictionary<string, byte> _asked = new();

    public FilesAsk(LinkBus bus, SpaceEngine space, FilesHost own, FileReceiver files, TimeSpan silence)
    {
        (_bus, _space, _own, _files, _silence) = (bus, space, own, files, silence);
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
        files.Asked = (id, link) => _fetches.TryGetValue(id, out var f) && !f.IsOver && SpaceIds.Same(f.Device, link is PeerLink p ? p.PeerId : SpaceIds.Phone);
        files.Progress += OnProgress;
        files.Received += OnReceived;
        files.Failed += OnFailed;
    }

    /// <summary>Something on its way moved on, arrived or ended. Any thread.</summary>
    public event Action<FileFetch>? Fetching;
    public IReadOnlyList<FileFetch> Fetches => _fetches.Values.Where(f => !f.IsOver).ToList();

    /// <summary>It was fetched on the Files page, which shows it: no message about it.</summary>
    public bool Mine(ReceivedFile f) => f.FilesId is not null || _asked.ContainsKey(f.Id);

    public enum Way { Full, Old, NeedsUpdate, Away }
    /// <summary>How this device can be asked now.</summary>
    public Way Of(string device) => device == FilesHost.Self ? Way.Full : !_bus.Has(device) ? Way.Away : _space.Abilities.Has(device, Abilities.Files) ? Way.Full : device == SpaceIds.Phone ? Way.Old : Way.NeedsUpdate;

    // ---------------- questions ----------------

    public Task<FileAnswer> RootsAsync(string device, CancellationToken ct = default) => Of(device) == Way.Old ? Task.FromResult(new FileAnswer(true) { Items = OldRoots() }) : AskAsync(device, "roots", [], null, ct);

    public Task<FileAnswer> ListAsync(string device, string dir, string sort, string? more, CancellationToken ct = default)
    {
        if (Of(device) == Way.Old) return OldListAsync(dir, sort, ct);
        var d = new JsonObject { ["dir"] = dir, ["sort"] = sort, ["n"] = FilesHost.Page };
        if (more is not null) d["more"] = more;
        return AskAsync(device, "list", d, null, ct);
    }

    public Task<FileAnswer> SearchAsync(string device, string text, string? kind, string? dir, Action<FileAnswer> part, CancellationToken ct = default)
    {
        if (Of(device) == Way.Old) return OldSearchAsync(text, kind, part, ct);
        var d = new JsonObject { ["text"] = text, ["n"] = FilesHost.Page };
        if (kind is not null) d["kind"] = kind;
        if (dir is not null) d["dir"] = dir;
        return AskAsync(device, "search", d, part, ct);
    }

    public Task<FileAnswer> ThumbsAsync(string device, IReadOnlyList<string> files, int side, Action<FileAnswer> part, CancellationToken ct = default)
        => Of(device) != Way.Full ? Task.FromResult(new FileAnswer(true)) : AskAsync(device, "thumbs", new() { ["files"] = new JsonArray(files.Take(24).Select(f => (JsonNode)f!).ToArray()), ["side"] = side }, part, ct);

    /// <summary>There, on that device: opened, or shown in its folder.</summary>
    public Task<FileAnswer> ThereAsync(FileEntry f, bool open, CancellationToken ct = default)
        => Of(f.Device) != Way.Full ? Task.FromResult(new FileAnswer(false, "failed") { Unknown = true }) : AskAsync(f.Device, open ? "open" : "show", new() { ["file"] = f.Id }, null, ct);

    /// <summary>From that device straight to another one.</summary>
    public Task<FileAnswer> HandOnAsync(string device, IReadOnlyList<FileEntry> files, string to, CancellationToken ct = default)
        => AskAsync(device, "fetch", new() { ["files"] = new JsonArray(files.Select(f => (JsonNode)f.Id!).ToArray()), ["to"] = to }, _ => { }, ct);

    async Task<FileAnswer> AskAsync(string device, string op, JsonObject d, Action<FileAnswer>? part, CancellationToken ct, string? id = null)
    {
        id ??= Guid.NewGuid().ToString();
        (d["id"], d["op"]) = (id, op);
        var q = new Question(device, part);
        _open[id] = q;
        using var stop = ct.Register(() => { if (_open.TryRemove(id, out _)) { Stop(device, id); q.End.TrySetResult(new(false, "stopped")); } });
        try
        {
            if (device == FilesHost.Self) _own.Do(FilesHost.Self, JsonSerializer.SerializeToElement(d), o => Take(FilesHost.Self, JsonSerializer.SerializeToElement(o)));
            else if (!await _bus.SendAsync(device, "filesDo", d).ConfigureAwait(false)) return new(false, "gone");
            // For a first part, and where parts keep coming for each.
            while (!q.End.Task.IsCompleted)
            {
                var left = _silence - (DateTime.UtcNow - q.Heard);
                if (left <= TimeSpan.Zero)
                {
                    Stop(device, id);
                    return new(false, "silent");
                }
                await Task.WhenAny(q.End.Task, Task.Delay(left, CancellationToken.None)).ConfigureAwait(false);
            }
            return await q.End.Task.ConfigureAwait(false);
        }
        finally { _open.TryRemove(id, out _); }
    }

    void Stop(string device, string id)
    {
        var d = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["op"] = "stop", ["of"] = id };
        if (device == FilesHost.Self) _own.Do(FilesHost.Self, JsonSerializer.SerializeToElement(d), _ => { }); else _ = _bus.SendAsync(device, "filesDo", d);
    }

    void OnHeard(string from, string type, JsonElement d)
    {
        if (type == "filesDid") Take(from, d);
        else if (from == SpaceIds.Phone && type == "browseData") _browse?.Invoke(d);
        else if (from == SpaceIds.Phone && type == "phoneSearchResults") _found?.Invoke(d);
    }

    void Take(string from, JsonElement d)
    {
        // Only the one that was asked can answer.
        if (d.Str("id") is not { } id || !_open.TryGetValue(id, out var q) || q.Device != from) return;
        q.Heard = DateTime.UtcNow;
        var ok = d.Bool("ok") ?? false;
        var answer = new FileAnswer(ok, ok ? null : d.Str("why") ?? "failed")
        {
            Items = d.Arr("items").Take(FilesHost.MostItems).Select(o => FileEntry.Read(from, o)).OfType<FileEntry>().ToList(), More = d.Str("more"), Count = d.Int("count"), Cut = d.Bool("cut") ?? false, End = !ok || (d.Bool("end") ?? false),
            File = d.Str("file"), Image = d.Str("image") is { Length: < 64_000 } s ? LenientJson.Base64(s) : null, Making = d.Int("making"), Bytes = d.Long("bytes") ?? 0, Missing = d.StrList("missing"), Unknown = d.Str("op") == "unknown",
        };
        try { if (ok) q.Part?.Invoke(answer); } catch { /* whoever showed it is gone */ }
        if (!answer.End) return;
        _open.TryRemove(id, out _);
        q.End.TrySetResult(answer);
    }

    void OnLinked(string id, bool on)
    {
        if (on) return;
        foreach (var (key, q) in _open.Where(p => p.Value.Device == id).ToList()) { _open.TryRemove(key, out _); q.End.TrySetResult(new(false, "gone")); }
        foreach (var f in _fetches.Values.Where(f => f.Device == id).ToList()) End(f, "gone");
    }

    // ---------------- fetching ----------------

    /// <summary>These files come here. Watch <see cref="Fetching"/>; <see cref="FileFetch.Stop"/> ends it, and what arrived whole stays.</summary>
    public FileFetch Fetch(IReadOnlyList<FileEntry> files)
    {
        var f = new FileFetch(files[0].Device, files);
        _fetches[f.Id] = f;
        f.Cts.Token.Register(() => { if (f.IsOver) return; Stop(f.Device, f.Id); foreach (var id in f.Parts.Keys) _files.Cancel(id); End(f, "stopped"); });
        _ = Of(f.Device) == Way.Old ? OldFetchAsync(f) : RunAsync(f);
        return f;
    }

    async Task RunAsync(FileFetch f)
    {
        var a = await AskAsync(f.Device, "fetch", new() { ["files"] = new JsonArray(f.Files.Select(x => (JsonNode)x.Id!).ToArray()) },
            p => { if (p.Making is { } m) { f.Making = m; Fetching?.Invoke(f); } }, CancellationToken.None, f.Id).ConfigureAwait(false);
        if (f.IsOver) return;
        if (!a.Ok) { End(f, a.Why); return; }
        (f.Making, f.Expected, f.Heard) = (null, a.Count ?? f.Files.Count, DateTime.UtcNow);
        if (a.Bytes > 0) f.Size = a.Bytes;
        if (a.Missing.Count > 0) f.Why ??= "notFound";
        Fetching?.Invoke(f);
        Settle(f);
        // It was promised; if nothing moves for half a minute it isn't coming.
        while (!f.IsOver)
        {
            await Task.Delay(1000).ConfigureAwait(false);
            if (f.IsOver) return;
            if (_bus.Has(f.Device) && Of(f.Device) != Way.Full) { End(f, "off"); return; } // switched off there meanwhile
            if (DateTime.UtcNow - f.Heard > TimeSpan.FromSeconds(30)) End(f, "silent");
        }
    }

    void Settle(FileFetch f) { if (f.Here.Count + f.Lost.Count >= f.Expected) End(f, f.Why); }

    void End(FileFetch f, string? why)
    {
        lock (f) { if (f.IsOver) return; (f.IsOver, f.Why) = (true, why); }
        _fetches.TryRemove(f.Id, out _);
        Fetching?.Invoke(f);
        f.Over.TrySetResult(why is null);
    }

    void OnProgress(TransferProgress p)
    {
        if (Find(p.FilesId, p.Id) is not { } f) return;
        f.Heard = DateTime.UtcNow;
        f.Parts[p.Id] = (p.Received, p.Size);
        var size = Math.Max(f.Size, f.Parts.Values.Sum(x => x.Size));
        // A packed folder is only weighed on the way: the bar waits then, it never goes back.
        lock (f) f.Done = size > 0 ? Math.Max(f.Done ?? 0, Math.Min(1, f.Parts.Values.Sum(x => x.Got) / (double)size)) : null;
        Fetching?.Invoke(f);
    }

    void OnReceived(ReceivedFile r)
    {
        if (Find(r.FilesId, r.Id) is not { } f) return;
        f.Heard = DateTime.UtcNow;
        f.Here[r.FileId ?? r.Id] = r.Path;
        Fetching?.Invoke(f);
        Settle(f);
    }

    /// <summary>One of them came to nothing; the others still come.</summary>
    void OnFailed(string id, string why)
    {
        if (_fetches.Values.FirstOrDefault(f => f.Parts.ContainsKey(id)) is not { } f) return;
        if (!_asked.ContainsKey(id) && _bus.Has(f.Device) && Of(f.Device) != Way.Full) { End(f, "off"); return; }
        f.Heard = DateTime.UtcNow;
        f.Lost[id] = 0;
        f.Why ??= "failed";
        Settle(f);
    }

    FileFetch? Find(string? filesId, string id) => filesId is not null ? _fetches.GetValueOrDefault(filesId) : _fetches.Values.FirstOrDefault(f => f.Parts.ContainsKey(id));

    // ---------------- a phone that doesn't know these questions yet (§35.7) ----------------

    Action<JsonElement>? _browse, _found;
    readonly SemaphoreSlim _oneAtATime = new(1);

    static List<FileEntry> OldRoots() => new[] { ("DCIM", "Camera", "camera"), ("Pictures", "Pictures", "pictures"), ("Download", "Downloads", "downloads"), ("Documents", "Documents", "documents"), ("Movies", "Videos", "movies"), ("Music", "Music", "music"), ("", "Everything", "folder") }
        .Select(r => new FileEntry(SpaceIds.Phone, r.Item1.Length == 0 ? Old : Old + "/" + r.Item1, r.Item2) { IsFolder = true, Icon = r.Item3 }).ToList();

    async Task<FileAnswer> OldListAsync(string dir, string sort, CancellationToken ct)
    {
        await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var got = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _browse = d => got.TrySetResult(d.Clone());
            if (!await _bus.SendAsync(SpaceIds.Phone, "browseLs", new { path = dir, showHidden = false }).ConfigureAwait(false)) return new(false, "gone");
            if (await Task.WhenAny(got.Task, Task.Delay(_silence, ct)).ConfigureAwait(false) != got.Task) { ct.ThrowIfCancellationRequested(); return new(false, "silent"); }
            var data = await got.Task.ConfigureAwait(false);
            if (data.Str("error") is { Length: > 0 }) return new(false, "notFound");
            var items = data.Arr("items").Where(i => i.Str("name") is { Length: > 0 } n && !n.StartsWith('.')).Select(i => new FileEntry(SpaceIds.Phone, dir + "/" + i.Str("name"), i.Str("name")!)
            {
                IsFolder = i.Bool("isDir") ?? false, Size = i.Long("size") ?? 0, Changed = FileEntry.FromMs(i.Long("time")), Kind = FileWords.Kind(i.Str("name")!),
            });
            var folders = items.OrderByDescending(i => i.IsFolder);
            return new(true) { Items = (sort switch { "name" => folders.ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase), "size" => folders.ThenByDescending(i => i.Size), "kind" => folders.ThenBy(i => i.Kind).ThenBy(i => i.Name), _ => folders.ThenByDescending(i => i.Changed) }).ToList() };
        }
        catch (OperationCanceledException) { return new(false, "stopped"); }
        finally { _browse = null; _oneAtATime.Release(); }
    }

    async Task<FileAnswer> OldSearchAsync(string text, string? kind, Action<FileAnswer> part, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString().ToUpperInvariant();
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Found(JsonElement d)
        {
            if (d.Str("id") != id) return;
            var items = d.Arr("results").Where(r => r.Str("kind") is "photos" or "files" && (r.Str("path") ?? r.Str("uri")) is not null && r.Str("title") is { Length: > 0 }).Select(r => new FileEntry(SpaceIds.Phone, r.Str("path") ?? r.Str("uri")!, r.Str("title")!)
            {
                Size = r.Long("size") ?? 0, Changed = FileEntry.FromMs(r.Long("date")), Where = (r.Str("subtitle") ?? "").Replace("/", " › "), Picture = LenientJson.Base64(r.Str("thumbnail")),
                Kind = r.Str("mime") is { } m && m.StartsWith("video/") ? "video" : r.Str("kind") == "photos" ? "photo" : FileWords.Kind(r.Str("title")!),
            }).Where(e => kind is null || e.Kind == kind).ToList();
            if (items.Count > 0) part(new(true) { Items = items, End = false });
            if (d.Bool("done") ?? true) end.TrySetResult();
        }
        _found += Found;
        try
        {
            if (!await _bus.SendAsync(SpaceIds.Phone, "phoneSearch", new { id, query = text, kinds = new[] { "files", "photos" }, limit = 60 }).ConfigureAwait(false)) return new(false, "gone");
            return await Task.WhenAny(end.Task, Task.Delay(TimeSpan.FromSeconds(6), ct)).ConfigureAwait(false) == end.Task ? new(true) : new(!ct.IsCancellationRequested, ct.IsCancellationRequested ? "stopped" : null);
        }
        finally { _found -= Found; }
    }

    async Task OldFetchAsync(FileFetch f)
    {
        foreach (var file in f.Files.Where(x => !x.IsFolder))
        {
            var id = "hibfetch-" + Guid.NewGuid().ToString().ToUpperInvariant();
            f.Parts[id] = (0, file.Size);
            _asked[id] = 0;
            if (!await _bus.SendAsync(SpaceIds.Phone, "phoneFetchFile", new { id, path = file.Id }).ConfigureAwait(false)) { End(f, "gone"); return; }
        }
        f.Expected = f.Parts.Count;
        if (f.Expected == 0) { End(f, "failed"); return; }
        while (!f.IsOver)
        {
            await Task.Delay(1000).ConfigureAwait(false);
            if (!f.IsOver && DateTime.UtcNow - f.Heard > TimeSpan.FromSeconds(25)) End(f, "silent");
        }
    }

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
        _files.Progress -= OnProgress;
        _files.Received -= OnReceived;
        _files.Failed -= OnFailed;
    }
}
