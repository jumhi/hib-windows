using HIB.Features;
using HIB.Features.Abstractions;
using HIB.Features.Adb;
using HIB.Features.PhoneAgent;

namespace HIB.FakePhone;

/// <summary>Memory, the user's own rules and routines (docs/SPACE.md §25). The same cases as the Mac's AssistantHabitsTests.swift.</summary>
[Collection(nameof(Alone))]
public class AssistantHabitsTests
{
    static DateTime At(int d, int h, int m) => new(2026, 12, d, h, m, 0); // the 23rd is a Wednesday

    [Fact]
    public void Remembers_what_it_may()
    {
        var store = new InMemorySettingsStore();
        var h = new AssistantHabits(store);
        Assert.Null(h.Remember("  My PC  means\nJARVIS "));
        Assert.Null(h.Remember("my pc means jarvis"));
        Assert.Equal(["My PC means JARVIS"], h.Notes);
        Assert.NotNull(h.Remember(" a "));
        foreach (var s in new[] { "My password is hunter2", "The PIN is 4711", "Card 4111 1111 1111 1111", "account 0123-4567-8901", "key AIzaMadeUpKeyForTests000000000000", "كلمة السر هي وردة" }) Assert.NotNull(h.Remember(s));
        foreach (var s in new[] { "Meetings are at 10:30 in room 204", "My flight is EK201 on 24 December", @"The project is in C:\Users\me\Documents\a-very-long-name-2026", "Call Sara at 050 123 4567" }) Assert.Null(h.Remember(s));
        Assert.Equal(5, new AssistantHabits(store).Notes.Count); // still there after a restart
        Assert.Empty(h.Forget("banana"));
        Assert.Empty(h.Forget(""));
        Assert.Equal(["My PC means JARVIS"], h.Forget("pc jarvis"));
        h.Rules = "Use Outlook for email.";
        Assert.Contains("Outlook", h.Prompt);
        Assert.Contains("never lift a safety rule", h.Prompt);
        Assert.Contains("- Call Sara", h.Prompt);
        Assert.Equal("", MemoryRules.Prompt(" ", []));
        Assert.NotNull(MemoryRules.Add("one more", Enumerable.Range(0, 60).Select(i => "note " + i).ToList()).No);
    }

    [Fact]
    public void Knows_when_a_routine_is_due()
    {
        Assert.Equal((8, 5), Routine.Time("08:05"));
        foreach (var t in new[] { "24:00", "8", "x:y", "8:60" }) Assert.Null(Routine.Time(t));
        Assert.Equal([1, 3], Routine.When("mon, wed")!.Value.Days);
        Assert.Equal([1, 5], Routine.When("Monday and Friday")!.Value.Days);
        Assert.Equal(At(24, 0, 0), Routine.When("2026-12-24")!.Value.Once);
        Assert.Null(Routine.When("sometimes"));
        Assert.Null(Routine.When("2026-02-31"));

        var r = new Routine("r1", "Show my calendar", 8, 0, []);
        Assert.Equal(At(23, 8, 0), r.Next(At(23, 7, 0)));
        Assert.Equal(At(24, 8, 0), r.Next(At(23, 8, 0)));
        Assert.True(r.Due(At(23, 7, 59), At(23, 8, 0)));
        Assert.False(r.Due(At(23, 8, 0), At(23, 8, 1)));
        Assert.True(r.Due(At(23, 3, 0), At(23, 8, 40)));   // a short nap: still done
        Assert.False(r.Due(At(22, 3, 0), At(23, 11, 0)));  // slept through: let go
        Assert.False((r with { Last = At(23, 8, 0) }).Due(At(23, 7, 59), At(23, 8, 0).AddSeconds(20)));
        Assert.Equal(At(28, 9, 30), new Routine("r2", "x", 9, 30, [1]).Next(At(23, 7, 0)));
        var once = new Routine("r3", "x", 9, 30, [], At(24, 0, 0));
        Assert.Equal(At(24, 9, 30), once.Next(At(23, 7, 0)));
        Assert.Null(once.Next(At(24, 10, 0)));
        Assert.Equal("once, on 2026-12-24 at 09:30", once.Says());
        Assert.Null((once with { On = false }).Next(At(23, 7, 0)));

        var h = new AssistantHabits(new InMemorySettingsStore());
        h.Add("daily", 8, 0, [], null);
        h.Add("once", 8, 0, [], At(23, 0, 0));
        Assert.Equal(2, h.Take(At(23, 7, 59), At(23, 8, 0)).Count);
        Assert.Equal("daily", Assert.Single(h.Routines).Text);
        Assert.Empty(h.Take(At(23, 8, 0), At(23, 8, 1)));
    }

