using System.Text.Json;
using HIB.Core.Phone;
using HIB.Core.Platform;
using HIB.Core.Space;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>A computer whose look the test decides.</summary>
sealed class FakeLook : ILookSource
{
    public volatile string Wallpaper = "one";
    public DeviceLook? Look = new() { Kind = "laptop", Maker = "Dell Inc.", Model = "XPS 15 9530" };
    public int Reads;
    public string Stamp() => Wallpaper;
    public DeviceLook? Read() { Interlocked.Increment(ref Reads); return Look; }
}

/// <summary>What a device looks like (docs/SPACE.md §21): the look object read defensively, this PC's own, and who gets it when.</summary>
public class LookTests
{
    static readonly byte[] SpaceKey = PeerDiagTests.SpaceKey;

    static DeviceLook? Parse(string json) => DeviceLook.Parse(JsonDocument.Parse(json).RootElement);

    static byte[] Picture(int w, int h, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
    {
        using var bmp = new SKBitmap(w, h);
        using (var c = new SKCanvas(bmp)) c.Clear(new SKColor(30, 90, 200));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(format, 80);
        return data.ToArray();
    }

    // ---------------- §21.1 the look ----------------

    [Fact]
    public void A_phones_look_is_read_and_written_the_same()
    {
        const string json = """
            {"kind":"phone","maker":"samsung","model":"SM-S948B","name":"Galaxy S26 Ultra","color":"#a1B2c3",
             "screen":{"w":1440,"h":3120,"mmW":73.0,"mmH":159.0,"corner":105,"cut":[[680,0,760,139]]},"pen":true,"later":{"x":1}}
            """;
        var look = Parse(json)!;
        Assert.Equal(("phone", "samsung", "SM-S948B", "Galaxy S26 Ultra", "#A1B2C3", true), (look.Kind, look.Maker, look.Model, look.Name, look.Color, look.Pen));
        var s = look.Screen!;
        Assert.Equal((1440, 3120, 73.0, 159.0, 105), (s.W, s.H, s.MmW, s.MmH, s.Corner));
        Assert.Equal(new LookCut(680, 0, 760, 139), Assert.Single(s.Cut));

        var wire = JsonSerializer.Serialize(look.ToWire());
        Assert.Equal(wire, JsonSerializer.Serialize(Parse(wire)!.ToWire()));
        Assert.DoesNotContain("wall", wire);     // unknown is left out, never null
        Assert.DoesNotContain("monitors", wire);
    }

    [Fact]
    public void A_computers_monitors_and_wallpaper_are_read_and_written_the_same()
    {
        var look = new DeviceLook
        {
            Kind = "desktop",
            Monitors = new[] { new LookMonitor("L24-4e", 1920, 1080, 527, 296, false, true), new LookMonitor("", 1080, 1920, 0, 0, true, false) },
            Wall = Picture(1280, 720),
        };
        var wire = JsonSerializer.Serialize(look.ToWire());
        var back = Parse(wire)!;
        Assert.Equal(look.Monitors, back.Monitors);
        Assert.Equal(look.Wall, back.Wall);
        Assert.Equal(1, wire.Split("mmW").Length - 1); // the size nobody knows isn't sent as 0
    }

    [Theory]
    [InlineData("""{"kind":"toaster","color":"red","maker":"","model":7e999,"screen":"big","pen":"maybe","monitors":{},"wall":"!!"}""")]
    [InlineData("""{"kind":["phone"],"color":"#12345","maker":{"a":1},"screen":{"w":0,"h":100},"monitors":[1,null,"x",{"w":-1,"h":5}],"wall":5}""")]
    [InlineData("""{"screen":{"w":99999999999999999999,"h":1e400}}""")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"phone\"")]
    public void Nonsense_is_left_out(string json)
    {
        var look = Parse(json);
        if (look is not null)
            Assert.Equal((null, null, null, false, 0, null), (look.Kind, look.Color, look.Screen, look.Pen, look.Monitors.Count, look.Wall));
        Assert.Null(DeviceLook.Parse(null));
    }

    [Fact]
    public void One_bad_field_doesnt_cost_the_others()
    {
        var look = Parse("""
            {"kind":"tablet","maker":"a\u0007b","name":"%LONG%","screen":{"w":800,"h":1280,"mmW":-3,"mmH":100,"corner":9000,
             "cut":[[1,2,3],[10,0,5,9],[0,0,801,5],["a",0,1,1],[1.5,0,3,3],[390,0,410,20]]}}
            """.Replace("%LONG%", new string('x', 500)))!;
        Assert.Equal("tablet", look.Kind);
        Assert.Equal("ab", look.Maker);
        Assert.Null(look.Name);
        Assert.Equal((0.0, 0.0, 0), (look.Screen!.MmW, look.Screen.MmH, look.Screen.Corner));
        Assert.Equal(new LookCut(390, 0, 410, 20), Assert.Single(look.Screen.Cut));
    }

