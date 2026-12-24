using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using HIB.Core.Everyday;
using HIB.Core.Phone;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.FakePhone;

/// <summary>One clipboard without the phone, carrying on, what comes next, and looking after itself (docs/SPACE.md §26 to §29).
/// The tables are the same as the Mac's tools/tests/EverydayTests.swift.</summary>
public class EverydayTests
{
    // ---------------- §26 ----------------

    [Fact]
    public void Names_of_copied_files_lead_nowhere_and_nonsense_is_refused()
    {
        Assert.Equal(["passwd", "c.txt", "hidden", "File", "x.pdf", "X 2.pdf", "_CON.txt"], ClipOffer.Safe(["../../etc/passwd", "a/b\\c.txt", ".hidden", "", "x.pdf", "X.pdf", "CON:.txt "]));
        var o = ClipOffer.Of("i", 5, "PC", [("a.txt", 5), ("empty", 0)])!;
        static JsonElement J(object x) => JsonSerializer.SerializeToElement(x);
        var back = ClipOffer.Parse(J(o.ToWire()), "PC", 9)!;
        Assert.Equal((o.Id, o.Ts, o.Bytes, 2), (back.Id, back.Ts, back.Bytes, back.Files.Count));
        Assert.Equal(9, ClipOffer.Parse(J(new { id = "i", ts = 99, files = new[] { new { name = "a", size = 1 } } }), "PC", 9)!.Ts);
        Assert.Null(ClipOffer.Of("i", 0, "", [("a", 150_000_000), ("b", 150_000_000)]));
        Assert.Null(ClipOffer.Parse(J(new { id = "i", files = new[] { new { name = "a", size = -1 } } }), "PC", 9));
        Assert.Null(ClipOffer.Parse(J(new { id = "i", files = new object[] { new { name = "a", size = 1 }, "x" } }), "PC", 9));
    }

    [Fact]
    public void Formatted_text_is_written_the_way_Windows_keeps_it()
    {
        const string html = "<b>Grüße</b> من هنا";
        var bytes = ClipHtml.Write(html);
        Assert.Equal(html, ClipHtml.Read(bytes));
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        int N(string k) => int.Parse(text.AsSpan(text.IndexOf(k + ":", StringComparison.Ordinal) + k.Length + 1, 10));
        Assert.StartsWith("<html>", System.Text.Encoding.UTF8.GetString(bytes, N("StartHTML"), 6));
        Assert.EndsWith("</html>", System.Text.Encoding.UTF8.GetString(bytes, 0, N("EndHTML")));
        Assert.Null(ClipHtml.Read(System.Text.Encoding.ASCII.GetBytes("Version:0.9\r\nStartFragment:0000000900\r\nEndFragment:0000001000\r\n")));
        Assert.Null(ClipHtml.Read(null));
    }

    sealed class Pair : IAsyncDisposable
    {
        public readonly TestHost A = new(name: "Desk", space: RoamTests.FastSpace()), B = new(name: "Laptop", space: RoamTests.FastSpace());
        public double Idle = 1000;

        public static async Task<Pair> New(Action<Pair>? before = null)
        {
            var p = new Pair();
            p.A.Clipboard.CountChanges = p.B.Clipboard.CountChanges = true;
            p.B.Core.ClipPeers.Idle = () => p.Idle;
            await Task.Delay(500); // both have seen what was there before
            before?.Invoke(p);
            foreach (var h in new[] { p.A, p.B }) h.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
            p.A.Core.SpaceEngine.RememberPeer("Laptop", "Laptop", "windows", ["127.0.0.1"], p.B.Core.Link.Port);
            p.B.Core.SpaceEngine.RememberPeer("Desk", "Desk", "windows", ["127.0.0.1"], p.A.Core.Link.Port);
            Assert.True(await Eventually.TrueAsync(() => p.A.Core.SpaceEngine.Network.Get("Laptop")?.Hello is { Clip: 1 } && p.B.Core.SpaceEngine.Network.Get("Desk")?.Hello is { Clip: 1 }, TimeSpan.FromSeconds(15)));
            return p;
        }
        public async ValueTask DisposeAsync() { await A.DisposeAsync(); await B.DisposeAsync(); }
    }

