using Avalonia;
using Avalonia.Headless.XUnit;
using HIB.Core.Look;
using HIB.Desk;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>The landscapes behind the desk (docs/SPACE.md §33), putting devices somewhere (§32.5) and how they act (§32.6). Pictures are saved when HIB_DESIGN_DIR is set.</summary>
public class LandscapeTests
{
    static readonly string? ShotDir = Environment.GetEnvironmentVariable("HIB_DESIGN_DIR");

    static DeskScene Scene(int n, Size size, bool sky = true, Func<DeskThing, DeskThing>? change = null)
    {
        var s = new DeskScene { HasSky = sky };
        s.Room(size, new Rect(48, 126, size.Width - 96, size.Height - 126 - 96));
        s.Set(DeskSceneTests.Things(n).Select(change ?? (t => t)).ToList());
        Settle(s);
        return s;
    }

    static void Settle(DeskScene s, int most = 600) { for (var i = 0; i < most && (i < 5 || s.Busy); i++) s.Step(1 / 60.0); }

    static LandDraw Land(DeskScene s, string scene, double hour, double time = 40) => new(scene, hour, time, time / 5, 0.45, s.Edge, time) { W = s.Size.Width, H = s.Size.Height, Near = s.Closeness, Side = s.Sideways };

    static void Save(SKBitmap b, string name) { if (ShotDir is not null) MacPainter.Save(b, Path.Combine(ShotDir, name + ".png")); }

