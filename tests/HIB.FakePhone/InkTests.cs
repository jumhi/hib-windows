using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using HIB.Core.Assistant;
using HIB.Core.Remote;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.FakePhone;

/// <summary>What the assistant draws on this PC's screen (docs/SPACE.md §25.2). The rules are checked with the same numbers as on the Mac (InkTests.swift).</summary>
public class InkTests
{
    const double W = 1728, H = 1117;
    static readonly InkRect All = new(0, 0, W, H), Send = new(800, 500, 90, 30);
    static bool Inside(InkRect r) => r.X >= 0 && r.Y >= 0 && r.Right <= W && r.Bottom <= H;

    [Fact]
    public void A_mark_goes_around_the_real_button()
    {
        var p = new InkPoint(850, 515);
        Assert.Equal(Send.Grow(6), InkRules.Around(p, null, Send, W, H));
        Assert.Equal(Send.Grow(6), InkRules.Around(p, new InkRect(790, 492, 120, 44), Send, W, H)); // a rough box snaps
        Assert.True(InkRules.Around(p, new InkRect(600, 300, 500, 400), Send, W, H).W > 480);      // an area stays one
        Assert.Equal(76, InkRules.Around(p, null, All, W, H).W);                                    // the window isn't the thing
        Assert.Equal(new InkRect(812, 489, 76, 52), InkRules.Around(p, null, null, W, H));
        Assert.True(Inside(InkRules.Around(new InkPoint(1, 1), null, null, W, H)));
    }

    [Fact]
    public void Labels_arrows_and_cards_stay_on_the_screen_beside_what_they_are_about()
    {
        foreach (var f in new InkRect[] { new(3, 3, 40, 20), new(1690, 3, 30, 20), new(1690, 1080, 30, 30), new(3, 1080, 60, 30) })
        {
            var l = InkRules.Label(240, 38, f, W, H);
            Assert.True(Inside(l) && l.With(f) is null, $"{l} for {f}");
            var (a, b) = InkRules.Arrow(f, null, W, H);
            Assert.True(All.Has(a) && !f.Has(b));
        }
        Assert.True(Inside(InkRules.Label(240, 38, new InkRect(4, 4, 1700, 1100), W, H)));
        foreach (var f in new InkRect[] { new(1500, 26, 84, 30), new(20, 1060, 84, 30), Send }) // an arrow's words leave its tip free
        {
            var m = new InkMark(InkKind.Arrow, f);
            var l = InkRules.Label(170, 40, InkRules.Labelled(m, W, H), W, H);
            Assert.True(Inside(l) && l.With(f) is null && !l.Grow(4).Has(InkRules.Path(m, W, H)[^1]), $"{l} for {f}");
        }
        var busy = new InkRect(1400, 60, 200, 100);
        Assert.Null(InkRules.Card(340, 200, null, [busy], W, H).With(busy));
        foreach (var k in new[] { InkKind.Box, InkKind.Circle, InkKind.Underline, InkKind.Arrow, InkKind.Step })
        {
            var way = InkRules.Path(new InkMark(k, Send), W, H);
            Assert.InRange(InkRules.Time(way), 0.4, 1.1);
            Assert.Equal(InkRules.Length(way) / 2, InkRules.Length(InkRules.Part(way, 0.5)), 3);
        }
    }

    [Fact]
    public void One_thing_at_a_time_steps_stay_and_a_press_counts()
    {
        var b = new InkBoard();
        var one = b.Add(new InkMark(InkKind.Box, Send, "Send"), W, H, 100);
        var two = b.Add(new InkMark(InkKind.Arrow, Send), W, H, 100.1);
        Assert.True(b.Marks.Count == 2 && two.Begins >= one.Begins + one.Draws);
        b.Add(new InkMark(InkKind.Circle, Send), W, H, 106);
        Assert.Equal(InkKind.Circle, Assert.Single(b.Marks).Kind);
        b.Add(new InkMark(InkKind.Write, default, "a"), W, H, 106.2);
        b.Add(new InkMark(InkKind.Write, default, "new"), W, H, 107);
        Assert.Equal("new", Assert.Single(b.Marks, m => m.Kind == InkKind.Write).Says);
        b.Clear();
        b.Add(new InkMark(InkKind.Step, Send), W, H, 200);
        var s = b.Add(new InkMark(InkKind.Step, Send, Waits: true), W, H, 201);
        Assert.Equal(2, s.Number);
        Assert.False(b.Press(new InkPoint(10, 10), 204));
        Assert.True(b.Press(new InkPoint(840, 510), 204) && b.WasPressed(s.Id));
        b.Tidy(205);
        Assert.Empty(b.Marks);
        Assert.Equal(3, b.Add(new InkMark(InkKind.Step, Send), W, H, 206).Number);
        Assert.Equal(1, b.Add(new InkMark(InkKind.Step, Send), W, H, 400).Number);
        for (var i = 0; i < 20; i++) b.Add(new InkMark(InkKind.Step, Send), W, H, 401 + i / 10.0);
        Assert.True(b.Marks.Count <= InkRules.Most);
    }