    [Fact]
    public async Task Copied_on_one_computer_pasted_on_the_other_without_a_phone()
    {
        await using var p = await Pair.New();
        p.A.Clipboard.Copy("from the desk");
        Assert.True(await Eventually.TrueAsync(() => p.B.Clipboard.Text == "from the desk"));
        p.B.Clipboard.Copy("and back");
        Assert.True(await Eventually.TrueAsync(() => p.A.Clipboard.Text == "and back"));
        await Task.Delay(700);
        Assert.Equal((1, 1), (p.A.Clipboard.Sets, p.B.Clipboard.Sets)); // no echo
        p.A.Clipboard.Copy("rich");
        p.A.Clipboard.Html = "<b>rich</b>";
        Assert.True(await Eventually.TrueAsync(() => p.B.Clipboard.Html == "<b>rich</b>" && p.B.Clipboard.Text == "rich"));
        p.A.Clipboard.Copy("a made-up secret");
        p.A.Clipboard.Secret = true;
        Assert.True(await Eventually.TrueAsync(() => p.B.Clipboard is { Text: "a made-up secret", Secret: true }));
        Assert.DoesNotContain(p.B.Core.LogLines.Concat(p.A.Core.LogLines), l => l.Contains("made-up"));
    }

    [Fact]
    public async Task What_was_copied_before_they_met_comes_when_they_do_but_no_secret()
    {
        await using (var p = await Pair.New(p => p.A.Clipboard.Copy("copied alone")))
            Assert.True(await Eventually.TrueAsync(() => p.B.Clipboard.Text == "copied alone"));
        await using var q = await Pair.New(p => { p.A.Clipboard.Copy("a made-up secret"); p.A.Clipboard.Secret = true; });
        await Task.Delay(1200);
        Assert.Null(q.B.Clipboard.Text);
    }

    [Fact]
    public async Task Copied_files_come_when_somebody_touches_the_other_computer()
    {
        await using var p = await Pair.New();
        var dir = Directory.CreateDirectory(Path.Combine(p.A.Root, "mine")).FullName;
        var (big, small) = (Path.Combine(dir, "Plan.pdf"), Path.Combine(dir, "note.txt"));
        var bytes = new byte[ClipOffer.Piece * 3 + 17];
        new Random(4).NextBytes(bytes);
        await File.WriteAllBytesAsync(big, bytes, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(small, "", TestContext.Current.CancellationToken);
        p.A.Clipboard.CopyFiles(big, small);
        Assert.True(await Eventually.TrueAsync(() => p.A.Core.LogLines.Any(l => l.Contains("offered 2 files"))));
        await Task.Delay(1500);
        Assert.Null(p.B.Clipboard.Files); // nobody is there
        p.Idle = 0;
        Assert.True(await Eventually.TrueAsync(() => p.B.Clipboard.Files is { Count: 2 }, TimeSpan.FromSeconds(10)));
        Assert.Equal(["Plan.pdf", "note.txt"], p.B.Clipboard.Files!.Select(f => Path.GetFileName(f)!));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(p.B.Clipboard.Files![0], TestContext.Current.CancellationToken));
        await Task.Delay(700);
        Assert.Equal(0, p.A.Clipboard.Sets); // they don't come back
        Assert.DoesNotContain(p.B.Core.LogLines, l => l.Contains("Plan"));
    }

