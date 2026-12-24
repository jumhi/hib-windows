using System.Text.Json.Nodes;
using HIB.Core.Assistant;
using HIB.Features;
using HIB.Features.Abstractions;
using HIB.Features.Adb;
using HIB.Features.PhoneAgent;

namespace HIB.FakePhone;

/// <summary>What is asked on the phone is done by this PC's assistant (docs/SPACE.md §24.3).</summary>
[Collection(nameof(Alone))]
public class AskRelayTests
{
    internal sealed class Model(params (string Name, object Input)[] turns) : IPhoneAgentModelClient
    {
        int _next;
        public string Intro = "", Told = "";
        public readonly List<string> Replies = [];
        public string ProviderName => "Test";
        public void Begin(string system, IReadOnlyList<PhoneAgentToolSpec> tools, string intro, PhoneAgentScreen? screen, string tree) => (Intro, Told) = (intro, system);
        public Task<PhoneAgentTurn> NextTurnAsync(PhoneAgentEffort effort, CancellationToken ct)
        {
            if (_next >= turns.Length) return Task.FromResult(new PhoneAgentTurn("All done.", [], PhoneAgentTurnEnd.EndTurn, default!));
            var (name, input) = turns[_next++];
            var o = (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(input)!;
            return Task.FromResult(new PhoneAgentTurn("", [new PhoneAgentToolCall($"c{_next}", name, o)], PhoneAgentTurnEnd.ToolUse, default!));
        }
        public void AddToolResults(IReadOnlyList<PhoneAgentToolReply> replies, Func<PhoneAgentScreen, string> tree) => Replies.AddRange(replies.Select(r => r.Text));
        public void AddNudge(IReadOnlyList<PhoneAgentToolCall> calls, string message) { }
    }

    internal sealed class OnlyHere : IAgentComputers
    {
        public IReadOnlyList<AgentComputer> All() => [new("", "Desk PC", "windows", true)];
        public Task<JsonObject> DoAsync(string id, string run, string op, JsonObject fields, CancellationToken ct) => Task.FromResult(new JsonObject { ["ok"] = false, ["error"] = "failed" });
        public Task<string?> SendAsync(string path, string id, CancellationToken ct) => Task.FromResult<string?>("no");
        public event Action<string>? Stopped { add { } remove { } }
        public void StepAside() { }
        public void ComeBack() { }
    }

    sealed class Setup : IAsyncDisposable
    {
        public readonly TestHost Host = new(name: "Desk PC");
        public FakePhone Phone = null!;
        public PhoneAgentController Agent = null!;
        public AskRelay Relay = null!;
        public Model Model = null!;

        public static async Task<Setup> New(bool key, params (string, object)[] turns)
        {
            HibFeatures.UiDispatcher = null; // another test's window has nobody left to run it
            var s = new Setup { Model = new Model(turns) };
            var store = new InMemorySettingsStore();
            var keys = new ApiKeyStore(Path.Combine(s.Host.Root, "keys"));
            if (key) keys.Save("made-up-key-for-tests", PhoneAgentProvider.Gemini);
            s.Agent = new PhoneAgentController(new AdbService(new AdbLocator(), store), null, store, keys)
            {
                Computers = new OnlyHere(), ClientFactory = (_, _) => s.Model, SettleDelay = TimeSpan.Zero,
            };
            var gate = new object();
            s.Relay = new AskRelay(s.Host.Core.Bus, s.Agent, a => { lock (gate) a(); }, TimeSpan.FromMilliseconds(20));
            s.Phone = await s.Host.ConnectPhoneAsync();
            return s;
        }

        public Task<DesktopMessage> State(string word) => Phone.WaitForAsync("aiAskState", match: m => m.Data.GetProperty("state").GetString() == word);
        public Task<DesktopMessage> With(string field) => Phone.WaitForAsync("aiAskState", match: m => m.Data.TryGetProperty(field, out _));
        public async ValueTask DisposeAsync() { Relay.Dispose(); Agent.Stop(); await Phone.DisposeAsync(); await Host.DisposeAsync(); }
    }

    [Fact]
    public async Task The_phone_asks_and_sees_how_it_ends()
    {
        await using var s = await Setup.New(true, ("done", new { summary = "Two new chats." }));
        await s.Phone.SendAsync("aiAsk", new { id = "a1", text = "  anything new on my MacBook? " });
        var d = (await s.State("done")).Data;
        Assert.Equal("a1", d.GetProperty("id").GetString());
        var last = d.GetProperty("steps").EnumerateArray().Last();
        Assert.Equal(("done", "Two new chats."), (last.GetProperty("k").GetString(), last.GetProperty("t").GetString()));
        Assert.Contains("anything new on my MacBook?", s.Model.Intro);
        Assert.False(s.Relay.IsOn);
        Assert.Equal("", s.Agent.Prompt); // nothing of it stays in the PC's own field
    }

