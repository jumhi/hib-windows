using HIB.Features.Adb;

namespace HIB.Features.Tests;

/// <summary>Computers watch for phone copies too (docs/SPACE.md §16.5): the rules on a fake clock, then the watcher with a fake adb.</summary>
public class ClipboardLogWatcherTests
{
    const string Denial = "E/ClipboardService( 1534): Denying clipboard access to com.sameerasw.airsync, application is not in focus nor is it a system service for user 0";
    static readonly DateTime T0 = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Matches_only_hib_being_refused()
    {
        Assert.True(ClipPokeRules.IsDenial(Denial));
        Assert.True(ClipPokeRules.IsDenial("Denying clipboard access to com.sameerasw.airsync"));
        // Another app being refused, or one whose package only starts like H.I.B's.
        Assert.False(ClipPokeRules.IsDenial("E/ClipboardService( 1534): Denying clipboard access to com.google.android.gm, application is not in focus"));
        Assert.False(ClipPokeRules.IsDenial("E/ClipboardService( 1534): Denying clipboard access to com.sameerasw.airsyncx, application is not in focus"));
        Assert.False(ClipPokeRules.IsDenial("E/ClipboardService( 1534): Denying clipboard access to com.sameerasw.airsync.other, application is not in focus"));
        // Case-sensitive; other ClipboardService chatter; nothing.
        Assert.False(ClipPokeRules.IsDenial("denying clipboard access to com.sameerasw.airsync"));
        Assert.False(ClipPokeRules.IsDenial("I/ClipboardService( 1534): setPrimaryClip from com.sameerasw.airsync"));
        Assert.False(ClipPokeRules.IsDenial("--------- beginning of main"));
        Assert.False(ClipPokeRules.IsDenial(""));
        Assert.False(ClipPokeRules.IsDenial(null));
    }

    [Fact]
    public void Logcat_command_is_the_contract_one()
    {
        Assert.Equal(new[] { "-s", "10.0.0.5:41000", "logcat", "-v", "brief", "-T", "1", "ClipboardService:V", "*:S" },
            ClipPokeRules.LogcatArgs("10.0.0.5:41000"));
    }

    [Fact]
    public void Lines_in_the_first_750_ms_are_the_old_tail()
    {
        var r = new ClipPokeRules();
        r.ReaderStarted(T0);
        Assert.Equal((false, false), r.OnLine(Denial, T0));
        Assert.Equal((false, false), r.OnLine(Denial, T0.AddMilliseconds(749)));
        Assert.True(r.OnLine(Denial, T0.AddMilliseconds(750)).Poke);

        // A restarted reader warms up again.
        r.ReaderStarted(T0.AddSeconds(10));
        Assert.False(r.OnLine(Denial, T0.AddSeconds(10.5)).Poke);
        Assert.True(r.OnLine(Denial, T0.AddSeconds(10.8)).Poke);
    }

    [Fact]
    public void At_most_one_poke_per_700_ms()
    {
        var r = new ClipPokeRules();
        r.ReaderStarted(T0);
        var t = T0.AddSeconds(1);
        Assert.True(r.OnLine(Denial, t).Poke);
        Assert.False(r.OnLine(Denial, t.AddMilliseconds(1)).Poke);   // Android logs a denial several times per copy
        Assert.False(r.OnLine(Denial, t.AddMilliseconds(699)).Poke);
        Assert.True(r.OnLine(Denial, t.AddMilliseconds(700)).Poke);
        Assert.False(r.OnLine(Denial, t.AddMilliseconds(1000)).Poke);
        Assert.True(r.OnLine(Denial, t.AddMilliseconds(1400)).Poke);
        // Other lines never poke nor use up the gap.
        Assert.False(r.OnLine("Denying clipboard access to com.example.notes", t.AddMilliseconds(2200)).Poke);
        Assert.True(r.OnLine(Denial, t.AddMilliseconds(2200)).Poke);
    }

    [Fact]
    public void Log_line_at_most_once_a_minute()
    {
        var r = new ClipPokeRules();
        r.ReaderStarted(T0);
        var logs = new List<DateTime>();
        var pokes = 0;
        for (var ms = 1000; ms <= 150_000; ms += 1000) // a denial every second for 2½ minutes
        {
            var t = T0.AddMilliseconds(ms);
            var (poke, log) = r.OnLine(Denial, t);
            if (poke) pokes++;
            if (log) logs.Add(t);
        }
        Assert.Equal(150, pokes);
        Assert.Equal(new[] { T0.AddSeconds(1), T0.AddSeconds(61), T0.AddSeconds(121) }, logs);
    }

    [Fact]
    public void Restart_backs_off_from_2_s_to_30_s()
    {
        var r = new ClipPokeRules();
        var t = T0;
        var waits = new List<double>();
        for (var i = 0; i < 7; i++)
        {
            var started = t;
            t = t.AddSeconds(1); // adb exits after a second
            var wait = r.ReaderExited(started, t);
            waits.Add(wait.TotalSeconds);
            t += wait;
        }
        Assert.Equal(new double[] { 2, 4, 8, 16, 30, 30, 30 }, waits);

        // A reader that ran a good while starts the back-off over…
        Assert.Equal(2, r.ReaderExited(t, t.AddMinutes(5)).TotalSeconds);
        Assert.Equal(4, r.ReaderExited(t, t.AddSeconds(1)).TotalSeconds);
        // …and so does a new ADB connection.
        r.ResetBackoff();
        Assert.Equal(2, r.ReaderExited(t, t.AddSeconds(1)).TotalSeconds);
    }

    // ---------------- the watcher, with a scripted reader instead of adb ----------------