    [AvaloniaFact]
    public void Every_landscape_can_be_drawn_and_its_words_can_be_read()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var painter = new MacPainter();
        foreach (var size in new[] { new Size(1440, 900), new Size(2560, 720), new Size(820, 900) })
        {
            var s = Scene(5, size);
            foreach (var scene in Landscapes.Ids.Skip(1))
                foreach (var (time, hour) in new[] { ("dawn", 6.6), ("day", 11.0), ("dusk", 18.0), ("night", 22.5) })
                {
                    // Words above every device, and in the middle of the sky.
                    var names = s.Things.Select(t => s.Above(t.Id)).Select(p => ((float)(p.X / size.Width), (float)(1 - (p.Y - 30) / size.Height), 0.09f, 0.035f)).Append((0.5f, 0.88f, 0.1f, 0.03f)).ToList();
                    using var b = painter.Draw(s.Frame() with { Land = Land(s, scene, hour) with { Names = names } }, (int)size.Width, (int)size.Height);
                    foreach (var (x, y, w, h) in names)
                        for (var i = -8; i <= 8; i++)
                            for (var j = -3; j <= 3; j++)
                            {
                                int px = (int)((x + i / 8f * (w - 0.01f) * size.Height / size.Width) * size.Width), py = (int)((1 - y + j / 3f * (h - 0.01f)) * size.Height);
                                // Only over the land: the light between the devices runs on the desk.
                                if (px < 0 || py < 0 || 1 - (double)py / b.Height < s.Edge + 0.01 || px >= b.Width || py >= b.Height || s.Things.Any(t => s.Bounds(t.Id).Inflate(14).Contains(new Point(px, py)))) continue;
                                var c = b.GetPixel(px, py);
                                static double L(byte v) => Math.Pow(v / 255.0, 2.2);
                                var bright = 0.2126 * L(c.Red) + 0.7152 * L(c.Green) + 0.0722 * L(c.Blue);
                                Assert.True(1.05 / (bright + 0.05) >= 4.5, $"{scene} {time} {size}: {c} at {px},{py}");
                            }
                    if (size.Width == 1440 || time == "dusk") Save(b, $"land-{scene}-{time}-{size.Width:0}");
                }
            Assert.InRange(s.Edge, 0.40, 0.72);
        }
    }

    [AvaloniaFact]
    public void Blue_is_as_it_was_one_scene_fades_into_another_and_there_are_pictures_to_choose_by()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var painter = new MacPainter();
        var s = Scene(5, new Size(1200, 760));
        var frame = s.Frame();
        SKBitmap Draw(LandDraw l) => painter.Draw(frame with { Land = l }, 1200, 760);
        using var blue = Draw(LandDraw.Blue);
        using var night = Draw(Land(s, "dunes", 22.5));
        using var half = Draw(Land(s, "dunes", 22.5) with { Old = "blue", Fade = 0.5 });
        for (var x = 20; x < 1200; x += 97)
            for (var y = 10; y < 760; y += 61)
            {
                if (s.Hit(new Point(x, y)) is not null) continue;
                SKColor a = blue.GetPixel(x, y), b = night.GetPixel(x, y), m = half.GetPixel(x, y);
                Assert.InRange(m.Blue, (a.Blue + b.Blue) / 2 - 6, (a.Blue + b.Blue) / 2 + 6);
            }
        // The size of the land's own picture is never seen in it.
        using var small = Draw(LandDraw.Blue with { W = 640, H = 400 });
        for (var i = 0; i < 60; i++) Assert.InRange(small.GetPixel(i * 19, i * 12).Blue - blue.GetPixel(i * 19, i * 12).Blue, -3, 3);
        var got = new List<DeskPicture>();
        foreach (var id in Landscapes.Ids) painter.Ask(new LandPicture(id, 18, got.Add));
        for (var i = 0; i < 6; i++) Draw(LandDraw.Blue).Dispose();
        Assert.Equal(6, got.Count);
        Assert.All(got, p => Assert.Equal((320, 200), (p.W, p.H)));
        Assert.Equal(6, got.Select(p => p.Rgba.Aggregate(17, (h, v) => h * 31 + v)).Distinct().Count());
        if (ShotDir is null) return;
        using var all = new SKBitmap(980, 420);
        using (var c = new SKCanvas(all))
            for (var i = 0; i < 6; i++)
            {
                using var b = new SKBitmap(new SKImageInfo(320, 200, SKColorType.Rgba8888, SKAlphaType.Premul));
                System.Runtime.InteropServices.Marshal.Copy(got[i].Rgba, 0, b.GetPixels(), got[i].Rgba.Length);
                c.DrawBitmap(b, 5 + i % 3 * 325, 5 + i / 3 * 205);
            }
        Save(all, "land-chooser");
    }

    // ---------------- somewhere else ----------------

    [Fact]
    public void Putting_one_somewhere_never_moves_the_others_and_nobody_stands_inside_another()
    {
        var size = new Size(1440, 900);
        var before = Scene(5, size);
        var s = Scene(5, size, change: t => t.Id == "phone" ? t with { At = new(-900, 900, 20) } : t);
        // The others keep their order from left to right.
        string[] Row(DeskScene d) => d.Things.Where(t => t.Id != "phone").OrderBy(t => d.Bounds(t.Id).Center.X).Select(t => t.Id).ToArray();
        Assert.Equal(Row(before), Row(s));
        Assert.True(s.Bounds("phone").Center.X < s.Things.Where(t => t.Id != "phone").Min(t => s.Bounds(t.Id).Center.X));
        foreach (var t in s.Things) Assert.True(new Rect(size).Contains(s.Bounds(t.Id)), t.Id);
        // All on one spot: pushed apart as far as there is room, still on the desk.
        var crowd = Scene(5, size, change: t => t with { At = new(0, 500, 0), Place = t.Id });
        Assert.Equal(5, crowd.Things.Select(t => crowd.Bounds(t.Id).Center).Distinct().Count());
        foreach (var t in crowd.Things) Assert.True(new Rect(size).Contains(crowd.Bounds(t.Id)), t.Id);
    }

    [Fact]
    public void Pushed_apart_is_the_same_everywhere_and_never_past_each_other()
    {
        DeskSpot[] auto = [new("a", 0, 0, 2, 1), new("b", 0.5f, 0, 1, 1)];
        Assert.Same(auto, DeskPlaces.Apart(auto));
        var two = DeskPlaces.Apart([auto[0], auto[1] with { Placed = true }]);
        Assert.True(two[0].X < two[1].X && two[1].X - two[0].X > 2.7f);
        var far = DeskPlaces.Apart([new("a", -3, 0, Placed: true), new("b", 3, 0)]);
        Assert.Equal((-3f, 3f), (far[0].X, far[1].X));
        // A computer's own things move as one.
        var group = DeskPlaces.Apart([new("pc", 0, 0, 2, 1, true), new("pc", 2.5f, 0.4f, 0.5f, 1, true), new("b", 2.6f, 0.4f, 1, 1)]);
        Assert.Equal((2.5f, 0.4f), (group[1].X - group[0].X, group[1].Z - group[0].Z));
        foreach (var at in new StandAt[] { new(-420, 300, 12), new(1000, 1000, -60), new(0, 0, 0) })
        {
            var (x, z, turn) = DeskPlaces.Usual.To(at);
            Assert.Equal(at, DeskPlaces.Usual.From(x, z, turn));
        }
        Assert.Equal(new StandAt(1000, 0, -60), DeskPlaces.Usual.From(99, -99, 4));
        // The soft lines: they hold, let go gently, and never jump.
        Assert.Equal((0f, 0f), DeskPlaces.Magnet(0.05f, [0]));
        Assert.Equal((0.5f, (float?)null), DeskPlaces.Magnet(0.5f, [0]));
        var last = 0f;
        for (var i = 0; i < 60; i++) { var v = DeskPlaces.Magnet(i / 100f, [0]).At; Assert.InRange(v - last, 0, 0.05f); last = v; }
        Assert.Equal((-3f, 0f, -3f, 0f), DeskPlaces.Usual.Pulled(-2.95f, 0.02f, [(3, 0)]));
    }

    [Fact]
    public void A_hand_takes_a_device_and_puts_it_down_where_it_lets_go()
    {
        var s = Scene(4, new Size(1440, 900));
        Assert.False(s.Take("phone", s.Bounds("phone").Center));
        s.Arranging = true;
        Settle(s);
        var foot = new Point(s.Bounds("phone").Center.X, s.Bounds("phone").Bottom - 6);
        Assert.True(s.Take("phone", foot));
        var to = foot + new Vector(-260, 60);
        for (var i = 1; i <= 20; i++) { s.Carry(foot + new Vector(-13 * i, 3 * i)); s.Step(1 / 60.0); }
        Assert.True(s.Busy);
        for (var i = 0; i < 60; i++) s.Step(1 / 60.0);
        Assert.InRange(s.Bounds("phone").Center.X - to.X, -30, 30);
        var put = s.Put();
        Assert.Equal("phone", put!.Value.Place);
        Assert.InRange(put.Value.At.X, -1000, -50);
        Assert.Null(s.Put());
        // Where it was let go is where it is when the app has written it down.
        var was = s.Bounds("phone").Center;
        s.Set(s.Things.Select(t => t.Id == "phone" ? t with { At = put.Value.At } : t).ToList());
        Settle(s);
        Assert.InRange(Point.Distance(was, s.Bounds("phone").Center), 0, 24);
        // With the keyboard, and a computer takes its case along.
        var gap = s.Bounds("tower").Center.X - s.Bounds("pc").Center.X;
        var step = s.Shove("tower", 0.3f, 0)!.Value;
        Assert.Equal("self", step.Place);
        Settle(s);
        Assert.InRange(s.Bounds("tower").Center.X - s.Bounds("pc").Center.X, gap - 12, gap + 12);
    }

    // ---------------- how they act ----------------

    static (double Peak, double Low, double Time) Run(string how, Func<DeskMotion, float> of)
    {
        var m = new DeskMotion();
        m.Act(how, 2, false);
        double t = 0, hi = 0, lo = 0, end = 0;
        while (t < 5)
        {
            m.Step(1 / 120f);
            t += 1 / 120.0;
            var v = of(m);
            (hi, lo) = (Math.Max(hi, v), Math.Min(lo, v));
            if (Math.Abs(v) > 0.06 * Math.Max(hi, -lo)) end = t;
        }
        Assert.True(m.Still, how);
        return (hi, lo, end);
    }

    [Fact]
    public void Every_way_to_act_is_as_long_and_as_far_as_it_should_be_and_comes_to_rest()
    {
        const double deg = 180 / Math.PI;
        var nod = Run("nod", m => m.Lean);
        Assert.InRange(nod.Peak * deg, 5.6, 6.4);
        Assert.InRange(nod.Time, 0.42, 0.68);
        var hop = Run("hop", m => m.Up);
        Assert.InRange(hop.Peak, 0.188, 0.212);
        Assert.InRange(hop.Time, 0.49, 0.61);
        Assert.True(hop.Low >= 0);
        var shake = Run("shake", m => m.Roll);
        Assert.InRange(shake.Peak * deg, 3, 4);
        Assert.True(shake.Low * deg < -1.5);
        Assert.InRange(shake.Time, 0.5, 0.85);
        var glow = Run("glow", m => m.Light);
        Assert.InRange(glow.Peak, 0.56, 0.64);
        Assert.InRange(glow.Time, 0.7, 1.15);
        // What he praised, to the frame: two hops in 0.9 s, each lower, and the shake.
        var buzz = new DeskMotion();
        buzz.Act("buzz", 2.6f, false);
        for (var i = 1; i < 54; i++)
        {
            buzz.Step(1 / 60f);
            var k = i / 54f;
            Assert.Equal(MathF.Abs(MathF.Sin(k * MathF.PI * 2)) * (1 - k) * 0.22f, buzz.Up, 0.004f);
            Assert.Equal(MathF.Sin(k * MathF.PI * 7) * 0.05f * (1 - k), buzz.Roll, 0.004f);
        }
        // What's shown stays 2.6 s.
        Assert.InRange(Run("note", m => m.Note).Time, 2.5, 3.2);
        Assert.InRange(Run("catch", m => m.Arrived).Time, 2.5, 3.3);
        Assert.Equal(0, Run("none", m => m.Light + m.Up).Peak);
        // Again in the middle of it: another push, no jump; twenty at once don't throw it over.
        var again = new DeskMotion();
        again.Act("nod", 2, false);
        for (var i = 0; i < 12; i++) again.Step(1 / 60f);
        var at = again.Lean;
        again.Act("nod", 2, false);
        again.Step(1 / 60f);
        Assert.InRange(again.Lean, at, at + 0.05f);
        for (var i = 0; i < 20; i++) again.Act("nod", 2, false);
        double top = 0;
        for (var i = 0; i < 60; i++) { again.Step(1 / 60f); top = Math.Max(top, again.Lean); }
        Assert.InRange(top * deg, 5, 14);
        // Less motion: one soft swell of light, whatever it is.
        var calm = new DeskMotion();
        calm.Act("buzz", 2, true);
        for (var i = 0; i < 20; i++) { calm.Step(1 / 60f); Assert.Equal((0f, 0f, 0f), (calm.Up, calm.Lean, calm.Roll)); }
        Assert.True(calm.Light > 0.3);
        // What lasts, and its middle light at rest.
        Assert.Equal(1.1f, DeskMotion.Mood(DeskMood.Breathe, 1, 1), 0.001f);
        Assert.Equal((1f, 0.625f, 1f), (DeskMotion.Mood(DeskMood.Breathe, 1, 0), DeskMotion.Mood(DeskMood.Dim, 1, 0), DeskMotion.Mood(DeskMood.None, 1, 1)));
    }

    [AvaloniaFact]
    public void Acting_and_arranging_look_like_something()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var painter = new MacPainter();
        var came = DeskSceneTests.Wall("#FFD27A", "#FF7A59");
        void Shot(DeskScene s, string name, string land = "meadow", double hour = 18)
        {
            using var b = painter.Draw(s.Frame() with { Land = Land(s, land, hour) }, 1440, 900);
            Save(b, name);
        }
        var s = Scene(4, new Size(1440, 900));
        s.Act("phone", "note");
        s.Act("mac", "catch", came);
        for (var i = 0; i < 60; i++) s.Step(1 / 60.0);
        Assert.Single(s.Frame().Cards);
        Assert.Contains(s.Frame().Bodies, b => b.Arrived == came && b.Shows > 0.9f);
        Shot(s, "act-note-catch");
        s = Scene(4, new Size(1440, 900));
        s.Act("phone", "buzz");
        for (var i = 0; i < 9; i++) s.Step(1 / 60.0);
        Shot(s, "act-buzz", "aurora", 22);
        s = Scene(5, new Size(1440, 900), change: t => t.Id switch { "phone" => t with { At = new(-700, 800, 15) }, "mac" => t with { At = new(620, 900, -20) }, _ => t });
        Shot(s, "placed", "shore", 18);
        s.Arranging = true;
        Settle(s);
        s.Take("phone", new Point(s.Bounds("phone").Center.X, s.Bounds("phone").Bottom - 5));
        for (var i = 0; i < 30; i++) { s.Carry(new Point(s.Bounds("phone").Center.X, s.Bounds("phone").Bottom - 5) + new Vector(1, 0)); s.Step(1 / 60.0); }
        Shot(s, "arranging", "shore", 18);
        s = Scene(5, new Size(1440, 900));
        s.Go("mac", new Rect(40, 80, 540, 740));
        Settle(s);
        Shot(s, "land-near-mac", "peaks", 11);
    }
}
