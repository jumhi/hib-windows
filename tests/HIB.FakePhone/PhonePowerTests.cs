using System.Text.Json;
using HIB.Core.Link;

namespace HIB.FakePhone;

/// <summary>A phone link that lets the phone sleep (docs/SPACE.md §17): the rules on a fake clock, then the real server.</summary>
public class PhonePowerTests
{
    static readonly TimeSpan Awake = TimeSpan.FromSeconds(4.5);
    static readonly TimeSpan AwakeTimeout = TimeSpan.FromSeconds(20);
    static readonly DateTime T0 = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    static bool? Idle(string json) => PhonePower.ParseIdle(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Parses_the_idle_flag_and_ignores_anything_else()
    {
        Assert.True(Idle("""{"idle":true}"""));
        Assert.False(Idle("""{"idle":false}"""));
        Assert.True(Idle("""{"idle":"true"}"""));
        Assert.Null(Idle("""{}"""));
        Assert.Null(Idle("""{"idle":1}"""));
        Assert.Null(Idle("""[]"""));
    }

    /// <summary>Runs the keep-alive's decisions tick by tick (one tick per awake interval) on a fake clock.</summary>
    sealed class Sim
    {
        public DateTime Now = T0;
        public DateTime LastActivity = T0;
        public DateTime? LastPing;
        public bool Idle;
        public readonly List<DateTime> Pings = new();
        public bool Dropped;

        public void Tick()
        {
            Now += Awake;
            if (PhonePower.IsSilent(Idle, LastActivity, Now, AwakeTimeout, PhonePower.IdleActivityTimeout)) { Dropped = true; return; }
            if (PhonePower.ShouldPing(Idle, LastPing, Now, PhonePower.IdlePingInterval)) { LastPing = Now; Pings.Add(Now); }
        }

        public void RunFor(TimeSpan span) { var end = Now + span; while (Now + Awake <= end && !Dropped) Tick(); }
    }

    [Fact]
    public void Awake_pings_every_tick_and_drops_after_the_usual_timeout()
    {
        var s = new Sim();
        s.RunFor(TimeSpan.FromSeconds(18));
        Assert.Equal(4, s.Pings.Count); // 4.5, 9, 13.5, 18 s
        Assert.False(s.Dropped);
        s.RunFor(TimeSpan.FromSeconds(9)); // no frame for > 20 s
        Assert.True(s.Dropped);
    }

    [Fact]
    public void Idle_pings_every_60_s_and_drops_only_after_150_s_of_silence()
    {
        var s = new Sim();
        s.Tick(); // an awake ping at 4.5 s
        s.Idle = true;
        s.RunFor(TimeSpan.FromSeconds(140));
        Assert.False(s.Dropped); // far past the 20 s awake timeout
        var idlePings = s.Pings.Skip(1).ToList();
        Assert.Equal(2, idlePings.Count);
        // Never more often than every 60 s, at most one tick late.
        var gaps = s.Pings.Zip(s.Pings.Skip(1), (a, b) => b - a).ToList();
        Assert.All(gaps, g => Assert.InRange(g.TotalSeconds, 60, 60 + Awake.TotalSeconds));
        s.RunFor(TimeSpan.FromSeconds(15)); // 155 s silent
        Assert.True(s.Dropped);
    }

    [Fact]
    public void Idle_link_that_answers_is_never_dropped()
    {
        var s = new Sim { Idle = true };
        for (var i = 0; i < 200; i++)
        {
            s.Tick();
            if (s.Pings.Count > 0 && s.Pings[^1] == s.Now) s.LastActivity = s.Now; // pong
        }
        Assert.False(s.Dropped);
        Assert.InRange(s.Pings.Count, 13, 16); // ~900 s / 60 s, not ~200
    }

    [Fact]
    public void Awake_again_pings_at_the_next_tick()
    {
        var s = new Sim();
        s.Tick();
        s.Idle = true;
        s.RunFor(TimeSpan.FromSeconds(30));
        Assert.Single(s.Pings);
        s.Idle = false;
        s.LastActivity = s.Now; // the phonePower idle:false frame itself
        s.Tick();
        Assert.Equal(2, s.Pings.Count);
        Assert.Equal(s.Now, s.Pings[^1]);
    }

    [Fact]
    public void Limits_and_log_lines()
    {
        Assert.Equal(AwakeTimeout, PhonePower.InactivityLimit(false, AwakeTimeout, PhonePower.IdleActivityTimeout));
        Assert.Equal(TimeSpan.FromSeconds(150), PhonePower.InactivityLimit(true, AwakeTimeout, PhonePower.IdleActivityTimeout));
        // An idle limit shorter than the awake one never shortens it.
        Assert.Equal(AwakeTimeout, PhonePower.InactivityLimit(true, AwakeTimeout, TimeSpan.FromSeconds(5)));
        Assert.True(PhonePower.ShouldPing(true, null, T0, PhonePower.IdlePingInterval)); // never pinged yet
        Assert.False(PhonePower.ShouldPing(true, T0, T0.AddSeconds(59.9), PhonePower.IdlePingInterval));
        Assert.True(PhonePower.ShouldPing(true, T0, T0.AddSeconds(60), PhonePower.IdlePingInterval));
        Assert.True(PhonePower.ShouldPing(false, T0, T0.AddSeconds(0.1), PhonePower.IdlePingInterval));
        Assert.Equal("[phone] idle: pings every 60 s", PhonePower.LogLine(true, Awake, PhonePower.IdlePingInterval));
        Assert.Equal("[phone] awake: pings every 4.5 s", PhonePower.LogLine(false, Awake, PhonePower.IdlePingInterval));
    }

    [Fact]
    public async Task Idle_phone_is_not_pinged_nor_dropped_and_awake_restores_pings()
    {
        // Awake: pings every 300 ms, dropped after 1.5 s of silence. Idle uses the real 60 s / 150 s.
        await using var host = new TestHost(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1.5));
        await using var phone = await host.ConnectPhoneAsync();
        Assert.True(await Eventually.TrueAsync(() => phone.PingsReceived >= 2));

        await phone.SendAsync("phonePower", new { idle = true });
        Assert.True(await Eventually.TrueAsync(() => host.Core.Link.PhoneIdle));
        Assert.True(await Eventually.TrueAsync(() => host.Core.LogLines.Any(l => l.EndsWith("[phone] idle: pings every 60 s"))));
        phone.AutoPong = false; // a sleeping phone says nothing
        await Task.Delay(500); // a ping already on its way may still land
        var before = phone.PingsReceived;

        await Task.Delay(TimeSpan.FromSeconds(10)); // > 6× the awake timeout, < the 60 s idle ping
        Assert.Equal(before, phone.PingsReceived);
        Assert.True(phone.IsOpen);
        Assert.True(host.Core.Link.IsConnected);

        phone.AutoPong = true;
        await phone.SendAsync("phonePower", new { idle = false });
        Assert.True(await Eventually.TrueAsync(() => phone.PingsReceived >= before + 3, TimeSpan.FromSeconds(3)));
        Assert.False(host.Core.Link.PhoneIdle);
        Assert.True(await Eventually.TrueAsync(() => host.Core.LogLines.Any(l => l.EndsWith("[phone] awake: pings every 0.3 s"))));
        // phonePower is the link's own business: no "handler threw" or other noise from it.
        Assert.DoesNotContain(host.Core.LogLines, l => l.Contains("phonePower"));

        // Awake again means the usual timeout again.
        phone.AutoPong = false;
        Assert.True(await phone.WaitClosedAsync(TimeSpan.FromSeconds(6)));
    }

