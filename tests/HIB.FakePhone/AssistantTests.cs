using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Assistant;
using HIB.Core.Remote;
using HIB.Core.Roam;
using HIB.Core.Space;

namespace HIB.FakePhone;

/// <summary>A computer's screen, apps and windows for the assistant, without any of them.</summary>
sealed class FakeAssistantPlatform : IAssistantPlatform
{
    public static readonly AssistantDisplay Main = new("1", new PixelBox(0, 0, 2560, 1440), true);
    public static readonly AssistantDisplay Left = new("2", new PixelBox(-1920, 200, 1920, 1080), false);

    public bool IsAvailable { get; set; } = true;
    public volatile bool Locked;
    public bool? Password = false;
    /// <summary>After this many pieces of text the focus is in a password field.</summary>
    public Func<bool?>? PasswordNow;
    public bool Reachable = true;
    public List<AssistantDisplay> Screens = [Main, Left];
    public List<AssistantWindow> Open = [Window(1, "Inbox – Mail", "Mail", new PixelBox(100, 100, 800, 600), true)];
    public List<InstalledApp> Apps = [new("Mail", "mail.id", @"C:\Mail\mail.exe"), new("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"), new("Word", "word.id")];
    public List<ScreenElement> Elements = [new(50000, "Send", new PixelBox(200, 200, 100, 40))];
    public readonly ConcurrentQueue<string> Did = new();
    public Action? Hands;
    public bool Disposed;

    public static AssistantWindow Window(nint h, string title, string process, PixelBox box, bool front = false)
        => new(h, title, null, null, process, box, front);

    public bool IsLocked() => Locked;
    public IReadOnlyList<AssistantDisplay> Displays() => Screens;
    public IReadOnlyList<AssistantWindow> Windows() { lock (Open) return Open.ToList(); }
    public IReadOnlyList<InstalledApp> Installed() => Apps;
    public byte[]? Capture(AssistantDisplay display, int w, int h) { Did.Enqueue($"capture {display.Id} {w}x{h}"); return [0xFF, 0xD8, 1, 2, 3]; }
    public Task<IReadOnlyList<ScreenElement>> ElementsAsync(AssistantWindow window, TimeSpan limit) => Task.FromResult<IReadOnlyList<ScreenElement>>(Elements);
    public Task<bool?> PasswordFocusedAsync(TimeSpan limit) => Task.FromResult(PasswordNow is { } f ? f() : Password);
    public bool CanReach((int X, int Y)? point) => Reachable;

    void Front(string name)
    {
        lock (Open)
        {
            Open = Open.Select(w => w with { Front = false }).Where(w => w.ProcessName != name).ToList();
            Open.Insert(0, Window(9, name + " window", name, new PixelBox(-1800, 300, 900, 700), true));
        }
    }

    public Func<(int X, int Y)?, AssistantWindow?> At = _ => Window(1, "Inbox – Mail", "Mail", new PixelBox(100, 100, 800, 600), true);
    public Func<(int X, int Y)?, (string, bool, string)> Under = _ => ("", false, "");
    public Func<(int X, int Y)?, bool> Own = _ => false;
    public bool IsOwn((int X, int Y)? point) => Own(point);
    public AssistantWindow? WindowAt((int X, int Y)? point) => At(point);
    public Task<(string Label, bool Search, string Role)> UnderAsync((int X, int Y)? point, TimeSpan limit) => Task.FromResult(Under(point));

    public bool Launch(InstalledApp app) { Did.Enqueue("launch " + app.LaunchId); Front(app.Name); return true; }
    public bool Activate(AssistantWindow window) { Did.Enqueue("activate " + window.Title); Front(window.ProcessName!); return true; }
    public bool OpenPage(string url) { Did.Enqueue("page " + url); return true; }

    sealed class Watch(FakeAssistantPlatform p) : IDisposable { public void Dispose() => p.Hands = null; }
    public IDisposable WatchHands(Action moved) { Hands = moved; return new Watch(this); }
    public void Dispose() => Disposed = true;
}

