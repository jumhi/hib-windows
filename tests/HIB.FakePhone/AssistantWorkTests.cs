using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Assistant;

namespace HIB.FakePhone;

/// <summary>Folders, documents and pictures (SPACE.md §20.5), for real, in a temporary folder that stands for the user's.</summary>
public class AssistantWorkTests
{
    sealed class Desk : IDisposable
    {
        public readonly FakeFiles Disk = new();
        public readonly FakeAssistantPlatform Platform = new();
        public bool Allowed = true;
        public readonly AssistantHost Host;
        public Desk()
        {
            foreach (var d in new[] { "desktop", "documents/Work", "pictures", "downloads" }) Directory.CreateDirectory(At(d));
            var o = AssistantHostTests.Fast(Platform);
            o.Files = () => Disk;
            Host = new AssistantHost(o, () => new FakeDesktopControl(), () => Allowed);
        }
        public string At(string p) => Path.Combine(Disk.Root, p.Replace('/', Path.DirectorySeparatorChar));
        public bool Has(string p) => File.Exists(At(p)) || Directory.Exists(At(p));
        public Task<JsonObject> Do(string op, object fields) => Host.DoAsync("mac", "r", op, JsonSerializer.SerializeToElement(fields));
        public async Task<string> Id(string op, object fields)
        {
            var r = await Do(op, fields);
            Assert.True(r["ok"]!.GetValue<bool>(), r.ToJsonString());
            return r["files"]![0]!["id"]!.GetValue<string>();
        }
        public async Task<string> Read(string id) { var r = await Do("read", new { file = id }); return r["text"]?.GetValue<string>() ?? ""; }
        public async Task<string> Refused(string op, object fields)
        {
            var r = await Do(op, fields);
            Assert.False(r["ok"]!.GetValue<bool>(), r.ToJsonString());
            return r["text"]?.GetValue<string>() ?? r["error"]!.GetValue<string>();
        }
        public void Dispose() { Host.Dispose(); Disk.Dispose(); }
    }

    [Theory]
    [InlineData("Plan.txt")] [InlineData("Plan.md")] [InlineData("Plan.docx")] [InlineData("Plan.csv")]
    public async Task What_it_writes_it_can_read_again(string name)
    {
        using var d = new Desk();
        var id = await d.Id("write", new { path = "Documents/Work", name, text = "Milk & <bread>\nقهوة" });
        Assert.True(d.Has("documents/Work/" + name));
        var said = await d.Read(id);
        Assert.Contains("Milk & <bread>", said);
        Assert.Contains("قهوة", said);
    }

    [Fact]
    public async Task Nothing_is_replaced_and_nothing_that_runs_is_written()
    {
        using var d = new Desk();
        await d.Id("write", new { path = "", name = "Note", text = "one" });
        await d.Id("write", new { path = "", name = "Note.txt", text = "two" });
        Assert.Equal("one", File.ReadAllText(d.At("desktop/Note.txt")));
        Assert.True(d.Has("desktop/Note (2).txt"));
        foreach (var n in new[] { "x.bat", "x.ps1", "x.exe", "x.lnk", "x.url" }) Assert.Contains("It can write", await d.Refused("write", new { path = "", name = n, text = "x" }));
        await d.Id("write", new { path = "", name = "..\\..\\up.txt", text = "x" });
        Assert.True(d.Has("desktop/-..-up.txt"));
    }

