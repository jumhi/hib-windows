using System.Text.Json;
using HIB.Core.Look;
using HIB.Core.Space;

namespace HIB.FakePhone;

/// <summary>The look all devices share (docs/SPACE.md §32) and the light of the landscapes (§33.4), with the values every app is tested with.</summary>
public class StyleTests
{
    static JsonElement Docs(string name)
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "docs", name))) dir = Path.GetDirectoryName(dir)!;
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "docs", name))).RootElement;
    }

    [Fact]
    public void Whose_change_counts_is_the_same_on_every_device()
    {
        var v = Docs("style-vectors.json");
        foreach (var c in v.GetProperty("merge").EnumerateArray())
        {
            var mine = StyleRules.Fields(c.GetProperty("mine"));
            var pass = StyleRules.Merge(mine, StyleRules.Fields(c.GetProperty("get")));
            var name = c.GetProperty("name").GetString()!;
            Assert.Equal(c.GetProperty("pass").EnumerateArray().Select(p => p.GetString()!).Order(), pass.Order());
            var after = c.GetProperty("after").EnumerateObject().ToList();
            Assert.True(after.Count == mine.Count, name);
            foreach (var p in after) Assert.True(JsonElement.DeepEquals(p.Value, JsonSerializer.SerializeToElement(mine[p.Name].ToWire())), $"{name}: {p.Name}");
        }
        foreach (var c in v.GetProperty("stamp").EnumerateArray())
            Assert.Equal(c.GetProperty("t").GetInt64(), StyleRules.Stamp(c.GetProperty("clock").GetInt64(), c.GetProperty("skew").GetInt64(), c.GetProperty("had") is { ValueKind: JsonValueKind.Number } had ? had.GetInt64() : null));
        foreach (var c in v.GetProperty("skew").EnumerateArray())
            Assert.Equal(c.GetProperty("skew").GetInt64(), StyleRules.Skew(c.GetProperty("clock").GetInt64(), c.GetProperty("now").GetInt64(), c.GetProperty("had").GetInt64()));
        foreach (var c in v.GetProperty("reacts").EnumerateArray())
            Assert.Equal(c.GetProperty("is").GetString(), Acts.Of(c.GetProperty("event").GetString()!, c.GetProperty("device").GetString()!,
                k => c.GetProperty("set").TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null));
    }

    [Fact]
    public void Nonsense_stays_out_and_the_order_of_messages_never_matters()
    {
        static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;
        Assert.Null(StyleRules.Read(J("""{"v":0,"set":{}}""")));
        Assert.Null(StyleRules.Read(J("""{"v":"1","set":{}}""")));
        Assert.Null(StyleRules.Read(J("""{"v":1}""")));
        Assert.Null(StyleRules.Read(J("""{"v":1,"set":{"a":{"v":"X","t":5,"by":"p"}}}""".Replace("X", new string('x', 70_000)))));
        var set = StyleRules.Read(J("""{"v":2,"now":1798000000000,"set":{"a":{"v":1.5,"t":5,"by":"p"},"b":{"v":[1],"t":5,"by":"p"},"c":{"v":{"x":{"y":1}},"t":5,"by":"p"},"d":{"t":5,"by":"p"},"e":{"v":null,"t":5,"by":"p"},"f":{"v":{"x":1,"y":true},"t":5,"by":"p"},"g":{"v":1,"t":5.5,"by":"p"}}}"""))!.Value;
        Assert.Equal(["e", "f"], set.Set.Keys.Order());
        Assert.Equal(1798000000000, set.Now);

        // Every order of the same changes ends in the same record.
        var changes = StyleRules.Fields(J("""{"scene":{"v":"meadow","t":10,"by":"phone"}}""")).Select(p => (p.Key, p.Value)).ToList();
        changes.AddRange([("scene", new(J("\"dunes\""), 10, "Mac")), ("scene", new(J("\"shore\""), 9, "PC")), ("scene", new(J("null"), 11, "PC")), ("scene", new(J("\"peaks\""), 11, "Zed"))]);
        foreach (var turn in Enumerable.Range(0, 5))
        {
            var mine = new Dictionary<string, StyleField>();
            foreach (var (k, f) in changes.Skip(turn).Concat(changes.Take(turn)).Reverse()) StyleRules.Merge(mine, new Dictionary<string, StyleField> { [k] = f });
            Assert.Equal((11L, "PC"), (mine["scene"].T, mine["scene"].By));
        }

        // Full: what only says "as if never chosen" makes room, the oldest first; nothing else does.
        var full = Enumerable.Range(0, StyleRules.MostFields).ToDictionary(i => "k" + i, i => new StyleField(J(i is 7 or 9 ? "null" : "1"), 1000 - i, "p"));
        Assert.Equal(["new"], StyleRules.Merge(full, new Dictionary<string, StyleField> { ["new"] = new(J("1"), 5, "p") }));
        Assert.False(full.ContainsKey("k9"));
        Assert.True(full.ContainsKey("k7"));
        StyleRules.Merge(full, new Dictionary<string, StyleField> { ["new2"] = new(J("1"), 5, "p") });
        Assert.Empty(StyleRules.Merge(full, new Dictionary<string, StyleField> { ["new3"] = new(J("1"), 5, "p") }));
        Assert.Equal(StyleRules.MostFields, full.Count);
    }

    [Fact]
    public void Keys_name_their_device()
    {
        Assert.Equal("stand.work pc", StyleRules.Stand("Work PC"));
        Assert.Equal("hide.münchen.pc", StyleRules.Hide("MüNCHEN.PC".Replace("ü", "ü")));
        Assert.Equal("münchen.pc", StyleRules.Device("hide.münchen.pc"));
        Assert.Equal("my.pc", StyleRules.Device("act.message.my.pc"));
        Assert.Null(StyleRules.Device("scene.wind"));
        Assert.Null(StyleRules.Device("act.message"));
    }

    // ---------------- §33.4 ----------------

    [Fact]
    public void Light_sun_and_dice_are_the_same_on_every_device()
    {
        var check = Docs("landscapes.json").GetProperty("check");
        foreach (var c in check.GetProperty("light").EnumerateArray())
        {
            var l = Landscapes.Light(c.GetProperty("scene").GetString()!, c.GetProperty("hour").GetDouble());
            var want = c.GetProperty("tone").EnumerateArray().SelectMany(t => Convert.FromHexString(t.GetString()![1..])).ToArray();
            for (var i = 0; i < 18; i++) Assert.InRange(l.Tone[i] * 255, want[i] - 0.6f, want[i] + 0.6f);
            Assert.Equal(c.GetProperty("stars").GetSingle(), l.Stars, 0.002f);
        }
        foreach (var c in check.GetProperty("sun").EnumerateArray())
        {
            // `wide` in these is `w` of the formula: 0.888 is a phone of 0.4615, drawn at 0.52.
            var w = c.GetProperty("wide").GetDouble();
            var s = Landscapes.Sun("meadow", c.GetProperty("hour").GetDouble(), w < 1.2 ? w * 0.52 : w);
            var want = c.GetProperty("sun").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            Assert.Equal(want[0], s.X, 0.002f);
            Assert.Equal(want[1], s.Y, 0.002f);
            Assert.Equal(want[2], s.Amount, 0.02f);
            Assert.Equal(want[3], s.Moon);
        }
        foreach (var d in check.GetProperty("dice").EnumerateArray()) Assert.Equal(d[2].GetInt32(), Landscapes.Dice(d[0].GetInt32(), d[1].GetInt32()));
        var grain = Landscapes.Grain();
        Assert.Equal([234, 197, 162, Landscapes.Dice(1, 1)], grain[..4]);
        Assert.Equal(default, Landscapes.Sun("aurora", 12, 1.6));
        for (double h = 0; h <= 24; h += 0.25) foreach (var s in Landscapes.Ids) Assert.Equal(18, Landscapes.Light(s, h).Tone.Length);
    }

    [Fact]
    public void The_land_never_leaps_slows_down_and_wakes_the_same_way()
    {
        var c = new LandClock(7);
        c.Step(0, "meadow", "auto", 12, 45, true, false);
        double time = c.Time, air = c.Air;
        for (var i = 0; i < 120; i++) c.Step(1 / 30.0, "meadow", "auto", 12, 45, true, false);
        Assert.Equal(1, c.Speed);
        Assert.InRange(c.Time - time, 3.2, 4);
        // A slider at its other end: the wind follows, and nothing jumps.
        air = c.Air;
        c.Step(1 / 30.0, "meadow", "auto", 12, 100, true, false);
        Assert.InRange(c.Air - air, 0, 0.02);
        // An hour away and back: one step is never more than a tenth of a second.
        time = c.Time;
        c.Step(3600, "meadow", "auto", 12, 45, true, false);
        Assert.InRange(c.Time - time, 0, 0.1);
        for (var i = 0; i < 18; i++) c.Step(1 / 30.0, "meadow", "auto", 12, 45, false, false);
        Assert.InRange(c.Speed, 0.4, 0.6);
        Assert.True(c.Settling);
        for (var i = 0; i < 30; i++) c.Step(1 / 30.0, "meadow", "auto", 12, 45, false, false);
        Assert.False(c.Settling);
        time = c.Time;
        c.Step(0.1, "meadow", "auto", 12, 45, false, false);
        Assert.Equal(time, c.Time);
        // Another time of day runs through the hours in between, the shorter way: from night to morning past midnight.
        c.Step(0.01, "meadow", "night", 22.5, 45, false, false);
        for (var i = 0; i < 60; i++) c.Step(1 / 30.0, "meadow", "night", 22.5, 45, false, false);
        Assert.Equal(22.5, c.Hour, 3);
        c.Step(0.01, "meadow", "dawn", 6.6, 45, false, false);
        var seen = new List<double>();
        for (var i = 0; i < 60; i++) { c.Step(1 / 30.0, "meadow", "dawn", 6.6, 45, false, false); seen.Add(c.Hour); }
        Assert.Contains(seen, h => h is < 2);
        Assert.DoesNotContain(seen, h => h is > 8 and < 17);
        Assert.Equal(6.6, c.Hour, 3);
        // Another landscape fades in within 0.9 s.
        c.Step(0.1, "shore", "dawn", 6.6, 45, false, false);
        Assert.Equal("meadow", c.Old);
        for (var i = 0; i < 9; i++) c.Step(0.1, "shore", "dawn", 6.6, 45, false, false);
        Assert.Null(c.Old);
        Assert.Equal(1, c.Fade);
    }

    [Fact]
    public void A_slow_card_gets_a_smaller_land_and_then_fewer_pictures()
    {
        var p = new LandPace();
        Assert.Equal((1280, 356), p.Of(5120, 1424));
        Assert.Equal((900, 600), p.Of(900, 600));
        double now = 0;
        void Run(double ms) { for (var i = 0; i < 70; i++) p.Took(ms, now += 1 / 30.0); }
        Run(3);
        Assert.Equal((1, 30), (p.Size, p.Rate));
        Run(9);
        Assert.Equal((0.75, 30), (p.Size, p.Rate));
        Run(9); Run(9); Run(9);
        Assert.Equal((0.56, 20), (p.Size, p.Rate));
        Run(1); Run(1);
        Assert.Equal((0.56, 20), (p.Size, p.Rate));
    }

    // ---------------- between devices ----------------

    static TestHost Host(string name) => new(name: name, space: RoamTests.FastSpace());

    static async Task Meet(TestHost a, TestHost b)
    {
        foreach (var h in new[] { a, b }) h.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        a.Core.SpaceEngine.RememberPeer(b.Core.Link.DesktopName, b.Core.Link.DesktopName, "windows", ["127.0.0.1"], b.Core.Link.Port);
        b.Core.SpaceEngine.RememberPeer(a.Core.Link.DesktopName, a.Core.Link.DesktopName, "windows", ["127.0.0.1"], a.Core.Link.Port);
        Assert.True(await Eventually.TrueAsync(() => a.Core.SpaceEngine.Abilities.Has(b.Core.Link.DesktopName, "style") && b.Core.SpaceEngine.Abilities.Has(a.Core.Link.DesktopName, "style"), TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task Two_computers_that_changed_things_apart_have_the_same_look_once_they_meet()
    {
        await using var a = Host("Desk PC");
        await using var b = Host("Laptop");
        a.Core.Style.Set("scene", "dunes");
        a.Core.Style.SetStand("Laptop", new(-420, 300, 12));
        await Task.Delay(20);
        b.Core.Style.Set("scene", "aurora");
        b.Core.Style.Set(StyleRules.Hide("Desk PC"), true);
        await Meet(a, b);
        foreach (var s in new[] { a.Core.Style, b.Core.Style })
        {
            Assert.True(await Eventually.TrueAsync(() => s.Scene == "aurora" && s.Stand("laptop") == new StandAt(-420, 300, 12) && s.Hidden("DESK PC")));
        }
        // And from then on at once.
        IReadOnlyList<string>? keys = null;
        string? by = "";
        b.Core.Style.Changed += (k, from) => (keys, by) = (k, from);
        a.Core.Style.Set("scene.wind", 80);
        Assert.True(await Eventually.TrueAsync(() => b.Core.Style.Wind == 80));
        Assert.Equal(["scene.wind"], keys!);
        Assert.Equal("Desk PC", by);
        Assert.DoesNotContain(a.Core.LogLines.Concat(b.Core.LogLines), l => l.Contains("aurora") || l.Contains("scene"));

        // Switched off here: nothing is sent or taken, and the other side knows. On again: the newer change counts.
        b.Core.Style.On = false;
        Assert.True(await Eventually.TrueAsync(() => !a.Core.SpaceEngine.Abilities.Has("Laptop", "style")));
        a.Core.Style.Set("scene", "peaks");
        await Task.Delay(400);
        Assert.Equal("aurora", b.Core.Style.Scene);
        b.Core.Style.On = true;
        Assert.True(await Eventually.TrueAsync(() => b.Core.Style.Scene == "peaks"));
        a.Core.Style.TidyUp();
        Assert.True(await Eventually.TrueAsync(() => b.Core.Style.Stand("Laptop") is null));
    }

    [Fact]
    public async Task The_phone_gets_and_gives_the_look_only_when_it_knows_it_and_its_clock_counts()
    {
        await using var pc = Host("Work PC");
        pc.Core.Style.Clock = () => DateTimeOffset.FromUnixTimeMilliseconds(1798000000000).UtcDateTime;
        await using (var old = await pc.ConnectPhoneAsync())
        {
            pc.Core.Style.Set("scene", "meadow");
            Assert.False(await old.ReceivesWithinAsync("style", TimeSpan.FromMilliseconds(500)));
        }
        await using var phone = new FakePhone(pc.Core.BuildQr());
        await phone.ConnectAsync();
        await phone.SendAsync("device", new { id = "p1", name = "Pixel", ipAddress = "192.168.1.33", port = phone.Qr.Port, version = "4.2", can = new[] { "style", "later" } });
        var all = (await phone.WaitForAsync("style")).Data;
        Assert.Equal("meadow", all.GetProperty("set").GetProperty("scene").GetProperty("v").GetString());
        Assert.Contains("style", (await phone.WaitForAsync("look")).Data.GetProperty("can").EnumerateArray().Select(x => x.GetString()));
        // This PC's clock is an hour behind: its next change still comes after the phone's.
        await phone.SendAsync("style", new { v = 1, now = 1798003600000, set = new Dictionary<string, object> { ["scene.wind"] = new { v = 20, t = 1798003500000, by = "phone" } } });
        Assert.True(await Eventually.TrueAsync(() => pc.Core.Style.Wind == 20));
        Assert.Equal(3600000, pc.Core.Style.Skew);
        pc.Core.Style.Set("scene.wind", 60);
        var one = (await phone.WaitForAsync("style")).Data;
        Assert.Equal(1798003600000, one.GetProperty("set").GetProperty("scene.wind").GetProperty("t").GetInt64());
        Assert.Equal(1798003600000, one.GetProperty("now").GetInt64());
        Assert.Single(one.GetProperty("set").EnumerateObject());
        // Asleep it hears nothing; awake it gets everything once.
        await phone.SendAsync("phonePower", new { idle = true });
        Assert.True(await Eventually.TrueAsync(() => pc.Core.Link.PhoneIdle));
        pc.Core.Style.Set("scene", "shore");
        await Task.Delay(50);
        pc.Core.Style.Set("scene.time", "night");
        Assert.False(await phone.ReceivesWithinAsync("style", TimeSpan.FromMilliseconds(900)));
        await phone.SendAsync("phonePower", new { idle = false });
        var woke = (await phone.WaitForAsync("style")).Data.GetProperty("set");
        Assert.Equal(("shore", "night"), (woke.GetProperty("scene").GetProperty("v").GetString(), woke.GetProperty("scene.time").GetProperty("v").GetString()));
        Assert.False(await phone.ReceivesWithinAsync("style", TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task It_is_kept_and_goes_with_a_new_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8]);
        await using (var a = new TestHost(name: "Old Name", root: root) { KeepRoot = true })
        {
            a.Core.Style.Set("scene", "peaks");
            a.Core.Style.SetStand("Old Name", new(5, 6, 7));
            a.Core.Rename("New Name");
            Assert.Equal(new StandAt(5, 6, 7), a.Core.Style.Stand("new name"));
            Assert.Null(a.Core.Style.Stand("Old Name"));
        }
        await using var again = new TestHost(name: "New Name", root: root);
        Assert.Equal(("peaks", new StandAt(5, 6, 7)), (again.Core.Style.Scene, again.Core.Style.Stand("New Name")!.Value));
        Assert.Equal(JsonValueKind.Null, again.Core.Style.All["stand.old name"].V.ValueKind);
    }
}
