// H.I.B (docs/SPACE.md §35): answers the person's other devices when they look through this computer's files: lists, searches, small pictures,
// and fetching. Only over a link of the person's own; only from the folders allowed here; file names are never logged.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;
using HIB.Features.PhoneAgent;

namespace HIB.Core.Files;

public sealed class FilesOptions
{
    /// <summary>Desktop, Documents and so on, where they are now. Nothing where Windows isn't.</summary>
    public Func<IReadOnlyList<SharedFolder>> Usual { get; set; } = () => OperatingSystem.IsWindows() ? WindowsFolders() : [];
    public Func<string, bool> Open { get; set; } = p => OperatingSystem.IsWindows() && new HIB.Core.Assistant.Windows.WindowsFileSource().Open(p);
    public Func<string, bool> Show { get; set; } = p => OperatingSystem.IsWindows() && new HIB.Core.Assistant.Windows.WindowsFileSource().Show(p);
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    public string Home { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    /// <summary>A search never takes longer.</summary>
    public TimeSpan Longest { get; set; } = TimeSpan.FromSeconds(4);
    public TimeSpan Silence { get; set; } = TimeSpan.FromSeconds(10);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static IReadOnlyList<SharedFolder> WindowsFolders()
    {
        var s = new HIB.Core.Assistant.Windows.WindowsFileSource();
        return new[] { ("Desktop", "desktop", "desktop"), ("Documents", "documents", "documents"), ("Downloads", "downloads", "downloads"), ("Pictures", "pictures", "pictures"), ("Videos", "videos", "movies"), ("Music", "music", "music") }
            .Select(f => new SharedFolder(f.Item1, s.Folder(f.Item2) ?? "", f.Item3)).Where(f => f.Path.Length > 0).ToList();
    }
}

public sealed class FilesHost : IDisposable
{
    public const string Self = "self";
    public const int AtOnce = 4, MostItems = 200, MostFetched = 50, Page = 100, MostBytes = 200 * 1024, Deepest = 8;
    public const long MostPacked = 2L * 1024 * 1024 * 1024;
    public const int MostPackedFiles = 20_000;

    sealed class Job { public required string Op; public readonly CancellationTokenSource Cts = new(); public bool Answered; public string Why = "stopped"; }
    sealed record Snapshot(IReadOnlyList<SharedItem> Items, DateTime At);
    sealed class Asker(Func<DateTime> clock)
    {
        public readonly FileIds Ids = new(clock);
        public readonly Dictionary<string, Job> Jobs = new();
        public readonly Dictionary<string, Snapshot> Lists = new();
        public required SharedFiles Files;
    }

    readonly LinkBus _bus;
    readonly SpaceEngine _space;
    readonly FilesOptions _o;
    readonly Func<bool> _managed, _locked;
    readonly string _path, _cache;
    readonly FilesChoice _choice;
    /// <summary>What other devices see, and what this computer's own page does: there nothing is taken out.</summary>
    readonly SharedFiles _shown, _mine;
    readonly Dictionary<string, Asker> _askers = new();
    readonly object _gate = new();

    public FilesHost(LinkBus bus, SpaceEngine space, string dataDir, FilesOptions options, Func<bool> managed, Func<bool> locked)
    {
        (_bus, _space, _o, _managed, _locked) = (bus, space, options, managed, locked);
        (_path, _cache) = (Path.Combine(dataDir, "files.json"), Path.Combine(dataDir, "outgoing"));
        try { _choice = JsonSerializer.Deserialize<FilesChoice>(File.ReadAllText(_path)) ?? new(); } catch { _choice = new(); }
        _shown = new SharedFiles(options.Usual, () => { lock (_gate) return new() { Added = [.. _choice.Added], Removed = [.. _choice.Removed] }; });
        _mine = new SharedFiles(options.Usual, () => { lock (_gate) return new() { Added = [.. _choice.Added] }; });
        space.Abilities.Add(Abilities.Files, () => On);
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
    }

    public event Action<string>? Log;
    /// <summary>What may be seen was changed here.</summary>
    public event Action? Changed;

    // ---------------- what the person allows ----------------

    /// <summary>"Show my files on my other devices".</summary>
    public bool On { get { lock (_gate) return _choice.Shows ?? !_managed(); } set { Change(c => c.Shows = value); _space.Abilities.Tell(); if (!value) EndAll(); } }
    /// <summary>"Download files from the cloud when I ask from another device".</summary>
    public bool Cloud { get { lock (_gate) return _choice.Cloud; } set => Change(c => c.Cloud = value); }
    public IReadOnlyList<SharedFolder> Folders => _shown.Folders();
    /// <summary>The usual ones that were taken out, to put back.</summary>
    public IReadOnlyList<SharedFolder> TakenOut { get { lock (_gate) return _o.Usual().Where(f => _choice.Removed.Contains(f.Path)).ToList(); } }