    [Fact]
    public async Task Files_wait_no_longer_than_the_next_copy()
    {
        await using var p = await Pair.New();
        var f = Path.Combine(p.A.Root, "a.txt");
        await File.WriteAllTextAsync(f, "a", TestContext.Current.CancellationToken);
        p.A.Clipboard.CopyFiles(f);
        Assert.True(await Eventually.TrueAsync(() => p.A.Core.LogLines.Any(l => l.Contains("offered 1 files"))));
        await Task.Delay(600);
        p.B.Clipboard.Copy("newer here");
        await Task.Delay(600);
        p.Idle = 0;
        await Task.Delay(1500);
        Assert.Equal(("newer here", null), (p.B.Clipboard.Text, p.B.Clipboard.Files));
    }

    // ---------------- §27 ----------------

    [Fact]
    public void Only_the_site_is_named_and_private_stays_private()
    {
        static string? Site(string? u, string t = "") => HandoffRules.Site(u is null ? null : new Uri(u), t);
        Assert.Equal("youtube.com", Site("https://www.youtube.com/watch?v=1"));
        foreach (var u in new[] { "http://localhost:3000/", "http://a.local/", "file:///a", "https://me:pw@x.com/", "about:blank", "chrome://settings" }) Assert.Null(Site(u));
        foreach (var t in new[] { "News - Google Chrome (Incognito)", "News - [InPrivate] - Microsoft Edge", "News — Mozilla Firefox Private Browsing" }) Assert.Null(Site("https://a.com", t));
        Assert.Null(HandoffRules.Opens("javascript:alert(1)"));
        Assert.Null(HandoffRules.Opens("file:///etc"));
        Assert.Equal("/x", HandoffRules.Opens("https://a.com/x")!.AbsolutePath);
        Assert.Equal("https://github.com/a/b", HandoffRules.Address("github.com/a/b")!.AbsoluteUri);
        Assert.Null(HandoffRules.Address("how to cook rice"));
        Assert.Null(HandoffRules.Address(""));
    }

    [Fact]
    public void It_is_offered_once_and_goes_quiet_when_nobody_wants_it()
    {
        var m = new HandoffManners();
        Assert.Equal((true, null, false), (m.Offer("a", 1000), m.Offer("a", 9000), m.Offer("b", 1100)));
        for (var i = 0; i < 3; i++) m.Answered(false);
        Assert.False(m.Offer("c", 99_000));
        m.Answered(true);
        Assert.True(m.Offer("d", 199_000));
    }

    [Fact]
    public async Task Come_to_the_other_computer_and_the_page_opens_there_after_a_yes()
    {
        await using var p = await Pair.New();
        const string page = "https://www.example.org/a/long?secret=1";
        string? opened = null;
        HandoffOffer? offer = null;
        p.A.Core.Handoff.Front = () => Task.FromResult<(Uri, string, string)?>((new Uri(page), "Example", "Edge"));
        p.B.Core.Handoff.Open = u => opened = u;
        p.B.Core.Handoff.Settles = TimeSpan.Zero;
        p.B.Core.Handoff.Offered += (o, _) => offer = o;
        await p.A.Core.SpaceEngine.Network.Get("Laptop")!.SendAsync("peerActivity", new { inUse = false, idleSeconds = 60 }, TestContext.Current.CancellationToken);
        Assert.True(await Eventually.TrueAsync(() => p.B.Core.SpaceEngine.LastUsed(900) == "Desk"));
        p.B.Core.Handoff.InUse(true);
        await Task.Delay(300);
        Assert.Null(offer); // it was used a moment ago: nobody came
        await p.B.Core.Handoff.AskAsync();
        Assert.True(await Eventually.TrueAsync(() => offer is not null));
        Assert.Equal(("example.org", "Desk", false), (offer!.What, offer.From, offer.IsFile));
        Assert.Null(opened);
        await p.B.Core.Handoff.TakeAsync(offer);
        Assert.True(await Eventually.TrueAsync(() => opened == page));
        Assert.DoesNotContain(p.A.Core.LogLines.Concat(p.B.Core.LogLines), l => l.Contains("example.org"));
        // Switched off, a computer says nothing about what is on it.
        p.A.Core.Handoff.On = false;
        offer = null;
        p.A.Core.Handoff.Front = () => Task.FromResult<(Uri, string, string)?>((new Uri("https://b.com/"), "", "Edge"));
        await p.B.Core.Handoff.AskAsync();
        await Task.Delay(500);
        Assert.Null(offer);
    }

