using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using HIB.Core.Files;
using HIB.Core.Space;
using HIB.ViewModels;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>The Files page in the window (docs/SPACE.md §35.7): every device's folders, one search for all, pictures, what's on its way.</summary>
public sealed class FilesUiTests : IDisposable
{
    readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8])).FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    void Put(string name, int size = 40_000, double daysOld = 0)
    {
        var p = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        if (Path.GetExtension(p) == ".jpg") Photo(p, Math.Abs(name.GetHashCode(StringComparison.Ordinal)) % 1000 + name.Length);
        else File.WriteAllBytes(p, new byte[size]);
        File.SetLastWriteTimeUtc(p, new DateTime(2026, 12, 24, 15, 20, 0, DateTimeKind.Utc).AddDays(-daysOld));
    }

    /// <summary>Hills under a sky: a photo that nobody took.</summary>
    static void Photo(string path, int seed)
    {
        var r = new Random(seed);
        using var b = new SKBitmap(900, 675);
        using (var c = new SKCanvas(b))
        {
            var hue = r.Next(360);
            using (var sky = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(0, 675), [SKColor.FromHsl(hue, 60, 34), SKColor.FromHsl((hue + 40) % 360, 75, 72)], SKShaderTileMode.Clamp) }) c.DrawRect(0, 0, 900, 675, sky);
            using (var sun = new SKPaint { Color = new SKColor(255, 240, 210, 230), IsAntialias = true }) c.DrawCircle(150 + r.Next(600), 170 + r.Next(130), 46, sun);
            for (var i = 0; i < 4; i++)
            {
                using var p = new SKPath();
                var y = 380 + i * 75;
                p.MoveTo(0, 675);
                for (var x = 0; x <= 900; x += 30) p.LineTo(x, y + MathF.Sin(x / (90f + i * 40) + seed + i) * (46 - i * 7));
                p.LineTo(900, 675);
                using var hill = new SKPaint { Color = SKColor.FromHsl((hue + 200) % 360, 38, 40 - i * 9), IsAntialias = true };
                c.DrawPath(p, hill);
            }
        }
        using var d = b.Encode(SKEncodedImageFormat.Jpeg, 88);
        File.WriteAllBytes(path, d.ToArray());
    }

    FilesOptions Folders(string who, params (string Name, string Icon)[] folders) => new()
    {
        Usual = () => folders.Select(f => new SharedFolder(f.Name, Path.Combine(_root, who, f.Name), f.Icon)).Where(f => Directory.Exists(f.Path)).ToList(), Home = _root, Open = _ => true, Show = _ => true, Silence = TimeSpan.FromSeconds(2),
    };

    /// <summary>A Mac and a phone that answer as real ones do.</summary>
    async Task<(DeskHarness, TestHost Mac, TestHost Phone, Func<bool, Task> Holds)> StartAsync()
    {
        Put("pc/Desktop/Budget 2027.xlsx", daysOld: 0.1);
        Put("pc/Documents/Rent contract.pdf", 380_000, 12);
        Put("pc/Documents/Work/Plan 2027.docx", 92_000, 3);
        Put("pc/Downloads/Boarding pass.pdf", 210_000, 0.3);
        Put("mac/Desktop/Screenshot.jpg", daysOld: 1);
        Put("mac/Documents/Work/Plan 2027 final.pdf", 1_840_000, 0.2);
        Put("mac/Documents/Work/Old plan.key", 9_120_331, 40);
        Put("mac/Documents/Letter.pages", 71_000, 5);
        Put("mac/Documents/Notes.md", 3_100, 0.5);
        Put("mac/Documents/House/Kitchen.pdf", 500_000, 9);
        Put("mac/Downloads/Invoice December.pdf", 120_000, 0.4);
        Put("mac/Music/Night drive.m4a", 6_200_000, 60);
        Put("mac/Pictures/Harbour.jpg", daysOld: 30);
        for (var i = 1; i <= 23; i++) Put($"phone/Camera/IMG_{400 + i:0000}.jpg", daysOld: 0.05 + i * 0.4);
        Put("phone/Camera/VID_0090.mp4", 48_000_000, 2);
        Put("phone/Downloads/Plan of the trip.pdf", 640_000, 2);
        var mac = new TestHost(name: "their mac", shared: Folders("mac", ("Desktop", "desktop"), ("Documents", "documents"), ("Downloads", "downloads"), ("Pictures", "pictures"), ("Music", "music")));
        var phone = new TestHost(name: "their phone", shared: Folders("phone", ("Camera", "camera"), ("Downloads", "downloads")));
        var h = await DeskHarness.StartAsync(shared: Folders("pc", ("Desktop", "desktop"), ("Documents", "documents"), ("Downloads", "downloads")));
        var hold = false;
        h.Link!.Hears = (type, d) => { if (type == "filesDo" && !hold) mac.Core.SharedFiles.Do("pc", d, a => _ = h.Link!.SendAsync("filesDid", a)); };
        await h.Link.SendAsync("peerHello", new { id = DeskHarness.Mac, name = DeskHarness.Mac, platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1, can = new[] { "files", "style" } });
        h.Phone!.Hears = (type, d) => { if (type == "filesDo") phone.Core.SharedFiles.Do("pc", d, a => _ = h.Phone!.SendAsync("filesDid", a)); };
        await h.Phone.SendAsync("device", new { id = "p1", name = "Galaxy S26 Ultra", ipAddress = "192.168.1.33", port = h.Phone.Qr.Port, version = "4.2", can = new[] { "files", "style" } });
        await RoamUiTests.PumpUntil(() => h.Host.Core.FilesAsk.Of(DeskHarness.Mac) == FilesAsk.Way.Full && h.Host.Core.FilesAsk.Of(SpaceIds.Phone) == FilesAsk.Way.Full, 5000);
        Assert.Equal((FilesAsk.Way.Full, FilesAsk.Way.Full), (h.Host.Core.FilesAsk.Of(DeskHarness.Mac), h.Host.Core.FilesAsk.Of(SpaceIds.Phone)));
        return (h, mac, phone, b => { hold = b; return Task.CompletedTask; });
    }

    static FilesViewModel Page(DeskHarness h) => (FilesViewModel)h.Main.CurrentContent!;
    static async Task For(Func<bool> yes) { await RoamUiTests.PumpUntil(yes, 6000); Assert.True(yes()); }
    /// <summary>The list has come to rest and its small pictures are there.</summary>
    static async Task Rest(DeskHarness h) { for (var i = 0; i < 14; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await RoamUiTests.PumpUntil(() => false, 50); } h.Settle(60); }

    [AvaloniaFact]
    public async Task Every_devices_files_on_one_page()
    {
        var (h, mac, phone, hold) = await StartAsync();
        await using var _ = h; await using var __ = mac; await using var ___ = phone;
        h.Go("files");
        var page = Page(h);
        Assert.Equal(["All", "This PC", "Galaxy S26 Ultra", "MacBook Pro", "Office PC"], page.Devices.Select(d => d.Name).OrderBy(n => n == "All" ? 0 : n == "This PC" ? 1 : 2).ThenBy(n => n));
        Assert.Equal("Away", page.Devices.First(d => d.Id == DeskHarness.Office).Note);
        await For(() => page.Rows.Count >= 25 && page.Rows.Any(r => r.Entry.Device == DeskHarness.Mac) && page.Rows.Any(r => r.Entry.Device == FilesHost.Self));
        Assert.Equal(page.Rows.Select(r => r.Entry.Changed).OrderDescending(), page.Rows.Select(r => r.Entry.Changed));
        await Rest(h);
        Assert.Contains(page.Rows, r => r.Picture is not null);
        h.Shot("files-newest");

        // A device, a folder in it, and back by its name in the way there.
        page.Pick(DeskHarness.Mac);
        await For(() => page.IsRoots && page.Rows.Count == 5);
        h.Settle(60);
        h.Shot("files-mac");
        page.Open(page.Rows.First(r => r.Name == "Documents"));
        await For(() => page.Rows.Count == 4 && !page.Rows[0].IsFaint);
        Assert.Equal(["House", "Work", "Notes.md", "Letter.pages"], page.Rows.Select(r => r.Name).ToList() is var n && page.Rows[0].Name == "Work" ? [n[1], n[0], n[2], n[3]] : n);
        page.Choose([page.Rows[2]]);
        Assert.Equal(("Notes.md", true, "Open on MacBook Pro"), (page.ChosenName, page.CanKeep, page.ThereLabel));
        h.Settle(60);
        h.Shot("files-chosen");
        await page.OpenThereCommand.ExecuteAsync(null);
        Assert.Equal("Open on MacBook Pro", page.Coming[0].Line);
        page.Coming[0].LeaveCommand.Execute(null);
        page.Crumbs[0].GoCommand.Execute(null);
        await For(() => page.IsRoots && page.Rows.Count == 5);

        // Mostly pictures: they show themselves.
        page.Pick(SpaceIds.Phone);
        await For(() => page.IsRoots && page.Rows.Count == 2);
        page.Open(page.Rows[0]);
        await For(() => page.AsPictures && page.Rows.Count == 24);
        await Rest(h);
        Assert.True(page.Rows.Count(r => r.Picture is not null) > 10);
        page.Choose([page.Rows[1], page.Rows[2], page.Rows[4]]);
        h.Settle(60);
        h.Shot("files-photos");
        Assert.True(page.Up());
        Assert.True(page.IsRoots);
        Assert.False(page.Up());

        // The Mac says nothing: shapes first, then that it doesn't answer.
        await hold(true);
        page.Pick(DeskHarness.Mac);
        await For(() => page.Rows.Count == 5 && page.Rows[0].IsFaint);
        page.Open(page.Rows.First(r => r.Name == "Downloads"));
        await For(() => page.IsWaiting);
        h.Settle(30);
        h.Shot("files-waiting");
        await For(() => page.HasTrouble);
        Assert.Equal(("MacBook Pro doesn't answer", "Again"), (page.Trouble, page.TroubleButton));
        h.Shot("files-silent");
        await hold(false);
        page.AgainCommand.Execute(null);
        await For(() => page.Rows.Count == 1 && !page.HasTrouble);
        page.Pick(DeskHarness.Office);
        await For(() => page.HasTrouble);
        Assert.Equal("Office PC is away", page.Trouble);
    }

    [AvaloniaFact]
    public async Task One_search_goes_through_all_and_what_is_fetched_shows_how_far_it_is()
    {
        var (h, mac, phone, _) = await StartAsync();
        await using var a1 = h; await using var a2 = mac; await using var a3 = phone;
        h.Go("files");
        var page = Page(h);
        page.Query = "pl";
        page.Query = "plan";
        await For(() => page.IsSearch && page.Rows.Count == 4 && page.Devices.All(d => !d.IsLooking));
        // Begins with it, a word in it does, and among equals the newest.
        Assert.Equal(["Plan 2027 final.pdf", "Plan of the trip.pdf", "Plan 2027.docx", "Old plan.key"], page.Rows.Select(r => r.Name).ToList());
        Assert.Equal("MacBook Pro · Documents › Work", page.Rows[0].Where);
        h.Settle(60);
        h.Shot("files-search");
        page.Kinds[3].PickCommand.Execute(null);
        await For(() => page.Rows.Count is > 0 and <= 5 && page.Devices.All(d => !d.IsLooking));

        // It comes: how far it is, then that it's here, and the picture of it.
        h.Link!.Hears = null;
        var plan = page.Rows.First(r => r.Name == "Plan 2027 final.pdf");
        page.Choose([plan]);
        page.KeepChosenCommand.Execute(null);
        await For(() => h.Link!.Of("filesDo").Any(d => d.GetProperty("op").GetString() == "fetch"));
        var ask = h.Link!.Of("filesDo").Last(d => d.GetProperty("op").GetString() == "fetch");
        var id = ask.GetProperty("id").GetString();
        await h.Link.SendAsync("filesDid", new { id, ok = true, part = 0, count = 1, bytes = 200_000, end = true });
        await h.Link.SendAsync("fileTransferInit", new { id = "t9", name = "Plan 2027 final.pdf", size = 200_000, mime = "application/pdf", chunkSize = 65536, filesId = id, file = plan.Entry.Id });
        for (var i = 0; i < 2; i++) await h.Link.SendAsync("fileChunk", new { id = "t9", index = i, chunk = Convert.ToBase64String(new byte[65536]) });
        await For(() => page.Coming.Count == 1 && page.Coming[0].Percent > 60);
        Assert.Equal("From MacBook Pro, 65%", page.Coming[0].Line);
        h.Settle(30);
        h.Shot("files-coming");
        await h.Link.SendAsync("fileChunk", new { id = "t9", index = 2, chunk = Convert.ToBase64String(new byte[65536]) });
        await h.Link.SendAsync("fileChunk", new { id = "t9", index = 3, chunk = Convert.ToBase64String(new byte[200_000 - 3 * 65536]) });
        await h.Link.SendAsync("fileTransferComplete", new { id = "t9", name = "Plan 2027 final.pdf", size = 200_000 });
        await For(() => page.Coming[0].IsHere);
        Assert.Equal("Here, from MacBook Pro", page.Coming[0].Line);
        Assert.True(File.Exists(Path.Combine(h.Host.Downloads, "Plan 2027 final.pdf")));
        lock (DeskHarness.Opened) DeskHarness.Opened.Clear();
        page.Coming[0].OpenCommand.Execute(null);
        Assert.Equal([Path.Combine(h.Host.Downloads, "Plan 2027 final.pdf")], DeskHarness.Opened);
        Assert.Empty(page.Coming);
        // No toast and no card about it: this page showed it.
        Assert.Empty(h.Controller.Toasts.OpenToasts);

        h.Main.Navigate("shown");
        h.Settle();
        h.Shot("files-shown");
        Assert.Contains("Take out", h.Texts());
    }

    static object Hello(params string[] can) => new { id = DeskHarness.Mac, name = DeskHarness.Mac, platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1, can };

    [AvaloniaFact]
    public async Task Out_of_sight_it_asks_nobody_and_an_empty_folder_stays_calm()
    {
        var (h, mac, phone, _) = await StartAsync();
        await using var a1 = h; await using var a2 = mac; await using var a3 = phone;
        Directory.CreateDirectory(Path.Combine(_root, "mac", "Documents", "Empty"));
        h.Host.Core.Files.Received += ReceivedFiles.Add; // as the app does when it starts
        int Asked() => h.Link!.Of("filesDo").Count;
        var n = 0;
        async Task Arrives()
        {
            var id = "in" + ++n;
            Put($"pc/Desktop/{id}.txt", 100, -n);
            await h.Link!.SendAsync("fileTransferInit", new { id, name = id + ".txt", size = 4, mime = "text/plain", chunkSize = 65536 });
            await h.Link.SendAsync("fileChunk", new { id, index = 0, chunk = "YWJjZA==" });
            await h.Link.SendAsync("fileTransferComplete", new { id, name = id + ".txt", size = 4 });
            await For(() => File.Exists(Path.Combine(h.Host.Downloads, id + ".txt")));
        }
        async Task Quiet() { var was = Asked(); await RoamUiTests.PumpUntil(() => false, 900); Assert.Equal(was, Asked()); }
        h.Go("files");
        var page = Page(h);
        await For(() => page.Rows.Any(r => r.Entry.Device == DeskHarness.Mac) && !page.IsWaiting);
        await RoamUiTests.PumpUntil(() => false, 500);
        // In sight: what came to this PC shows, and only this PC was looked through for it.
        var before = Asked();
        await Arrives();
        await For(() => page.Rows.Any(r => r.Name == "in1.txt"));
        Assert.Contains(page.Rows, r => r.Entry.Device == DeskHarness.Mac);
        Assert.Equal(before, Asked());
        // Out of sight: nothing at all, and once it's seen everything is new.
        h.Go("desk");
        await Arrives();
        await Arrives();
        await Quiet();
        h.Go("files");
        await For(() => page.Rows.Any(r => r.Name == "in3.txt") && Asked() > before);
        await RoamUiTests.PumpUntil(() => false, 500);
        // The window is put away with the page in it: the same.
        h.Window.Hide();
        await Arrives();
        await Quiet();
        before = Asked();
        h.Window.Show();
        await For(() => page.Rows.Any(r => r.Name == "in4.txt") && Asked() > before);

        // Empty is no trouble that has to be tried again whenever something changes.
        page.Pick(DeskHarness.Mac);
        await For(() => page.IsRoots && page.Rows.Count == 5 && !page.Rows[0].IsFaint);
        page.Open(page.Rows.First(r => r.Name == "Documents"));
        await For(() => page.Rows.Any(r => r.Name == "Empty"));
        page.Open(page.Rows.First(r => r.Name == "Empty"));
        await For(() => page.Trouble == "Nothing in here");
        before = Asked();
        for (var i = 0; i < 3; i++) await h.Link!.SendAsync("peerHello", Hello("files", i % 2 == 0 ? "music" : "style"));
        await Quiet();
        Assert.Equal((before, "Nothing in here"), (Asked(), page.Trouble));

        // Its files are switched on there: seen, they come by themselves; out of sight only when it's seen.
        await h.Link!.SendAsync("peerHello", Hello("style"));
        await For(() => h.Host.Core.FilesAsk.Of(DeskHarness.Mac) == FilesAsk.Way.NeedsUpdate);
        page.Pick(DeskHarness.Mac);
        await For(() => page.Trouble.StartsWith("Update H.I.B"));
        await h.Link.SendAsync("peerHello", Hello("files"));
        await For(() => page.Rows.Count == 5 && !page.HasTrouble);
        await h.Link.SendAsync("peerHello", Hello("style"));
        await For(() => h.Host.Core.FilesAsk.Of(DeskHarness.Mac) == FilesAsk.Way.NeedsUpdate);
        page.Pick(DeskHarness.Mac);
        await For(() => page.HasTrouble);
        h.Go("desk");
        await h.Link.SendAsync("peerHello", Hello("files"));
        await Quiet();
        h.Go("files");
        await For(() => page.Rows.Count == 5 && !page.HasTrouble);
    }

    [AvaloniaFact]
    public async Task More_than_fifty_all_go_and_what_didnt_is_said()
    {
        var (h, mac, phone, _) = await StartAsync();
        await using var a1 = h; await using var a2 = mac; await using var a3 = phone;
        for (var i = 0; i < 60; i++) Put($"mac/Documents/Many/{i:00}.txt", 10, i);
        var asked = new List<(int Files, string? To)>();
        h.Link!.Hears = (type, d) =>
        {
            if (type != "filesDo") return;
            if (d.GetProperty("op").GetString() != "fetch") { mac.Core.SharedFiles.Do("pc", d, a => _ = h.Link!.SendAsync("filesDid", a)); return; }
            var ids = d.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToList();
            var to = d.TryGetProperty("to", out var t) ? t.GetString() : null;
            lock (asked) asked.Add((ids.Count, to));
            var id = d.GetProperty("id").GetString();
            // The last one is gone.
            if (to is null) _ = h.Link!.SendAsync("filesDid", new { id, ok = false, why = "notFound", end = true });
            else if (ids.Count == 50) _ = h.Link!.SendAsync("filesDid", new { id, ok = true, count = 50, bytes = 500, end = true });
            else _ = h.Link!.SendAsync("filesDid", new { id, ok = true, count = ids.Count - 1, bytes = 90, missing = new[] { ids[^1] }, end = true });
        };
        h.Go("files");
        var page = Page(h);
        page.Pick(DeskHarness.Mac);
        await For(() => page.IsRoots && page.Rows.Count == 5 && !page.Rows[0].IsFaint);
        page.Open(page.Rows.First(r => r.Name == "Documents"));
        await For(() => page.Rows.Any(r => r.Name == "Many"));
        page.Open(page.Rows.First(r => r.Name == "Many"));
        await For(() => page.Rows.Count == 60);
        page.Choose(page.Rows.ToList());
        page.Targets.First(t => t.Id == SpaceIds.Phone).PickCommand.Execute(null);
        await For(() => page.Coming.Count == 2 && page.Coming.All(c => c.IsOver));
        lock (asked) Assert.Equal([(50, SpaceIds.Phone), (10, SpaceIds.Phone), (1, null)], asked);
        Assert.Equal(["It isn't on MacBook Pro any more", "59 of 60 are on Galaxy S26 Ultra"], page.Coming.Select(c => c.Line));
        Assert.True(page.Coming[0].CanAgain);
        h.Shot("files-most-went");
    }
}
