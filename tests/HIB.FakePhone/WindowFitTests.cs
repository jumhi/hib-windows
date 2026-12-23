using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.Services;
using HIB.Views;
using HIB.Views.Desk;

namespace HIB.FakePhone;

/// <summary>A window opens inside the room a monitor has for programs, at every scaling, also where it once was larger or somewhere else.</summary>
public class WindowFitTests
{
    static readonly Size Wanted = new(1180, 780), Least = new(820, 540);
    static FitScreen Screen(int x, int y, int w, int h, double scale = 1, bool primary = true) => new(new PixelRect(x, y, w, h), scale, primary);
    static PixelRect Px((PixelPoint At, Size Size, FitScreen On)? p) => new(p!.Value.At, PixelSize.FromSize(p.Value.Size, p.Value.On.Scale));

    [Fact]
    public void The_first_time_it_is_whole_on_every_monitor_and_scaling()
    {
        foreach (var (w, h) in new[] { (1024, 728), (1280, 680), (1366, 728), (1920, 1032), (2560, 1392), (3840, 2112), (5120, 1392), (800, 560) })
            foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
                foreach (var corner in new[] { new PixelPoint(0, 0), new PixelPoint(-w, 48) })
                {
                    var on = Screen(corner.X, corner.Y, w, h, scale);
                    var r = Px(WindowFit.Place([on], Wanted, Least));
                    Assert.True(on.Work.Contains(r), $"{r} in {on}");
                    // All it wants where there's room; else all there is, but for a little air.
                    Assert.True(r.Width >= Math.Min(Wanted.Width * scale, w - 17 * scale) - 1 && r.Height >= Math.Min(Wanted.Height * scale, h - 17 * scale) - 1, $"{r} in {on}");
                    Assert.InRange(r.X + r.Width / 2 - (on.Work.X + w / 2), -1, 1);
                }
    }

    [Fact]
    public void It_opens_where_it_was_as_far_as_that_still_exists()
    {
        FitScreen main = Screen(0, 0, 2560, 1392), side = Screen(2560, 0, 1920, 1032, 1.25, primary: false);
        // Where it was, to the pixel: also at an edge.
        Assert.Equal(new PixelRect(2700, 80, 1250, 875), Px(WindowFit.Place([main, side], Wanted, Least, new(2700, 80, 1000, 700))));
        Assert.Equal(new PixelRect(0, 0, 1000, 700), Px(WindowFit.Place([main, side], Wanted, Least, new(0, 0, 1000, 700))));
        // Half of it hung over an edge.
        Assert.Equal(new PixelRect(1560, 692, 1000, 700), Px(WindowFit.Place([main], Wanted, Least, new(2000, 1000, 1000, 700))));
        // Its monitor is gone: in the middle of the main one, as large as it was.
        Assert.Equal(new PixelRect(780, 346, 1000, 700), Px(WindowFit.Place([main], Wanted, Least, new(2700, 80, 1000, 700))));
        // It's smaller now.
        var small = Screen(0, 0, 1024, 728);
        Assert.True(small.Work.Contains(Px(WindowFit.Place([small], Wanted, Least, new(300, 100, 2400, 1300)))));
        Assert.True(small.Work.Contains(Px(WindowFit.Place([small], Wanted, Least, new(-32000, -32000, 1180, 780)))));
        // A broken file.
        foreach (var odd in new WindowSpot[] { new(0, 0, double.NaN, 700), new(0, 0, -5, 700), new(int.MaxValue, int.MinValue, 1e9, 1e9) }) Assert.True(main.Work.Contains(Px(WindowFit.Place([main], Wanted, Least, odd))));
        Assert.Null(WindowFit.Place([], Wanted, Least));
    }

