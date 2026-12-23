using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.Core.Space;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;
using HIB.Views.Desk;

namespace HIB.FakePhone;

/// <summary>What the desk decides: who stands on it, who can be reached, when it draws, and that the keyboard gets everywhere.</summary>
public class DeskLogicTests
{
    // ---------------- from anywhere ----------------

    static Anywhere.Member M(string os, string name, string ip, bool on = true) => new(os, name, [ip], on);

    [Fact]
    public void Tailscale_is_read_and_nothing_is_guessed_when_it_is_not_running()
    {
        var all = Anywhere.Parse("""{"BackendState":"Running","Peer":{"b":{"OS":"windows","HostName":"Office","TailscaleIPs":["100.64.0.3"],"Online":false},"a":{"OS":"macOS","HostName":"Air","TailscaleIPs":["100.64.0.2"],"Online":true}}}""");
        Assert.Equal(["Air", "Office"], all!.Select(m => m.Name));
        Assert.False(all![1].On);
        Assert.Empty(Anywhere.Parse("""{"BackendState":"Running"}""")!);
        Assert.Null(Anywhere.Parse("""{"BackendState":"NeedsLogin"}"""));
        Assert.Null(Anywhere.Parse("not json"));
        Assert.Null(Anywhere.Parse(null));
    }

    [Fact]
    public void A_device_is_found_by_address_or_name_and_never_mistaken_for_another()
    {
        var net = new[] { M("macOS", "haithams-macbook", "100.64.0.2"), M("windows", "office-pc", "100.64.0.3"), M("android", "sm-s948b", "100.64.0.4") };
        Assert.Equal("haithams-macbook", Anywhere.Find("MacBook Pro", "x", "mac", ["100.64.0.2"], "", net)?.Name);
        Assert.Equal("office-pc", Anywhere.Find("Office PC", "x", "windows", [], "", net)?.Name);
        Assert.Null(Anywhere.Find("Other Mac", "x", "mac", [], "", net));
        Assert.Null(Anywhere.Find("Office PC", "x", "mac", [], "", net)); // the same name on another system isn't it
        Assert.Equal("sm-s948b", Anywhere.Find("My phone", "phone", "android", [], "SM-S948B", net)?.Name);
        Assert.Null(Anywhere.Find("My phone", "phone", "android", [], "SM-X910", net)); // that's another model
        Assert.NotNull(Anywhere.Find("My phone", "phone", "android", [], "SM-X910", [M("android", "localhost", "100.64.0.9")]));
    }

    [AvaloniaFact]
    public async Task It_asks_once_per_device_and_not_about_one_that_is_only_off()
    {
        await using var h = await DeskHarness.StartAsync();
        var a = h.Controller.Anywhere;
        Assert.True(a.Asks);
        a.Enough();
        Assert.False(a.Asks);
        foreach (var d in h.Host.Core.Space.Devices) h.Controller.Desk.SetNotAway(d.Id, false);
        a.Read = () => """{"BackendState":"Running","Peer":{"a":{"OS":"macOS","HostName":"MacBook Pro","TailscaleIPs":[],"Online":true},"b":{"OS":"android","HostName":"localhost","TailscaleIPs":[],"Online":true},"c":{"OS":"windows","HostName":"Office PC","TailscaleIPs":[],"Online":false}}}""";
        await a.LookAsync(true);
        Assert.Equal(Reach.Off, a.Of(DeskHarness.Office));
        Assert.False(a.Asks);
        h.Settle(6);
        Assert.True(h.Main.ShowsHint); // one hint at a time: now there's room for this one
    }

    // ---------------- who stands on the desk ----------------