    [Fact]
    public async Task Files_are_moved_copied_renamed_packed_and_thrown_away()
    {
        using var d = new Desk();
        var id = await d.Id("write", new { path = "Documents/Work", name = "a.txt", text = "hello" });
        await d.Id("arrange", new { @do = "rename", file = id, path = "", name = "Shopping" });
        Assert.True(d.Has("documents/Work/Shopping.txt") && !d.Has("documents/Work/a.txt"));
        var trip = await d.Id("arrange", new { @do = "new_folder", file = "", path = "Desktop", name = "Trip" });
        await d.Id("arrange", new { @do = "move", file = id, path = trip, name = "" });
        Assert.True(d.Has("desktop/Trip/Shopping.txt") && !d.Has("documents/Work/Shopping.txt"));
        Assert.Equal("hello", await d.Read(id)); // still the same file to the assistant
        await d.Id("arrange", new { @do = "copy", file = trip, path = "Documents", name = "" });
        Assert.True(d.Has("documents/Trip/Shopping.txt") && d.Has("desktop/Trip/Shopping.txt"));
        await d.Refused("arrange", new { @do = "move", file = trip, path = trip, name = "" });
        await d.Id("arrange", new { @do = "zip", file = trip, path = "", name = "" });
        using (var z = ZipFile.OpenRead(d.At("desktop/Trip.zip"))) Assert.Contains(z.Entries, e => e.Name == "Shopping.txt");
        await d.Id("arrange", new { @do = "trash", file = id, path = "", name = "" });
        Assert.Equal(["Shopping.txt"], d.Disk.Thrown);
        Assert.Contains("isn't there any more", await d.Refused("read", new { file = id }));
    }