    static (PhoneAgentController Agent, AskRelayTests.Model Model) New(params (string, object)[] turns)
    {
        HibFeatures.UiDispatcher = null;
        var model = new AskRelayTests.Model(turns);
        var store = new InMemorySettingsStore();
        var keys = new ApiKeyStore(Path.Combine(Path.GetTempPath(), "hib-habits-" + Guid.NewGuid()));
        keys.Save("made-up-key-for-tests", PhoneAgentProvider.Gemini);
        return (new PhoneAgentController(new AdbService(new AdbLocator(), store), null, store, keys) { Computers = new AskRelayTests.OnlyHere(), ClientFactory = (_, _) => model, SettleDelay = TimeSpan.Zero }, model);
    }
    static async Task Until(Func<bool> f) { for (var i = 0; i < 400 && !f(); i++) await Task.Delay(10); Assert.True(f()); }

    [Fact]
    public async Task A_routine_is_always_asked_and_what_is_remembered_reaches_the_model()
    {
        var (a, m) = New(("remember", new { note = "My PC means JARVIS" }), ("routine", new { action = "add", what = "Show my calendar", time = "08:00", days = "weekdays" }), ("done", new { summary = "ok" }));
        a.Settings.Trusted = true;
        a.Prompt = "remember it";
        a.Run();
        await Until(() => a.PendingConfirmation is not null);
        Assert.Contains("Show my calendar", a.PendingConfirmation);
        Assert.False(a.CanAlways);
        Assert.Empty(a.Habits.Routines);
        a.ResolveConfirmation(true);
        await Until(() => !a.IsRunning);
        Assert.Equal("Mon, Tue, Wed, Thu, Fri at 08:00", Assert.Single(a.Habits.Routines).Says());
        a.Prompt = "again";
        a.Run();
        await Until(() => !a.IsRunning);
        Assert.Contains("- My PC means JARVIS", m.Told);
    }

    [Fact]
    public async Task Does_it_by_itself_and_tells()
    {
        var (a, m) = New(("done", new { summary = "Two meetings today." }));
        var now = At(23, 7, 59);
        var news = new List<(string, string)>();
        var clock = new RoutineClock(a, (t, b) => news.Add((t, b)), () => now);
        a.Habits.Add("Show my calendar", 8, 0, [], null);
        a.Prompt = "half a sen";
        clock.Tick();
        Assert.False(a.IsRunning);
        now = At(23, 8, 0);
        clock.Tick();
        await Until(() => !a.IsRunning && a.Steps.Any(s => s.Kind == PhoneAgentStepKind.Done));
        Assert.Contains("Show my calendar", m.Intro);
        Assert.Equal("half a sen", a.Prompt);
        clock.Tick();
        Assert.Equal(("Show my calendar", "Two meetings today."), Assert.Single(news));
        now = At(23, 8, 1);
        clock.Tick();
        Assert.False(a.IsRunning);
    }

    [Fact]
    public async Task Lets_go_when_nobody_answers()
    {
        var (a, _) = New(("ask_user", new { question = "Which one?" }));
        var now = At(23, 7, 59);
        var news = new List<(string, string)>();
        var clock = new RoutineClock(a, (t, b) => news.Add((t, b)), () => now);
        a.Habits.Add("Show my calendar", 8, 0, [], null);
        clock.Tick();
        now = At(23, 8, 0);
        clock.Tick();
        await Until(() => a.PendingQuestion is not null);
        clock.Tick();
        now = now.AddMinutes(9);
        clock.Tick();
        Assert.True(a.IsRunning);
        now = now.AddMinutes(2);
        clock.Tick();
        await Until(() => !a.IsRunning);
        clock.Tick();
        Assert.Single(news);
    }
}