    [Fact]
    public async Task A_new_link_starts_awake()
    {
        await using var host = new TestHost(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(3));
        await using (var first = await host.ConnectPhoneAsync())
        {
            await first.SendAsync("phonePower", new { idle = true });
            Assert.True(await Eventually.TrueAsync(() => host.Core.Link.PhoneIdle));
        }
        Assert.True(await Eventually.TrueAsync(() => !host.Core.Link.IsConnected));
        await using var second = await host.ConnectPhoneAsync();
        Assert.False(host.Core.Link.PhoneIdle);
        var start = second.PingsReceived;
        Assert.True(await Eventually.TrueAsync(() => second.PingsReceived >= start + 2, TimeSpan.FromSeconds(3)));
    }

    // ---------------- what this computer says by itself (§17) ----------------

    static HIB.Core.Space.SpaceOptions Quick(FakeActivity activity, FakeLook look, double heartbeatMs) => new()
    {
        ActivitySampler = activity.Sample,
        ActivityCheck = TimeSpan.FromMilliseconds(10),
        ActivityHeartbeat = TimeSpan.FromMilliseconds(heartbeatMs),
        Look = () => look,
        LookGap = TimeSpan.FromMilliseconds(50),
    };

    static HIB.Core.Phone.DisplayScreen Screen(string name) => new("1", name, true, 0, 0, 1920, 1080) { PxW = 1920, PxH = 1080 };