    [Fact]
    public async Task A_folder_is_listed_without_what_is_hidden()
    {
        using var d = new Desk();
        d.Disk.Add("documents/Work/new.pdf", 1);
        d.Disk.Add("documents/Work/old.pdf", 60);
        d.Disk.Add("documents/Work/.secret", 1);
        Directory.CreateDirectory(d.At("documents/Work/Sub"));
        var r = await d.Do("folder", new { path = "Documents/Work" });
        var names = r["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToList();
        Assert.Equal(3, r["count"]!.GetValue<int>());
        Assert.DoesNotContain(".secret", names);
        Assert.True(names.IndexOf("new.pdf") < names.IndexOf("old.pdf"));
        Assert.Contains(r["files"]!.AsArray(), f => f!["name"]!.GetValue<string>() == "Sub" && f["size"]!.GetValue<string>() == "folder");
    }

    [Fact]
    public async Task Closed_places_stay_closed()
    {
        using var d = new Desk();
        d.Disk.Add("AppData/Roaming/x.txt");
        d.Disk.Add(".ssh/id_rsa");
        var outside = Directory.CreateTempSubdirectory("hib-outside").FullName;
        File.WriteAllText(Path.Combine(outside, "s.txt"), "secret");
        try
        {
            foreach (var p in new[] { "AppData", "AppData/Roaming", ".ssh", "../", outside, "Desktop/../AppData", @"\\server\share", OperatingSystem.IsWindows() ? @"C:\Windows" : "/etc" }) await d.Refused("folder", new { path = p });
            if (!OperatingSystem.IsWindows()) // making a link needs a right on Windows
            {
                Directory.CreateSymbolicLink(d.At("desktop/link"), outside);
                await d.Refused("folder", new { path = "Desktop/link" });
                File.CreateSymbolicLink(d.At("desktop/s.txt"), Path.Combine(outside, "s.txt"));
                Assert.Equal(0, (await d.Do("folder", new { path = "Desktop" }))["count"]!.GetValue<int>());
            }
            // A main folder never moves; what is in it may.
            d.Disk.Chosen = [d.At("documents")];
            var id = (await d.Do("files", new { place = "selected", kind = "any", query = "" }))["files"]![0]!["id"]!.GetValue<string>();
            foreach (var what in new[] { "trash", "rename", "move" }) Assert.Contains("main folders", await d.Refused("arrange", new { @do = what, file = id, path = "Desktop", name = "x" }));
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public async Task Keys_and_password_lists_are_never_read()
    {
        using var d = new Desk();
        foreach (var n in new[] { "server.pem", "My passwords.txt", "vault.kdbx", "prod.env" }) d.Disk.Add("desktop/" + n);
        var all = (await d.Do("folder", new { path = "Desktop" }))["files"]!.AsArray();
        Assert.Equal(4, all.Count);
        foreach (var f in all) Assert.Contains("keys or passwords", await d.Refused("read", new { file = f!["id"]!.GetValue<string>() }));
    }

    [Fact]
    public async Task A_pdf_is_read()
    {
        using var d = new Desk();
        var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        b.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("The rent is due on Friday", 12, new(50, 700), font);
        File.WriteAllBytes(d.At("desktop/Lease.pdf"), b.Build());
        var id = await d.Id("folder", new { path = "Desktop" });
        Assert.Contains("The rent is due on Friday", await d.Read(id));
        File.WriteAllText(d.At("desktop/Broken.pdf"), "no pdf");
        id = (await d.Do("folder", new { path = "Desktop" }))["files"]!.AsArray().First(f => f!["name"]!.GetValue<string>() == "Broken.pdf")!["id"]!.GetValue<string>();
        Assert.Contains("no words", await d.Refused("read", new { file = id }));
    }

    [Fact]
    public async Task Pictures_become_files()
    {
        using var d = new Desk();
        Assert.Contains("plain colour", await d.Refused("picture", new { what = "wallpaper", name = "" }));
        d.Disk.Paper = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        await d.Id("picture", new { what = "wallpaper", name = "" });
        Assert.Single(Directory.GetFiles(d.At("pictures/H.I.B"), "Wallpaper *.jpg"));
        d.Host.Work!.CopiedPicture = () => Task.FromResult<byte[]?>([0x89, 0x50, 0x4E, 0x47, 1]);
        await d.Id("picture", new { what = "clipboard", name = "Cat.jpg" });
        Assert.True(d.Has("pictures/H.I.B/Cat.png"));
    }

    [Fact]
    public async Task Only_when_allowed_and_unlocked()
    {
        using var d = new Desk { Allowed = false };
        Assert.Equal("off", await d.Refused("folder", new { path = "" }));
        d.Allowed = true;
        Assert.Contains("powershell", await d.Refused("script", new { lang = "shell", code = "dir" }));
    }

    [Fact]
    public void On_Windows_itself_a_file_goes_to_the_Recycle_Bin_and_the_places_are_known()
    {
        if (!OperatingSystem.IsWindows()) return;
        var w = new HIB.Core.Assistant.Windows.WindowsFileSource();
        Assert.True(Directory.Exists(w.Home));
        Assert.True(w.Folder("music") is { Length: > 0 } && w.Folder("desktop") is { Length: > 0 });
        Assert.DoesNotContain(w.Drives(), d => Environment.SystemDirectory.StartsWith(d, StringComparison.OrdinalIgnoreCase));
        _ = w.Wallpaper(); // a picture or none, but no crash
        var places = new WorkPlaces(w.Home, new Dictionary<string, string>(), w.Drives());
        Assert.NotNull(places.Shut(Path.Combine(w.Home, "AppData", "Local")));
        Assert.NotNull(places.Shut(Environment.SystemDirectory));
        Assert.Null(places.Shut(Path.Combine(w.Home, "some folder", "a.txt")));
        var folder = Directory.CreateDirectory(Path.Combine(w.Home, "hib-test-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var f = Path.Combine(folder, "قديم.txt");
            File.WriteAllText(f, "x");
            Assert.True(w.Recycle(f));
            Assert.False(File.Exists(f));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Names_are_never_paths_or_devices()
    {
        Assert.Equal("fallback", WorkPlaces.NewName("CON", "fallback"));
        Assert.Equal("fallback", WorkPlaces.NewName("nul.txt", "fallback"));
        Assert.Equal("a-b.txt", WorkPlaces.NewName("a:b.txt", "x"));
        Assert.Equal("Plan.pdf", WorkPlaces.Renamed("a.pdf", "Plan"));
        Assert.Equal("Plan.exe.pdf", WorkPlaces.Renamed("a.pdf", "Plan.exe"));
    }
}
