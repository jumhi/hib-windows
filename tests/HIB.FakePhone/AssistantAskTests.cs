using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HIB.Features.PhoneAgent;
using HIB.ViewModels;

namespace HIB.FakePhone;

/// <summary>"Always" on the assistant's question, and "Do everything without asking me" (SPACE.md §20.4).</summary>
public class AssistantAskTests
{
    sealed class Asks(params string[] questions) : IPhoneAgentModelClient
    {
        int _next;
        public string ProviderName => "Test";
        public void Begin(string system, IReadOnlyList<PhoneAgentToolSpec> tools, string intro, PhoneAgentScreen? screen, string tree) { }
        public Task<PhoneAgentTurn> NextTurnAsync(PhoneAgentEffort effort, CancellationToken ct)
            => Task.FromResult(_next < questions.Length
                ? new PhoneAgentTurn("", [new PhoneAgentToolCall("c" + _next, "request_confirmation", new JsonObject { ["summary"] = questions[_next++] })], PhoneAgentTurnEnd.ToolUse, default!)
                : new PhoneAgentTurn("Done.", [], PhoneAgentTurnEnd.EndTurn, default!));
        public void AddToolResults(IReadOnlyList<PhoneAgentToolReply> replies, Func<PhoneAgentScreen, string> tree) { }
        public void AddNudge(IReadOnlyList<PhoneAgentToolCall> calls, string message) { }
    }

    [AvaloniaFact]
    public async Task The_question_has_Always_but_not_for_paying_and_the_switch_hides_the_single_ones()
    {
        await using var h = await DeskHarness.StartAsync();
        var agent = h.Features!.Agent;
        agent.Keys.Save("test-key-not-real", agent.Provider);
        agent.ClientFactory = (_, _) => new Asks("Send “Running late, sorry!” to Ali on WhatsApp?", "Pay 210 dirhams to Noon for the shoes?", "Call Ali?");
        h.Go("agent");
        agent.Prompt = "Tell Ali I'm late";
        agent.Run();
        Button? Shown(string words) => h.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.Content as string == words);
        async Task Asked(string start)
        {
            await RoamUiTests.PumpUntil(() => agent.PendingConfirmation?.StartsWith(start) == true);
            h.Settle();
            Assert.StartsWith(start, agent.PendingConfirmation);
            Assert.NotNull(Shown("Yes, do it"));
            Assert.NotNull(Shown("No"));
        }
        await Asked("Send");
        Assert.True(h.Main.ShowsPermissions); // no assistant answers its own question
        h.Shot("assistant-asks");
        Shown("Always")!.Command!.Execute(null);
        await Asked("Pay");
        Assert.Null(Shown("Always"));
        h.Shot("assistant-asks-pay");
        Shown("No")!.Command!.Execute(null);
        await Asked("Call");
        Assert.NotNull(Shown("Always"));
        Shown("Yes, do it")!.Command!.Execute(null);
        await RoamUiTests.PumpUntil(() => !agent.IsRunning);
        Assert.False(h.Main.ShowsPermissions);
        Assert.Equal((false, true, false), (agent.Settings.ConfirmSending, agent.Settings.ConfirmCalls, agent.Settings.Trusted));

        h.Go("s.assistant");
        h.Settle();
        string Text() => string.Join("\n", h.Window.GetVisualDescendantsText());
        Assert.Contains("Placing calls", Text());
        Assert.Contains("Running commands and uploading files", Text());
        h.Shot("assistant-allowed");
        var row = h.Main.Catalog.Rows(AreaId.Assistant).SelectMany(g => g.All).OfType<SwitchRow>().Single(r => r.Title == "Do everything without asking me");
        Assert.False(row.IsOn); // off unless switched on
        row.IsOn = true;
        h.Go("desk");
        Assert.False(h.Main.ShowsPermissions);
        h.Go("s.general");
        h.Main.SettingsQuery = "clipboard";
        Assert.False(h.Main.ShowsPermissions);
        h.Main.SettingsQuery = "without asking"; // the search brings the switch up as well
        Assert.True(h.Main.ShowsPermissions);
        h.Main.SettingsQuery = "";
        h.Go("agent.key");
        Assert.True(h.Main.ShowsPermissions);
        h.Go("s.assistant");
        Assert.True(h.Main.ShowsPermissions);
        h.Settle();
        Assert.DoesNotContain("Placing calls", Text());
        Assert.Contains("On: it sends, deletes, calls, runs commands, uploads files and changes settings on its own. It still asks before it pays for anything.", Text());
        h.Shot("assistant-trusted");
    }
}