    static async Task GoIdleAsync(TestHost host, FakePhone phone)
    {
        await phone.SendAsync("phonePower", new { idle = true });
        Assert.True(await Eventually.TrueAsync(() => host.Core.Link.PhoneIdle));
        await Task.Delay(300); // what was already on its way lands
    }

    [Fact]
    public async Task While_the_phone_sleeps_state_waits_and_only_the_newest_goes_out_when_it_wakes()
    {
        var activity = new FakeActivity();
        var look = new FakeLook();
        await using var host = new TestHost(space: Quick(activity, look, 100));
        host.Core.Aim.SetScreens([Screen("One")]);
        await using var phone = await host.ConnectPhoneAsync();
        await phone.WaitForAsync("look");
        await phone.WaitForAsync("desktopActivity");

        await GoIdleAsync(host, phone);
        var before = phone.History.Count;
        for (var i = 1; i <= 5; i++)
        {
            activity.Idle = i;
            activity.InUse = i % 2 == 1; // ends in use, 5 s ago
            look.Wallpaper = "picture " + i;
            host.Core.Aim.SetScreens([Screen("Screen " + i)]);
            host.Core.Remote.ReportLock(i % 2 == 1); // ends locked
            await Task.Delay(150);
        }
        Assert.Empty(phone.History.Skip(before).Select(m => m.Type));

        // What a person does goes out at once, asleep or not.
        host.Clipboard.Copy("from the desk");
        Assert.Equal("from the desk", (await phone.WaitForAsync("clipboardUpdate")).Data.GetProperty("text").GetString());
        Assert.True(await host.Core.Link.SendAsync("ringPhone", new { ring = true }));
        await phone.WaitForAsync("ringPhone");
        Assert.Equal(["clipboardUpdate", "ringPhone"], phone.History.Skip(before).Select(m => m.Type));

        before = phone.History.Count;
        await phone.SendAsync("phonePower", new { idle = false });
        Assert.True(await Eventually.TrueAsync(() => phone.History.Skip(before).Any(m => m.Type == "remoteLockState")));
        await Task.Delay(60);
        var woke = phone.History.Skip(before).ToList();
        var first = woke.First(m => m.Type == "desktopActivity").Data;
        Assert.True(first.GetProperty("inUse").GetBoolean());
        Assert.Equal(5, first.GetProperty("idleSeconds").GetInt32());
        Assert.Equal("Screen 5", Assert.Single(woke, m => m.Type == "screensInfo").Data.GetProperty("screens")[0].GetProperty("name").GetString());
        Assert.True(Assert.Single(woke, m => m.Type == "remoteLockState").Data.GetProperty("locked").GetBoolean());
        Assert.Single(woke, m => m.Type == "look");
    }