    // ---------------- §28 ----------------

    static SuggestMoment At(int d, int m, params string[] e) => new(d, m, d % 7 is not (5 or 6), e);

    [Fact]
    public void What_you_usually_do_is_offered_at_its_time_and_says_why()
    {
        var b = new SuggestBook();
        for (var d = 0; d < 3; d++) b.Used("monitor|PC", At(d, 540 + d * 10));
        var s = Assert.Single(b.Now(At(3, 545)));
        Assert.Equal("monitor|PC", s.What);
        Assert.Matches("^Most workdays around 9:[03]0$", s.Why);
        Assert.Empty(b.Now(At(3, 700)));
        Assert.Empty(b.Now(At(5, 545)));
        Assert.Empty(b.Now(At(3, 545), _ => false));
        b.Used("monitor|PC", At(3, 541));
        Assert.Empty(b.Now(At(3, 560)));
        foreach (var d in new[] { 7, 8, 9, 10, 11, 14 }) b.Here(At(d, 600));
        Assert.Empty(b.Now(At(15, 545)));
        var c = new SuggestBook();
        for (var d = 0; d < 4; d++) { c.Here(At(d, 300 + d * 200, "arrived")); c.Used("sound|self|on", At(d, 300 + d * 200, "arrived")); }
        Assert.Equal("Usually when you come here", c.Now(At(4, 1300, "arrived"))[0].Why);
        Assert.Empty(c.Now(At(4, 1300)));
        c.Refuse("sound|self|on");
        Assert.Empty(c.Now(At(4, 1300, "arrived")));
        Assert.Equal((false, false, true, false), (c.Take("sound|self|on"), c.Take("sound|self|on"), c.Take("sound|self|on"), c.Take("sound|self|on")));
        c.ByItself("sound|self|on", true);
        c.Undo("sound|self|on");
        Assert.Single(c.Alone);
        c.Undo("sound|self|on");
        Assert.Empty(c.Alone);
        Assert.True(SuggestBook.MayRunAlone("monitor|PC") && !SuggestBook.MayRunAlone("ring|phone") && !SuggestBook.MayRunAlone("clip|phone"));
        var n = new SuggestBook();
        for (var d = 0; d < 3; d++) n.Used("x|y", At(d, d == 0 ? 1435 : 5));
        Assert.Single(n.Now(At(3, 2)));
        for (var d = 100; d < 104; d++) n.Used("x|y", At(d, 5));
        Assert.Equal(4, n.Uses.Count);
        var kept = JsonSerializer.Deserialize<SuggestBook>(JsonSerializer.Serialize(c))!;
        Assert.Equal((c.Uses.Count, 2, 4), (kept.Uses.Count, kept.No["sound|self|on"], kept.Seen["arrived"].Count));
    }

    // ---------------- §29 ----------------