    static DeskStore Store() => new(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8])).FullName);

    [Fact]
    public void A_computer_long_gone_or_taken_off_is_not_on_the_desk()
    {
        var now = DateTimeOffset.Now;
        SpaceDevice D(SpaceDeviceKind kind, bool on, double days) => new("x", "X", kind, "", on, false, SpaceRoute.Unavailable, null, false) { LastSeen = now.AddDays(-days) };
        var store = Store();
        Assert.True(DeskViewModel.Belongs(D(SpaceDeviceKind.Windows, false, 20), store, now));
        Assert.False(DeskViewModel.Belongs(D(SpaceDeviceKind.Windows, false, 22), store, now));
        Assert.True(DeskViewModel.Belongs(D(SpaceDeviceKind.Windows, true, 22), store, now));
        Assert.True(DeskViewModel.Belongs(D(SpaceDeviceKind.Phone, false, 90), store, now));
        store.TakeOff("x", "X");
        Assert.False(DeskViewModel.Belongs(D(SpaceDeviceKind.Windows, true, 0), store, now));
        store.BringBack("x");
        Assert.True(DeskViewModel.Belongs(D(SpaceDeviceKind.Windows, true, 0), store, now));
    }

    [AvaloniaFact]
    public async Task Take_it_off_the_desk_and_bring_it_back()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Go("device:" + DeskHarness.Office + "#settings");
        var off = ((DevicePageViewModel)h.Main.CurrentContent!).Settings.SelectMany(g => g.All).OfType<PressRow>().Single(r => r.Id == "off");
        off.Run();
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.All(t => t.Device != DeskHarness.Office), 3000);
        h.Go("desk");
        Assert.DoesNotContain(h.Main.Desk.Labels, l => l.Device == DeskHarness.Office);
        var back = h.Main.Catalog.Rows(AreaId.Computers).SelectMany(g => g.All).OfType<PressRow>().Single(r => r.Title == DeskHarness.Office);
        back.Run();
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Labels.Any(l => l.Device == DeskHarness.Office), 3000);
        Assert.Contains(h.Main.Desk.Things, t => t.Device == DeskHarness.Office);
    }

    // ---------------- names ----------------

    [Fact]
    public void Names_keep_twelve_apart_and_stay_inside()
    {
        var rnd = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var boxes = Enumerable.Range(0, rnd.Next(2, 6)).Select(i => (i, new Rect(rnd.Next(-60, 880), rnd.Next(90, 130), rnd.Next(90, 150), 44))).ToList();
            var put = DeskView.Spread(boxes, new Rect(8, 60, 1084, 600));
            var r = put.Select(p => new Rect(p.X, p.Y, boxes[p.Item].Item2.Width, 44)).OrderBy(x => x.X).ToList();
            Assert.All(r, x => Assert.InRange(x.X, 7.9, 1092.1 - x.Width));
            for (var i = 1; i < r.Count; i++) Assert.True(r[i].X - r[i - 1].Right >= 10.5, $"round {round}: {r[i].X - r[i - 1].Right:0.0} between two names");
        }
    }

    // ---------------- settings ----------------

    [AvaloniaFact]
    public async Task Every_setting_is_there_once_and_found_by_the_words_people_use()
    {
        await using var h = await DeskHarness.StartAsync();
        var c = h.Main.Catalog;
        foreach (var a in Area.All)
        {
            var rows = c.Rows(a.Id).SelectMany(g => g.All).ToList();
            Assert.NotEmpty(rows);
            Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
            Assert.All(rows, r => Assert.False(string.IsNullOrWhiteSpace(r.Title)));
        }
        foreach (var (typed, id) in new[] { ("otp", "codes"), ("hotkey", "keys"), ("tailscale", "anywhere"), ("vpn", "anywhere"), ("bitrate", "rate"), ("dex", "desktop"), 
                     ("qr", "pair"), ("usb wired", "cable"), ("restart adb", "fresh"), ("mdns", "mdns"), ("jarvis", "ask"), ("lost", "ring"), ("hdmi", "follow"), ("3d", "flat"), ("dnd", "toasts"), ("game", "quietgames") })
        {
            Assert.True(c.Find(typed).Any(f => f.Row.Id == id), $"'{typed}' doesn't find {id}");
        }
        // One id for one thing: the search shows each only once.
        var twice = Area.All.SelectMany(a => c.Rows(a.Id)).Concat(c.Picture()).SelectMany(g => g.All).GroupBy(r => r.Id).Where(g => g.Count() > 1 && g.Any(r => r is not PageRow p || p.Page != (g.First() as PageRow)?.Page)).Select(g => g.Key);
        Assert.Empty(twice);
        Assert.Empty(c.Find("  "));
        Assert.Empty(c.Find("zebra crossing"));
        foreach (var d in SettingsCatalog.Details) { h.Main.Navigate(d.Key); Assert.Equal(d.Key, h.Main.Place); }
    }

    [AvaloniaFact]
    public async Task The_key_buttons_wait_until_there_is_a_key()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Go("agent.key");
        var a = (PhoneAgentViewModel)h.Main.CurrentContent!;
        Assert.Equal((false, false, false), (a.CanSaveKey, a.CanTestKey, a.CanRemoveKey));
        a.ApiKey = "made-up";
        Assert.Equal((true, true, false), (a.CanSaveKey, a.CanTestKey, a.CanRemoveKey));
        a.SaveKeyCommand.Execute(null); // into this test's own folder
        Assert.Equal((false, true, true), (a.CanSaveKey, a.CanTestKey, a.CanRemoveKey));
        a.RemoveKeyCommand.Execute(null);
        Assert.Equal((false, false, false), (a.CanSaveKey, a.CanTestKey, a.CanRemoveKey));
    }

    [AvaloniaFact]
    public async Task The_search_shows_which_page_it_is_on_and_marks_the_line_there()
    {
        await using var h = await DeskHarness.StartAsync();
        var m = h.Main;
        string[] Marked() => ((RowsViewModel)m.CurrentContent!).Groups.SelectMany(g => g.All).Where(r => r.IsMarked).Select(r => r.Id).ToArray();
        h.Go("s.general");
        Assert.Empty(Marked());
        m.SettingsQuery = "otp";
        Assert.Equal("Messages and calls", m.Areas.Single(a => a.IsSelected).Title); // not General any more
        Assert.All(m.Areas, a => Assert.Equal(a.IsSelected, !a.HasNone));
        Assert.Equal("General", m.BackTitle);
        m.OpenFoundCommand.Execute(null); // Enter
        h.Settle();
        Assert.Equal(("s.messages", "Messages and calls", ""), (m.Place, m.PageTitle, m.SettingsQuery));
        Assert.Equal(["codes"], Marked());
        Assert.All(m.Areas, a => Assert.False(a.HasNone));
        Assert.Contains(h.Window.GetVisualDescendants().OfType<StackPanel>(), p => p.Classes.Contains("found") && p.IsEffectivelyVisible);
        h.Go("s.files");
        Assert.Empty(Marked()); // only right after a search

        // On a page that opens from a line, the line is marked. Clearing the search leads back to where it began.
        m.SettingsQuery = "bitrate";
        ((FoundViewModel)m.CurrentContent!).Groups[0].Open!.Execute(null);
        Assert.Equal(["picture"], Marked());
        m.SettingsQuery = "otp";
        m.SettingsQuery = "";
        Assert.Equal("s.screen", m.Place);
        Assert.Empty(Marked());

        // A page opened from the results leads back to the page its line is on.
        m.SettingsQuery = "hotkey";
        m.Navigate("keys");
        Assert.Equal("General", m.BackTitle);
    }

    [AvaloniaFact]
    public async Task What_is_off_is_not_offered_and_nothing_warns_before_it_was_tried()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Go("device:" + DeskHarness.Office);
        var row = ((DevicePageViewModel)h.Main.CurrentContent!).Rows.All.OfType<PressRow>().Single(r => r.Id == "anywhere");
        Assert.Equal(("It's off. You can set this up when it's on", false), (row.Hint, row.HasButton));
        Assert.Equal(("It's off", false), (h.Main.Anywhere.Items.Single(i => i.Id == DeskHarness.Office).State, h.Main.Anywhere.Items.Single(i => i.Id == DeskHarness.Office).HasButton));

        h.Go("agent");
        var a = (PhoneAgentViewModel)h.Main.CurrentContent!;
        Assert.False(a.Tried);
        a.RunCommand.Execute(null); // nothing asked yet
        Assert.False(a.Tried);
        a.Agent.Prompt = "Check my messages";
        a.RunCommand.Execute(null);
        Assert.True(a.Tried);
    }

    [Theory]
    [InlineData(820, 540, 1), InlineData(1440, 900, 1), InlineData(1920, 1040, 1), InlineData(2560, 1080, 1), InlineData(3413, 920, 1)]
    [InlineData(2560, 1400, 1.25), InlineData(5120, 1400, 1.3), InlineData(5120, 1440, 1.35), InlineData(3840, 2100, 1.6)]
    public void Words_grow_only_in_a_very_large_window(double w, double h, double zoom) => Assert.Equal(zoom, DeskLayout.Zoom(new Size(w, h)), 3);

    /// <summary>Every colour small text is written in, on everything it can stand on: at least 4.5 to 1.</summary>
    [AvaloniaFact]
    public async Task Hints_can_be_read()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Go("agent"); // the theme shows them half see-through
        Assert.All(h.Window.GetVisualDescendants().OfType<TextBox>().SelectMany(t => t.GetVisualDescendants().OfType<TextBlock>()), t => Assert.Equal(1, t.Opacity));
        Avalonia.Media.Color Of(string key) => ((Avalonia.Media.ISolidColorBrush)Application.Current!.FindResource(key)!).Color;
        static double[] Over(Avalonia.Media.Color c, double[] on) => [c.A / 255.0 * c.R / 255 + (1 - c.A / 255.0) * on[0], c.A / 255.0 * c.G / 255 + (1 - c.A / 255.0) * on[1], c.A / 255.0 * c.B / 255 + (1 - c.A / 255.0) * on[2]];
        static double Light(double[] c) { double L(double v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); return 0.2126 * L(c[0]) + 0.7152 * L(c[1]) + 0.0722 * L(c[2]); }
        static double Ratio(double[] a, double[] b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
        var panel = Over(Avalonia.Media.Color.Parse("#F2141C41"), [11 / 255.0, 15 / 255.0, 44 / 255.0]);
        var grounds = new Dictionary<string, double[]> { ["panel"] = panel, ["box"] = Over(Of("HibBox"), panel), ["glass"] = Over(Of("HibGlassFill"), panel), ["box in glass"] = Over(Of("HibBox"), Over(Of("HibGlassFill"), panel)), ["field"] = Over(Of("HibFieldFill"), Over(Of("HibBox"), panel)), ["chosen"] = Over(Of("HibCyanSelected"), panel) };
        var bad = new List<string>();
        foreach (var text in new[] { "HibText", "HibSoft", "HibMuted", "HibFaint", "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused", "TextControlButtonForeground", "HibWarning" })
            foreach (var (name, on) in grounds)
                if (Ratio(Over(Of(text), on), on) is < 4.5 and var r) bad.Add($"{text} on {name}: {r:0.0}");
        Assert.Empty(bad);
    }

    // ---------------- when it draws ----------------

    [AvaloniaFact]
    public async Task Nothing_is_drawn_or_kept_while_a_game_runs_or_the_window_is_away()
    {
        await using var h = await DeskHarness.StartAsync();
        var desk = h.Desk;
        Assert.True(desk.HasSurface);
        var game = true;
        desk.FullScreen = () => game ? new PixelRect(0, 0, 5120, 1440) : null; // on the monitor H.I.B is on
        await RoamUiTests.PumpUntil(() => !desk.HasSurface, 6000);
        Assert.False(desk.HasSurface);
        Assert.False(desk.IsRunning);
        desk.Wake();
        Assert.False(desk.IsRunning);
        game = false;
        await RoamUiTests.PumpUntil(() => desk.HasSurface, 6000);
        Assert.True(desk.HasSurface);

        h.Window.WindowState = WindowState.Minimized;
        await RoamUiTests.PumpUntil(() => !desk.HasSurface, 1000);
        Assert.False(desk.HasSurface);
        h.Window.WindowState = WindowState.Normal;
        await RoamUiTests.PumpUntil(() => desk.HasSurface, 1000);
        Assert.True(desk.HasSurface);

        h.Window.Hide();
        await RoamUiTests.PumpUntil(() => !desk.HasSurface, 1000);
        Assert.False(desk.HasSurface);
        h.Window.Show();
        await RoamUiTests.PumpUntil(() => desk.HasSurface, 1000);
        Assert.True(desk.HasSurface);
    }

    [AvaloniaFact]
    public async Task With_a_game_on_the_other_monitor_the_last_picture_stays()
    {
        if (!OperatingSystem.IsMacOS()) return;
        await using var h = await DeskHarness.StartAsync();
        var desk = h.Desk;
        var paint = (PaintedSurface)desk.Surface!;
        desk.FullScreen = () => new PixelRect(5120, 0, 2560, 1440);
        await RoamUiTests.PumpUntil(() => paint.Frame!.Last && !desk.IsRunning, 6000);
        Assert.Same(paint, desk.Surface);
        Assert.True(paint.Frame!.Last);
        Assert.NotEmpty(paint.Frame.Bodies);
        Assert.False(desk.IsRunning);
        var had = paint.Frames;
        desk.Wake();
        Assert.False(desk.IsRunning);
        // Something changes on the desk: one picture, with everything where it belongs, and no more.
        h.Controller.Desk.TakeOff(DeskHarness.Office, "Office PC");
        await RoamUiTests.PumpUntil(() => paint.Frames > had, 6000);
        Assert.Equal(had + 1, paint.Frames);
        Assert.False(desk.Scene.Busy);
        await RoamUiTests.PumpUntil(() => paint.Frames > had + 1, 3500);
        Assert.Equal(had + 1, paint.Frames);
        // The game is over: life goes on.
        desk.FullScreen = () => null;
        await RoamUiTests.PumpUntil(() => paint.Frames > had + 3, 6000);
        Assert.False(paint.Frame!.Last && desk.IsRunning);
        Assert.True(paint.Frames > had + 1);
    }

    [AvaloniaFact]
    public async Task While_playing_only_calls_show()
    {
        await using var h = await DeskHarness.StartAsync();
        var t = h.Controller.Toasts;
        var playing = true;
        h.Controller.Playing = () => playing;
        int Open() { Dispatcher.UIThread.RunJobs(); return t.OpenToasts.Count; }
        t.OpenToasts.ToList().ForEach(w => w.Close());
        Assert.True(h.Controller.Desk.QuietGames); // on from the start
        t.Show(new ToastViewModel { Title = "Ali" });
        Assert.Equal(0, Open());
        t.Show(new ToastViewModel { Key = "call", Title = "Ali", IsCall = true, Persistent = true });
        Assert.Equal(1, Open());
        t.Close("call");
        Assert.Equal(0, Open());
        h.Controller.Desk.QuietGames = false;
        t.Show(new ToastViewModel { Key = "a", Title = "Ali" });
        Assert.Equal(1, Open());
        h.Controller.Desk.QuietGames = true;
        playing = false;
        t.Show(new ToastViewModel { Key = "b", Title = "Ali" });
        Assert.Equal(2, Open());
        foreach (var w in t.OpenToasts.ToList()) w.Close();
    }

    [AvaloniaFact]
    public async Task It_falls_asleep_without_the_mouse_and_wakes_with_it()
    {
        if (!OperatingSystem.IsMacOS()) return; // only there the tests can draw in 3D: a still desk always sleeps
        await using var h = await DeskHarness.StartAsync();
        var desk = h.Desk;
        var now = DateTime.UtcNow;
        desk.Clock = () => now;
        h.Window.Activate();
        h.Window.MouseMove(new Point(700, 300));
        desk.Step(0.01);
        Assert.True(desk.Scene.Alive);
        now += DeskView.Rest + TimeSpan.FromSeconds(1);
        desk.Step(0.01);
        Assert.False(desk.Scene.Alive);
        h.Window.MouseMove(new Point(720, 310));
        desk.Step(0.01);
        Assert.True(desk.Scene.Alive);
        desk.WantsCalm = () => true; // Windows' own "Animation effects" is off
        h.Window.WindowState = WindowState.Minimized;
        h.Window.WindowState = WindowState.Normal;
        h.Go("device:" + DeskHarness.Mac);
        Assert.True(desk.Scene.Calm);
        Assert.False(desk.Scene.Moving);
        Assert.False(desk.Scene.Alive);
    }

    // ---------------- the keyboard and the screen reader ----------------

    [AvaloniaFact]
    public async Task The_keyboard_gets_everywhere()
    {
        await using var h = await DeskHarness.StartAsync();
        void Key(PhysicalKey k, RawInputModifiers m = RawInputModifiers.None) { h.Window.KeyPressQwerty(k, m); h.Window.KeyReleaseQwerty(k, m); h.Settle(6); }
        string? On() => (h.Window.FocusManager?.GetFocusedElement() as Control)?.DataContext is DeskLabel l ? l.Device : null;

        h.Window.Focus();
        var seen = new HashSet<string>();
        for (var i = 0; i < 5; i++) { Key(PhysicalKey.ArrowRight); if (On() is { } d) seen.Add(d); }
        Assert.Equal(4, seen.Count); // every device can be reached with the arrows
        var at = On()!;
        Key(PhysicalKey.Enter);
        Assert.Equal("device:" + at, h.Main.Place);
        Key(PhysicalKey.Escape);
        Assert.True(h.Main.IsDesk);

        for (var i = 0; i < h.Main.Tabs.Count; i++)
        {
            Key(PhysicalKey.Digit1 + i, RawInputModifiers.Control);
            Assert.True(h.Main.Tabs[i].IsSelected, h.Main.Tabs[i].Key);
            if (h.Main.HasPage) Assert.NotNull(h.Window.FocusManager?.GetFocusedElement()); // the keyboard went along
        }
        var focus = h.Window.FocusManager?.GetFocusedElement();
        Key(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.True(h.Main.IsDesk, $"{h.Main.Place}, keyboard on {focus} {(focus as Control)?.Name}");
        Key(PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(h.Main.IsSettings);
        Assert.Equal("Search", (h.Window.FocusManager?.GetFocusedElement() as Control)?.Name);
        h.Window.KeyTextInput("clip");
        h.Settle(6);
        Assert.IsType<FoundViewModel>(h.Main.CurrentContent);
        Key(PhysicalKey.Escape);
        Assert.IsType<RowsViewModel>(h.Main.CurrentContent);
        Key(PhysicalKey.Escape);
        Assert.True(h.Main.IsDesk);
    }

    [AvaloniaFact]
    public async Task Everything_to_press_or_fill_in_has_a_name_for_the_screen_reader()
    {
        await using var h = await DeskHarness.StartAsync();
        var bad = new List<string>();
        var places = new[] { "desk", "device:self", "device:phone", "device:phone#settings", "device:" + DeskHarness.Mac, "device:" + DeskHarness.Mac + "#settings", "notifications", "apps", "files", "agent" }
            .Concat(Area.All.Select(a => a.Key)).Concat(SettingsCatalog.Details.Select(d => d.Key));
        foreach (var place in places)
        {
            h.Main.Navigate("desk");
            h.Main.Navigate(place);
            h.Settle(6);
            foreach (var x in h.Window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null && c is Button or TextBox or Slider or ComboBox && c.IsEffectivelyVisible && c.TemplatedParent is null))
            {
                var name = ControlAutomationPeer.CreatePeerForElement(x).GetName();
                if (string.IsNullOrWhiteSpace(name) && x is Button) name = string.Join(" ", x.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
                if (string.IsNullOrWhiteSpace(name) && x is TextBox t2) name = t2.PlaceholderText;
                if (string.IsNullOrWhiteSpace(name)) bad.Add($"{place}: {x.GetType().Name} {x.Name} {x.DataContext?.GetType().Name}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Distinct()));
    }
}
