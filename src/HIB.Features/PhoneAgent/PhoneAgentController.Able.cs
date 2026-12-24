// The assistant and H.I.B itself (docs/SPACE.md §37): look up what it can do, hear how things are, do it. The computer that is asked says
// whether the user has to agree; the question is shown here, where the user is.
using System.Text.Json.Nodes;

namespace HIB.Features.PhoneAgent;

public sealed partial class PhoneAgentController
{
    private async Task<ToolResult?> OnAbleAsync(string name, JsonObject input, CancellationToken ct)
    {
        if (name is not ("hib" or "hib_find" or "hib_state")) return null;
        string Str(string k) => (Json.Str(input[k]) ?? "").Trim();
        var on = AllComputers().FirstOrDefault(c => c.IsThis);
        if (Str("device") is { Length: > 0 } said)
        {
            var (phone, c) = AgentWords.Find(said, PhoneName, AllComputers());
            if (phone) return new ToolResult("H.I.B's settings for the phone are on this PC: leave device empty.", IsError: true);
            if (c is null) return NoSuchDevice();
            on = c;
        }
        if (on is null) return NoSuchDevice();
        ToolResult Old() => new($"{on.Called} can't tell that yet: H.I.B there is an older version. Use its screen instead: use_device.", IsError: true);
        ToolResult Said(JsonObject r) => Json.Bool(r["ok"]) == true ? new ToolResult(Json.Str(r["text"]) ?? "Done.")
            : Json.Str(r["text"]) is { Length: > 0 } text ? new ToolResult(text, IsError: true)
            : Json.Str(r["error"]) is null or "failed" or "unknown" ? Old() : new ToolResult(AgentWords.Problem(Json.Str(r["error"]), on.Called), IsError: true);

        if (name == "hib_find") return Said(await AskAsync(on, "ableFind", new() { ["words"] = Str("words") }, ct));
        if (name == "hib_state") return Said(await AskAsync(on, "ableState", new() { ["about"] = Str("about") }, ct));

        string action = Str("action"), value = input["value"] is JsonValue v ? Json.Str(v) ?? v.ToJsonString().Trim('"') : "";
        var r = await AskAsync(on, "ableDo", new() { ["action"] = action, ["value"] = value }, ct);
        // Twice at most: the thing may have changed while the user was thinking.
        for (var i = 0; i < 2 && Json.Str(r["error"]) == "ask"; i++)
        {
            var always = Json.Bool(r["always"]) != false; // unsure: ask
            if (!await ApproveAsync($"{Json.Str(r["question"])}{(on.IsThis ? "" : $" (on {on.Name})")}?", ct, own: always))
                return new ToolResult("denied: the user doesn't want that. Don't ask again.", IsError: true, Finished: ct.IsCancellationRequested);
            r = await AskAsync(on, "ableDo", new() { ["action"] = action, ["value"] = value, ["yes"] = true, ["sign"] = Json.Str(r["sign"]) }, ct);
        }
        var said2 = Said(r);
        if (!said2.IsError) AppendAction(said2.Text.Length > 90 ? said2.Text[..90] + "…" : said2.Text);
        return said2;
    }
}