    [Fact]
    public async Task It_tidies_only_its_own_old_files_and_only_while_nobody_is_there()
    {
        await using var h = new TestHost();
        var now = DateTime.UtcNow;
        Assert.False(Care.Due(10, TimeSpan.FromHours(1), default, now));
        Assert.False(Care.Due(null, TimeSpan.FromHours(1), default, now));
        Assert.False(Care.Due(400, TimeSpan.FromMinutes(5), default, now));
        Assert.False(Care.Due(400, TimeSpan.FromHours(1), now - TimeSpan.FromHours(5), now));
        Assert.True(Care.Due(400, TimeSpan.FromHours(1), now - TimeSpan.FromHours(7), now) && Care.Due(400, TimeSpan.FromHours(1), now + TimeSpan.FromDays(9), now));
        var care = h.Core.Care;
        string Put(string dir, string name, double days) { Directory.CreateDirectory(dir); var f = Path.Combine(dir, name); File.WriteAllText(f, "x"); File.SetLastWriteTimeUtc(f, now - TimeSpan.FromDays(days)); return f; }
        var old = Put(Path.Combine(h.Core.ClipPeers.Folder, "abc"), "a.txt", 2);
        var fresh = Put(Path.Combine(h.Core.ClipPeers.Folder, "def"), "b.txt", 0.2);
        var mine = Put(h.Downloads, "Letter.docx", 90);
        long? full = null;
        care.NearlyFull += gb => full = gb;
        care.Free = () => 3_000_000_000;
        care.Do(now);
        Assert.Equal((false, true, true), (File.Exists(old), File.Exists(fresh), File.Exists(mine)));
        Assert.Contains("Cleared 1 old file of its own", care.Last);
        Assert.Equal(3, full);
        full = null;
        care.Do(now);
        Assert.Null(full); // once a week is enough
        Assert.Contains("Everything was fine", care.Last);
    }

    // ---------------- how it looks ----------------

    [AvaloniaFact]
    public async Task The_desk_shows_what_comes_next_and_the_line_at_the_bottom_asks()
    {
        await using var host = new TestHost(name: "Office PC");
        var window = new MainWindow { Width = 1180, Height = 780 };
        var controller = new AppController(host.Core, null) { WindowOverride = window, Playing = () => false };
        controller.Screens.Override = () => [FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, 1180, 780), 1, true)];
        host.Core.Settings.LastPhoneName = "Phone";
        var main = new MainViewModel(controller);
        window.DataContext = main;
        window.Show();
        void Shot(Window w, string name) { if (Environment.GetEnvironmentVariable("HIB_SCREENSHOT_DIR") is { Length: > 0 } dir) w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png")); }
        try
        {
            var (ran, refused) = (0, 0);
            controller.Next.Pretend([new("h", "Continue from MacBook Pro", "github.com", Icons.Globe, true, () => ran++, null), new("m", "Show Work PC on the monitor", "Most workdays around 9:00", Icons.Monitor, false, () => ran++, () => refused++)]);
            await RoamUiTests.PumpUntil(() => main.HasNext, 2000);
            main.Navigate("desk");
            await RoamUiTests.PumpUntil(() => false, 400);
            Shot(window, "next-desk");
            main.Next[0].Press.Execute(null);
            main.Next[1].Refuse.Execute(null);
            Assert.Equal((1, 1), (ran, refused));
            var pill = controller.Next.Pill;
            var (yes, no) = (0, 0);
            pill.Ask("Continue from MacBook Pro: github.com", Icons.Globe, "Continue", 30, () => yes++, () => no++);
            await RoamUiTests.PumpUntil(() => false, 900);
            Shot(pill.Window!, "pill-ask");
            pill.Window!.Main!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal((1, 0), (yes, no));
            Assert.Null(pill.Window);
            pill.Ask("Again?", Icons.Globe, "Yes", 0.2, () => yes++, () => no++);
            await RoamUiTests.PumpUntil(() => no == 1, 2000);
            Assert.Equal((1, 1), (yes, no)); // nobody answered
            pill.Working("Bringing Holiday.mov from Work PC");
            pill.Part(0.62);
            await RoamUiTests.PumpUntil(() => false, 900);
            Shot(pill.Window!, "pill-bringing");
            pill.Ask("Not now", Icons.Globe, "Yes", 5, () => yes++, () => no++);
            Assert.True(pill.Window!.Busy); // what is on its way stays
            pill.End();
            Assert.Null(pill.Window);
        }
        finally { controller.Next.Dispose(); controller.Assistant.Dispose(); window.AllowClose = true; window.Close(); }
    }
}
