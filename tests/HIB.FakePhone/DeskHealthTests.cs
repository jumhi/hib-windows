using System.Runtime.InteropServices;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using HIB.Desk;
using HIB.Views.Desk;

namespace HIB.FakePhone;

/// <summary>When the desk gives up 3D: a software renderer, slow pictures, an error of the driver, resets; and that it doesn't try over and over.</summary>
public class DeskHealthTests
{
    [Theory]
    [InlineData("ANGLE (NVIDIA, NVIDIA GeForce RTX 4080 (0x00002704) Direct3D11 vs_5_0 ps_5_0, D3D11)", false, "NVIDIA GeForce RTX 4080 (0x00002704) Direct3D11 vs_5_0 ps_5_0")]
    [InlineData("ANGLE (Intel, Intel(R) UHD Graphics 770 Direct3D11 vs_5_0 ps_5_0, D3D11-31.0)", false, "Intel(R) UHD Graphics 770 Direct3D11 vs_5_0 ps_5_0")]
    [InlineData("ANGLE (Microsoft, Microsoft Basic Render Driver Direct3D11 vs_5_0 ps_5_0, D3D11)", true, "Microsoft Basic Render Driver Direct3D11 vs_5_0 ps_5_0")]
    [InlineData("Google SwiftShader", true, "Google SwiftShader")]
    [InlineData("llvmpipe (LLVM 17, 256 bits)", true, "llvmpipe (LLVM 17, 256 bits)")]
    [InlineData("Apple M4 Pro", false, "Apple M4 Pro")]
    public void Knows_a_renderer_without_a_graphics_card(string name, bool software, string card)
    {
        Assert.Equal(software, DeskHealth.IsSoftware(name));
        Assert.Equal(card, DeskHealth.Card(name));
    }

    [Fact]
    public void Five_slow_pictures_in_a_row_are_enough_and_a_quick_one_starts_over()
    {
        var s = new SlowFrames();
        for (var i = 0; i < SlowFrames.WarmUp; i++) Assert.False(s.Add(900)); // loading
        for (var i = 0; i < 4; i++) Assert.False(s.Add(41));
        Assert.False(s.Add(12));
        for (var i = 0; i < 4; i++) Assert.False(s.Add(41));
        Assert.True(s.Add(41));
    }

    [Fact]
    public void It_looks_at_every_picture_at_first_then_now_and_then_and_closely_once_one_was_slow()
    {
        var s = new SlowFrames();
        var measured = 0;
        for (var i = 0; i < 660; i++) { var m = s.Measures; if (m) measured++; Assert.False(s.Add(m ? 5 : null)); }
        Assert.Equal(60 + 20, measured);
        while (!s.Measures) s.Add(null);
        var more = 0;
        while (!s.Add(s.Measures ? 60 : null)) more++;
        Assert.Equal(SlowFrames.InARow - 1, more);
    }

    [Fact]
    public void A_reset_is_forgiven_once_in_ten_minutes()
    {
        var t = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        var r = new Resets();
        Assert.True(r.Again(t));
        Assert.False(r.Again(t.AddMinutes(3)));
        Assert.True(r.Again(t.AddMinutes(20)));
    }

    // ---------------- how many dots ----------------

    [Fact]
    public void Standing_still_every_dot_is_drawn_and_fewer_only_while_it_moves()
    {
        Assert.Equal((5120, 1440), Sharpness.Size(5120, 1440, full: true));
        var (w, h) = Sharpness.Size(5120, 1440, full: false);
        Assert.InRange(w * h, 2_400_000, 2_500_000);
        Assert.InRange((double)w / h, 3.54, 3.57);
        Assert.Equal((1440, 900), Sharpness.Size(1440, 900, full: false)); // small enough anyway
        Assert.True(Sharpness.Size(7680, 4320, full: true) is { W: < 7680, W: > 5000 });

        var s = new Sharpness();
        Assert.False(s.Full(still: false, last: false));
        Assert.True(s.Full(still: true, last: true));
        Assert.True(s.Asks);
        s.Took(80); // the first one makes room
        Assert.True(s.Asks);
        s.Took(30); // this card has to work for it: its own quiet life gets fewer dots
        Assert.False(s.Full(still: true, last: false));
        Assert.True(s.Full(still: true, last: true)); // but the picture that stays is sharp
        var quick = new Sharpness();
        quick.Took(80);
        quick.Took(6);
        Assert.True(quick.Full(still: true, last: false));
        Assert.False(quick.Full(still: false, last: false));
    }

    // ---------------- an OLED screen ----------------

    [Theory]
    [InlineData("Odyssey G95SC", true), InlineData("Odyssey OLED G9", true), InlineData("AW3423DWF", true), InlineData("LG ULTRAGEAR+ 27GS95QE", true)]
    [InlineData("DELL U2723QE", false), InlineData("L24-4e", false), InlineData("Odyssey G95NC", false), InlineData("C49G95T", false), InlineData("", false)]
    public void Knows_an_OLED_monitor(string name, bool oled) => Assert.Equal(oled, HIB.Services.ScreenCare.IsOled(name));

