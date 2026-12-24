using System.Text.Json.Nodes;
using HIB.Features.Abstractions;

namespace HIB.Features.Tests;

/// <summary>H.I.B's own things through the assistant (docs/SPACE.md §37, the asking side).</summary>
public partial class AssistantTests
{
    static JsonObject Json_(string s) => (JsonObject)JsonNode.Parse(s)!;

    [Fact]
    public async Task It_looks_H_I_B_up_and_does_it_without_a_screen()
    {
        var c = new Computers { Answer = (_, op) => op switch { "ableFind" => Json_("""{"ok":true,"text":"set_quietgames | Quiet while I play"}"""), "ableDo" => Json_("""{"ok":true,"text":"Quiet while I play: on."}"""), _ => null } };
        var r = Make(null, c, [Call("hib_find", new { words = "quiet games" })], [Call("hib", new { action = "set_quietgames", value = "on" })], [Call("done", new { summary = "Done." })]);
        await r.RunAsync("keep it quiet while I play");
        Assert.Contains(r.Model.Replies, x => x.Text.Contains("set_quietgames"));
        Assert.Empty(r.Confirmations);
        Assert.Equal("on", c.Asked.First(a => a.Op == "ableDo").Fields["value"]!.GetValue<string>());
        Assert.DoesNotContain(c.Ops, o => o.EndsWith("look"));
    }

    [Theory]
    [InlineData(true, false, true, 0)] // allowed once and for all
    [InlineData(true, true, true, 1)] // never covered by that
    [InlineData(false, false, true, 1)]
    [InlineData(false, true, false, 1)]
    public async Task The_other_computer_says_when_to_ask(bool trusted, bool always, bool yes, int asked)
    {
        var n = 0;
        var c = new Computers { Answer = (_, op) => op != "ableDo" ? null : n++ == 0 ? Json_($$"""{"ok":false,"error":"ask","question":"Disconnect the phone","sign":"s1","always":{{(always ? "true" : "false")}}}""") : Json_("""{"ok":true,"text":"Done."}""") };
        var r = Make(null, c, [Call("hib", new { action = "do_disconnect", value = "", device = "MacBook" })], [Call("done", new { summary = "x" })]);
        r.Agent.Settings.Trusted = trusted;
        r.Agent.Settings.ConfirmOther = true;
        await r.RunAsync("disconnect it", yes);
        Assert.Equal(asked, r.Confirmations.Count);
        var did = c.Asked.Where(a => a.Op == "ableDo").ToList();
        Assert.Equal(yes ? 2 : 1, did.Count);
        if (!yes) return;
        Assert.Equal("s1", did[1].Fields["sign"]!.GetValue<string>());
        Assert.True(did[1].Fields["yes"]!.GetValue<bool>());
        Assert.All(did, d => Assert.Equal("mac-1", d.Id));
    }

    [Fact]
    public async Task An_older_computer_says_so()
    {
        var c = new Computers { Answer = (_, op) => op.StartsWith("able") ? Json_("""{"ok":false,"error":"failed"}""") : null };
        var r = Make(null, c, [Call("hib_state", new { device = "MacBook" })], [Call("done", new { summary = "x" })]);
        await r.RunAsync("how are things");
        Assert.Contains(r.Model.Replies, x => x.Text.Contains("older version"));
    }
}