/// <summary>What needs no computer at all: keys, pixels, one run at a time, apps, pages and the lines about the screen (§20).</summary>
public class AssistantLogicTests
{
    [Theory]
    [InlineData("ctrl+f", "E0", 0x09)]
    [InlineData("cmd+F", "E0", 0x09)] // cmd arriving on Windows means ctrl
    [InlineData("Ctrl + Shift + T", "E0 E1", 0x17)]
    [InlineData("ctrl+cmd+c", "E0", 0x06)]
    [InlineData("alt+tab", "E2", 0x2B)]
    [InlineData("win+e", "E3", 0x08)]
    [InlineData("win", "", 0xE3)]
    [InlineData("enter", "", 0x28)]
    [InlineData("return", "", 0x28)]
    [InlineData("pageDown", "", 0x4E)]
    [InlineData("f12", "", 0x45)]
    [InlineData("0", "", 0x27)]
    [InlineData("ctrl++", "E0", 0x2E)]
    public void Key_names_become_usages(string said, string hold, int key)
    {
        var k = AssistantKeys.Parse(said);
        Assert.NotNull(k);
        Assert.Equal(hold, string.Join(" ", k.Value.Hold.Select(h => h.ToString("X2"))));
        Assert.Equal(key, k.Value.Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ctrl+")]
    [InlineData("f13")]
    [InlineData("a+b")]
    [InlineData("ctrl+nope")]
    [InlineData("calc.exe")]
    public void What_isnt_a_key_is_refused(string? said) => Assert.Null(AssistantKeys.Parse(said));

    [Theory]
    [InlineData("a", true)]
    [InlineData("shift+a", true)]
    [InlineData("space", true)]
    [InlineData("ctrl+v", false)]
    [InlineData("enter", false)]
    [InlineData("tab", false)]
    public void Only_keys_that_write_something_count_as_typing(string said, bool types)
    {
        var k = AssistantKeys.Parse(said)!.Value;
        Assert.Equal(types, AssistantKeys.Types(k.Hold, k.Key));
    }

    [Fact]
    public void Picture_pixels_map_to_the_right_desktop_pixel_on_scaled_and_second_screens()
    {
        var main = new AssistantPicture(FakeAssistantPlatform.Main, 1280, 720);
        Assert.Equal((0, 0), main.ToDesktop(0, 0));
        Assert.Equal((1280, 720), main.ToDesktop(640, 360));
        Assert.Equal((2559, 1439), main.ToDesktop(1280, 720));
        Assert.Equal((2559, 0), main.ToDesktop(99999, -5)); // never outside the display it shows
        var left = new AssistantPicture(FakeAssistantPlatform.Left, 1280, 720);
        Assert.Equal((-1920, 200), left.ToDesktop(0, 0));
        Assert.Equal((-960, 740), left.ToDesktop(640, 360));
        Assert.Equal((-1, 1279), left.ToDesktop(1280, 720));
        Assert.Equal((640, 360), left.ToPicture(-960, 740));
        Assert.Null(left.ToPicture(10, 740));
        Assert.Null(main.ToDesktop(double.NaN, 1));
    }

    [Fact]
    public void The_display_with_the_front_window_is_shown_and_never_enlarged()
    {
        AssistantDisplay[] all = [FakeAssistantPlatform.Main, FakeAssistantPlatform.Left];
        Assert.Equal("2", AssistantDisplays.Pick(new PixelBox(-1000, 300, 1200, 600), all)!.Id);
        Assert.Equal("1", AssistantDisplays.Pick(null, all)!.Id);
        Assert.Equal("1", AssistantDisplays.Pick(new PixelBox(-32000, -32000, 160, 28), all)!.Id); // minimized
        Assert.Null(AssistantDisplays.Pick(null, []));
        Assert.Equal((1280, 720), AssistantDisplays.PictureSize(new PixelBox(0, 0, 2560, 1440), null));
        Assert.Equal((1920, 1080), AssistantDisplays.PictureSize(new PixelBox(0, 0, 3840, 2160), 9999));
        Assert.Equal((1024, 768), AssistantDisplays.PictureSize(new PixelBox(0, 0, 1024, 768), 1280));
    }

    [Fact]
    public void One_run_at_a_time_and_a_stopped_one_stays_stopped()
    {
        var t = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        var g = new AssistantRunGate(TimeSpan.FromSeconds(90));
        Assert.Equal("failed", g.Use("mac", "1", t));
        Assert.Null(g.Begin("mac", "1", t));
        Assert.Null(g.Begin("mac", "1", t)); // again is fine
        Assert.Equal("busy", g.Begin("", "2", t.AddSeconds(89)));
        Assert.Equal("busy", g.Use("other", "1", t)); // the same id from another computer isn't the same run
        Assert.Null(g.Use("mac", "1", t.AddSeconds(80)));
        Assert.False(g.Expire(t.AddSeconds(169)));
        Assert.True(g.Expire(t.AddSeconds(170)));
        Assert.Null(g.Begin("", "2", t.AddSeconds(171)));
        Assert.False(g.End("mac", "2"));
        Assert.True(g.Stop());
        Assert.Equal("stopped", g.Use("", "2", t.AddSeconds(172)));
        Assert.Equal("stopped", g.Begin("", "2", t.AddSeconds(172)));
        Assert.Null(g.Begin("", "3", t.AddSeconds(172)));
    }

    [Fact]
    public void Apps_are_installed_and_running_ones_together()
    {
        InstalledApp[] installed = [new("Word", "word.id", @"C:\o\winword.exe"), new("Word (Safe Mode)", "word.safe", @"C:\o\winword.exe"),
            new("WhatsApp Business", "wab!App"), new("WhatsApp", "wa!App"), new("Zoom", "zoom.id")];
        AssistantWindow[] windows = [
            new(1, "Letter.docx - Word", @"c:\O\WINWORD.EXE", null, "WINWORD", default, false),
            new(2, "Ali", null, "wa!App", "ApplicationFrameHost", default, true),
            new(3, "A tool", @"C:\tool.exe", null, "My Tool", default, false)];
        var all = AssistantApps.Merge(installed, windows);
        Assert.Equal(["My Tool", "WhatsApp", "Word", "WhatsApp Business", "Word (Safe Mode)", "Zoom"], all.Select(a => a.Name));
        Assert.Equal([true, true, true, false, false, false], all.Select(a => a.Running));
        Assert.Equal("WhatsApp", all.Single(a => a.Front).Name);
        Assert.Equal(["Ali"], AssistantApps.Titles(all[1]));

        Assert.Equal("WhatsApp", AssistantApps.Match("whatsapp", all)!.Name);
        Assert.Equal("WhatsApp Business", AssistantApps.Match("WhatsApp Business", all)!.Name);
        Assert.Equal("Zoom", AssistantApps.Match("zoo", all)!.Name);
        Assert.Null(AssistantApps.Match(@"C:\Windows\System32\cmd.exe", all));
        Assert.Null(AssistantApps.Match("", all));
        Assert.Equal(["Word"], AssistantApps.Find(all, "letter").Select(a => a.Name)); // by a window's title too
        Assert.Equal(80, AssistantApps.Find(AssistantApps.Merge([.. Enumerable.Range(0, 200).Select(i => new InstalledApp("App " + i, "id" + i))], []), "").Count);
    }

    [Theory]
    [InlineData("Uninstall Zoom", "x", null, false)]
    [InlineData("Zoom help", "https://zoom.us", null, false)]
    [InlineData("Read me", "id", @"C:\readme.txt", false)]
    [InlineData("Setup script", "id", @"C:\run.bat", false)]
    [InlineData("Zoom", "id", @"C:\zoom.exe", true)]
    [InlineData("WhatsApp", "wa!App", null, true)]
    public void Only_apps_are_offered(string name, string id, string? target, bool ok) => Assert.Equal(ok, AssistantApps.IsOpenable(name, id, target));

    [Theory]
    [InlineData("https://example.com/a?b=c", "https://example.com/a?b=c")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("file:///C:/Windows/System32/cmd.exe", null)]
    [InlineData(@"C:\Windows\System32\cmd.exe", null)]
    [InlineData(@"\\server\share", null)]
    [InlineData("ms-settings:privacy", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("https://user:pw@example.com", null)]
    [InlineData("https://example.com /calc", null)]
    [InlineData("notepad", null)]
    [InlineData("", null)]
    public void Only_web_pages_are_opened(string said, string? page) => Assert.Equal(page, AssistantPages.Parse(said));

    [Fact]
    public void Elements_are_one_line_each_with_what_can_be_pressed_first()
    {
        var picture = new AssistantPicture(FakeAssistantPlatform.Main, 1280, 720);
        var lines = AssistantElements.Lines([
            new(50020, "Hello", new PixelBox(0, 0, 200, 40)),
            new(50000, "Say \"hi\"", new PixelBox(200, 200, 100, 40)),
            new(50000, "Off", new PixelBox(400, 200, 100, 40), false),
            new(50004, "", new PixelBox(0, 1000, 400, 40)),
            new(50000, "", new PixelBox(0, 0, 40, 40)),          // no name
            new(50000, "Elsewhere", new PixelBox(-500, 0, 40, 40)), // another display
            new(50033, "Pane", new PixelBox(0, 0, 400, 400))], picture);
        Assert.Equal(["button \"Say 'hi'\" 125,110", "button \"Off\" 225,110 (off)", "field \"\" 100,510", "text \"Hello\" 50,10"], lines);
        Assert.Equal(150, AssistantElements.Lines(Enumerable.Range(0, 400).Select(i => new ScreenElement(50000, "b" + i, new PixelBox(i, i, 10, 10))), picture)!.Count);
        Assert.Null(AssistantElements.Lines([], picture));
    }

    [Fact]
    public void Text_goes_in_pieces_that_end_where_the_focus_may_move_and_never_split_an_emoji()
    {
        var text = new string('a', 39) + "😀" + "b\r\nمرحبا\tz";
        var pieces = AssistantText.Pieces(text).ToList();
        Assert.Equal(text.Replace("\r\n", "\n"), string.Concat(pieces));
        Assert.Equal(new string('a', 39) + "😀", pieces[0]);
        Assert.Equal(["b\n", "مرحبا\t", "z"], pieces.Skip(1));
        Assert.True(AssistantText.MovesFocus("b\n"));
        Assert.False(AssistantText.MovesFocus("z"));
    }

    [Fact]
    public void The_log_never_repeats_what_a_sender_made_up()
    {
        Assert.Equal("type", AssistantOps.ForLog("type"));
        Assert.Equal("?", AssistantOps.ForLog("my secret"));
    }
}

/// <summary>The one door to this computer: every op, real hands first, Stop, locked and password fields (§20.1–§20.2).</summary>
public class AssistantHostTests
{
    sealed class Desk : IDisposable
    {
        public readonly FakeAssistantPlatform Platform = new();
        public readonly FakeDesktopControl Control = new();
        public readonly List<string> Log = new();
        public bool Allowed = true;
        public readonly AssistantHost Host;

        public Desk(Action<AssistantOptions>? options = null)
        {
            var o = Fast(Platform);
            options?.Invoke(o);
            Host = new AssistantHost(o, () => Control, () => Allowed);
            Host.Log += l => { lock (Log) Log.Add(l); };
        }

        public Task<JsonObject> Do(string op, object? fields = null, string run = "r1", string owner = "")
            => Host.DoAsync(owner, run, op, JsonSerializer.SerializeToElement(fields ?? new { }));

        public void Dispose() => Host.Dispose();
    }

    internal static AssistantOptions Fast(FakeAssistantPlatform platform) => new()
    {
        Platform = () => platform,
        Files = () => null, // never the real files of the PC that runs the tests
        Pause = _ => Task.CompletedTask,
        HandsStill = TimeSpan.FromMilliseconds(300),
        HandsWait = TimeSpan.FromSeconds(5),
        OpenSettle = TimeSpan.FromMilliseconds(10),
        OpenWait = TimeSpan.FromMilliseconds(500),
        ReplyTimeout = TimeSpan.FromSeconds(10),
        OwnerAway = TimeSpan.FromMilliseconds(500),
    };

    static bool Ok(JsonObject r) => r["ok"]!.GetValue<bool>();
    static string? Error(JsonObject r) => r["error"]?.GetValue<string>();

    [Fact]
    public async Task Nothing_is_pressed_typed_or_dragged_where_H_I_B_shows_its_own_permissions()
    {
        using var d = new Desk();
        await d.Do("begin");
        await d.Do("look");
        var shows = true;
        d.Host.ShowsPermissions = () => shows;
        d.Platform.Own = p => p is null || p.Value.X < 1000;
        async Task Refused(string op, object fields)
        {
            var r = await d.Do(op, fields);
            Assert.Equal(("failed", AssistantHost.OwnPermissions), (Error(r), r["text"]!.GetValue<string>()));
        }
        await Refused("click", new { x = 10, y = 10 });
        await Refused("click", new { x = 10, y = 10, button = "right" });
        await Refused("drag", new { x1 = 10, y1 = 10, x2 = 900, y2 = 10 });
        await Refused("drag", new { x1 = 900, y1 = 10, x2 = 10, y2 = 10 });
        await Refused("type", new { text = "x" });
        await Refused("press", new { keys = "space" });
        Assert.Empty(d.Control.Log);
        Assert.True(Ok(await d.Do("click", new { x = 900, y = 10 }))); // another app beside it
        shows = false;
        Assert.True(Ok(await d.Do("click", new { x = 10, y = 10 }))); // H.I.B's other pages

        // One text that searches for the switch and goes on to it with Tab and Space: it stops where the switch comes up.
        var before = d.Control.Log.Count;
        d.Host.ShowsPermissions = () => d.Control.Log.Count > before;
        await Refused("type", new { text = "without asking\t " });
        Assert.Equal(["text without asking\t"], d.Control.Log.Skip(before));
        before = d.Control.Log.Count + 1; // after the pointer is there
        await Refused("click", new { x = 10, y = 10, count = 2 }); // the first click led there
        Assert.Equal(1, d.Control.Log.Skip(before).Count(l => l.EndsWith("down")));
    }

    [Fact]
    public async Task What_a_press_would_land_on_is_said_just_before_it()
    {
        using var d = new Desk();
        Assert.Equal("failed", Error(await d.Do("what"))); // nothing began
        await d.Do("begin");
        Assert.Equal(AssistantHost.LookFirst, (await d.Do("what", new { x = 1, y = 1 }))["text"]!.GetValue<string>());
        await d.Do("look", new { maxW = 1280 });
        (int, int)? asked = null;
        d.Platform.Under = p => { asked = p; return p is null ? ("", true, "field") : ("Send", false, "button"); };
        d.Platform.At = p => p is null ? null : FakeAssistantPlatform.Window(7, "Ali", "WhatsApp", new PixelBox(0, 0, 10, 10));
        var press = await d.Do("what", new { x = 640, y = 360 });
        Assert.Equal((1280, 720), asked); // desktop pixels
        Assert.Equal(("WhatsApp", "Ali", "Send"), (press["front"]!.GetValue<string>(), press["title"]!.GetValue<string>(), press["label"]!.GetValue<string>()));
        Assert.Null(press["search"]);
        Assert.Equal("button", press["role"]!.GetValue<string>());
        d.Platform.At = p => p!.Value.X < 1000 ? null : FakeAssistantPlatform.Window(7, "Ali", "WhatsApp", new PixelBox(0, 0, 10, 10));
        var drag = await d.Do("what", new { x = 10, y = 10, x2 = 640, y2 = 360 });
        Assert.Equal(("", "WhatsApp", "Ali", "Send"), (drag["front"]!.GetValue<string>(), drag["to"]!.GetValue<string>(), drag["toTitle"]!.GetValue<string>(), drag["toLabel"]!.GetValue<string>()));
        d.Platform.At = _ => null;
        var key = await d.Do("what");
        Assert.Equal(("", "", true), (key["front"]!.GetValue<string>(), key["title"]!.GetValue<string>(), key["search"]!.GetValue<bool>()));
        Assert.Empty(d.Control.Log);
        Assert.DoesNotContain("WhatsApp", string.Join("\n", d.Log));
    }

    [Fact]
    public void The_words_on_a_button_belong_to_the_button()
    {
        const int text = 50020, image = 50006, button = 50000, item = 50007;
        static (string, string) Up(params (int Type, string Name)[] way)
        {
            var c = new AssistantElements.Climb();
            foreach (var (type, name) in way) if (c.Meets(type, name)) break;
            return (c.Label, c.Role);
        }
        Assert.Equal(("Complete purchase", "button"), Up((text, "purchase"), (button, "Complete purchase"), (item, "x")));
        Assert.Equal(("Buy now", "button"), Up((text, "Buy now"), (button, "")));
        Assert.Equal(("Send", "button"), Up((image, ""), (button, "Send")));
        Assert.Equal(("Sam  Did you pay?", "item"), Up((text, "Did you pay?"), (item, "Sam  Did you pay?")));
        Assert.Equal(("Total", "text"), Up((text, "Total")));
        Assert.Equal(("", ""), Up((image, "")));
    }

    [Theory]
    [InlineData("Address and search bar", "", true)]
    [InlineData("", "urlbar-input", true)]
    [InlineData("بحث", null, true)]
    [InlineData("Email address", "", false)]
    [InlineData("Type a message", "", false)]
    public void A_field_that_looks_something_up(string? name, string? id, bool search) => Assert.Equal(search, AssistantElements.LooksUp(name, id));

    [Fact]
    public async Task Begin_says_what_is_open_and_look_shows_the_front_windows_display()
    {
        using var d = new Desk();
        Assert.Equal("failed", Error(await d.Do("look"))); // nothing began
        var begin = await d.Do("begin", new { from = "MacBook", task = "check mail" });
        Assert.True(Ok(begin));
        Assert.Equal("Mail", begin["front"]!.GetValue<string>());
        var apps = begin["apps"]!.AsArray();
        Assert.Equal(["Mail", "WhatsApp", "Word"], apps.Select(a => a!["name"]!.GetValue<string>()));
        Assert.Equal(["front", "name", "running", "windows"], apps[0]!.AsObject().Select(p => p.Key).Order());
        Assert.Equal("Inbox – Mail", apps[0]!["windows"]![0]!.GetValue<string>());
        Assert.True(d.Host.IsActive);

        var look = await d.Do("look", new { maxW = 1280 });
        Assert.Equal((1280, 720), (look["w"]!.GetValue<int>(), look["h"]!.GetValue<int>()));
        Assert.Equal([0xFF, 0xD8, 1, 2, 3], Convert.FromBase64String(look["image"]!.GetValue<string>()));
        Assert.Equal(("Mail", "Inbox – Mail"), (look["front"]!.GetValue<string>(), look["title"]!.GetValue<string>()));
        Assert.Equal(["button \"Send\" 125,110"], look["elements"]!.AsArray().Select(l => l!.GetValue<string>()));

        var found = await d.Do("apps", new { query = "what" });
        Assert.Equal("WhatsApp", Assert.Single(found["apps"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.True(Ok(await d.Do("end")));
        Assert.False(d.Host.IsActive);
        Assert.Null(d.Platform.Hands); // nothing watches the mouse any more
    }

    [Fact]
    public async Task Mouse_and_keys_arrive_where_the_picture_shows_them()
    {
        using var d = new Desk();
        await d.Do("begin");
        var early = await d.Do("click", new { x = 1, y = 1 });
        Assert.Equal(("failed", AssistantHost.LookFirst), (Error(early), early["text"]!.GetValue<string>()));
        Assert.Empty(d.Control.Log);
        await d.Do("look");
        Assert.True(Ok(await d.Do("click", new { x = 640, y = 360, button = "left", count = 2 })));
        Assert.True(Ok(await d.Do("click", new { x = 10, y = 10, button = "right" })));
        Assert.True(Ok(await d.Do("scroll", new { x = 0, y = 0, dx = 1, dy = 3 })));
        Assert.True(Ok(await d.Do("press", new { keys = "ctrl+shift+t" })));
        Assert.True(Ok(await d.Do("type", new { text = "Hi سلام\n" })));
        Assert.Equal([
            "moveTo 1280,720", "button Left down", "button Left up", "button Left down", "button Left up",
            "moveTo 20,20", "button Right down", "button Right up",
            "moveTo 0,0", "scroll 40,-120",
            "key E0 down", "key E1 down", "key 17 down", "key 17 up", "key E1 up", "key E0 up",
            "text Hi سلام\n"], d.Control.Log);
        Assert.True(d.Host.PutPointerAt(0, 0));
        d.Host.NoteHands();
        Assert.False(d.Host.PutPointerAt(0, 0));
    }

    [Fact]
    public async Task A_drag_holds_the_button_from_start_to_end()
    {
        using var d = new Desk();
        await d.Do("begin");
        await d.Do("look");
        Assert.True(Ok(await d.Do("drag", new { x1 = 0, y1 = 0, x2 = 100, y2 = 50 })));
        var log = d.Control.Log;
        Assert.Equal(["moveTo 0,0", "button Left down"], log.Take(2));
        Assert.Equal(["moveTo 200,100", "button Left up"], log.TakeLast(2));
    }

    [Fact]
    public async Task Open_takes_installed_apps_and_web_pages_only()
    {
        using var d = new Desk();
        await d.Do("begin");
        var opened = await d.Do("open", new { app = "whatsapp" });
        Assert.Equal("WhatsApp", opened["front"]!.GetValue<string>());
        Assert.Contains("launch 5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", d.Platform.Did);
        await d.Do("open", new { app = "Mail" }); // it runs already: its window comes forward, no second copy
        Assert.Contains("activate Inbox – Mail", d.Platform.Did);
        Assert.True(Ok(await d.Do("open", new { url = "example.com" })));
        Assert.Contains("page https://example.com/", d.Platform.Did);
        var before = d.Platform.Did.Count;
        foreach (object bad in new object[] { new { app = @"C:\Windows\System32\cmd.exe" }, new { app = "cmd /c calc" }, new { url = "file:///C:/x.exe" }, new { url = "ms-settings:" }, new { } })
            Assert.Equal("notFound", Error(await d.Do("open", bad)));
        Assert.Equal(before, d.Platform.Did.Count);
    }

    [Fact]
    public async Task Password_fields_are_never_typed_into_not_even_when_Tab_moves_there()
    {
        using var d = new Desk();
        await d.Do("begin");
        d.Platform.Password = true;
        Assert.Equal("secure", Error(await d.Do("type", new { text = "hunter2" })));
        Assert.Equal("secure", Error(await d.Do("press", new { keys = "a" })));
        Assert.Empty(d.Control.Log);
        Assert.True(Ok(await d.Do("press", new { keys = "esc" })));
        d.Platform.PasswordNow = () => d.Control.Log.Any(l => l.StartsWith("text "));
        Assert.Equal("secure", Error(await d.Do("type", new { text = "me\thunter2" })));
        Assert.Equal(["text me\t"], d.Control.Log.Where(l => l.StartsWith("text ")));
    }

    [Fact]
    public async Task Off_locked_admin_and_unsupported_say_so()
    {
        using var d = new Desk();
        d.Allowed = false;
        Assert.Equal("off", Error(await d.Do("begin")));
        d.Allowed = true;
        d.Platform.Locked = true;
        Assert.Equal("locked", Error(await d.Do("begin")));
        Assert.False(d.Host.IsActive); // no pill over a lock screen
        d.Platform.Locked = false;
        await d.Do("begin");
        await d.Do("look");
        d.Platform.Locked = true;
        Assert.Equal("locked", Error(await d.Do("click", new { x = 1, y = 1 })));
        d.Platform.Locked = false;
        d.Platform.Reachable = false;
        Assert.Equal("permission", Error(await d.Do("click", new { x = 1, y = 1 })));
        Assert.Equal("permission", Error(await d.Do("type", new { text = "x" })));
        Assert.Empty(d.Control.Log);
        d.Platform.Reachable = true;
        Assert.Equal("failed", Error(await d.Do("press", new { keys = "nope" })));
        Assert.Equal("failed", Error(await d.Do("dance")));
        d.Platform.IsAvailable = false;
        Assert.Equal("failed", Error(await d.Do("look")));
    }

    [Fact]
    public async Task Real_hands_come_first()
    {
        using var d = new Desk();
        await d.Do("begin");
        await d.Do("look");
        d.Platform.Hands!();
        var paused = false;
        d.Host.Changed += () => paused |= d.Host.IsPaused;
        var started = DateTime.UtcNow;
        var click = d.Do("click", new { x = 1, y = 1 });
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Empty(d.Control.Log);
        d.Platform.Hands!(); // still moving: the wait starts again
        Assert.True(Ok(await click));
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(440));
        Assert.True(paused);
        Assert.False(d.Host.IsPaused);
        Assert.NotEmpty(d.Control.Log);
    }

    [Fact]
    public async Task Hands_that_never_rest_end_in_busy()
    {
        using var d = new Desk(o => { o.HandsWait = TimeSpan.FromMilliseconds(500); o.HandsStill = TimeSpan.FromSeconds(5); });
        await d.Do("begin");
        d.Host.NoteHands();
        Assert.Equal("busy", Error(await d.Do("press", new { keys = "enter" })));
        Assert.Empty(d.Control.Log);
    }

    [Fact]
    public async Task Stop_ends_the_run_in_the_middle_of_typing_and_for_good()
    {
        Desk? desk = null;
        using var d = desk = new Desk(o => o.Pause = _ =>
        {
            if (desk!.Control.Log.Count(l => l.StartsWith("text ")) == 2) desk.Host.Stop();
            return Task.CompletedTask;
        });
        (string, string)? stopped = null;
        d.Host.Stopped += (o, r) => stopped = (o, r);
        await d.Do("begin", owner: "MacBook");
        Assert.Equal("stopped", Error(await d.Do("type", new { text = new string('x', 400) }, owner: "MacBook")));
        Assert.Equal(2, d.Control.Log.Count);
        Assert.Equal(("MacBook", "r1"), stopped);
        Assert.False(d.Host.IsActive);
        Assert.Equal("stopped", Error(await d.Do("look", owner: "MacBook")));
        Assert.Equal("stopped", Error(await d.Do("begin", owner: "MacBook")));
        Assert.True(Ok(await d.Do("begin", run: "r2", owner: "MacBook"))); // a new task may ask again
    }

    [Fact]
    public async Task Stop_during_a_drag_lets_go_of_the_button()
    {
        Desk? desk = null;
        using var d = desk = new Desk(o => o.Pause = _ =>
        {
            if (desk!.Control.Log.Count == 5) desk.Host.Stop();
            return Task.CompletedTask;
        });
        await d.Do("begin");
        await d.Do("look");
        Assert.Equal("stopped", Error(await d.Do("drag", new { x1 = 0, y1 = 0, x2 = 100, y2 = 100 })));
        Assert.Equal("button Left up", d.Control.Log[^1]);
    }

    [Fact]
    public async Task Another_task_is_busy_and_a_quiet_one_ends_by_itself()
    {
        using var d = new Desk(o => o.Quiet = TimeSpan.FromMilliseconds(700));
        await d.Do("begin", run: "a", owner: "MacBook");
        Assert.Equal("busy", Error(await d.Do("begin", run: "b")));
        Assert.Equal("busy", Error(await d.Do("look", run: "b")));
        Assert.True(await Eventually.TrueAsync(() => !d.Host.IsActive));
        Assert.Equal("failed", Error(await d.Do("look", run: "a", owner: "MacBook")));
        Assert.True(Ok(await d.Do("begin", run: "b")));
    }

    [Fact]
    public async Task The_log_has_ops_and_errors_only()
    {
        using var d = new Desk();
        await d.Do("begin", new { from = "MacBook", task = "private task" });
        await d.Do("look");
        await d.Do("type", new { text = "private text" });
        await d.Do("open", new { app = "private app" });
        await d.Do("private op");
        Assert.Equal(["[assistant] begin ok", "[assistant] look ok", "[assistant] type ok", "[assistant] open notFound", "[assistant] ? failed"], d.Log);
    }
}

/// <summary>agentDo and agentDid between two cores over a real peer link (§20.1).</summary>
public class AssistantLinkTests
{
    const string Pc = "Office PC", Mac = "Haitham’s MacBook";

    internal sealed class TwoComputers : IAsyncDisposable
    {
        public required TestHost A, B;
        public required FakeAssistantPlatform Screen;
        public required FakeDesktopControl Control;

        public static async Task<TwoComputers> StartAsync(Action<AssistantOptions>? options = null)
        {
            var platform = new FakeAssistantPlatform();
            var control = new FakeDesktopControl();
            var o = AssistantHostTests.Fast(platform);
            options?.Invoke(o);
            var a = new TestHost(name: Mac, space: RoamTests.FastSpace());
            var b = new TestHost(name: Pc, space: RoamTests.FastSpace(), desktop: () => control, assistant: o);
            foreach (var h in new[] { a, b }) h.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
            a.Core.SpaceEngine.RememberPeer(Pc, Pc, "windows", ["127.0.0.1"], b.Core.Link.Port);
            b.Core.SpaceEngine.RememberPeer(Mac, Mac, "mac", ["127.0.0.1"], a.Core.Link.Port);
            Assert.True(await Eventually.TrueAsync(() => a.Core.Assistant.All().Any(c => c.Id == Pc && c.Problem is null)
                                                         && b.Core.Assistant.All().Any(c => c.Id == Mac && c.Problem is null), TimeSpan.FromSeconds(10)));
            return new TwoComputers { A = a, B = b, Screen = platform, Control = control };
        }

        public Task<JsonObject> Do(string op, JsonObject? fields = null, string run = "r1", CancellationToken ct = default)
            => A.Core.Assistant.DoAsync(Pc, run, op, fields ?? new JsonObject(), ct);

        public async ValueTask DisposeAsync() { await A.DisposeAsync(); await B.DisposeAsync(); }
    }

    static string? Error(JsonObject r) => r["error"]?.GetValue<string>();

    [Fact]
    public async Task A_whole_task_on_the_other_computer()
    {
        await using var t = await TwoComputers.StartAsync();
        var all = t.A.Core.Assistant.All();
        Assert.Equal((true, "", Mac), (all[0].IsThis, all[0].Id, all[0].Name));
        Assert.Equal((Pc, "windows"), (all[1].Name, all[1].Platform));

        Assert.Equal("Mail", (await t.Do("begin", new JsonObject { ["from"] = Mac, ["task"] = "" }))["front"]!.GetValue<string>());
        Assert.True(t.B.Core.Assistant.Host.IsActive);
        Assert.False(t.A.Core.Assistant.Host.IsActive);
        Assert.Equal("WhatsApp", (await t.Do("open", new JsonObject { ["app"] = "WhatsApp" }))["front"]!.GetValue<string>());
        var look = await t.Do("look", new JsonObject { ["maxW"] = 960 });
        Assert.Equal((960, 540), (look["w"]!.GetValue<int>(), look["h"]!.GetValue<int>()));
        Assert.Contains("capture 2 960x540", t.Screen.Did); // WhatsApp opened on the left monitor
        Assert.Null(Error(await t.Do("click", new JsonObject { ["x"] = 480, ["y"] = 270, ["button"] = "left", ["count"] = 1 })));
        Assert.Null(Error(await t.Do("type", new JsonObject { ["text"] = "مرحبا" })));
        Assert.Equal(["moveTo -960,740", "button Left down", "button Left up", "text مرحبا"], t.Control.Log);
        Assert.Null(Error(await t.Do("end")));
        Assert.False(t.B.Core.Assistant.Host.IsActive);
        var log = string.Join("\n", t.A.Core.LogLines.Concat(t.B.Core.LogLines));
        Assert.Contains("[assistant] click ok", log);
        Assert.DoesNotContain("مرحبا", log);
        Assert.DoesNotContain("WhatsApp", log);
    }

    [Fact]
    public async Task Stop_and_the_switch_there_reach_the_asking_computer()
    {
        await using var t = await TwoComputers.StartAsync();
        await t.Do("begin");
        t.B.Core.Assistant.Host.Stop();
        Assert.Equal("stopped", Error(await t.Do("look")));
        await t.Do("begin", run: "r2");
        t.B.Core.AssistantAllowed = false; // also ends what goes on
        Assert.False(t.B.Core.Assistant.Host.IsActive);
        Assert.Equal("off", Error(await t.Do("begin", run: "r3")));
    }

    [Fact]
    public async Task End_gets_through_while_an_op_waits_for_hands()
    {
        await using var t = await TwoComputers.StartAsync(o => { o.HandsStill = TimeSpan.FromSeconds(20); o.HandsWait = TimeSpan.FromSeconds(20); });
        await t.Do("begin");
        t.B.Core.Assistant.Host.NoteHands();
        using var cts = new CancellationTokenSource();
        var press = t.Do("press", new JsonObject { ["keys"] = "enter" }, ct: cts.Token);
        Assert.True(await Eventually.TrueAsync(() => t.B.Core.Assistant.Host.IsPaused));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => press);
        await t.Do("end");
        Assert.False(t.B.Core.Assistant.Host.IsActive);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Empty(t.Control.Log);
    }

    [Fact]
    public async Task A_computer_that_goes_away_answers_away_and_its_own_run_ends_there()
    {
        await using var t = await TwoComputers.StartAsync(o => { o.HandsStill = TimeSpan.FromSeconds(20); o.HandsWait = TimeSpan.FromSeconds(20); });
        await t.Do("begin");
        await t.A.DisposeAsync();
        Assert.True(await Eventually.TrueAsync(() => !t.B.Core.Assistant.Host.IsActive, TimeSpan.FromSeconds(10)));
        Assert.Equal("away", Error(await t.B.Core.Assistant.DoAsync(Mac, "x", "begin", new JsonObject(), TestContext.Current.CancellationToken)));
        Assert.Equal("away", t.B.Core.Assistant.All().Single(c => c.Id == Mac).Problem);
    }

    [Fact]
    public async Task Only_a_peer_that_said_hello_is_listened_to_and_an_old_one_is_told_apart()
    {
        var platform = new FakeAssistantPlatform();
        await using var pc = new TestHost(name: Pc, space: RoamTests.FastSpace(), desktop: () => new FakeDesktopControl(), assistant: AssistantHostTests.Fast(platform));
        pc.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        using var raw = new PeerDiagTests.RawPeer();
        await raw.ConnectAsync(pc.Core.Link.Port);
        await raw.SendAsync("agentDo", new { run = "r", n = 1, op = "begin" });
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(raw.Saw("agentDid"));
        Assert.False(pc.Core.Assistant.Host.IsActive);

        // An older H.I.B: the same hello without "agent".
        using var old = new PeerDiagTests.RawPeer();
        await old.ConnectAsync(pc.Core.Link.Port);
        await old.SendAsync("peerHello", new { id = Mac, name = Mac, platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1 });
        Assert.True(await Eventually.TrueAsync(() => old.Saw("peerHello")));
        Assert.Equal(1, old.Inbox.First(m => m.Type == "peerHello").Data.GetProperty("agent").GetInt32());
        Assert.True(await Eventually.TrueAsync(() => pc.Core.Assistant.All().Any(c => c.Id == Mac && c.Problem == "update")));
        Assert.Equal("update", Error(await pc.Core.Assistant.DoAsync(Mac, "x", "begin", new JsonObject(), TestContext.Current.CancellationToken)));
        // It may still ask, and gets run and n back.
        await old.SendAsync("agentDo", new { run = "r", n = 7, op = "begin" });
        Assert.True(await Eventually.TrueAsync(() => old.Saw("agentDid")));
        var did = old.Inbox.First(m => m.Type == "agentDid").Data;
        Assert.Equal(("r", 7, true), (did.GetProperty("run").GetString(), did.GetProperty("n").GetInt32(), did.GetProperty("ok").GetBoolean()));
    }

    [Fact]
    public async Task The_phone_link_has_no_agentDo()
    {
        var platform = new FakeAssistantPlatform();
        await using var pc = new TestHost(desktop: () => new FakeDesktopControl(), assistant: AssistantHostTests.Fast(platform));
        await using var phone = await pc.ConnectPhoneAsync();
        await phone.SendAsync("agentDo", new { run = "r", n = 1, op = "begin" });
        Assert.False(await phone.ReceivesWithinAsync("agentDid", TimeSpan.FromMilliseconds(400)));
        Assert.False(pc.Core.Assistant.Host.IsActive);
    }
}
