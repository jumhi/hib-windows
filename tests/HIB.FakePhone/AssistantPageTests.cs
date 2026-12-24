using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HIB.Features.PhoneAgent;
using HIB.ViewModels;
using HIB.Views;
using HIB.Views.Controls;

namespace HIB.FakePhone;

/// <summary>The Assistant page: a conversation with the one place to begin at the bottom, the last ones at the side, and its memory.</summary>
[Collection(nameof(Alone))]
public class AssistantPageTests
{
    static PhoneAgentViewModel Page(DeskHarness h) => (PhoneAgentViewModel)h.Main.CurrentContent!;
    static IEnumerable<T> Seen<T>(DeskHarness h) where T : Control => h.Window.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);
    static async Task For(Func<bool> yes) { await RoamUiTests.PumpUntil(yes, 6000); Assert.True(yes()); }
    static async Task Rest(DeskHarness h)
    {
        for (var i = 0; i < 12; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await RoamUiTests.PumpUntil(() => false, 30); }
        h.Settle(20);
    }
    static async Task Shot(DeskHarness h, string name) { await Rest(h); foreach (var o in Seen<TalkOrb>(h)) o.Settle(1.4); await Rest(h); h.Shot(name); }

    /// <summary>A few conversations from the last days, made up.</summary>
    static void Fill(DeskHarness h, params (string Ask, string End, double DaysAgo)[] all)
    {
        var path = Path.Combine(h.Host.Core.Options.DataDir, "talks.json");
        var list = all.Select((a, i) => new PastTalk("t" + i, [new(TalkWho.You, a.Ask, DateTime.Now.AddDays(-a.DaysAgo)), new(TalkWho.Answer, a.End, DateTime.Now.AddDays(-a.DaysAgo))]) { Ai = "Test" });
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(list));
    }
    static readonly (string, string, double)[] Some =
    [
        ("Find the budget for the kitchen", "It is Kitchen budget.xlsx on your desktop, from Tuesday. The total is 18,400.", 0.001),
        ("Can you please write to Ali that I'll be ten minutes late?", "Sent on WhatsApp: “Running ten minutes late, sorry!”", 0.002),
        ("Turn the holiday pictures into a zip and send it to the MacBook", "Done. Holiday.zip is in the Downloads there.", 1.1),
        ("What was the name of the restaurant my sister wrote about?", "Lantern House. She wrote about it on Sunday.", 1.3),
        ("Open the slides for Monday", "They are open.", 4),
    ];

    static async Task<(DeskHarness H, AskRelayTests.Model Model)> StartAsync(Size? size = null, params (string, object)[] turns)
    {
        var h = await DeskHarness.StartAsync(size, before: null);
        var a = h.Features!.Agent;
        a.Keys.Save("made-up-key-for-tests", PhoneAgentProvider.Gemini); // into this test's own folder
        var model = new AskRelayTests.Model(turns);
        (a.ClientFactory, a.SettleDelay) = ((_, _) => model, TimeSpan.Zero);
        return (h, model);
    }

    [AvaloniaFact]
    public async Task A_conversation_can_be_had_and_gone_back_to()
    {
        var (h, model) = await StartAsync(null, ("done", new { summary = "It is Kitchen budget.xlsx on your desktop, from Tuesday." }), ("done", new { summary = "Sent." }), ("done", new { summary = "19:40." }));
        await using var _ = h;
        Fill(h, Some);
        h.Go("agent");
        var p = Page(h);
        Assert.True(p is { ShowTalk: true, IsNew: true, IsEmpty: true, NeedsKey: false });
        Assert.Equal(["Today", "Find the budget for the kitchen", "Write to Ali that I'll be ten minutes late?"], p.Past.Take(3).Select(r => r.Text));
        Assert.Equal("Go on with “Find the budget for the kitchen”", p.Last!.Text);
        await Shot(h, "talk-start");

        p.Agent.Prompt = "Find the kitchen budget";
        p.RunCommand.Execute(null);
        Assert.Equal("", p.Agent.Prompt);
        await For(() => p.Lines.Count == 2 && !p.Agent.IsRunning);
        Assert.Equal(["Find the kitchen budget", "It is Kitchen budget.xlsx on your desktop, from Tuesday."], p.Lines.Select(l => l.Text));
        Assert.True(p.Past[1].IsOn);
        var first = p.Lines[0];
        p.Agent.Prompt = "Send it to Ali";
        p.RunCommand.Execute(null);
        await For(() => p.Lines.Count == 4 && !p.Agent.IsRunning);
        Assert.Same(first, p.Lines[0]); // what stands there stays there
        Assert.Contains("GOES ON", model.Intro);
        await Shot(h, "talk-lines");

        // Back to an older one: its lines are there, and the assistant knows what it was about.
        p.Past.Single(r => r.Text.StartsWith("Open the slides")).OpenCommand.Execute(null);
        await For(() => p.Lines.Count == 2);
        p.Agent.Prompt = "When are they?";
        p.RunCommand.Execute(null);
        await For(() => p.Lines.Count == 4 && !p.Agent.IsRunning);
        Assert.Contains("Open the slides for Monday", model.Intro);
        Assert.DoesNotContain("Kitchen", model.Intro);
        Assert.StartsWith("Open the slides", p.Past[1].Text); // the newest now
        p.Past[1].DeleteCommand.Execute(null);
        await For(() => p.IsNew && p.Lines.Count == 0);
        p.NewTalkCommand.Execute(null);
        Assert.True(p.IsEmpty);
    }

    [AvaloniaFact]
    public async Task What_it_does_is_seen_and_what_it_did_can_be_opened()
    {
        var (h, _) = await StartAsync(null, ("request_confirmation", new { summary = "Send “Running ten minutes late, sorry!” to Ali?" }), ("done", new { summary = "Sent on WhatsApp." }));
        await using var _2 = h;
        Fill(h, Some);
        h.Go("agent");
        var p = Page(h);
        p.Agent.Prompt = "Write to Ali that I'll be ten minutes late";
        p.RunCommand.Execute(null);
        await For(() => p.HasConfirmation);
        Assert.False(p.Works);
        await Shot(h, "talk-asks");
        Assert.Contains(Seen<Button>(h), b => b.Content as string == "Yes, do it");
        p.ApproveCommand.Execute(null);
        await For(() => !p.Agent.IsRunning);
        p.Agent.Steps.Insert(1, new(PhoneAgentStepKind.Action, "Open WhatsApp on the phone") { Thumbnail = FeatureIntegrationTests.SamplePng() });
        p.Agent.Steps.Insert(2, new(PhoneAgentStepKind.Action, "Tap “Ali”", "Chat list, first row") { Thumbnail = FeatureIntegrationTests.SamplePng() });
        await For(() => p.DidShown);
        Assert.Equal("What it did, in 2 steps", p.DidWords);
        p.ToggleStepsCommand.Execute(null);
        await Rest(h);
        Assert.Contains(Seen<TextBlock>(h), t => t.Text == "Tap “Ali”");
        Assert.Equal(2, Seen<Image>(h).Count(i => i.Source is not null && i.Bounds.Height > 40));
        await Shot(h, "talk-did");
        p.NewTalkCommand.Execute(null);
        await For(() => !p.DidShown);
    }

    sealed class Slow : IPhoneAgentModelClient
    {
        public string ProviderName => "Test";
        public readonly TaskCompletionSource Until = new();
        public void Begin(string system, IReadOnlyList<PhoneAgentToolSpec> tools, string intro, PhoneAgentScreen? screen, string tree) { }
        public async Task<PhoneAgentTurn> NextTurnAsync(PhoneAgentEffort effort, CancellationToken ct) { await Until.Task.WaitAsync(ct); return new("", [], PhoneAgentTurnEnd.EndTurn, default!); }
        public void AddToolResults(IReadOnlyList<PhoneAgentToolReply> replies, Func<PhoneAgentScreen, string> tree) { }
        public void AddNudge(IReadOnlyList<PhoneAgentToolCall> calls, string message) { }
    }

    [AvaloniaFact]
    public async Task While_it_works_something_moves_and_stop_is_there()
    {
        var (h, _) = await StartAsync();
        await using var _2 = h;
        Fill(h, Some);
        var slow = new Slow();
        h.Features!.Agent.ClientFactory = (_, _) => slow;
        h.Go("agent");
        var p = Page(h);
        p.Agent.Prompt = "What is open on the MacBook?";
        p.RunCommand.Execute(null);
        await For(() => p.Agent.IsRunning && p.Lines.Count == 1);
        p.Agent.Steps.Add(new(PhoneAgentStepKind.Action, "Looking at MacBook Pro") { Thumbnail = FeatureIntegrationTests.SamplePng(320, 200) });
        await For(() => p.HasPicture);
        Assert.Equal("Looking at MacBook Pro", p.Doing);
        await Shot(h, "talk-works");
        // Another conversation is looked at meanwhile: it says which one it is at.
        p.Past.Single(r => r.Text.StartsWith("Find the budget")).OpenCommand.Execute(null);
        await For(() => p.Lines.Count == 2 && p.DoingElsewhere == "What is open on the MacBook?");
        p.StopCommand.Execute(null);
        await For(() => !p.Agent.IsRunning);
        Assert.Equal(2, p.Lines.Count); // its end belongs to the other one
        Assert.Equal("Stopped.", p.Agent.Talks.Past[0].Lines[^1].Text);
    }

    [AvaloniaFact]
    public async Task Talking_shows_what_it_hears_mutes_counts_down_and_leaves()
    {
        var (h, _) = await StartAsync(null, ("done", new { summary = "Three windows: Notes, Mail and a browser." }));
        await using var _2 = h;
        var (mic, ears, mouth) = (new FakeMic(), new FakeEars("What is open on the MacBook?"), new FakeMouth { Until = new() });
        (h.Host.Core.Options.Talk.Microphone, h.Host.Core.Options.Talk.Ears, h.Host.Core.Options.Talk.Mouth) = (() => mic, ears, () => mouth);
        Fill(h, Some);
        h.Go("agent");
        var p = Page(h);
        var orb = Seen<TalkOrb>(h).Single();
        Assert.True(orb.Bounds.Width >= 96); // big
        p.ToggleTalkCommand.Execute(null);
        await For(() => p.TalkWords == "I'm listening");
        Assert.True(mic.IsOpen);
        mic.Hears(0.002, 0.4);
        mic.Hears(0.1, 0.6);
        await For(() => p.TalkWords == "Go on" && orb.Level > 0.5);
        await Shot(h, "talk-hears");
        mic.Hears(0.002, 1.7);
        await RoamUiTests.PumpUntil(() => p.TalkWords == "Speaking", 3000);
        Assert.True(p.TalkWords == "Speaking", $"{p.Talk.Phase} {p.Talk.Problem} {ears.Heard.Count} {p.Agent.IsRunning} {p.Agent.Steps.Count} {mouth.Said.Count}");
        Assert.False(mic.IsOpen);
        Assert.Equal(["What is open on the MacBook?", "Three windows: Notes, Mail and a browser."], p.Lines.Select(l => l.Text));
        await Shot(h, "talk-speaks");
        // The desk says that it listens, and ends it.
        h.Go("desk");
        Assert.Equal("Your assistant is listening", h.Main.News);
        h.Go("agent");
        mouth.Until!.SetResult();
        await For(() => mic.IsOpen);
        p.MuteCommand.Execute(null);
        await For(() => p.TalkWords.StartsWith("Muted"));
        Assert.False(mic.IsOpen);
        Assert.Equal("Listen again", p.MuteName);
        await Shot(h, "talk-muted");
        p.MuteCommand.Execute(null);
        p.LeaveIndex = 0; // ten seconds
        await RoamUiTests.PumpUntil(() => p.IsLeaving, 9000);
        Assert.Matches("Leaving in [1-5]", p.TalkWords);
        await Shot(h, "talk-leaving");
        p.StayCommand.Execute(null);
        await For(() => !p.IsLeaving);
        // Nobody is listened to behind a closed window.
        h.Main.StopTalking();
        await For(() => !p.Talk.IsOn);
        Assert.False(mic.IsOpen);
    }

    [AvaloniaFact]
    public async Task Memory_is_read_put_right_and_forgotten()
    {
        var (h, _) = await StartAsync();
        await using var _2 = h;
        var m = h.Features!.Agent.Habits;
        foreach (var n in new[] { "My sister is called Sara", "I like short answers", "The project folder is on the office computer" }) m.Remember(n);
        m.Rules = "Use Outlook for email.";
        m.Add("Tell me what is in my calendar", 8, 0, [1, 2, 3, 4, 5], null);
        h.Go("agent.memory");
        var p = Page(h);
        await For(() => p.Notes.Count == 3);
        Assert.Equal("The project folder is on the office computer", p.Notes[0].Text); // the newest first
        await Shot(h, "talk-memory");
        p.Notes[2].EditCommand.Execute(null);
        p.Notes[2].Words = "My sister is called Sarah";
        await Shot(h, "talk-memory-edit");
        p.Notes[2].SaveCommand.Execute(null);
        await For(() => p.Notes[2].Text == "My sister is called Sarah" && !p.Notes[2].IsEditing);
        p.Adding = "the PIN is 4711";
        p.AddNoteCommand.Execute(null);
        Assert.Contains("never remembered", p.MemoryNo);
        Assert.Equal("the PIN is 4711", p.Adding);
        p.Adding = "I park on level 3";
        p.AddNoteCommand.Execute(null);
        await For(() => p.Notes.Count == 4 && p.MemoryNo is null && p.Adding == "");
        p.Notes[1].ForgetCommand.Execute(null);
        await For(() => p.Notes.Count == 3);
        p.Routines[0].IsOn = false;
        Assert.False(m.Routines[0].On);
        p.AskClearCommand.Execute(null);
        Assert.Equal("Forget all 3 things it remembers?", p.ClearWords);
        Assert.NotEmpty(m.Notes); // only after it was said twice
        p.ClearNotesCommand.Execute(null);
        await For(() => p.NoNotes);
        Assert.Empty(m.Notes);
        Assert.Equal("Use Outlook for email.", m.Rules);
        h.Go("agent.key");
        await Shot(h, "talk-key");
        h.Go("agent");
        Assert.True(p.ShowTalk);
    }

    [AvaloniaFact]
    public async Task What_follows_him_is_offered_large_enough_for_two_steps_away()
    {
        static async Task<Size> Of(double size, string? name)
        {
            var took = false;
            var w = new HintPillWindow("Continue from Studio Mac: example.org", Icons.Globe, "Continue", false, () => took = true, () => { }, size);
            w.Show();
            for (var i = 0; i < 30; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await RoamUiTests.PumpUntil(() => false, 30); }
            if (name is not null && Environment.GetEnvironmentVariable("HIB_DESIGN_DIR") is { } dir) w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
            w.Main!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(took);
            var s = w.Bounds.Size;
            w.Close();
            return s;
        }
        var (usual, large) = (await Of(1, null), await Of(1.5, "follow-pill"));
        Assert.InRange(large.Width / usual.Width, 1.4, 1.6);
    }

    [AvaloniaFact]
    public async Task In_a_small_window_the_earlier_ones_come_when_they_are_asked_for()
    {
        var (h, _) = await StartAsync(new Size(820, 560));
        await using var _2 = h;
        Fill(h, Some);
        h.Go("agent");
        await Shot(h, "talk-narrow");
        var view = Seen<PhoneAgentView>(h).Single();
        var side = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Side");
        Assert.False(side.IsVisible);
        Seen<Button>(h).Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Earlier conversations").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Shot(h, "talk-narrow-earlier");
        Assert.True(side.IsVisible);
        Page(h).Past.First(r => r.IsTalk).OpenCommand.Execute(null);
        await For(() => !side.IsVisible && Page(h).Lines.Count == 2);
    }
}
