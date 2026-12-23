using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Assistant;
using HIB.Features.PhoneAgent;

namespace HIB.FakePhone;

/// <summary>A user's folders made in a temporary place (SPACE.md §20.4).</summary>
sealed class FakeFiles : IAssistantFileSource, IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "hib-files-" + Guid.NewGuid().ToString("N")[..8]);
    public List<string> Chosen = [], Copies = [];
    public readonly List<string> Opened = [];

    public string Add(string path, double minutesAgo = 0, int size = 10)
    {
        var full = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, new byte[size]);
        var when = DateTime.UtcNow.AddMinutes(-minutesAgo);
        File.SetCreationTimeUtc(full, when);
        File.SetLastWriteTimeUtc(full, when);
        return full;
    }

    public IReadOnlyList<string> Selected() => Chosen;
    public IReadOnlyList<string> Copied() => Copies;
    public string? Folder(string kind) => Path.Combine(Root, kind);
    public bool Open(string path) { Opened.Add(Path.GetFileName(path)); return true; }
    public string Home => Root;
    public List<string> Thrown = [];
    public byte[]? Paper;
    public bool Recycle(string path) { Thrown.Add(Path.GetFileName(path)); if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); return true; }
    public byte[]? Wallpaper() => Paper;
    public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
}

public class AssistantFilesTests
{
    sealed class Desk : IDisposable
    {
        public readonly FakeFiles Disk = new();
        public readonly FakeAssistantPlatform Platform = new();
        public readonly List<string> Log = [];
        public bool Allowed = true;
        public readonly AssistantHost Host;

        public Desk()
        {
            var o = AssistantHostTests.Fast(Platform);
            o.Files = () => Disk;
            Host = new AssistantHost(o, () => new FakeDesktopControl(), () => Allowed);
            Host.Log += l => { lock (Log) Log.Add(l); };
        }

        public Task<JsonObject> Do(string op, object fields) => Host.DoAsync("mac", "r", op, JsonSerializer.SerializeToElement(fields));
        public async Task<List<(string Id, string Name, string Place)>> Find(object fields)
            => ((await Do("files", fields))["files"]!.AsArray()).Select(f => (S(f!, "id")!, S(f!, "name")!, S(f!, "place")!)).ToList();
        public async Task<string> Names(object fields) => string.Join(", ", (await Find(fields)).Select(f => f.Name));
        public void Dispose() { Host.Dispose(); Disk.Dispose(); }
    }

    static string? S(JsonNode r, string key) => r[key]?.GetValue<string>();

    [Fact]
    public async Task Files_are_listed_newest_first_without_a_run_or_a_pill()
    {
        using var d = new Desk();
        d.Disk.Add("desktop/Plan B.pdf", 5, 2_400_000);
        d.Disk.Add("documents/work/Plan A.docx", 90);
        d.Disk.Add("downloads/holiday.JPG", 1);
        d.Disk.Add("pictures/cat.png", 60 * 24 * 40);
        d.Disk.Add("screenshots/Screenshot 1.png", 2);
        d.Disk.Add("videos/plan.mp4", 3);
        var all = (await d.Do("files", new { place = "anywhere", kind = "any", query = "", minutes = 5_256_000 }))["files"]!.AsArray();
        Assert.Equal(["holiday.JPG", "Screenshot 1.png", "plan.mp4", "Plan B.pdf", "Plan A.docx", "cat.png"], all.Select(f => S(f!, "name")!));
        Assert.Equal(("2.4 MB", "5 min ago", "Desktop"), (S(all[3]!, "size"), S(all[3]!, "age"), S(all[3]!, "place")));
        Assert.All(all, f => Assert.Equal(["age", "id", "name", "place", "size"], f!.AsObject().Select(p => p.Key).Order())); // no path

        Assert.Equal("plan.mp4, Plan B.pdf, Plan A.docx", await d.Names(new { query = "PLAN" }));
        Assert.Equal("Plan B.pdf, Plan A.docx", await d.Names(new { query = "plan", kind = "document" }));
        Assert.Equal("Plan A.docx", await d.Names(new { query = "a plan docx", place = "documents" }));
        Assert.Equal("cat.png", await d.Names(new { place = "camera" }));
        Assert.Equal("Screenshot 1.png", await d.Names(new { place = "screenshots", minutes = 10 }));
        Assert.Equal("", await d.Names(new { place = "camera", minutes = 60 }));
        Assert.Equal("", await d.Names(new { query = "invoice" }));
        Assert.False(d.Host.IsActive);
        Assert.DoesNotContain("lan", string.Join("\n", d.Log)); // no names in the log
        Assert.Equal("[assistant] files ok", d.Log[0]);
    }