    [Fact]
    public void The_shade_and_the_small_steps()
    {
        Assert.Equal(0, HIB.Services.ScreenCare.Shade(TimeSpan.FromSeconds(239)));
        Assert.Equal(0.67, HIB.Services.ScreenCare.Shade(TimeSpan.FromMinutes(4)));
        Assert.Equal(0.95, HIB.Services.ScreenCare.Shade(TimeSpan.FromMinutes(15)));
        var at = Enumerable.Range(0, 9).Select(i => HIB.Services.ScreenCare.Nudge(TimeSpan.FromMinutes(3 * i))).ToList();
        Assert.Equal((0, 0), at[0]);
        Assert.Equal(at[0], at[8]);
        Assert.Equal(8, at.Distinct().Count());
        Assert.All(at.Zip(at.Skip(1)), p => Assert.Equal(1, Math.Abs(p.First.X - p.Second.X) + Math.Abs(p.First.Y - p.Second.Y))); // never a jump you'd see
        Assert.All(at, p => Assert.True(p is { X: >= 0 and <= 2, Y: >= 0 and <= 2 }));
    }

    [AvaloniaFact]
    public async Task His_G9_is_sharp_when_nothing_moves_and_dims_when_nobody_is_there()
    {
        if (!OperatingSystem.IsMacOS()) return;
        await using var h = await DeskHarness.StartAsync(new Avalonia.Size(5120, 1400));
        var paint = (PaintedSurface)h.Desk.Surface!;
        void Paint() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        Paint();
        Assert.Equal(new Avalonia.PixelSize(5120, 1400), paint.Drawn);
        h.Main.Navigate("device:" + DeskHarness.Mac); // the camera goes
        h.Desk.Step(0.02);
        Paint();
        Assert.InRange(paint.Drawn.Width * paint.Drawn.Height, 2_000_000, 2_500_000);
        h.Settle();
        Paint();
        Assert.Equal(new Avalonia.PixelSize(5120, 1400), paint.Drawn);
        h.Desk.Clock = () => DateTime.UtcNow.AddMinutes(5);
        h.Desk.Step(0.02);
        Assert.True(paint.Frame!.Last); // asleep: this one stays

        var idle = 0;
        var w = h.Window;
        w.IdleSeconds = () => idle;
        w.Care();
        Assert.False(w.Dim.IsVisible);
        idle = 300;
        w.Care();
        Assert.Equal((true, 0.67), (w.Dim.IsVisible, w.Dim.GetBaseValue(Avalonia.Visual.OpacityProperty).Value));
        idle = 1000;
        w.Care();
        Assert.Equal(0.95, w.Dim.GetBaseValue(Avalonia.Visual.OpacityProperty).Value);
        h.Window.MouseMove(new Avalonia.Point(700, 300)); // the first move is enough
        Assert.False(w.Dim.IsVisible);
        var open = DateTime.UtcNow;
        w.Clock = () => open.AddMinutes(4);
        w.Care();
        Assert.Equal(1, w.Bar.RenderTransform!.Value.M31);

        // On any other monitor nothing of this happens.
        h.Controller.Screens.DetailsOverride = () => [new HIB.Core.Platform.MonitorDetails(@"\\.\DISPLAY1", "DELL U4924DW", 1196, 336, false)];
        await Task.Delay(1100); // the mouse move from before counts too
        w.Care();
        Assert.Equal((false, 0.0), (w.Dim.IsVisible, w.Bar.RenderTransform!.Value.M31));
    }

    static int _error;
    [UnmanagedCallersOnly] static int Error() { var e = _error; _error = 0; return e; }
    [UnmanagedCallersOnly] static void NothingDrawn(int mode, int count, int type, nint from) => _error = 0x502;
    [UnmanagedCallersOnly] static void ResetWhileDrawing(int mode, int count, int type, nint from) => _error = 0x507;