    [Fact]
    public async Task What_waited_for_a_link_that_went_away_is_dropped_and_listeners_hear_awake()
    {
        await using var host = new TestHost();
        var heard = new List<bool>();
        host.Core.Link.PhoneIdleChanged += i => { lock (heard) heard.Add(i); };
        await using (var phone = await host.ConnectPhoneAsync())
        {
            await GoIdleAsync(host, phone);
            Assert.True(await host.Core.Link.SendStateAsync("oldNews", () => new { n = 1 }));
        }
        Assert.True(await Eventually.TrueAsync(() => !host.Core.Link.IsConnected));
        Assert.False(host.Core.Link.PhoneIdle);
        lock (heard) Assert.Equal([true, false], heard);
        Assert.False(await host.Core.Link.SendStateAsync("oldNews", () => new { n = 2 })); // nobody there: not kept
        await using var next = await host.ConnectPhoneAsync();
        Assert.False(await next.ReceivesWithinAsync("oldNews", TimeSpan.FromMilliseconds(400)));
    }

    [Fact]
    public async Task An_open_deck_rests_while_the_phone_sleeps()
    {
        await using var host = new TestHost(deckInterval: TimeSpan.FromMilliseconds(50));
        await using var phone = await host.ConnectPhoneAsync();
        await phone.SendAsync("deckOpen", new { open = true });
        await phone.WaitForAsync("deckState");
        await GoIdleAsync(host, phone);
        var before = phone.History.Count;
        await Task.Delay(500);
        Assert.Equal(before, phone.History.Count);
        await phone.SendAsync("phonePower", new { idle = false });
        Assert.True(await Eventually.TrueAsync(() => phone.History.Skip(before).Any(m => m.Type == "deckState")));
    }

    /// <summary>One hour with nothing happening, 600 times as fast: 6 s awake (what a sleeping phone used to get), 6 s idle.</summary>
    [Fact]
    public async Task An_hour_asleep_is_sixty_pings_and_nothing_else()
    {
        await using var host = new TestHost(space: Quick(new FakeActivity(), new FakeLook(), 50)); // 30 s / 600
        host.Core.Aim.SetScreens([Screen("One")]);
        await using var phone = await host.ConnectPhoneAsync();
        await phone.WaitForAsync("look");
        await Task.Delay(500);
        int Others(int from) => phone.History.Skip(from).Count(m => m.Type != "ping");

        var start = phone.History.Count;
        await Task.Delay(TimeSpan.FromSeconds(6));
        var awake = Others(start);
        await GoIdleAsync(host, phone);
        start = phone.History.Count;
        await Task.Delay(TimeSpan.FromSeconds(6));
        var asleep = Others(start);
        TestContext.Current.TestOutputHelper?.WriteLine($"by itself in an hour, besides pings: {awake} before, {asleep} asleep");
        Assert.InRange(awake, 60, 125);
        Assert.Equal(0, asleep);

        // The pings of that hour, on the fake clock (the phone answers each one).
        var s = new Sim { Idle = true };
        for (var i = 0; i < 60; i++) { s.LastActivity = s.Now; s.RunFor(TimeSpan.FromMinutes(1)); }
        Assert.InRange(s.Pings.Count, 50, 60);
        TestContext.Current.TestOutputHelper?.WriteLine($"pings in that hour: {s.Pings.Count}");
    }

    [Fact]
    public void A_beacon_for_other_computers_goes_out_rarely_while_the_phone_sleeps()
    {
        var usual = HIB.Core.Space.PeerBeacon.PeriodicInterval;
        Assert.Equal(TimeSpan.FromSeconds(10), PhonePower.BeaconInterval(false, usual)); // 360 an hour
        Assert.Equal(TimeSpan.FromMinutes(5), PhonePower.BeaconInterval(true, usual)); // 12 an hour
    }
}
