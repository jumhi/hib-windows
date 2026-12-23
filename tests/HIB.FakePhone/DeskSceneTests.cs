using System.Security.Cryptography;
using Avalonia;
using Avalonia.Headless.XUnit;
using HIB.Core.Space;
using HIB.Desk;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>The desk's own logic, and pictures of it (saved when HIB_DESIGN_DIR is set).</summary>
public class DeskSceneTests
{
    static readonly string? ShotDir = Environment.GetEnvironmentVariable("HIB_DESIGN_DIR");

    public static DeskPicture Wall(params string[] colors) => DeskPicture.Make(1280, 720, (c, r) =>
    {
        using var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(r.Width, r.Height), colors.Select(SKColor.Parse).ToArray(), SKShaderTileMode.Clamp) };
        c.DrawRect(r, p);
        using var q = new SKPaint { Color = SKColors.White.WithAlpha(28), IsAntialias = true };
        c.DrawCircle(r.Width * 0.7f, r.Height * 0.35f, r.Height * 0.5f, q);
        c.DrawCircle(r.Width * 0.2f, r.Height * 0.9f, r.Height * 0.6f, q);
    });

    public static readonly LookMonitor G9 = new("Odyssey G95SC", 5120, 1440, 1196, 336, false, true), L24 = new("LEN L24-4e", 1920, 1080, 527, 296, false, false);
    static readonly DeviceLook S26 = new() { Kind = "phone", Model = "SM-S948B", Name = "Galaxy S26 Ultra" }, Mac = new() { Kind = "laptop", Model = "Mac16,8", Name = "MacBook Pro" };

    public static DeskThing[] Things(int n)
    {
        var blue = Wall("#0B2A6B", "#2E6BE6", "#6FD3FF");
        DeskThing[] all =
        [
            new("pc", "self", DeskBody.Monitor(G9)) { On = true, Hub = true, Order = 0, Picture = blue },
            new("phone", "phone", DeskBody.Phone(S26, "", "", 0)) { On = true, Picture = Wall("#1D7F98", "#0A2240") },
            new("tower", "self", DeskBody.Computer(new DeviceLook { Kind = "desktop" }, false)) { On = true, Hub = true, Order = 0.1 },
            new("mac", "mac", DeskBody.Computer(Mac, true)) { On = true, Order = 2, Picture = Wall("#3B1D5E", "#C2557A", "#F3B27A") },
            new("shared", "shared", DeskBody.Monitor(L24)) { On = true, Order = 1, Picture = Wall("#223", "#465") },
            new("office", "office", DeskBody.Monitor(null)) { On = false, Order = 3 },
            new("tab", "tab", DeskBody.Phone(new DeviceLook { Kind = "tablet" }, "", "", 0)) { On = false },
            new("lap", "lap", DeskBody.Computer(new DeviceLook { Kind = "laptop" }, false)) { On = true, Order = -1, Picture = blue },
        ];
        return all[..n];
    }

    static DeskScene Settled(DeskThing[] things, Size size, string? at = null)
    {
        var s = new DeskScene();
        s.Room(size, new Rect(48, 96, size.Width - 96, size.Height - 190));
        s.Set(things);
        if (at is not null) s.Go(at, new Rect(40, 80, size.Width * 0.38, size.Height - 160));
        for (var i = 0; i < 400; i++) s.Step(1 / 60.0);
        return s;
    }

    [AvaloniaFact]
    public void Every_body_can_be_read_and_comes_from_the_phone_app()
    {
        foreach (var m in DeskBody.Models)
        {
            using var s = MacPainter.Open(m + ".hib");
            using var all = new MemoryStream();
            s.CopyTo(all);
            var body = BodyModel.Read(all.ToArray());
            Assert.NotEmpty(body.Parts);
            if (m != "monitor") Assert.Equal(new DeskBody(m, default, default).Half, body.Half, 2);
            Assert.Throws<InvalidDataException>(() => BodyModel.Read(all.ToArray()[..^9]));
        }
        Assert.Throws<InvalidDataException>(() => BodyModel.Read([1, 2, 3, 4, 5, 6, 7, 8]));
        using var source = new StreamReader(MacPainter.Open("SOURCE.txt"));
        foreach (var line in source.ReadToEnd().ReplaceLineEndings("\n").Split('\n').Skip(1).Where(l => l.Length > 0))
        {
            using var f = MacPainter.Open(line.Split(' ')[0]);
            Assert.Equal(line.Split(' ')[1], Convert.ToHexStringLower(SHA256.HashData(f)));
        }
    }

    [Theory]
    [InlineData(900, 600), InlineData(1100, 720), InlineData(1440, 900), InlineData(2560, 1080), InlineData(5120, 1440)]
    public void Nothing_covers_anything_and_everything_is_in_the_window(int w, int h)
    {
        for (var n = 1; n <= 8; n++)
        {
            var s = Settled(Things(n), new Size(w, h));
            var rects = s.Things.Select(t => (t.Id, R: s.Bounds(t.Id))).ToList();
            foreach (var (id, r) in rects)
            {
                Assert.True(r.X >= 40 && r.Right <= w - 40 && r.Y >= 90 && r.Bottom <= h - 80, $"{n} things: {id} at {r} in {w}x{h}");
                Assert.Equal(id, s.Hit(r.Center));
                foreach (var (other, o) in rects.Where(o => o.Id != id)) Assert.True(r.Intersect(o) is { Width: < 6 } or { Height: < 6 }, $"{n} things: {id} {r} covers {other} {o} in {w}x{h}");
            }
        }
    }

    [Fact]
    public void Going_up_to_a_device_and_back()
    {
        var size = new Size(1440, 900);
        var s = Settled(Things(5), size);
        var before = s.Bounds("mac");
        var safe = new Rect(40, 80, 540, 740);
        s.Go("mac", safe);
        Assert.True(s.Moving && s.Busy);
        for (var i = 0; i < 300; i++) s.Step(1 / 60.0);
        Assert.False(s.Busy);
        Assert.True(s.Bounds("mac").Width > before.Width * 1.5);
        Assert.True(safe.Inflate(2).Contains(s.Bounds("mac")));
        Assert.Equal(0, s.Seen("phone"));
        Assert.Null(s.Hit(s.Bounds("phone").Center) is "phone" ? "phone" : null);
        s.Go(null, new Rect(48, 96, size.Width - 96, size.Height - 190));
        for (var i = 0; i < 300; i++) s.Step(1 / 60.0);
        Assert.Equal(before.X, s.Bounds("mac").X, 1);
        Assert.Equal(1, s.Seen("phone"));
    }

    [Fact]
    public void Turning_by_hand_comes_home_and_calm_means_calm()
    {
        var s = Settled(Things(2), new Size(1100, 720));
        for (var i = 0; i < 10; i++) { s.Spin("phone", 12, 2, 0.016); s.Step(0.016); }
        s.LetGo("phone");
        Assert.True(s.Busy);
        for (var i = 0; i < 1200 && s.Busy; i++) s.Step(1 / 60.0);
        Assert.False(s.Busy);
        s.Calm = true;
        s.Fly("self", "phone");
        s.Cheer("phone");
        s.Go("phone", new Rect(0, 0, 400, 700));
        Assert.False(s.Moving);
        s.Step(0.02);
        Assert.False(s.Busy);
    }

    [AvaloniaFact]
    public void The_desk_can_be_drawn()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var painter = new MacPainter();
        void Shot(DeskScene s, string name)
        {
            using var b = painter.Draw(s.Frame(), (int)s.Size.Width, (int)s.Size.Height);
            var colours = new HashSet<SKColor>();
            for (var x = 3; x < b.Width; x += 17) for (var y = 3; y < b.Height; y += 17) colours.Add(b.GetPixel(x, y));
            Assert.True(colours.Count > 200, name + " is nearly empty");
            if (ShotDir is not null) MacPainter.Save(b, Path.Combine(ShotDir, name + ".png"));
        }
        foreach (var n in new[] { 1, 2, 3, 5, 8 }) Shot(Settled(Things(n), new Size(1440, 900)), $"desk-{n}");
        Shot(Settled(Things(5), new Size(900, 600)), "desk-small");
        Shot(Settled(Things(5), new Size(2560, 1080)), "desk-wide");
        foreach (var at in new[] { "self", "phone", "mac", "shared" }) Shot(Settled(Things(5), new Size(1440, 900), at), "near-" + at);
        var spun = Settled(Things(4), new Size(1440, 900));
        for (var i = 0; i < 20; i++) spun.Spin("phone", 10, 0, 0.016);
        spun.Fly("self", "phone");
        for (var i = 0; i < 20; i++) spun.Step(0.016);
        Shot(spun, "desk-spun");
    }

    /// <summary>
    /// Makes the still pictures for computers that can't draw the desk: HIB_STILLS=src/HIB/Assets/still dotnet test --filter Make_the_stills.
    /// The glass is left open; sizes.txt says where it is.
    /// </summary>
    [AvaloniaFact]
    public void Make_the_stills()
    {
        if (Environment.GetEnvironmentVariable("HIB_STILLS") is not { } dir || !OperatingSystem.IsMacOS()) return;
        using var painter = new MacPainter();
        var white = DeskPicture.Make(64, 64, (c, _) => c.Clear(SKColors.White));
        var black = DeskPicture.Make(64, 64, (c, _) => c.Clear(SKColors.Black));
        var sizes = new List<string>();
        var bodies = DeskBody.Models.Where(m => m != "monitor").Select(m => new DeskBody(m, m is "laptop" ? DeskBody.Grey : m is "tower" ? DeskBody.Black : DeskBody.Silver, DeskBody.Silver))
            .Concat([DeskBody.Monitor(null), DeskBody.Monitor(new("", 3440, 1440, 800, 335, false, false)) with { Round = 0 }, DeskBody.Monitor(G9) with { Round = 0 }, DeskBody.Monitor(new("", 1080, 1920, 296, 527, false, false))]);
        foreach (var b in bodies)
        {
            var name = HIB.Views.Desk.StillDesk.NameFor(b);
            const float rim = HIB.Views.Desk.StillDesk.Rim, up = 9 * MathF.PI / 180;
            float wide = 2 * (b.Half + rim), high = b.Tall + 2 * rim, k = MathF.Min(1100 / wide, 700 / high);
            int w = (int)(wide * k), h = (int)(high * k);
            // From far away through a long lens: nothing is pulled out of shape, and feet to top is as high as the picture says.
            var at = new V3(0, b.Tall / 2, 0);
            const float far = 60;
            var fov = 2 * MathF.Atan(high * MathF.Cos(up) / 2 / far) * 180 / MathF.PI;
            // (Drawn small and near: the light in the room doesn't reach that far.)
            const float near = 14 / far;
            var place = M4.Scale(near, near, near);
            var cam = new DeskCamera((at + new V3(0, MathF.Sin(up), MathF.Cos(up)) * far) * near, at * near, fov);
            using var lit = painter.Draw(new DeskFrame(cam, [new BodyDraw(b, place, 1, 1, 0.4f, b.HasGlass ? white : null, 1)], [], [], []) { Bare = true, Pictures = [white] }, w, h);
            using var dark = painter.Draw(new DeskFrame(cam, [new BodyDraw(b, place, 1, 1, 0.4f, b.HasGlass ? black : null, 1)], [], [], []) { Bare = true, Pictures = [black] }, w, h);
            // What is much lighter with a white picture than with a black one is glass.
            int l = w, t = h, r = 0, d = 0;
            float px = w / wide;
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    SKColor on = lit.GetPixel(x, y), off = dark.GetPixel(x, y);
                    if (!b.HasGlass || on.Alpha < 250 || on.Green - off.Green < 90) continue;
                    (l, t, r, d) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x), Math.Max(d, y));
                    lit.SetPixel(x, y, SKColors.Transparent);
                }
            Directory.CreateDirectory(dir);
            using (var data = lit.Encode(SKEncodedImageFormat.Webp, 88)) File.WriteAllBytes(Path.Combine(dir, name + ".webp"), data.ToArray());
            string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            sizes.Add($"{name} {N(b.Half)} {N(b.Tall)} {N((l - w / 2.0) / px)} {N((h - d - 1) / px - rim)} {N((r + 1 - w / 2.0) / px)} {N((h - t) / px - rim)}");
        }
        File.WriteAllText(Path.Combine(dir, "sizes.txt"), string.Join("\n", sizes) + "\n");
    }
}