    [Fact]
    public void Nothing_on_the_screen_asks_for_a_password_or_a_code()
    {
        Assert.Equal("Click here to send", InkRules.Words("Click  here\nto send", InkKind.Box));
        Assert.Equal("1. Open it\n2. Press Send", InkRules.Words("1. Open it\\n2. Press Send", InkKind.Write));
        Assert.Equal(600, InkRules.Words(new string('a', 900), InkKind.Write)!.Length);
        foreach (var s in new[] { "Enter your password here", "Type the verification code", "please tell me your PIN", "اكتب كلمة السر هنا", "Paste your card number" }) Assert.Null(InkRules.Words(s, InkKind.Write));
        foreach (var s in new[] { "This is where you change your password", "Click Send", "The PIN settings are here", "اضغط هنا" }) Assert.NotNull(InkRules.Words(s, InkKind.Box));
    }

    [Fact]
    public void Bigger_in_the_middle_and_over_the_whole_screen()
    {
        // Letters half as wide as they are high, lines a quarter apart.
        static (double W, double H) Measure(double k, double width) => (9 * 7.5 * k, Math.Ceiling(60 * 7.5 * k / width) * 19 * k);
        var normal = InkRules.Sheet(1, W, H, Measure);
        Assert.Equal((350, 1, false), (normal.W, normal.K, normal.Full));
        var twice = InkRules.Sheet(2, W, H, Measure);
        Assert.True(twice.K == 2 && twice.W > 500 && !twice.Full);
        var whole = InkRules.Sheet(10, W, H, Measure);
        Assert.True(whole.Full && whole.W == W && whole.H == H && whole.K > 4);
        Assert.Equal(1, InkRules.Scale(double.NaN));
        Assert.Equal(new InkRect((W - 400) / 2, (H - 200) / 2, 400, 200), InkRules.Spot(400, 200, InkPlace.Of("Centered")!.Value, W, H));
        Assert.Equal(new InkPlace(1, 0), InkPlace.Of("top right"));
        Assert.Null(InkPlace.Of("somewhere"));
        var b = new InkBoard();
        Assert.Null(b.Change(2, null, false, W, H, 0, m => m));
        var card = b.Add(new InkMark(InkKind.Write, new InkRect(10, 10, 350, 100), "Hello"), W, H, 0);
        var big = b.Change(2, null, true, W, H, 1, m => m with { Frame = new InkRect(0, 0, 700, 200) })!;
        Assert.Equal((card.Id, 2.0, true, 1), (big.Id, big.K, big.Stays, b.Marks.Count));
        Assert.Equal(new InkRect(10, 10, 350, 100), big.At(1).Frame); // it grows from where it was
        Assert.InRange(big.At(1.2).Frame.W, 351, 800);
        Assert.Equal(700, big.At(3).Frame.W);
        b.Clear();
        b.Add(new InkMark(InkKind.Box, new InkRect(100, 100, 50, 20), "This"), W, H, 0);
        b.Tidy(500); // it went by itself; "make it bigger" still means it
        Assert.Equal(new InkRect(75, 90, 100, 40), b.Change(2, null, false, W, H, 501, m => m)!.Frame);
        Assert.Single(b.Marks);
        (string, double, double)[] all = [("Send", 10, 10), ("Send later", 200, 200), ("Senden", 5, 5), ("Send", 900, 900)];
        Assert.Equal((0, 3, 1), (InkRules.Named("send", all, (0, 0)), InkRules.Named("Send", all, (800, 800)), InkRules.Named("Send later…", all, null)));
        Assert.Null(InkRules.Named("Delete", all, null));
    }

    sealed class Paper : IAssistantInk
    {
        public InkAsk? Asked;
        public bool Hidden, Pressed;
        public Task<int> ShowAsync(InkAsk ask) { Asked = ask; return Task.FromResult(7); }
        public (bool, bool) State(int id) => (Pressed && id == 7, id == 7);
        public void Hide() => Hidden = true;
    }