    [Fact]
    public void A_wallpaper_must_be_a_whole_jpeg_of_a_sane_size()
    {
        static bool Kept(byte[] wall) => Parse(JsonSerializer.Serialize(new { kind = "mini", wall = Convert.ToBase64String(wall) }))!.Wall is not null;
        Assert.True(Kept(Picture(4096, 16)));
        Assert.False(Kept(Picture(4097, 16)));
        Assert.False(Kept(Picture(64, 64, SKEncodedImageFormat.Png)));
        var whole = Picture(800, 600);
        Assert.False(Kept(whole[..(whole.Length / 2)]));
        Assert.False(Kept(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
    }

    // ---------------- this PC ----------------

    /// <summary>A raw SMBIOS table: a type 1, then a type 3 per chassis type, then the end marker.</summary>
    static byte[] Smbios(params int[] chassis)
    {
        var t = new List<byte>();
        void Add(byte type, byte[] body, string strings)
        {
            t.AddRange(new byte[] { type, (byte)(4 + body.Length), 0, 0 });
            t.AddRange(body);
            t.AddRange(System.Text.Encoding.ASCII.GetBytes(strings + "\0\0"));
        }
        Add(1, new byte[23], "LENOVO\0ThinkPad");
        foreach (var c in chassis) Add(3, new byte[] { 1, (byte)c, 0, 0, 0 }, "LENOVO");
        Add(127, Array.Empty<byte>(), "");
        return t.ToArray();
    }

    [Theory]
    [InlineData("laptop", 10)]
    [InlineData("laptop", 0x80 | 31)] // the top bit only says it has a lock
    [InlineData("desktop", 3)]
    [InlineData("allinone", 13)]
    [InlineData("mini", 35)]
    [InlineData("tablet", 30)]
    [InlineData(null, 1)]            // "other": virtual machines
    [InlineData("laptop", 12, 9)]    // a docking station first
    public void The_chassis_says_which_kind_of_computer(string? kind, params int[] chassis)
        => Assert.Equal(kind, ComputerLook.KindFor(ComputerLook.ChassisTypes(Smbios(chassis))));

    [Fact]
    public void A_broken_firmware_table_says_nothing()
    {
        Assert.Empty(ComputerLook.ChassisTypes(Array.Empty<byte>()));
        Assert.Empty(ComputerLook.ChassisTypes(new byte[64]));
        var whole = Smbios(10);
        for (var n = 0; n < whole.Length; n++) ComputerLook.ChassisTypes(whole.AsSpan(0, n)); // never throws
    }

    [Fact]
    public void Filler_the_maker_never_replaced_isnt_a_name()
    {
        foreach (var s in new[] { "To be filled by O.E.M.", "System Product Name", "default string", "System manufacturer", " ", "...", null })
            Assert.Null(ComputerLook.Clean(s));
        Assert.Equal("XPS 15 9530", ComputerLook.Clean(" XPS 15 9530 "));

        var lenovo = ComputerLook.Identity("laptop", "LENOVO", "21HM002DUS", "ThinkPad X1 Carbon Gen 11");
        Assert.Equal(("LENOVO", "21HM002DUS", "ThinkPad X1 Carbon Gen 11"), (lenovo.Maker, lenovo.Model, lenovo.Name));
        Assert.Null(ComputerLook.Identity("desktop", "LENOVO", "90XX", "None").Name);
        Assert.Null(ComputerLook.Identity("laptop", "Dell Inc.", "XPS 15 9530", "A05").Name); // elsewhere the version is no name
    }

    [Fact]
    public void Off_Windows_there_is_nothing_to_tell()
    {
        if (!OperatingSystem.IsWindows()) Assert.Null(ComputerLook.CreateDefault().Read());
    }

    // ---------------- §21.2, §21.3 on the links ----------------

    static SpaceOptions Options(FakeLook look, double gapSeconds) => new()
    {
        ActivitySampler = new FakeActivity().Sample,
        Look = () => look,
        LookGap = TimeSpan.FromSeconds(gapSeconds),
    };

    static async Task<PeerDiagTests.RawPeer> LinkAsync(TestHost host)
    {
        var peer = new PeerDiagTests.RawPeer();
        await peer.ConnectAsync(host.Core.Link.Port);
        await peer.SendAsync("peerHello", new { id = "Remote Mac", name = "Remote Mac", platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1 });
        Assert.True(await Eventually.TrueAsync(() => peer.Saw("peerHello")));
        return peer;
    }

    static List<JsonElement> Looks(PeerDiagTests.RawPeer peer)
        => peer.Inbox.Where(m => m.Type == "peerLook").Select(m => m.Data.GetProperty("look")).ToList();

    [Fact]
    public async Task A_linked_computer_gets_the_look_once_and_again_when_it_changes()
    {
        var own = new FakeLook();
        await using var host = new TestHost(name: "Office PC", space: Options(own, 0.4));
        host.Core.SpaceEngine.SetSpaceKey(SpaceKey);
        host.Core.Aim.SetScreens(new[] { new DisplayScreen("1", "L24-4e", true, 0, 0, 1920, 1080) { PxW = 1920, PxH = 1080, MmW = 527, MmH = 296 } });
        using var peer = await LinkAsync(host);

        Assert.True(await Eventually.TrueAsync(() => Looks(peer).Count == 1));
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        var first = Assert.Single(Looks(peer)); // nothing changed: nothing more
        Assert.Equal(1, own.Reads);
        Assert.Equal("laptop", first.GetProperty("kind").GetString());
        Assert.Equal("L24-4e", first.GetProperty("monitors")[0].GetProperty("name").GetString());
        Assert.Equal(527, first.GetProperty("monitors")[0].GetProperty("mmW").GetDouble());

        own.Wallpaper = "two";
        Assert.True(await Eventually.TrueAsync(() => Looks(peer).Count == 2));
        host.Core.Aim.SetScreens(new[] { new DisplayScreen("1", "Other", true, 0, 0, 2560, 1440) { PxW = 2560, PxH = 1440 } });
        Assert.True(await Eventually.TrueAsync(() => Looks(peer).Count == 3));
        Assert.Equal("Other", Looks(peer)[2].GetProperty("monitors")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_wallpaper_that_keeps_changing_is_sent_at_most_once_per_gap()
    {
        var own = new FakeLook();
        await using var host = new TestHost(name: "Office PC", space: Options(own, 1));
        host.Core.SpaceEngine.SetSpaceKey(SpaceKey);
        using var peer = await LinkAsync(host);
        var until = DateTime.UtcNow.AddSeconds(3);
        for (var i = 0; DateTime.UtcNow < until; i++)
        {
            own.Wallpaper = i.ToString();
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Assert.InRange(Looks(peer).Count, 2, 4);
    }

    [Fact]
    public async Task Nothing_is_sent_where_there_is_nothing_to_tell()
    {
        await using var host = new TestHost(name: "Office PC", space: Options(new FakeLook { Look = null }, 0.2));
        host.Core.SpaceEngine.SetSpaceKey(SpaceKey);
        using var peer = await LinkAsync(host);
        await Task.Delay(800, TestContext.Current.CancellationToken);
        Assert.Empty(Looks(peer));
    }

    [Fact]
    public async Task Another_computers_look_is_kept_across_runs_and_a_huge_one_dropped()
    {
        var wall = Picture(1280, 720);
        string root;
        await using (var host = new TestHost(name: "Office PC") { KeepRoot = true })
        {
            root = host.Root;
            host.Core.SpaceEngine.SetSpaceKey(SpaceKey);
            using var peer = await LinkAsync(host);
            await peer.SendAsync("somethingNew", new { a = 1 }); // §21.2: an unknown type is ignored
            await peer.SendAsync("peerLook", new { look = new { kind = "laptop", model = "Mac17,6", color = "#2E2C2E", wall = Convert.ToBase64String(wall) } });
            Assert.True(await Eventually.TrueAsync(() => host.Core.Space.Find("Remote Mac")?.Look is not null));

            await peer.SendAsync("peerLook", new { look = new { kind = "desktop" }, pad = new string('x', DeviceLook.MaxMessageBytes) });
            await peer.SendAsync("peerLook", new { look = "?" });
            await peer.SendAsync("ping", new { });
            Assert.True(await Eventually.TrueAsync(() => peer.Saw("pong")));
            Assert.Equal("laptop", host.Core.Space.Find("Remote Mac")!.Look!.Kind);
            Assert.DoesNotContain(host.Core.LogLines, l => l.Contains("Mac17,6"));
        }
        await using var again = new TestHost(name: "Office PC", root: root);
        var look = again.Core.Space.Find("Remote Mac")!.Look!;
        Assert.Equal(("laptop", "Mac17,6", "#2E2C2E"), (look.Kind, look.Model, look.Color));
        Assert.Equal(wall, look.Wall);
    }

    [Fact]
    public async Task The_phones_look_comes_with_its_device_message()
    {
        await using var host = new TestHost();
        await using var phone = await host.ConnectPhoneAsync();
        Assert.Null(host.Core.Space.Find("phone")!.Look);

        Task Device(string id, object? look) => phone.SendAsync("device",
            new { id, name = "S26", ipAddress = "192.168.1.33", port = 6996, targetIpAddress = "192.168.1.20", look });
        await Device("aa", new { kind = "phone", model = "SM-S948B", pen = true, wall = Convert.ToBase64String(Picture(64, 64)) });
        Assert.True(await Eventually.TrueAsync(() => host.Core.Space.Find("phone")!.Look is not null));
        var look = host.Core.Space.Find("phone")!.Look!;
        Assert.Equal(("phone", "SM-S948B", true), (look.Kind, look.Model, look.Pen));
        Assert.Null(look.Wall); // computers only

        // The same phone without one keeps it; another phone doesn't inherit it.
        await Device("aa", null);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.NotNull(host.Core.Space.Find("phone")!.Look);
        await Device("bb", null);
        Assert.True(await Eventually.TrueAsync(() => host.Core.Space.Find("phone")!.Look is null));
    }
}
