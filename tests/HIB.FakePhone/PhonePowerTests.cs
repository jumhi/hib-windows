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
        Assert.Contains(host.Core.LogLines, l => l.EndsWith("[phone] idle: pings every 60 s"));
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
        Assert.Contains(host.Core.LogLines, l => l.EndsWith("[phone] awake: pings every 0.3 s"));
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
}