    [AvaloniaFact]
    public async Task Show_finds_the_button_and_shown_says_whether_it_was_pressed()
    {
        var paper = new Paper();
        await using var host = new TestHost(name: "Office PC", desktop: () => new FakeDesktopControl(), assistant: AssistantHostTests.Fast(new FakeAssistantPlatform()));
        var a = host.Core.Assistant.Host;
        a.Ink = paper;
        Task<JsonObject> Do(string op, object f) => a.DoAsync("", "r1", op, JsonSerializer.SerializeToElement(f));
        await Do("begin", new { });
        Assert.False((await Do("show", new { kind = "box", x = 5, y = 5, says = "x" }))["ok"]!.GetValue<bool>()); // look first
        await Do("look", new { maxW = 1280 }); // half the size of the 2560×1440 display
        var r = await Do("show", new { kind = "box", x = 125, y = 110, x2 = 0, y2 = 0, says = "Send is here", wait = true });
        Assert.True(r["ok"]!.GetValue<bool>());
        Assert.Equal(("Send", 7), (r["on"]!.GetValue<string>(), r["id"]!.GetValue<int>()));
        Assert.Equal(new PixelBoxed(200, 200, 100, 40), paper.Asked!.Thing);
        Assert.True(paper.Asked.Waits);
        Assert.False((await Do("shown", new { id = 7 }))["pressed"]!.GetValue<bool>());
        // By its words: it is found where it is now, whatever the picture said.
        r = await Do("show", new { kind = "circle", x = 900, y = 600, on = "send", says = "Here" });
        Assert.Equal("Send", r["on"]!.GetValue<string>());
        Assert.Equal(new PixelBoxed(200, 200, 100, 40), paper.Asked!.Thing);
        r = await Do("show", new { kind = "change", size = 10, place = "center", stay = true });
        Assert.True(r["ok"]!.GetValue<bool>());
        Assert.Equal((InkKind.Change, 10.0, InkPlace.Middle, true), (paper.Asked!.Kind, paper.Asked.Scale, paper.Asked.Place!.Value, paper.Asked.Stays));
        paper.Pressed = true;
        Assert.True((await Do("shown", new { id = 7 }))["pressed"]!.GetValue<bool>());
        Assert.False((await Do("show", new { kind = "write", says = "Type your password here" }))["ok"]!.GetValue<bool>());
        await Do("click", new { x = 125, y = 110 });
        Assert.True(paper.Hidden); // what it does itself isn't covered
    }

    [AvaloniaFact]
    public async Task The_light_draws_it_and_your_click_ends_it()
    {
        await using var host = new TestHost(name: "Office PC");
        var window = new MainWindow { Width = 1100, Height = 760 };
        var controller = new AppController(host.Core, null) { WindowOverride = window };
        controller.Screens.Override = () => [FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, 1000, 640), 1, true)];
        var ink = controller.Assistant.Ink;
        (int X, int Y, bool Down) hand = (900, 600, false);
        ink.Pointer = () => hand;
        controller.Assistant.Visit.Calm = () => false;
        var display = new PixelBox(0, 0, 1000, 640);
        void Shot(string name)
        {
            if (Environment.GetEnvironmentVariable("HIB_SCREENSHOT_DIR") is { Length: > 0 } dir) ink.Window!.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
        }
        try
        {
            var id = await ink.ShowAsync(new InkAsk(InkKind.Step, "Press AutoSum", true, (235, 215), null, new PixelBoxed(190, 200, 90, 30), null, display));
            await ink.ShowAsync(new InkAsk(InkKind.Write, "## Add up a column\n1. Click the empty cell\n2. Press AutoSum\n3. Press Enter", false, null, null, null, null, display));
            await RoamUiTests.PumpUntil(() => controller.Assistant.Visit.Light is not null, 2000);
            var light = controller.Assistant.Visit.Light!;
            Assert.NotNull(light);
            await RoamUiTests.PumpUntil(() => light.At.X < 330 && light.At.Y < 260, 4000);
            await RoamUiTests.PumpUntil(() => ink.Now > ink.Marks[0].Begins + 2.6, 5000);
            Assert.Equal((false, true), ink.State(id));
            Assert.InRange(light.At.X, 280, 330); // beside what it shows
            Shot("ink-windows");
            async Task Change(double by, string? place, string shot)
            {
                Assert.True(await ink.ShowAsync(new InkAsk(InkKind.Change, "", false, null, null, null, null, display) { Scale = by, Place = InkPlace.Of(place), Stays = true }) > 0);
                await RoamUiTests.PumpUntil(() => false, 900);
                Shot(shot);
            }
            await Change(2, "center", "ink-windows-bigger");
            var bigger = ink.Marks.First(m => m.Kind == InkKind.Write);
            Assert.InRange(bigger.Frame.MidX, 499, 501);
            await Change(10, null, "ink-windows-whole");
            Assert.True(ink.Marks.First(m => m.Kind == InkKind.Write) is { Full: true, Frame: { W: 1000, H: 640 } });
            await Change(0.1, "bottom right", "ink-windows-small");
            Assert.False(ink.Marks.First(m => m.Kind == InkKind.Write).Full);
            hand = (900, 600, true); // a click elsewhere is nothing
            await RoamUiTests.PumpUntil(() => false, 150);
            hand = (230, 212, false);
            await RoamUiTests.PumpUntil(() => false, 150);
            Assert.False(ink.State(id).Pressed);
            hand = (230, 212, true);
            await RoamUiTests.PumpUntil(() => ink.State(id).Pressed, 2000);
            Assert.True(ink.State(id).Pressed);
            Shot("ink-windows-pressed");
            ink.Hide();
            await RoamUiTests.PumpUntil(() => ink.Window is null && controller.Assistant.Visit.Light is null, 3000);
            Assert.Null(ink.Window);
            Assert.Null(controller.Assistant.Visit.Light); // it leaves with the last mark
        }
        finally { controller.Assistant.Dispose(); window.AllowClose = true; window.Close(); }
    }
}