    [AvaloniaTheory]
    [InlineData(1024, 768, 1), InlineData(1280, 720, 1), InlineData(1280, 720, 1.5), InlineData(1920, 1080, 2)]
    public async Task The_real_window_opens_whole_and_comes_back_where_it_was(int w, int h, double scale)
    {
        await using var host = new TestHost();
        var work = new PixelRect(0, 0, w, h - (int)(48 * scale));
        MainWindow Open()
        {
            var window = new MainWindow { AllowClose = true };
            window.SetRenderScaling(scale);
            var app = new AppController(host.Core, null) { WindowOverride = window };
            app.Screens.Override = () => [FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, w, h), scale, true, work)];
            window.Fit(app.Desk);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return window;
        }
        PixelRect Seen(Window x) => new(x.PointToScreen(default), PixelSize.FromSize(x.ClientSize, scale));

        var first = Open();
        Assert.True(work.Contains(Seen(first)), $"{Seen(first)} in {work}");
        Assert.True(first.Bounds.Width >= first.MinWidth && first.Bounds.Height >= first.MinHeight);
        (first.Width, first.Height) = (first.Width - 40, first.Height - 30);
        Dispatcher.UIThread.RunJobs();
        first.Position = new PixelPoint(12, Math.Min(9, work.Height - Seen(first).Height));
        Dispatcher.UIThread.RunJobs();
        var was = Seen(first);
        first.Hide(); // beside the clock and back
        first.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(was, Seen(first));
        first.Close();

        var second = Open();
        Assert.Equal(was, Seen(second));
        second.WindowState = WindowState.Maximized;
        Dispatcher.UIThread.RunJobs();
        second.Close();
        var third = Open();
        Assert.Equal(WindowState.Maximized, third.WindowState);
        third.WindowState = WindowState.Normal;
        third.Close();
    }

    /// <summary>What matters is whole and in reach in the smallest rooms: 1024×728 and 1280×680, and the latter at 125 and 150 %.</summary>
    [AvaloniaTheory]
    [InlineData(1008, 712, 1), InlineData(1180, 664, 1), InlineData(1008, 540, 1.25), InlineData(836, 452, 1.5)]
    public async Task Everything_that_matters_shows_in_a_small_window(int w, int height, double scale)
    {
        await using var h = await DeskHarness.StartAsync(new Size(w, height), scale: scale);
        if (height < h.Window.MinHeight) { h.Window.MinHeight = height; h.Window.Height = height; h.Settle(); } // as WindowFit does there
        Assert.Equal(new Size(w, height), h.Window.ClientSize);
        var all = new Rect(0, 0, w, height);
        Rect In(Visual v) => new Rect(v.Bounds.Size).TransformToAABB(v.TransformToVisual(h.Window)!.Value);
        void Whole(Visual v, Rect room, string what) => Assert.True(v.IsEffectivelyVisible && room.Inflate(0.6).Contains(In(v)), $"{what}: {In(v)} in {room}");
        foreach (var place in new[] { "desk", "device:phone", "device:self", "device:" + DeskHarness.Mac, "notifications", "apps", "files", "agent", "s.general", "s.phone", "pair" })
        {
            h.Main.Navigate("desk");
            h.Go(place);
            h.Shot($"small-{w}x{height}-{place.Replace("device:", "").Replace(' ', '-').ToLowerInvariant()}");
            // The row of places clear of Back and of the window's own three buttons.
            Whole(h.Window.Bar, new Rect(0, 0, w - 200, height), place + ": the places");
            if (place != "desk") { Whole(h.Window.BackButton, all, place + ": back"); Assert.False(In(h.Window.BackButton).Intersects(In(h.Window.Bar))); Whole(h.Window.Page, all, place + ": the page"); }
            else
            {
                Whole(h.Window.Foot, all, "asking and adding");
                foreach (var name in h.Window.GetVisualDescendants().OfType<DeskLabelView>().Where(n => n.IsEffectivelyVisible)) { Whole(name, all, "a name"); Assert.False(In(name).Intersects(In(h.Window.Bar)), "a name under the places"); }
            }
            if (place == "pair")
            {
                var code = h.Window.GetVisualDescendants().OfType<Image>().Single(i => i.Width == 204);
                Whole(code, In(h.Window.PageContent), "the code to scan");
            }
        }
    }

    /// <summary>On Windows the window's own title is drawn over the page: it would stand on top of Back.</summary>
    [AvaloniaFact]
    public void Its_title_is_only_in_the_taskbar()
    {
        var d = new WindowDrawnDecorations { Title = "H.I.B" };
        var host = new Window();
        ((ISetLogicalParent)d).SetParent(host);
        d.ApplyStyling();
        typeof(WindowDrawnDecorations).GetMethod("ApplyTemplate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(d, null);
        var page = new Border();
        host.Content = new Panel { Children = { page, (Control)(object)d.Content!.Overlay! } };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        var title = host.GetVisualDescendants().OfType<Control>().Single(x => x.GetVisualDescendants().Any(t => t is TextBlock { Text: "H.I.B" }) && x is Panel && !x.GetVisualDescendants().OfType<Button>().Any());
        Assert.Equal(1, title.Opacity);
        MainWindow.Untitle(page);
        Assert.Equal(0, title.Opacity);
        Assert.Equal("H.I.B", new MainWindow().Title);
        host.Close();
    }
}