    [Fact]
    public async Task It_knows_the_person_is_on_the_phone_and_what_was_asked_before_and_the_answer_comes_whole()
    {
        var answer = string.Join(" ", Enumerable.Repeat("A long answer.", 200)); // 2,999 letters
        await using var s = await Setup.New(true, ("done", new { summary = answer }), ("done", new { summary = "Sent." }));
        await s.Phone.SendAsync("aiAsk", new { id = "a1", text = "write me a speech" });
        var d = (await s.State("done")).Data;
        Assert.Equal(answer, d.GetProperty("steps").EnumerateArray().Last().GetProperty("t").GetString());
        Assert.Contains("looking at the phone", s.Model.Told);
        Assert.DoesNotContain("The user is at their PC", s.Model.Told);
        Assert.DoesNotContain("the one the user is at", s.Model.Intro);
        Assert.DoesNotContain("Just before this", s.Model.Intro);
        await s.Phone.SendAsync("aiAsk", new { id = "a2", text = "now send it to Ali" });
        await s.Phone.WaitForAsync("aiAskState", match: m => m.Data.GetProperty("id").GetString() == "a2" && m.Data.GetProperty("state").GetString() == "done");
        Assert.Contains("write me a speech", s.Model.Intro);
        Assert.Contains("A long answer.", s.Model.Intro);
    }

    [Fact]
    public void What_was_asked_before_is_short_and_soon_forgotten()
    {
        var (r, t) = (new RecentAsks(), new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal("", r.Text("Gemini", t));
        for (var i = 0; i < 9; i++) r.Add($"ask {i}", new string('x', 2000), "Gemini", t);
        var said = r.Text("Gemini", t);
        Assert.True(said.Contains("ask 5") && said.Contains("ask 8") && !said.Contains("ask 4") && said.Length < 4 * 900 + 300);
        Assert.Equal("", r.Text("Claude", t));
        Assert.Equal("", r.Text("Gemini", t.AddMinutes(16)));
    }

    [Fact]
    public async Task A_yes_counts_only_for_the_question_that_was_read()
    {
        await using var s = await Setup.New(true, ("request_confirmation", new { summary = "Send “Running late” to Ali?" }), ("done", new { summary = "ok" }));
        await s.Phone.SendAsync("aiAsk", new { id = "a1", text = "tell Ali I'm late" });
        var d = (await s.With("confirm")).Data;
        var words = d.GetProperty("confirm").GetString()!;
        Assert.Contains("Running late", words);
        Assert.True(d.GetProperty("always").GetBoolean());
        await s.Phone.SendAsync("aiYes", new { id = "a1", ask = "Pay 500 dirhams?", yes = true });
        await s.Phone.SendAsync("aiYes", new { id = "other", ask = words, yes = true });
        await Task.Delay(200);
        Assert.NotNull(s.Agent.PendingConfirmation);
        await s.Phone.SendAsync("aiYes", new { id = "a1", ask = words, yes = true });
        await s.State("done");
        Assert.Contains(s.Model.Replies, r => r.StartsWith("approved"));
    }

    [Fact]
    public async Task Paying_has_no_always_even_when_the_phone_says_so()
    {
        await using var s = await Setup.New(true, ("request_confirmation", new { summary = "Pay 210 dirhams to Noon for the shoes?" }), ("request_confirmation", new { summary = "Pay 90 dirhams to Noon?" }), ("done", new { summary = "ok" }));
        await s.Phone.SendAsync("aiAsk", new { id = "a1", text = "buy the shoes" });
        var d = (await s.With("confirm")).Data;
        Assert.False(d.GetProperty("always").GetBoolean());
        await s.Phone.SendAsync("aiYes", new { id = "a1", ask = d.GetProperty("confirm").GetString(), yes = true, always = true });
        // The next payment is asked again.
        var next = await s.Phone.WaitForAsync("aiAskState", match: m => m.Data.TryGetProperty("confirm", out var c) && c.GetString()!.Contains("90"));
        await s.Phone.SendAsync("aiYes", new { id = "a1", ask = next.Data.GetProperty("confirm").GetString(), yes = false });
        await s.State("done");
        Assert.Contains(s.Model.Replies, r => r.StartsWith("denied"));
    }

    [Fact]
    public async Task A_question_is_answered_from_the_phone_and_stop_stops()
    {
        await using var s = await Setup.New(true, ("ask_user", new { question = "Which file?" }), ("ask_user", new { question = "Which folder?" }));
        await s.Phone.SendAsync("aiAsk", new { id = "a1", text = "send the file" });
        await s.With("question");
        await s.Phone.SendAsync("aiAnswer", new { id = "a1", text = "The newest" });
        await s.Phone.WaitForAsync("aiAskState", match: m => m.Data.TryGetProperty("question", out var q) && q.GetString() == "Which folder?");
        Assert.Contains(s.Model.Replies, r => r.Contains("The newest"));
        await s.Phone.SendAsync("aiStop", new { id = "someone else's" });
        await Task.Delay(100);
        Assert.True(s.Agent.IsRunning);
        await s.Phone.SendAsync("aiStop", new { id = "a1" });
        await s.State("stopped");
        Assert.False(s.Agent.IsRunning);
    }

    [Fact]
    public async Task Busy_and_without_a_key_it_says_so()
    {
        await using (var s = await Setup.New(false))
        {
            await s.Phone.SendAsync("aiAsk", new { id = "a1", text = "hello" });
            await s.State("noKey");
            Assert.False(s.Agent.IsRunning);
        }
        await using var b = await Setup.New(true, ("ask_user", new { question = "Which file?" }));
        b.Agent.Prompt = "the PC's own task";
        b.Agent.Run();
        await b.Phone.SendAsync("aiAsk", new { id = "a2", text = "hello" });
        await b.State("busy");
        // The PC's own question isn't the phone's to answer.
        await b.Phone.SendAsync("aiAnswer", new { id = "a2", text = "x" });
        await b.Phone.SendAsync("aiStop", new { id = "a2" });
        await Task.Delay(150);
        Assert.True(b.Agent.IsRunning);
    }
}