    sealed class Rig
    {
        public readonly FakeAdb Fake = new();
        public readonly AdbService Adb;
        public readonly FakePhoneLink Link = new() { IsConnected = true };
        public readonly ClipboardLogWatcher Watcher;
        public DateTime Now = T0;
        public readonly List<IReadOnlyList<string>> Runs = new();
        public readonly List<TimeSpan> Waits = new();
        public readonly List<string> Log = new();
        /// <summary>What run #n (1-based) does: feed lines, then return (adb exited) or hold until stopped.</summary>
        public Func<int, Action<string>, bool> Script = (_, _) => true;
        public int Live;

        public Rig()
        {
            Adb = Fake.Service();
            Watcher = new ClipboardLogWatcher(Adb, Link, () => Now)
            {
                Runner = async (args, onLine, ct) =>
                {
                    int n;
                    lock (Runs) { Runs.Add(args); n = Runs.Count; }
                    var hold = Script(n, onLine);
                    if (!hold) return;
                    Interlocked.Increment(ref Live);
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    finally { Interlocked.Decrement(ref Live); }
                },
                Delay = (t, ct) => { lock (Waits) Waits.Add(t); return Task.CompletedTask; },
            };
            Watcher.Log += Log.Add;
        }

        public int RunCount { get { lock (Runs) return Runs.Count; } }
        public int PokeCount { get { lock (Link.Sent) return Link.Sent.Count(s => s.Type == "clipPoke"); } }
    }

    static async Task Until(Func<bool> cond)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!cond() && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.True(cond());
    }

    [Fact]
    public async Task Runs_only_while_adb_is_connected()
    {
        var r = new Rig();
        r.Watcher.Start();
        await Task.Delay(50);
        Assert.Equal(0, r.RunCount); // no ADB yet

        r.Adb.MarkConnected("10.0.0.5", 41000, "ok");
        await Until(() => r.Live == 1);
        Assert.Equal(ClipPokeRules.LogcatArgs("10.0.0.5:41000"), r.Runs[0]);
        Assert.Equal("10.0.0.5:41000", r.Watcher.WatchingSerial);

        await r.Adb.DisconnectAsync();
        await Until(() => r.Live == 0);
        Assert.Null(r.Watcher.WatchingSerial);
        Assert.Equal(1, r.RunCount);

        // A new connection (new port) starts a new reader; disposing stops it.
        r.Adb.MarkConnected("10.0.0.5", 42000, "ok");
        await Until(() => r.Live == 1);
        Assert.Equal(ClipPokeRules.LogcatArgs("10.0.0.5:42000"), r.Runs[1]);
        r.Watcher.Dispose();
        await Until(() => r.Live == 0);
    }

    [Fact]
    public async Task Restarts_with_back_off_while_adb_stays_connected()
    {
        var r = new Rig { Script = (n, _) => n >= 7 }; // adb exits six times, then keeps running
        r.Adb.MarkConnected("10.0.0.5", 41000, "ok");
        r.Watcher.Start();
        await Until(() => r.Live == 1);
        Assert.Equal(7, r.RunCount);
        Assert.Equal(new double[] { 2, 4, 8, 16, 30, 30 }, r.Waits.Select(w => w.TotalSeconds));
        r.Watcher.Dispose();
        await Until(() => r.Live == 0);
    }

    [Fact]
    public async Task Denial_lines_become_clip_pokes_with_the_gap_and_warmup()
    {
        var r = new Rig();
        r.Script = (n, line) =>
        {
            line(Denial);                         // the old tail, at the reader's start
            r.Now = T0.AddSeconds(1);
            line(Denial);                         // a copy → poke
            line(Denial);                         // same copy, logged twice → no
            line("E/ClipboardService( 1534): Denying clipboard access to com.example.notes, application is not in focus");
            r.Now = T0.AddSeconds(1.7);
            line(Denial);                         // next copy → poke
            return true;
        };
        r.Adb.MarkConnected("10.0.0.5", 41000, "ok");
        r.Watcher.Start();
        await Until(() => r.Live == 1);
        Assert.Equal(2, r.PokeCount);
        Assert.All(r.Link.Sent, s => Assert.Equal(("clipPoke", "{}"), s));
        Assert.Equal(new[] { "[clip] poke from adb" }, r.Log); // once, not per line
        r.Watcher.Dispose();
    }

    [Fact]
    public async Task No_poke_while_the_phone_link_is_down()
    {
        var r = new Rig();
        r.Link.IsConnected = false;
        r.Script = (_, line) => { r.Now = T0.AddSeconds(5); line(Denial); return true; };
        r.Adb.MarkConnected("10.0.0.5", 41000, "ok");
        r.Watcher.Start();
        await Until(() => r.Live == 1);
        Assert.Equal(0, r.PokeCount);
        Assert.Empty(r.Log);
        r.Watcher.Dispose();
    }

    [Fact]
    public async Task The_reader_rests_while_the_phone_sleeps()
    {
        var r = new Rig();
        var idle = false;
        r.Watcher.PhoneIdle = () => idle;
        r.Watcher.Start();
        r.Adb.MarkConnected("10.0.0.5", 41000, "ok");
        await Until(() => r.Live == 1);

        idle = true;
        r.Watcher.PhoneIdleChanged();
        await Until(() => r.Live == 0);
        Assert.Null(r.Watcher.WatchingSerial);
        await Task.Delay(100);
        Assert.Equal(1, r.RunCount); // and no restarts

        idle = false;
        r.Watcher.PhoneIdleChanged();
        await Until(() => r.Live == 1);
        Assert.Equal(2, r.RunCount);
        r.Watcher.Dispose();
        await Until(() => r.Live == 0);
    }
}
