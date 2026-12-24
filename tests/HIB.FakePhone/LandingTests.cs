using HIB.Core.Space;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>SPACE.md §22: the phone sees this PC, a throw can land on the desktop or the clipboard, and it can be taken back.</summary>
public class LandingTests
{
    static async Task<(TestHost Host, FakePhone Phone, FakeClipboard Clip, List<string> Bin, string Desktop)> StartAsync(FakeLook? look = null)
    {
        var host = new TestHost(name: "PC-INTERN", space: look is null ? null : new SpaceOptions { Look = () => look });
        var clip = new FakeClipboard { CountChanges = true };
        host.Core.AttachClipboard(clip);
        var desktop = Path.Combine(host.Root, "Desktop");
        Directory.CreateDirectory(desktop);
        host.Core.Landing.DesktopDir = () => desktop;
        var bin = new List<string>();
        host.Core.Landing.Recycle = p => { bin.Add(p); File.Delete(p); return true; };
        var phone = await host.ConnectPhoneAsync();
        return (host, phone, clip, bin, desktop);
    }

    static async Task ThrowAsync(FakePhone phone, string id, string name, byte[] content, object? start = null, bool whole = true)
    {
        await phone.SendAsync("flickStart", start ?? new { id, kind = "file", name, size = content.Length });
        await phone.SendAsync("fileTransferInit", new { id, name, size = content.Length, chunkSize = content.Length, flickId = id });
        await phone.SendAsync("fileChunk", new { id, index = 0, chunk = Convert.ToBase64String(content) });
        if (whole) await phone.SendAsync("fileTransferComplete", new { id, name, size = content.Length });
    }

    static byte[] Png()
    {
        using var b = new SKBitmap(20, 20);
        b.Erase(SKColors.CornflowerBlue);
        using var d = b.Encode(SKEncodedImageFormat.Png, 90);
        return d.ToArray();
    }

    [Fact]
    public async Task The_phone_gets_this_pcs_look_and_what_it_can_do()
    {
        var (host, phone, _, _, _) = await StartAsync(new FakeLook { Look = new DeviceLook { Kind = "desktop", Maker = "Custom", Model = "PC", Monitors = [DeskSceneTests.G9] } });
        await using var _h = host;
        await using var _p = phone;
        await phone.SendDeviceAsync();
        var m = await phone.WaitForAsync("look", TimeSpan.FromSeconds(8));
        Assert.Equal("desktop", m.Data.GetProperty("look").GetProperty("kind").GetString());
        Assert.Equal(["undo", "land"], m.Data.GetProperty("can").EnumerateArray().Select(c => c.GetString()!).Take(2));
    }

    [Fact]
    public async Task Thrown_at_the_desktop_it_lies_there_and_never_replaces_anything()
    {
        var (host, phone, _, _, desktop) = await StartAsync();
        await using var _h = host;
        await using var _p = phone;
        File.WriteAllText(Path.Combine(desktop, "plan.txt"), "mine");
        await ThrowAsync(phone, "f1", "plan.txt", [1, 2, 3], new { id = "f1", kind = "file", name = "plan.txt", size = 3, land = "desktop" });
        Assert.True(await Eventually.TrueAsync(() => File.Exists(Path.Combine(desktop, "plan(1).txt"))));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(desktop, "plan.txt")));
        // A place this PC doesn't know, and a camera picture: the usual folder.
        await ThrowAsync(phone, "f2", "a.txt", [1], new { id = "f2", kind = "file", name = "a.txt", size = 1, land = "moon" });
        await ThrowAsync(phone, "f3", "b.txt", [1], new { id = "f3", kind = "file", name = "b.txt", size = 1, land = "desktop", cameraId = "c1" });
        Assert.True(await Eventually.TrueAsync(() => File.Exists(Path.Combine(host.Downloads, "a.txt")) && File.Exists(Path.Combine(host.Downloads, "b.txt"))));
    }

    [Fact]
    public async Task Thrown_at_the_clipboard_it_can_be_pasted_and_is_gone_from_it_when_taken_back()
    {
        var (host, phone, clip, bin, _) = await StartAsync();
        await using var _h = host;
        await using var _p = phone;
        await ThrowAsync(phone, "p1", "photo.png", Png(), new { id = "p1", kind = "image", name = "photo.png", size = Png().Length, land = "clipboard" });
        Assert.True(await Eventually.TrueAsync(() => clip.Image is not null));
        await ThrowAsync(phone, "d1", "report.pdf", [4, 5, 6], new { id = "d1", kind = "file", name = "report.pdf", size = 3, land = "clipboard" });
        Assert.True(await Eventually.TrueAsync(() => clip.Files is { Count: 1 }));
        Assert.Equal(Path.Combine(host.Downloads, "report.pdf"), clip.Files![0]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        // The picture isn't on the clipboard any more: taking it back leaves the clipboard alone.
        await phone.SendAsync("flickUndo", new { ids = new[] { "p1" } });
        Assert.True(await Eventually.TrueAsync(() => bin.Count == 1));
        Assert.NotNull(clip.Files);
        await phone.SendAsync("flickUndo", new { ids = new[] { "d1", "nobody" } });
        Assert.True(await Eventually.TrueAsync(() => bin.Count == 2 && clip.Files is null));
    }

    [Fact]
    public async Task Only_what_is_still_as_it_came_goes_and_only_what_this_phone_threw()
    {
        var (host, phone, _, bin, _) = await StartAsync();
        await using var _h = host;
        await using var _p = phone;
        List<string> closed = [];
        host.Core.Landing.TakenBack += ids => { lock (closed) closed.AddRange(ids); };
        await ThrowAsync(phone, "f1", "a.txt", [1, 2]);
        await ThrowAsync(phone, "f2", "b.txt", [1, 2]);
        await ThrowAsync(phone, "f3", "c.txt", [1, 2], new { id = "f3", kind = "file", name = "c.txt", size = 2, from = "MacBook" });
        var changed = Path.Combine(host.Downloads, "b.txt");
        Assert.True(await Eventually.TrueAsync(() => File.Exists(changed) && File.Exists(Path.Combine(host.Downloads, "c.txt"))));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        File.AppendAllText(changed, "more");
        await phone.SendAsync("flickStart", new { id = "l1", kind = "link", name = "", text = "https://hib.example" });
        await phone.SendAsync("flickUndo", new { ids = new[] { "f1", "f2", "f3", "l1" } });
        Assert.True(await Eventually.TrueAsync(() => { lock (closed) return closed.Count == 3; }));
        Assert.Equal(["f1", "f2", "l1"], closed);
        Assert.Equal([Path.Combine(host.Downloads, "a.txt")], bin);
        Assert.True(File.Exists(changed) && File.Exists(Path.Combine(host.Downloads, "c.txt")));
    }

    [Fact]
    public async Task Taken_back_while_it_was_still_coming()
    {
        var (host, phone, _, bin, _) = await StartAsync();
        await using var _h = host;
        await using var _p = phone;
        await ThrowAsync(phone, "f1", "a.txt", [1, 2], whole: false);
        await phone.SendAsync("flickUndo", new { ids = new[] { "f1" } });
        await phone.SendAsync("fileTransferComplete", new { id = "f1", name = "a.txt", size = 2 });
        Assert.True(await Eventually.TrueAsync(() => bin.Count == 1));
    }
}
