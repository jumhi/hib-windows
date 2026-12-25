using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Files;
using HIB.Core.Space;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>The files of every device (docs/SPACE.md §35): what is shown and never shown, searching, small pictures, fetching, stopping.</summary>
public sealed class FilesTests : IDisposable
{
    readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8])).FullName;
    readonly List<string> _opened = [];
    bool _locked;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    string Put(string name, string text = "x", int daysOld = 0)
    {
        var p = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-daysOld));
        return p;
    }

    FilesOptions Options(params string[] folders) => new()
    {
        Usual = () => folders.Select(f => new SharedFolder(f, Path.Combine(_root, f), f.ToLowerInvariant())).ToList(),
        Open = p => { _opened.Add("open " + Path.GetFileName(p)); return true; }, Show = p => { _opened.Add("show " + Path.GetFileName(p)); return true; }, Home = _root, Silence = TimeSpan.FromSeconds(3),
    };

    // ---------------- rules ----------------

    [Fact]
    public void Words_fit_without_capitals_accents_and_short_vowels()
    {
        Assert.True(FileWords.Fits("Café Menü 2027.pdf", FileWords.Of("MENU cafe")));
        Assert.True(FileWords.Fits("أحمد والمدرسة.pdf", FileWords.Of("احمد")));
        Assert.True(FileWords.Fits("مُحَمَّد.txt", FileWords.Of("محمد")));
        Assert.False(FileWords.Fits("Plan.pdf", FileWords.Of("plan final")));
        Assert.Equal([0, 1, 2], new[] { "Plan 2027.pdf", "My plan.pdf", "Explanation.pdf" }.Select(n => FileWords.Rank(n, "plan")));
        Assert.Equal(["photo", "video", "audio", "document", "archive", "app", "other"], new[] { "a.HEIC", "a.mov", "a.flac", "a.pdf", "a.zip", "a.exe", "a" }.Select(FileWords.Kind));
    }

    [Fact]
    public void Ids_say_nothing_and_the_longest_unused_go_first()
    {
        var now = DateTime.UtcNow;
        var ids = new FileIds(() => now, 3);
        var a = ids.Of("/one/a");
        Assert.Matches("^f:[A-Za-z0-9_-]{12}$", a);
        Assert.Equal(a, ids.Of("/one/a"));
        var b = ids.Of("/one/b");
        ids.Of("/one/c");
        Assert.Equal("/one/a", ids.Path(a));
        ids.Of("/one/d");
        Assert.Null(ids.Path(b));
        Assert.Equal("/one/a", ids.Path(a));
        now += TimeSpan.FromMinutes(50);
        ids.Path(a);
        now += TimeSpan.FromMinutes(50);
        ids.Tidy();
        Assert.Equal((1, "/one/a"), (ids.Count, ids.Path(a)));
    }

    [Fact]
    public void What_is_never_shown_isnt_there_and_links_are_looked_at_where_they_lead()
    {
        Put("Documents/Plan.pdf");
        Put("Documents/.secret");
        Put("Documents/id_rsa");
        Put("Documents/passwords.txt");
        Put("Documents/work/node_modules/x.js");
        Put("Documents/work/Notes.txt");
        Put("Private/Diary.txt");
        File.CreateSymbolicLink(Path.Combine(_root, "Documents", "way out.txt"), Path.Combine(_root, "Private", "Diary.txt"));
        File.CreateSymbolicLink(Path.Combine(_root, "Documents", "way in.txt"), Path.Combine(_root, "Documents", "work", "Notes.txt"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "Documents", "round"), Path.Combine(_root, "Documents"));
        var f = new SharedFiles(Options("Documents").Usual, () => new());
        var docs = Path.Combine(_root, "Documents");
        Assert.Equal(["Plan.pdf", "round", "way in.txt", "work"], f.List(docs).Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.Empty(f.List(Path.Combine(docs, "work", "node_modules")));
        Assert.Null(f.Open(Path.Combine(docs, "..", "Private", "Diary.txt")));
        Assert.Null(f.Open(Path.Combine(docs, "way out.txt")));
        Assert.Null(f.Open(Path.Combine(docs, "passwords.txt")));
        Assert.Equal("denied", f.Why(Path.Combine(docs, "way out.txt")));
        Assert.Equal("notFound", f.Why(Path.Combine(docs, "gone.txt")));
        // A folder beside it whose name only begins the same isn't in it.
        Put("Documents2/x.txt");
        Assert.Null(f.Open(Path.Combine(_root, "Documents2", "x.txt")));
        // Going round and round ends.
        Assert.Equal(2, f.Walk(null, 8, () => true).Count(h => h is { Item.IsFolder: false }));
        Assert.Equal(["Documents › work"], f.Walk(null, 8, () => true).Where(h => h?.Item.Name == "Notes.txt").Select(h => h!.Value.Where));
        Assert.Equal(["Documents/Plan.pdf", "Documents/work/Notes.txt"], f.Whole(docs, false).Select(w => w.Inside).Order());
    }

    [Fact]
    public void Only_the_persons_own_folders_can_be_added()
    {
        Assert.True(SharedFiles.MayAdd(Dir("Projects"), _root));
        Assert.False(SharedFiles.MayAdd(Dir(".ssh"), _root));
        Assert.False(SharedFiles.MayAdd(Dir("AppData/Roaming"), _root));
        Assert.False(SharedFiles.MayAdd(_root, _root));
        Assert.False(SharedFiles.MayAdd(Path.GetDirectoryName(_root)!, _root));
        Assert.False(SharedFiles.MayAdd("/usr", _root));
        Assert.False(SharedFiles.MayAdd(Path.Combine(_root, "nothing"), _root));
    }

    // ---------------- questions, as another device asks them ----------------

    sealed class Asks(TestHost pc, string from = "Mac")
    {
        readonly List<JsonElement> _got = [];
        public string Send(object d)
        {
            var o = JsonSerializer.SerializeToNode(d)!.AsObject();
            var id = (string?)o["id"] ?? Guid.NewGuid().ToString();
            o["id"] = id;
            pc.Core.SharedFiles.Do(from, JsonSerializer.SerializeToElement(o), a => { lock (_got) _got.Add(JsonSerializer.SerializeToElement(a)); });
            return id;
        }
        public List<JsonElement> Of(string id) { lock (_got) return _got.Where(g => g.GetProperty("id").GetString() == id).ToList(); }
        public async Task<List<JsonElement>> AskAsync(object d)
        {
            var id = Send(d);
            Assert.True(await Eventually.TrueAsync(() => Of(id).Any(g => g.TryGetProperty("end", out _))));
            return Of(id);
        }
        public async Task<JsonElement> OneAsync(object d) => Assert.Single(await AskAsync(d));
    }
    static List<JsonElement> Items(JsonElement a) => a.GetProperty("items").EnumerateArray().ToList();
    static string Id(JsonElement i) => i.GetProperty("id").GetString()!;
    static string Name(JsonElement i) => i.GetProperty("name").GetString()!;
    static string? Why(JsonElement a) => a.GetProperty("ok").GetBoolean() ? null : a.GetProperty("why").GetString();

    [Fact]
    public async Task A_long_folder_comes_in_pages_and_stays_as_it_was()
    {
        for (var i = 0; i < 250; i++) Put($"Downloads/{i:000}.txt", daysOld: i);
        Put("Downloads/Trip/a.jpg");
        await using var pc = new TestHost(shared: Options("Downloads", "Music"));
        var a = new Asks(pc);
        var root = Assert.Single(Items(await a.OneAsync(new { op = "roots" })));
        Assert.Equal(("Downloads", "downloads", true), (Name(root), root.GetProperty("icon").GetString(), root.GetProperty("dir").GetBoolean()));
        var one = await a.OneAsync(new { op = "list", dir = Id(root) });
        Assert.Equal((251, 100, "Trip", "000.txt"), (one.GetProperty("count").GetInt32(), Items(one).Count, Name(Items(one)[0]), Name(Items(one)[1])));
        Assert.DoesNotContain(_root, one.GetRawText());
        Put("Downloads/newest.txt");
        var two = await a.OneAsync(new { op = "list", dir = Id(root), more = one.GetProperty("more").GetString() });
        var three = await a.OneAsync(new { op = "list", dir = Id(root), more = two.GetProperty("more").GetString() });
        Assert.False(three.TryGetProperty("more", out _));
        Assert.Equal(251, Items(one).Concat(Items(two)).Concat(Items(three)).Select(Id).Distinct().Count());
        Assert.Equal("forgotten", Why(await a.OneAsync(new { op = "list", dir = Id(root), more = "c:100.nothing" })));
        Assert.Equal("Trip", Name(Items(await a.OneAsync(new { op = "list", dir = Id(root), sort = "name", n = 1 }))[0]));
        // An id is for the one it was given to, and a file that went is said to be gone.
        Assert.Equal("forgotten", Why(await new Asks(pc, "Tablet").OneAsync(new { op = "list", dir = Id(root) })));
        var trip = Items(one)[0];
        Directory.Delete(Path.Combine(_root, "Downloads", "Trip"), true);
        Assert.Equal("notFound", Why(await a.OneAsync(new { op = "list", dir = Id(trip) })));
        var odd = await a.OneAsync(new { op = "rename" });
        Assert.Equal(("failed", "unknown"), (Why(odd), odd.GetProperty("op").GetString()));
    }

    [Fact]
    public async Task A_new_search_ends_the_old_one_and_a_fifth_question_waits()
    {
        for (var i = 0; i < 60; i++) Put($"Documents/{i % 6}/{i / 10}/Plan {i}.pdf");
        Put("Documents/Work/Plan 2027.pdf");
        Put("Documents/Work/Plan 2027.mov");
        await using var pc = new TestHost(shared: Options("Documents"));
        var a = new Asks(pc);
        var all = await a.AskAsync(new { op = "search", text = "2027 PLAN" });
        Assert.Equal(["Plan 2027.mov", "Plan 2027.pdf"], all.SelectMany(Items).Select(Name).Order());
        Assert.All(all.SelectMany(Items), i => Assert.Equal("Documents › Work", i.GetProperty("where").GetString()));
        Assert.Equal(Enumerable.Range(0, all.Count), all.Select(x => x.GetProperty("part").GetInt32()));
        Assert.Equal("Plan 2027.mov", Name(Assert.Single((await a.AskAsync(new { op = "search", text = "plan", kind = "video" })).SelectMany(Items))));
        var cut = await a.AskAsync(new { op = "search", text = "plan", n = 5 });
        Assert.Equal((5, true), (cut.SelectMany(Items).Count(), cut[^1].GetProperty("cut").GetBoolean()));
        Assert.Empty((await a.AskAsync(new { op = "search", text = "nothing like it" })).SelectMany(Items));

        // As long as the first lasts, a second ends it.
        var wait = new ManualResetEventSlim();
        await using var slow = new TestHost(shared: Slow(wait));
        var b = new Asks(slow);
        var first = b.Send(new { op = "search", text = "x" });
        var ids = Enumerable.Range(0, 3).Select(_ => b.Send(new { op = "roots" })).ToList();
        Assert.Equal("busy", Why(await b.OneAsync(new { op = "roots" })));
        var second = b.Send(new { op = "search", text = "xy" });
        wait.Set();
        Assert.True(await Eventually.TrueAsync(() => b.Of(first).Count == 1 && b.Of(second).Count == 1 && ids.All(i => b.Of(i).Count == 1)));
        Assert.Equal("stopped", Why(b.Of(first)[0]));
        Assert.Null(Why(b.Of(second)[0]));
    }

    FilesOptions Slow(ManualResetEventSlim wait)
    {
        var o = Options("Documents");
        var usual = o.Usual;
        o.Usual = () => { wait.Wait(5000); return usual(); };
        return o;
    }

    [Fact]
    public async Task Pictures_are_small_and_a_locked_pc_opens_nothing()
    {
        using (var b = new SKBitmap(3000, 1500))
        {
            using (var c = new SKCanvas(b)) { c.Clear(SKColors.SteelBlue); for (var i = 0; i < 400; i++) c.DrawCircle(i * 37 % 3000, i * 91 % 1500, 60, new SKPaint { Color = new SKColor((uint)(0xFF000000 + i * 7919)) }); }
            using var d = b.Encode(SKEncodedImageFormat.Jpeg, 95);
            Directory.CreateDirectory(Path.Combine(_root, "Pictures"));
            File.WriteAllBytes(Path.Combine(_root, "Pictures", "a.jpg"), d.ToArray());
        }
        Put("Pictures/broken.jpg", "not a picture");
        Put("Pictures/run.exe");
        var o = Options("Pictures");
        await using var pc = new TestHost(shared: o, remote: new HIB.Core.Remote.PhoneRemoteOptions { Pipelines = () => new HIB.Core.Remote.NullScreenPipelineFactory(), System = () => new Lock(() => _locked), TailscaleAddrs = () => [] });
        var a = new Asks(pc);
        var items = Items(await a.OneAsync(new { op = "list", dir = Id(Items(await a.OneAsync(new { op = "roots" }))[0]), sort = "name" }));
        var parts = await a.AskAsync(new { op = "thumbs", files = items.Take(2).Select(Id), side = 256 });
        Assert.Equal(2, parts.Count);
        Assert.True(parts.Single(p => p.GetProperty("file").GetString() == Id(items[1])).GetProperty("none").GetBoolean());
        var jpeg = Convert.FromBase64String(parts.Single(p => p.TryGetProperty("image", out _)).GetProperty("image").GetString()!);
        using var small = SKBitmap.Decode(jpeg);
        Assert.True(jpeg.Length <= 24 * 1024 && small.Width <= 256 && small.Width == small.Height * 2, $"{jpeg.Length} {small.Width}x{small.Height}");

        Assert.Null(Why(await a.OneAsync(new { op = "open", file = Id(items[0]) })));
        Assert.Equal("denied", Why(await a.OneAsync(new { op = "open", file = Id(items[2]) })));
        Assert.Null(Why(await a.OneAsync(new { op = "show", file = Id(items[2]) })));
        Assert.Equal(["open a.jpg", "show run.exe"], _opened);
        _locked = true;
        pc.Core.Remote.ReportLock(true);
        Assert.Equal("locked", Why(await a.OneAsync(new { op = "open", file = Id(items[0]) })));

        // Switched off: nobody sees anything any more, but this PC's own page does.
        pc.Core.SharedFiles.On = false;
        Assert.Equal("off", Why(await a.OneAsync(new { op = "roots" })));
        Assert.DoesNotContain("files", pc.Core.SpaceEngine.Abilities.Own);
        Assert.Null(Why(await new Asks(pc, FilesHost.Self).OneAsync(new { op = "roots" })));
    }

    sealed class Lock(Func<bool> locked) : HIB.Core.Remote.IRemoteSystem
    {
        public bool? IsLocked() => locked();
        public bool OnMainsPower => true;
        public void SetAwake(HIB.Core.Remote.RemoteAwake need) { }
        public (bool Domain, bool Entra) JoinState() => (false, false);
        public HIB.Core.Remote.IRemoteFocusSource? CreateFocusSource() => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task What_the_person_allows_is_kept_and_an_organisations_pc_shows_nothing_by_itself()
    {
        Put("Documents/a.txt");
        Put("Projects/b.txt");
        var root = Path.Combine(_root, "app");
        await using (var pc = new TestHost(shared: Options("Documents"), root: root) { KeepRoot = true })
        {
            Assert.True(pc.Core.SharedFiles.On);
            Assert.True(pc.Core.SharedFiles.Add(Path.Combine(_root, "Projects")));
            Assert.False(pc.Core.SharedFiles.Add("/usr"));
            pc.Core.SharedFiles.Remove(Path.Combine(_root, "Documents"));
        }
        await using (var again = new TestHost(shared: Options("Documents"), root: root) { KeepRoot = true })
        {
            Assert.Equal(["Projects"], again.Core.SharedFiles.Folders.Select(f => f.Name));
            Assert.Equal("Documents", Assert.Single(again.Core.SharedFiles.TakenOut).Name);
            again.Core.SharedFiles.PutBack(Path.Combine(_root, "Documents"));
            Assert.Equal(["Documents", "Projects"], again.Core.SharedFiles.Folders.Select(f => f.Name));
        }
        await using var work = new TestHost(shared: Options("Documents"), guard: () => new Managed());
        Assert.False(work.Core.SharedFiles.On);
        Assert.DoesNotContain("files", work.Core.SpaceEngine.Abilities.Own);
        work.Core.SharedFiles.On = true;
        Assert.Contains("files", work.Core.SpaceEngine.Abilities.Own);
    }

    sealed class Managed : HIB.Core.Guard.IGuardSystem
    {
        public bool IsAvailable => true;
        public bool IsManaged() => true;
        public bool IsInstalled() => false;
        public Stream? Call() => null;
        public bool OpenSetup(string pipe) => false;
    }

    // ---------------- two computers, and an older phone ----------------

    static async Task Meet(TestHost a, TestHost b)
    {
        foreach (var h in new[] { a, b }) h.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        a.Core.SpaceEngine.RememberPeer(b.Core.Link.DesktopName, b.Core.Link.DesktopName, "windows", ["127.0.0.1"], b.Core.Link.Port);
        b.Core.SpaceEngine.RememberPeer(a.Core.Link.DesktopName, a.Core.Link.DesktopName, "windows", ["127.0.0.1"], a.Core.Link.Port);
        Assert.True(await Eventually.TrueAsync(() => a.Core.SpaceEngine.Abilities.Has(b.Core.Link.DesktopName, "files") && b.Core.SpaceEngine.Abilities.Has(a.Core.Link.DesktopName, "files"), TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task Files_and_a_whole_folder_come_from_the_other_computer_without_their_names_in_the_log()
    {
        Put("Documents/Secret plan.pdf", new string('p', 200_000));
        Put("Documents/Gone.txt");
        Put("Documents/Trip/one.txt", "1");
        Put("Documents/Trip/deep/two.txt", "22");
        Put("Documents/Trip/.hidden", "no");
        await using var a = new TestHost(name: "Desk PC", space: RoamTests.FastSpace());
        await using var b = new TestHost(name: "Laptop", space: RoamTests.FastSpace(), shared: Options("Documents"));
        await Meet(a, b);
        var ask = a.Core.FilesAsk;
        var root = Assert.Single((await ask.RootsAsync("Laptop")).Items);
        var list = (await ask.ListAsync("Laptop", root.Id, "name", null)).Items;
        Assert.Equal(["Trip", "Gone.txt", "Secret plan.pdf"], list.Select(i => i.Name));
        File.Delete(Path.Combine(_root, "Documents", "Gone.txt"));
        var steps = new List<double>();
        ask.Fetching += f => { lock (steps) if (f.Done is { } d) steps.Add(d); };
        var fetch = ask.Fetch(list);
        Assert.False(await fetch.Finished.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(("notFound", 2), (fetch.Why, fetch.Here.Count));
        Assert.Equal(200_000, new FileInfo(fetch.Here[list[2].Id]).Length);
        using (var zip = ZipFile.OpenRead(fetch.Here[list[0].Id])) Assert.Equal(["Trip/deep/two.txt", "Trip/one.txt"], zip.Entries.Select(e => e.FullName).Order());
        double[] seen;
        lock (steps) seen = [.. steps];
        Assert.True(seen.Length > 2 && seen.SequenceEqual(seen.Order()), string.Join(" ", seen));
        Assert.True(await Eventually.TrueAsync(() => !Directory.Exists(Path.Combine(b.Root, "data", "outgoing")) || Directory.GetDirectories(Path.Combine(b.Root, "data", "outgoing")).Length == 0));
        Assert.DoesNotContain(a.Core.LogLines.Concat(b.Core.LogLines), l => l.Contains("Secret") || l.Contains("Trip"));

        var found = new List<FileEntry>();
        Assert.True((await ask.SearchAsync("Laptop", "plan", null, null, p => { lock (found) found.AddRange(p.Items); })).Ok);
        Assert.Equal("Secret plan.pdf", Assert.Single(found).Name);

        // Stopped here: it ends there, nothing half is left.
        Put("Documents/Big.bin", new string('b', 30_000_000));
        var big = (await ask.ListAsync("Laptop", root.Id, "size", null)).Items.First(i => i.Name == "Big.bin");
        var stop = ask.Fetch([big]);
        Assert.True(await Eventually.TrueAsync(() => stop.Done > 0));
        stop.Stop();
        Assert.Equal((false, "stopped"), (await stop.Finished, stop.Why));
        Assert.False(File.Exists(Path.Combine(a.Downloads, "Big.bin")));
        Assert.True(await Eventually.TrueAsync(() => Directory.GetFiles(Path.Combine(a.Root, "data", "incoming")).Length == 0));

        // It never lets others in here: this PC shows no folders of its own.
        Assert.Empty((await b.Core.FilesAsk.RootsAsync("Desk PC")).Items);
        Assert.Equal("gone", (await ask.RootsAsync("Nobody")).Why);
    }

    [Fact]
    public async Task What_didnt_go_is_always_named()
    {
        for (var i = 0; i < 53; i++) Put($"Documents/{i:00}.txt", i.ToString());
        await using var a = new TestHost(name: "Desk PC", space: RoamTests.FastSpace());
        await using var b = new TestHost(name: "Laptop", space: RoamTests.FastSpace(), shared: Options("Documents"));
        await Meet(a, b);
        var ask = a.Core.FilesAsk;
        var root = Assert.Single((await ask.RootsAsync("Laptop")).Items);
        var list = (await ask.ListAsync("Laptop", root.Id, "name", null)).Items;
        Assert.Equal(53, list.Count);
        // One is in use and can't be read; three are more than go at once.
        FileAnswer r;
        using (new FileStream(Path.Combine(_root, "Documents", "07.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) r = await ask.HandOnAsync("Laptop", list, "Desk PC");
        Assert.True(r.Ok, r.Why);
        Assert.Equal((49, 4), (r.Count, r.Missing.Count));
        Assert.Equal(["07.txt", "50.txt", "51.txt", "52.txt"], list.Where(i => r.Missing.Contains(i.Id)).Select(i => i.Name));
        Assert.True(await Eventually.TrueAsync(() => Directory.GetFiles(a.Downloads).Length == 49));
        // The same for a plain fetch.
        var f = ask.Fetch(list);
        Assert.False(await f.Finished.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(("notFound", 50), (f.Why, f.Here.Count));
    }

    [Fact]
    public async Task Only_what_was_asked_for_and_is_whole_counts_as_here()
    {
        await using var pc = new TestHost(space: RoamTests.FastSpace());
        var key = HIB.Core.Link.LinkCrypto.GenerateKey();
        pc.Core.SpaceEngine.SetSpaceKey(key);
        await using var mac = await RawMac.DialAsync(pc.Core.Link.Port, key);
        await mac.SendAsync("peerHello", new { id = "A Mac", name = "A Mac", platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1, can = new[] { "files" } });
        Assert.True(await Eventually.TrueAsync(() => pc.Core.SpaceEngine.Abilities.Has("A Mac", "files")));
        async Task Send(string id, string filesId, string file, string text, string? sum = null)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            await mac.SendAsync("fileTransferInit", new { id, name = file + ".txt", size = bytes.Length, mime = "text/plain", chunkSize = 65536, filesId, file, checksum = sum ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) });
            await mac.SendAsync("fileChunk", new { id, index = 0, chunk = Convert.ToBase64String(bytes) });
            await mac.SendAsync("fileTransferComplete", new { id, name = file + ".txt", size = bytes.Length });
        }
        // Nobody asked for this one.
        await Send("t0", "made-up", "f:0", "surprise");
        Assert.True(await Eventually.TrueAsync(() => mac.Of("fileTransferCancel").Any(c => c.GetProperty("id").GetString() == "t0")));
        // Three were asked for; the first one arrives damaged and the others still come.
        FileEntry E(string id) => new("A Mac", id, id + ".txt") { Size = 4 };
        var fetch = pc.Core.FilesAsk.Fetch([E("f1"), E("f2"), E("f3")]);
        Assert.True(await Eventually.TrueAsync(() => mac.Of("filesDo").Count == 1));
        await mac.SendAsync("filesDid", new { id = fetch.Id, ok = true, count = 3, bytes = 12, end = true });
        await Send("t1", fetch.Id, "f1", "bent", new string('0', 64));
        await Send("t2", fetch.Id, "f2", "good");
        await Send("t3", fetch.Id, "f3", "fine");
        Assert.False(await fetch.Finished.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("failed", fetch.Why);
        Assert.Equal(["f2", "f3"], fetch.Here.Keys.Order());
        Assert.Equal(["f2.txt", "f3.txt"], Directory.GetFiles(pc.Downloads).Select(Path.GetFileName).Order());
        Assert.True(await Eventually.TrueAsync(() => mac.Of("transferVerified").Any(v => v.GetProperty("id").GetString() == "t1" && !v.GetProperty("verified").GetBoolean())));
        Assert.Empty(Directory.GetFiles(Path.Combine(pc.Root, "data", "incoming")));
    }

    /// <summary>What is given up while it is on the wire never takes the link along, and what waits behind it still comes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Giving_up_a_send_halfway_leaves_the_link_alone(bool phone)
    {
        // Nothing else on the way: a ping standing still would keep the big one waiting for its turn.
        var space = RoamTests.FastSpace();
        space.Peer.PingInterval = TimeSpan.FromSeconds(30);
        await using var pc = new TestHost(pingInterval: TimeSpan.FromSeconds(30), space: space);
        // The other side stops reading, so a big message stands still halfway.
        using var reads = new ManualResetEventSlim();
        var heard = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Hears(string type, JsonElement _) { if (type == "hold") reads.Wait(TimeSpan.FromSeconds(20)); heard.Enqueue(type); }
        await using var a = phone ? await pc.ConnectPhoneAsync() : null;
        var key = HIB.Core.Link.LinkCrypto.GenerateKey();
        if (!phone) pc.Core.SpaceEngine.SetSpaceKey(key);
        await using var mac = phone ? null : await RawMac.DialAsync(pc.Core.Link.Port, key);
        Assert.True(await Eventually.TrueAsync(() => phone ? pc.Core.Link.IsConnected : pc.Core.SpaceEngine.PeerLinks.Count == 1));
        HIB.Core.Link.ILinkSession link = phone ? pc.Core.Link : pc.Core.SpaceEngine.PeerLinks[0];
        if (a is not null) a.Hears = Hears; else mac!.Hears = Hears;
        var ended = false;
        link.ConnectionChanged += (_, on) => ended |= !on;

        Assert.True(await link.SendAsync("hold"));
        using var stop = new CancellationTokenSource();
        // Windows takes a whole big message in at once while it has any room left: they go until one stands still.
        Task<bool> half;
        var more = 0;
        do half = link.SendAsync("fileChunk", new { chunk = new string('b', 8_000_000) }, stop.Token);
        while (await Task.WhenAny(half, Task.Delay(400)) == half && ++more < 20);
        var waits = link.SendAsync("fileChunk", new { chunk = "small" }, stop.Token);
        Assert.False(half.IsCompleted || waits.IsCompleted);
        stop.Cancel();
        Assert.False(await waits.WaitAsync(TimeSpan.FromSeconds(5))); // it hadn't begun, so it never goes
        var after = link.SendAsync("after");
        reads.Set();
        await half.WaitAsync(TimeSpan.FromSeconds(20)); // whole, or not at all when something small of the link's own stood in front of it
        Assert.True(await after.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.True(await Eventually.TrueAsync(() => heard.Contains("after"), TimeSpan.FromSeconds(20)));
        Assert.True(link.IsConnected && !ended);
    }

    [Fact]
    public async Task Switched_off_what_is_on_its_way_stops_too()
    {
        Put("Documents/Big.bin", new string('b', 60_000_000));
        Put("Documents/Next.bin", "n");
        await using var a = new TestHost(name: "Desk PC", space: RoamTests.FastSpace());
        await using var b = new TestHost(name: "Laptop", space: RoamTests.FastSpace(), shared: Options("Documents"));
        await Meet(a, b);
        var ask = a.Core.FilesAsk;
        var root = Assert.Single((await ask.RootsAsync("Laptop")).Items);
        var list = (await ask.ListAsync("Laptop", root.Id, "size", null)).Items;
        var fetch = ask.Fetch(list);
        Assert.True(await Eventually.TrueAsync(() => fetch.Done > 0));
        b.Core.SharedFiles.On = false;
        Assert.False(await fetch.Finished.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.Equal(("off", 0), (fetch.Why, fetch.Here.Count));
        await Task.Delay(500);
        Assert.Empty(Directory.GetFiles(a.Downloads));
        // Its own page still shows them.
        Assert.NotEmpty((await b.Core.FilesAsk.RootsAsync(FilesHost.Self)).Items);
    }

    [Fact]
    public async Task A_phone_with_an_older_app_is_asked_the_old_way()
    {
        await using var pc = new TestHost(shared: Options());
        await using var phone = await pc.ConnectPhoneAsync();
        var ask = pc.Core.FilesAsk;
        Assert.Equal(FilesAsk.Way.Old, ask.Of(SpaceIds.Phone));
        var roots = (await ask.RootsAsync(SpaceIds.Phone)).Items;
        Assert.Equal("Camera", roots[0].Name);
        var list = ask.ListAsync(SpaceIds.Phone, roots[0].Id, "new", null);
        Assert.Equal("/storage/emulated/0/DCIM", (await phone.WaitForAsync("browseLs")).Data.GetProperty("path").GetString());
        await phone.SendAsync("browseData", new { path = "/storage/emulated/0/DCIM", items = new object[] { new { name = "Camera", isDir = true, size = 0, time = 1763600000000 }, new { name = "old.jpg", isDir = false, size = 5, time = 1 }, new { name = "new.jpg", isDir = false, size = 9, time = 1763600000000 } } });
        Assert.Equal(["Camera", "new.jpg", "old.jpg"], (await list).Items.Select(i => i.Name));

        var found = new List<FileEntry>();
        var search = ask.SearchAsync(SpaceIds.Phone, "beach", null, null, p => found.AddRange(p.Items));
        var q = (await phone.WaitForAsync("phoneSearch")).Data;
        await phone.SendAsync("phoneSearchResults", new { id = q.GetProperty("id").GetString(), done = false, results = new object[] { new { kind = "photos", title = "Beach.jpg", subtitle = "DCIM/Camera", mime = "image/jpeg", path = "/storage/emulated/0/DCIM/Camera/Beach.jpg", size = 4, date = 1763600000000 }, new { kind = "apps", title = "Beach", subtitle = "x.y", path = "x.y" } } });
        await phone.SendAsync("phoneSearchResults", new { id = q.GetProperty("id").GetString(), done = true, results = Array.Empty<object>() });
        Assert.True((await search).Ok);
        Assert.Equal(("photo", "DCIM › Camera"), (Assert.Single(found).Kind, found[0].Where));

        var fetch = ask.Fetch(found);
        var id = (await phone.WaitForAsync("phoneFetchFile")).Data.GetProperty("id").GetString()!;
        await phone.SendAsync("fileTransferInit", new { id, name = "Beach.jpg", size = 4, mime = "image/jpeg", chunkSize = 65536, searchFetchId = id });
        await phone.SendAsync("fileChunk", new { id, index = 0, chunk = Convert.ToBase64String("wave"u8) });
        await phone.SendAsync("fileTransferComplete", new { id, name = "Beach.jpg", size = 4 });
        Assert.True(await fetch.Finished.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("wave", File.ReadAllText(Assert.Single(fetch.Here).Value));
    }
}