    /// <summary>False: that one can't be shown (the system's, another person's, a hidden one).</summary>
    public bool Add(string path)
    {
        if (!SharedFiles.MayAdd(path, _o.Home)) return false;
        Change(c => { c.Removed.Remove(path); if (_o.Usual().All(f => f.Path != path) && !c.Added.Contains(path)) c.Added.Add(path); });
        return true;
    }
    public void Remove(string path) => Change(c => { if (!c.Added.Remove(path) && !c.Removed.Contains(path)) c.Removed.Add(path); });
    public void PutBack(string path) => Change(c => c.Removed.Remove(path));

    /// <summary>Switched off: what is on its way to other devices stops as well. This computer's own page goes on.</summary>
    void EndAll()
    {
        List<Job> all;
        lock (_gate) all = _askers.Where(a => a.Key != Self).SelectMany(a => a.Value.Jobs.Values).ToList();
        foreach (var j in all) { j.Why = "off"; End(j); }
    }
    /// <summary>Whoever says so doesn't wait for what comes of it. It may be over just now.</summary>
    static void End(Job j) { try { _ = j.Cts.CancelAsync(); } catch (ObjectDisposedException) { } }

    void Change(Action<FilesChoice> f)
    {
        lock (_gate)
        {
            f(_choice);
            try { File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_choice)); File.Move(_path + ".tmp", _path, true); }
            catch { /* it still holds until H.I.B closes */ }
        }
        Changed?.Invoke();
    }

    // ---------------- questions ----------------

    void OnHeard(string from, string type, JsonElement d)
    {
        if (type != "filesDo") return;
        var data = d.Clone();
        Do(from, data, answer => _ = _bus.SendAsync(from, "filesDid", answer));
    }

    void OnLinked(string id, bool on)
    {
        List<Job> gone;
        lock (_gate)
        {
            if (!_askers.TryGetValue(id, out var a)) return;
            if (on) { a.Ids.Tidy(); return; }
            gone = a.Jobs.Values.ToList();
            a.Jobs.Clear();
            a.Lists.Clear();
        }
        foreach (var j in gone) End(j);
    }

    Asker Of(string from) { lock (_gate) return _askers.TryGetValue(from, out var a) ? a : _askers[from] = new Asker(_o.Clock) { Files = from == Self ? _mine : _shown }; }

    /// <summary>The file behind an id this computer gave itself (its own files on its own Files page).</summary>
    public string? OwnPath(string id) => Of(Self).Ids.Path(id) is { } p ? _mine.Open(p) is null ? null : p : null;

    /// <summary>One question. The answers come in parts through <paramref name="reply"/>, on any thread.</summary>
    public void Do(string from, JsonElement d, Action<JsonObject> reply)
    {
        if (d.Str("id") is not { Length: > 0 and <= 100 } id) return;
        var op = d.Str("op") ?? "";
        var asker = Of(from);
        if (op == "stop")
        {
            Job? of;
            lock (_gate) asker.Jobs.TryGetValue(d.Str("of") ?? "", out of);
            if (of is not null) End(of);
            return;
        }
        void No(string why, string? unknown = null) => reply(unknown is null ? new() { ["id"] = id, ["ok"] = false, ["why"] = why, ["end"] = true } : new() { ["id"] = id, ["ok"] = false, ["why"] = why, ["op"] = unknown, ["end"] = true });
        if (from != Self && !On) { No("off"); return; }
        if (op is not ("roots" or "list" or "search" or "thumbs" or "open" or "show" or "fetch")) { No("failed", "unknown"); return; }
        var job = new Job { Op = op };
        lock (_gate)
        {
            if (op == "search") foreach (var old in asker.Jobs.Values.Where(j => j.Op == "search")) End(old);
            if (asker.Jobs.ContainsKey(id)) return;
            if (from != Self && !On) { No("off"); return; } // switched off this very moment
            if (asker.Jobs.Values.Count(j => !j.Answered && !j.Cts.IsCancellationRequested) >= AtOnce) { No("busy"); return; }
            asker.Jobs[id] = job;
        }
        var part = 0;
        // The last part closes it, whatever came before.
        void Part(JsonObject o, bool end)
        {
            (o["id"], o["ok"], o["part"]) = (id, true, part++);
            if (end) { o["end"] = true; job.Answered = true; }
            reply(o);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var why = op switch
                {
                    "roots" => Roots(asker, Part),
                    "list" => List(asker, d, Part),
                    "search" => Search(asker, d, Part, job.Cts.Token),
                    "thumbs" => await ThumbsAsync(asker, d, Part, job.Cts.Token).ConfigureAwait(false),
                    "fetch" => await FetchAsync(from, id, asker, d, Part, job.Cts.Token).ConfigureAwait(false),
                    _ => Here(asker, d, op == "open", Part),
                };
                if (why is not null && !job.Answered) No(why);
            }
            catch (OperationCanceledException) { if (!job.Answered) No(job.Why); }
            catch (Exception e) { Log?.Invoke($"[files] {op}: {e.GetType().Name}"); if (!job.Answered) No("failed"); }
            finally { lock (_gate) asker.Jobs.Remove(id); job.Cts.Dispose(); }
        });
    }

    static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    static JsonObject Wire(Asker asker, SharedItem i, string? where = null)
    {
        var o = new JsonObject { ["id"] = asker.Ids.Of(i.Path), ["name"] = i.Name, ["time"] = Ms(i.Changed) };
        if (i.IsFolder) o["dir"] = true; else (o["size"], o["kind"]) = (i.Size, i.Kind);
        if (i.Cloud) o["cloud"] = true;
        if (where is not null) o["where"] = where;
        return o;
    }

    string? Roots(Asker asker, Action<JsonObject, bool> part)
    {
        var items = new JsonArray();
        foreach (var f in asker.Files.Folders()) items.Add(new JsonObject { ["id"] = asker.Ids.Of(f.Path), ["name"] = f.Name, ["dir"] = true, ["icon"] = f.Icon, ["time"] = Ms(Directory.GetLastWriteTimeUtc(f.Path)) });
        part(new() { ["items"] = items }, true);
        return null;
    }

    static IEnumerable<SharedItem> Sorted(IEnumerable<SharedItem> all, string sort) => sort switch
    {
        "name" => all.OrderByDescending(i => i.IsFolder).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        "size" => all.OrderByDescending(i => i.IsFolder).ThenByDescending(i => i.Size).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        "kind" => all.OrderByDescending(i => i.IsFolder).ThenBy(i => FileWords.Kinds.ToList().IndexOf(i.Kind)).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => all.OrderByDescending(i => i.IsFolder).ThenByDescending(i => i.Changed),
    };

    string? List(Asker asker, JsonElement d, Action<JsonObject, bool> part)
    {
        if (asker.Ids.Path(d.Str("dir") ?? "") is not { } dir) return "forgotten";
        if (asker.Files.Open(dir) is not { } real) return asker.Files.Why(dir);
        if (!Directory.Exists(real)) return "notFound";
        var n = Math.Clamp(d.Int("n") ?? Page, 1, MostItems);
        var at = 0;
        string key;
        Snapshot? snap;
        lock (_gate)
        {
            var now = _o.Clock();
            foreach (var old in asker.Lists.Where(l => now - l.Value.At > TimeSpan.FromMinutes(2)).Select(l => l.Key).ToList()) asker.Lists.Remove(old);
            if (d.Str("more") is { } more)
            {
                // "c:100.k3x9": from the hundredth, of the list as it was.
                var words = more.Split(':', '.');
                if (words.Length != 3 || !int.TryParse(words[1], out at) || at < 0 || !asker.Lists.TryGetValue(words[2], out snap)) return "forgotten";
                key = words[2];
                asker.Lists[key] = snap = snap with { At = now };
            }
            else (key, snap) = (Guid.NewGuid().ToString("N")[..8], null);
        }
        if (snap is null)
        {
            snap = new(Sorted(asker.Files.List(dir), d.Str("sort") ?? "new").ToList(), _o.Clock());
            lock (_gate) if (snap.Items.Count > n) asker.Lists[key] = snap;
        }
        var items = new JsonArray();
        var size = 0;
        var next = at;
        for (; next < snap.Items.Count && items.Count < n && size < MostBytes; next++)
        {
            var o = Wire(asker, snap.Items[next]);
            size += o.ToJsonString().Length;
            items.Add(o);
        }
        var answer = new JsonObject { ["count"] = snap.Items.Count, ["items"] = items };
        if (next < snap.Items.Count) { answer["more"] = $"c:{next}.{key}"; lock (_gate) asker.Lists[key] = snap; }
        part(answer, true);
        return null;
    }

    string? Search(Asker asker, JsonElement d, Action<JsonObject, bool> part, CancellationToken ct)
    {
        string? dir = null;
        if (d.Str("dir") is { Length: > 0 } id)
        {
            dir = asker.Ids.Path(id);
            if (dir is null) return "forgotten";
            if (asker.Files.Open(dir) is null) return asker.Files.Why(dir);
        }
        var words = FileWords.Of(d.Str("text") ?? "");
        var kind = d.Str("kind") is { } k && FileWords.Kinds.Contains(k) ? k : null;
        if (words.Length == 0 && kind is null) { part(new() { ["items"] = new JsonArray() }, true); return null; }
        var most = Math.Clamp(d.Int("n") ?? Page, 1, MostItems);
        // A thread of its own, behind everything else this computer does.
        Exception? wrong = null;
        var t = new Thread(() =>
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var found = 0;
                var said = TimeSpan.Zero;
                bool first = true, cut = false;
                var items = new JsonArray();
                void Say(bool end)
                {
                    var o = new JsonObject { ["items"] = items };
                    if (end && cut) o["cut"] = true;
                    part(o, end);
                    (items, said, first) = (new JsonArray(), clock.Elapsed, false);
                }
                foreach (var hit in asker.Files.Walk(dir, Deepest, () => !(cut = found >= most || clock.Elapsed > _o.Longest) && !ct.IsCancellationRequested))
                {
                    if (hit is { } h && (kind is null || !h.Item.IsFolder && h.Item.Kind == kind) && FileWords.Fits(h.Item.Name, words)) { items.Add(Wire(asker, h.Item, h.Where)); found++; }
                    if (items.Count > 0 && (items.Count >= 60 || clock.Elapsed - said > TimeSpan.FromMilliseconds(first ? 120 : 350))) Say(false);
                }
                ct.ThrowIfCancellationRequested();
                Say(true);
            }
            catch (Exception e) { wrong = e; }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "H.I.B file search" };
        t.Start();
        t.Join();
        return wrong is null ? null : throw wrong;
    }

    async Task<string?> ThumbsAsync(Asker asker, JsonElement d, Action<JsonObject, bool> part, CancellationToken ct)
    {
        var ids = d.StrList("files").Take(24).ToList();
        var side = d.Int("side") is 96 or 256 ? d.Int("side")!.Value : 160;
        var left = ids.Count;
        if (left == 0) return "failed";
        var said = new SemaphoreSlim(1);
        await Task.WhenAll(ids.Select(async id =>
        {
            byte[]? jpeg = null;
            if (asker.Ids.Path(id) is { } path && asker.Files.Look(path) is { IsFolder: false, Cloud: false } item && item.Kind is "photo" or "video" or "document") jpeg = await FileThumbs.MakeAsync(SharedFiles.Real(item.Path), item.Kind, side, ct).ConfigureAwait(false);
            await said.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var o = new JsonObject { ["file"] = id };
                if (jpeg is null) o["none"] = true; else o["image"] = Convert.ToBase64String(jpeg);
                part(o, --left == 0);
            }
            finally { said.Release(); }
        })).ConfigureAwait(false);
        return null;
    }

    string? Here(Asker asker, JsonElement d, bool open, Action<JsonObject, bool> part)
    {
        if (asker.Ids.Path(d.Str("file") ?? "") is not { } path) return "forgotten";
        if (_locked()) return "locked";
        if (asker.Files.Look(path) is not { } item) return asker.Files.Why(path);
        var real = SharedFiles.Real(path);
        // By what it really is: a link called "photo.jpg" may lead to something that runs.
        if (open && !item.IsFolder && !AgentFiles.MayOpen(real)) return "denied";
        if (item.Cloud && !Cloud) return "cloud";
        if (!(open ? _o.Open(real) : _o.Show(real))) return "failed";
        part(new(), true);
        return null;
    }

    // ---------------- fetching ----------------

    async Task<string?> FetchAsync(string from, string id, Asker asker, JsonElement d, Action<JsonObject, bool> part, CancellationToken ct)
    {
        var wanted = d.StrList("files").Distinct().ToList();
        var ids = wanted.Take(MostFetched).ToList();
        var missing = new JsonArray();
        // More than go at once: it is told which ones didn't.
        foreach (var more in wanted.Skip(MostFetched)) missing.Add(more);
        var why = "notFound";
        var go = new List<(string Id, string Path, string? Pack)>();
        var packs = new List<(string Dir, string Zip)>();
        long bytes = 0;
        void Answer(int count, long size)
        {
            var answer = new JsonObject { ["count"] = count, ["bytes"] = size };
            if (missing.Count > 0) answer["missing"] = missing;
            part(answer, true);
        }
        try
        {
            foreach (var one in ids)
            {
                string? no = null;
                if (asker.Ids.Path(one) is not { } path) no = "forgotten";
                else if (asker.Files.Look(path) is not { } item) no = asker.Files.Why(path);
                else if (item.Cloud && !Cloud) no = "cloud";
                else if (!item.IsFolder) { bytes += item.Size; go.Add((one, SharedFiles.Real(path), null)); }
                else
                {
                    var (zip, wrong) = await PackAsync(asker.Files, path, p => part(new() { ["making"] = p }, false), ct).ConfigureAwait(false);
                    if (zip is null) no = wrong; else { packs.Add((Path.GetDirectoryName(zip)!, zip)); bytes += new FileInfo(zip).Length; go.Add((one, zip, zip)); }
                }
                if (no is null) continue;
                missing.Add(one);
                why = no;
            }
            if (go.Count == 0) return why;
            if (d.Str("to") is { Length: > 0 } to)
            {
                if (_space.Find(to) is not { CanReceive: true }) return "failed";
                using var beat = new Timer(_ => { try { part(new() { ["making"] = 100 }, false); } catch { } }, null, 1000, 2000);
                var sent = await _space.SendFilesAsync(to, go.Select(g => g.Path).ToList(), ct).ConfigureAwait(false);
                await beat.DisposeAsync().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                // Only what is there now counts: the person may put the originals away.
                var there = go.Where((_, i) => i < sent.Count && sent[i].Ok).ToList();
                if (there.Count == 0) return "failed";
                foreach (var g in go.Except(there)) missing.Add(g.Id);
                Answer(there.Count, there.Sum(g => File.Exists(g.Path) ? new FileInfo(g.Path).Length : 0));
                return null;
            }
            Answer(go.Count, bytes);
            var went = 0;
            foreach (var g in go)
            {
                ct.ThrowIfCancellationRequested();
                if ((await _space.SendPlainAsync(from, g.Path, new Dictionary<string, object?> { ["filesId"] = id, ["file"] = g.Id }, ct).ConfigureAwait(false)).Ok) went++;
            }
            Log?.Invoke($"[files] {went} of {go.Count} fetched by {_space.Find(from)?.Name ?? from}");
            return null;
        }
        finally { foreach (var (dir, _) in packs) try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>A folder as one zip, in this computer's own cache. Says every second how far it is.</summary>
    async Task<(string? Zip, string Why)> PackAsync(SharedFiles shown, string dir, Action<int> made, CancellationToken ct)
    {
        var files = new List<(string Path, string Inside, long Size)>();
        long all = 0, done = 0;
        foreach (var f in shown.Whole(dir, Cloud))
        {
            ct.ThrowIfCancellationRequested();
            files.Add(f);
            if ((all += f.Size) > MostPacked || files.Count > MostPackedFiles) return (null, "tooBig");
        }
        var into = Path.Combine(_cache, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(into);
        var zip = Path.Combine(into, Path.GetFileName(dir.TrimEnd('/', '\\')) is { Length: > 0 } n ? n + ".zip" : "Folder.zip");
        var said = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            made(0);
            await using var to = new FileStream(zip, FileMode.Create);
            using var pack = new ZipArchive(to, ZipArchiveMode.Create);
            var buffer = new byte[256 * 1024];
            foreach (var f in files)
            {
                try
                {
                    await using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    // What is packed already doesn't get smaller, only slower.
                    var e = pack.CreateEntry(f.Inside, FileWords.Kind(f.Inside) is "photo" or "video" or "audio" or "archive" ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                    await using var o = e.Open();
                    int got;
                    while ((got = await s.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await o.WriteAsync(buffer.AsMemory(0, got), ct).ConfigureAwait(false);
                        done += got;
                        if (said.ElapsedMilliseconds >= 1000) { said.Restart(); made((int)Math.Min(99, all == 0 ? 0 : done * 100 / all)); }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* that one is in use; the others go */ }
            }
        }
        catch
        {
            try { Directory.Delete(into, true); } catch { }
            throw;
        }
        return (zip, "");
    }

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
        lock (_gate) foreach (var j in _askers.Values.SelectMany(a => a.Jobs.Values)) End(j);
    }
}