    [Fact]
    public async Task Hidden_files_code_folders_and_deep_ones_are_left_out_and_twenty_are_enough()
    {
        using var d = new Desk();
        foreach (var p in new[] { ".secret.txt", ".git/config.txt", "node_modules/a.txt", "x/build/b.txt", "1/2/3/4/ok.txt", "1/2/3/4/5/deep.txt" }) d.Disk.Add("documents/" + p);
        var hidden = d.Disk.Add("documents/desktop.ini");
        if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System); else File.Delete(hidden);
        Assert.Equal("ok.txt", await d.Names(new { place = "documents" }));
        for (var i = 0; i < 30; i++) d.Disk.Add($"downloads/n{i}.txt", i);
        Assert.Equal(20, (await d.Find(new { place = "downloads" })).Count);
        Assert.Empty(AssistantFiles.Walk([(d.Disk.Root, "x")], default, TimeSpan.FromTicks(-1))); // out of time
    }

    [Fact]
    public async Task This_file_is_what_is_chosen_and_an_old_one_that_was_just_copied_here_is_new()
    {
        using var d = new Desk();
        var plan = d.Disk.Add("elsewhere/Plan.pdf", 60 * 24 * 365);
        Directory.CreateDirectory(Path.Combine(d.Disk.Root, "elsewhere", "folder"));
        d.Disk.Chosen = [plan, Path.Combine(d.Disk.Root, "elsewhere", "folder"), "::{645FF040-5081-101B-9F08-00AA002F954E}"];
        d.Disk.Copies = [d.Disk.Add("elsewhere/Song.mp3")];
        Assert.Equal([("folder", "a folder, chosen here"), ("Plan.pdf", "chosen here")], (await d.Find(new { place = "selected" })).Select(f => (f.Name, f.Place)));
        Assert.Equal(("Song.mp3", "copied"), (await d.Find(new { place = "clipboard" })).Select(f => (f.Name, f.Place)).Single());
        d.Disk.Chosen = [];
        Assert.Empty(await d.Find(new { place = "selected" }));

        if (!OperatingSystem.IsWindows()) return; // only there the two times are apart
        var old = d.Disk.Add("downloads/old.pdf", 60 * 24 * 365);
        File.SetCreationTimeUtc(old, DateTime.UtcNow);
        Assert.Equal("old.pdf", await d.Names(new { place = "downloads", minutes = 5 }));
    }

    [Fact]
    public async Task A_file_goes_only_by_an_id_from_a_list()
    {
        using var d = new Desk();
        var sent = new List<(string, string)>();
        string? problem = null;
        d.Host.Files!.Send = (path, to, _) => { sent.Add((Path.GetFileName(path), to)); return Task.FromResult(problem); };
        var path = d.Disk.Add("desktop/Plan.pdf");
        foreach (var file in new[] { path, "../desktop/Plan.pdf", "Plan.pdf", "" })
        {
            Assert.Equal(AssistantFiles.Forgotten, S(await d.Do("give", new { file, to = "phone" }), "text"));
            Assert.Equal(AssistantFiles.Forgotten, S(await d.Do("openFile", new { file }), "text"));
        }
        var id = (await d.Find(new { place = "desktop" })).Single().Id;
        Assert.Equal(id, (await d.Find(new { place = "desktop" })).Single().Id); // the same file keeps its id
        Assert.True((await d.Do("give", new { file = id, to = "phone" }))["ok"]!.GetValue<bool>());
        Assert.Equal([("Plan.pdf", "phone")], sent);
        problem = "Phone isn't reachable";
        var no = await d.Do("give", new { file = id, to = "phone" });
        Assert.Equal(("failed", problem), (S(no, "error"), S(no, "text")));
        Assert.Equal("failed", S(await d.Do("give", new { file = id }), "error"));
        File.Delete(path);
        Assert.Equal(AssistantFiles.Gone, S(await d.Do("give", new { file = id, to = "phone" }), "text"));
    }

    [Fact]
    public async Task A_file_goes_on_the_clipboard_by_its_id()
    {
        using var disk = new FakeFiles();
        var path = disk.Add("desktop/Setup.exe");
        await using var t = await AssistantLinkTests.TwoComputers.StartAsync(o => o.Files = () => disk);
        var id = S((await t.Do("files", new JsonObject { ["place"] = "desktop" }))["files"]![0]!, "id")!;
        Assert.True((await t.Do("copyFile", new JsonObject { ["file"] = id }))["ok"]!.GetValue<bool>()); // pasting doesn't run it
        Assert.Equal([path], t.B.Clipboard.Files);
        Assert.Equal(AssistantFiles.Forgotten, S(await t.Do("copyFile", new JsonObject { ["file"] = path }), "text"));
        using var d = new Desk(); // no clipboard there
        d.Disk.Add("desktop/a.txt");
        Assert.Equal(AssistantFiles.DidNotCopy, S(await d.Do("copyFile", new { file = (await d.Find(new { place = "desktop" })).Single().Id }), "text"));
    }

    [Fact]
    public async Task Only_what_cannot_run_is_opened_and_nothing_when_locked_or_off()
    {
        using var d = new Desk();
        d.Disk.Add("downloads/Plan.pdf", 1);
        d.Disk.Add("downloads/Setup.exe", 2);
        d.Disk.Add("downloads/Plan.pdf.lnk", 3);
        var f = await d.Find(new { place = "downloads" });
        Assert.True((await d.Do("openFile", new { file = f[0].Id }))["ok"]!.GetValue<bool>());
        Assert.Equal(AssistantFiles.NotToOpen, S(await d.Do("openFile", new { file = f[1].Id }), "text"));
        Assert.Equal(AssistantFiles.NotToOpen, S(await d.Do("openFile", new { file = f[2].Id }), "text"));
        Assert.Equal(["Plan.pdf"], d.Disk.Opened);

        d.Platform.Locked = true;
        foreach (var op in new[] { "files", "give", "openFile", "copyFile" }) Assert.Equal("locked", S(await d.Do(op, new { file = f[0].Id, to = "phone" }), "error"));
        d.Platform.Locked = false;
        d.Allowed = false;
        foreach (var op in new[] { "files", "give", "openFile", "copyFile" }) Assert.Equal("off", S(await d.Do(op, new { file = f[0].Id, to = "phone" }), "error"));
        Assert.Single(d.Disk.Opened);
    }

    [Fact]
    public async Task A_long_give_keeps_nothing_else_waiting()
    {
        using var d = new Desk();
        var arrives = new TaskCompletionSource<string?>();
        d.Host.Files!.Send = (_, _, _) => arrives.Task;
        d.Disk.Add("desktop/Film.mp4");
        var give = d.Do("give", new { file = (await d.Find(new { place = "desktop" })).Single().Id, to = "phone" });
        Assert.True((await d.Do("begin", new { from = "Mac" }))["ok"]!.GetValue<bool>());
        Assert.False(give.IsCompleted);
        arrives.SetResult(null);
        Assert.True((await give)["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_give_ends_with_its_run_and_on_Stop()
    {
        using var d = new Desk();
        var began = 0;
        d.Host.Files!.Send = async (_, _, ct) => { Interlocked.Increment(ref began); await Task.Delay(Timeout.Infinite, ct); return null; };
        d.Disk.Add("desktop/Film.mp4");
        var fields = JsonSerializer.SerializeToElement(new { file = (await d.Find(new { place = "desktop" })).Single().Id, to = "phone" });
        async Task<Task<JsonObject>> Give(string owner, string run, CancellationToken ct = default)
        {
            var n = began;
            var give = d.Host.DoAsync(owner, run, "give", fields, ct);
            Assert.True(await Eventually.TrueAsync(() => began > n, TimeSpan.FromSeconds(5)));
            return give;
        }
        async Task<string?> Error(Task<JsonObject> give) => S(await give.WaitAsync(TimeSpan.FromSeconds(5)), "error");

        var one = await Give("mac", "r1");
        var other = await Give("mac", "r2");
        await d.Host.DoAsync("pc", "r1", "end", default); // another computer's run of the same name
        await d.Host.DoAsync("mac", "r1", "end", default);
        Assert.Equal("stopped", await Error(one));
        Assert.False(other.IsCompleted);
        d.Host.Stop(); // here, or the switch turned off: also without a run on
        Assert.Equal("stopped", await Error(other));

        using var gone = new CancellationTokenSource();
        var left = await Give("mac", "r3", gone.Token);
        gone.Cancel();
        Assert.Equal("away", await Error(left));

        // A run the person has stopped here gets nothing more either.
        await d.Do("begin", new { from = "Mac" });
        d.Host.Stop();
        Assert.Equal("stopped", S(await d.Host.DoAsync("mac", "r", "give", fields), "error"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task On_Stop_and_when_the_link_drops_the_other_computer_gives_up(bool stop)
    {
        using var disk = new FakeFiles();
        disk.Add("desktop/Film.mp4");
        await using var t = await AssistantLinkTests.TwoComputers.StartAsync(o => o.Files = () => disk);
        var id = S((await t.Do("files", new JsonObject { ["place"] = "desktop" }))["files"]![0]!, "id")!;
        var (began, ended) = (new TaskCompletionSource(), new TaskCompletionSource());
        t.B.Core.Assistant.Host.Files!.Send = async (_, _, ct) =>
        {
            began.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); } finally { ended.SetResult(); }
            return null;
        };
        using var cts = new CancellationTokenSource();
        var give = t.Do("give", new JsonObject { ["file"] = id, ["to"] = "phone" }, ct: cts.Token);
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (stop)
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => give);
        }
        else
        {
            t.A.Core.SpaceEngine.Network.Get("Office PC")!.Dispose();
            Assert.Equal("away", S(await give.WaitAsync(TimeSpan.FromSeconds(5)), "error"));
        }
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_chosen_folder_goes_as_one_zip()
    {
        using var disk = new FakeFiles();
        disk.Add("documents/Trip/a.txt", 0, 5000);
        disk.Add("documents/Trip/days/b.txt", 0, 5000);
        disk.Chosen = [Path.Combine(disk.Root, "documents", "Trip")];
        await using var t = await AssistantLinkTests.TwoComputers.StartAsync(o => o.Files = () => disk);
        var f = (await t.Do("files", new JsonObject { ["place"] = "selected" }))["files"]![0]!;
        Assert.Equal(("Trip", "a folder, chosen here"), (S(f, "name"), S(f, "place")));
        Assert.Equal(AssistantFiles.NotToOpen, S(await t.Do("openFile", new JsonObject { ["file"] = S(f, "id") }), "text"));
        var gave = await t.Do("give", new JsonObject { ["file"] = S(f, "id"), ["to"] = "" });
        Assert.True(gave["ok"]!.GetValue<bool>(), gave.ToJsonString());
        using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(t.A.Downloads, "Trip.zip"));
        Assert.Equal(["a.txt", "days/b.txt"], zip.Entries.Select(e => e.FullName.Replace('\\', '/')).Order());
        Assert.Empty(Directory.GetFiles(disk.Root, "*.zip", SearchOption.AllDirectories)); // nothing is left behind
        Assert.True((await t.Do("copyFile", new JsonObject { ["file"] = S(f, "id") }))["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Between_two_computers_it_arrives_before_it_is_said_to_have()
    {
        using var disk = new FakeFiles();
        disk.Add("desktop/Plan.pdf", 0, 300_000);
        // The answer to `give` may take longer than the answer to anything else.
        await using var t = await AssistantLinkTests.TwoComputers.StartAsync(o => o.Files = () => disk);
        var found = await t.Do("files", new JsonObject { ["place"] = "desktop" });
        var id = S(found["files"]![0]!, "id")!;
        var gave = await t.Do("give", new JsonObject { ["file"] = id, ["to"] = "" }); // "" is the asker itself
        Assert.True(gave["ok"]!.GetValue<bool>(), gave.ToJsonString());
        Assert.Equal(300_000, new FileInfo(Path.Combine(t.A.Downloads, "Plan.pdf")).Length);
        Assert.Equal(AssistantFiles.AlreadyHere, S(await t.Do("give", new JsonObject { ["file"] = id, ["to"] = "Office PC" }), "text"));
        Assert.Contains("isn't reachable", S(await t.Do("give", new JsonObject { ["file"] = id, ["to"] = "phone" }), "text"));
        Assert.False(t.B.Core.Assistant.Host.IsActive);
        Assert.DoesNotContain("Plan.pdf", string.Join("\n", t.B.Core.LogLines.Where(l => l.Contains("[assistant]"))));
    }
}