    [AvaloniaFact]
    public unsafe void An_error_of_the_driver_is_noticed_after_the_picture()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var things = DeskSceneTests.Things(2);
        var scene = new DeskScene();
        scene.Room(new(400, 300), new(10, 10, 380, 280));
        scene.Set(things);
        for (var i = 0; i < 120; i++) scene.Step(1 / 60.0);
        (DeskGlException E, string Card) Draw(nint elements)
        {
            using var p = new MacPainter(n => n switch { "glGetError" => (nint)(delegate* unmanaged<int>)&Error, "glDrawElements" => elements, _ => 0 });
            _error = 0;
            return (Assert.Throws<DeskGlException>(() => p.Draw(scene.Frame(), 400, 300)), p.Card);
        }
        var broken = Draw((nint)(delegate* unmanaged<int, int, int, nint, void>)&NothingDrawn);
        Assert.False(broken.E.Lost);
        Assert.Equal("OpenGL error 0x502", broken.E.Message);
        Assert.NotEmpty(broken.Card);
        Assert.True(Draw((nint)(delegate* unmanaged<int, int, int, nint, void>)&ResetWhileDrawing).E.Lost);
    }

    [Fact]
    public void An_alarm_that_may_be_false_passes_after_ten_minutes_but_not_after_the_third()
    {
        var c = new SecondChances();
        var t = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        for (var i = 1; i <= 2; i++)
        {
            c.Alarm(t);
            Assert.False(c.Now(t.AddMinutes(9)));
            Assert.True(c.Now(t = t.AddMinutes(10)));
        }
        c.Alarm(t);
        Assert.True(c.Over);
        Assert.False(c.Now(t.AddDays(1)));
        c.Forget();
        c.Alarm(t);
        Assert.True(c.Now(t.AddMinutes(10)));
    }

    [AvaloniaFact]
    public async Task A_slow_moment_costs_3D_ten_minutes_and_says_so()
    {
        if (!OperatingSystem.IsMacOS()) return; // only there the tests can draw in 3D
        await using var h = await DeskHarness.StartAsync(phone: false, others: false, features: false);
        var now = DateTime.UtcNow;
        DeskSurfaces.Clock = () => now;
        void Reopen() { h.Window.Hide(); h.Settle(2); h.Window.Show(); h.Settle(2); }
        try
        {
            for (var alarm = 1; alarm <= 3; alarm++)
            {
                ((PaintedSurface)h.Desk.Surface!).Break("too slow", alarm == 2 ? DeskTrouble.Silent : DeskTrouble.Slow);
                h.Settle(4);
                Assert.IsType<StillDesk>(h.Desk.Surface);
                Assert.Equal(alarm == 2 ? "3D didn't start just now, so the desk shows still pictures" : "3D was too slow just now, so the desk shows still pictures", h.Main.News);
                Assert.Equal("Try again", h.Main.NewsButton);
                var row = (HIB.ViewModels.SwitchRow)h.Main.Catalog.Rows(HIB.ViewModels.AreaId.General).SelectMany(g => g.Rows).First(r => r.Id == "flat");
                Assert.EndsWith(alarm < 3 ? "It's tried again later; switch it on to try now" : "Switch it on to try again", row.Says!());
                now += TimeSpan.FromMinutes(9);
                Reopen();
                Assert.IsType<StillDesk>(h.Desk.Surface);
                now += TimeSpan.FromMinutes(2);
                Reopen();
                if (alarm < 3) Assert.IsType<PaintedSurface>(h.Desk.Surface); else Assert.IsType<StillDesk>(h.Desk.Surface);
            }
            h.Main.RunNewsCommand.Execute(null); // "Try again" also after the third
            h.Settle(4);
            Assert.IsType<PaintedSurface>(h.Desk.Surface);
            // Nothing to try again where the processor would draw.
            ((PaintedSurface)h.Desk.Surface!).Break("no graphics card draws here", DeskTrouble.Processor);
            h.Settle(4);
            Assert.StartsWith("This PC has no graphics card", h.Main.News);
            Assert.False(h.Main.HasNewsButton);
        }
        finally { DeskSurfaces.Clock = () => DateTime.UtcNow; DeskSurfaces.TryAgain(); }
    }

    [AvaloniaFact]
    public async Task Once_given_up_3D_is_not_tried_again_until_the_user_wants_it()
    {
        if (!OperatingSystem.IsMacOS()) return; // only there the tests can draw in 3D
        var made = 0;
        await using var h = await DeskHarness.StartAsync(phone: false, others: false, features: false);
        var was = DeskSurfaces.Override!;
        try
        {
            DeskSurfaces.Override = () => { made++; return was(); };
            ((PaintedSurface)h.Desk.Surface!).Break("the graphics card was reset twice");
            h.Settle(4);
            Assert.IsType<StillDesk>(h.Desk.Surface);
            Assert.True(await Eventually.TrueAsync(() => h.Host.Core.LogLines.Any(l => l.EndsWith("[desk] still pictures from here on: the graphics card was reset twice"))));
            for (var i = 0; i < 3; i++) { h.Window.Hide(); h.Settle(2); Assert.Null(h.Desk.Surface); h.Window.Show(); h.Settle(2); Assert.IsType<StillDesk>(h.Desk.Surface); }
            Assert.Equal(0, made);
            var row = (HIB.ViewModels.SwitchRow)h.Main.Catalog.Rows(HIB.ViewModels.AreaId.General).SelectMany(g => g.Rows).First(r => r.Id == "flat");
            Assert.False(row.Get());
            Assert.Equal("3D stopped working, so the desk shows still pictures. Switch it on to try again", row.Says!());
            row.Set(true);
            h.Settle(4);
            Assert.True(row.Get());
            Assert.IsType<PaintedSurface>(h.Desk.Surface);
            Assert.Equal(1, made);
        }
        finally { DeskSurfaces.TryAgain(); }
    }
}
