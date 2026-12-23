// What the assistant may not do without a yes, held back in the app itself (AgentGuard): asked just before every press, key and text,
// with what the device says is really there (docs/SPACE.md §20.4, `what`).
using System.Text.Json.Nodes;

namespace HIB.Features.PhoneAgent;

public sealed partial class PhoneAgentController
{
    private readonly AgentGuard _guard = new();
    /// <summary>Devices where something is typed that isn't sent yet. Being stopped doesn't clear it.</summary>
    private readonly HashSet<string> _drafts = new();
    private bool _tabbed;

    private static readonly HashSet<string> Presses = ["click", "double_click", "right_click", "tap", "long_press"];
    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>Something that can't be taken back, without a yes: it doesn't happen, whatever the model thinks it heard.</summary>
    private async Task<ToolResult?> HeldAsync(string name, JsonObject input, CancellationToken ct)
    {
        var press = Presses.Contains(name);
        if (!press && name is not ("drag" or "swipe" or "type_text" or "press_keys" or "key"))
        {
            if (name is "open_app" or "open_page" or "use_device") _tabbed = false;
            return null;
        }
        var on = _using?.Id ?? "phone";
        var tree = _lastScreen?.UiTree ?? "";
        var place = await PlaceAsync(name, press, input, ct);
        var k = AgentGuard.Risk(name, input, tree, place, _drafts.Contains(on), _tabbed);
        if (k != AgentKind.None && !Allowed(k) && !_guard.Allows(k, Now))
        {
            HibFeatures.Trace($"[agent] held back: {k}, without a yes");
            return new ToolResult(AgentGuard.Refusal(k), IsError: true);
        }
        if (k == AgentKind.Send || k == AgentKind.None && name is "press_keys" or "key" && AgentGuard.IsEnter(input)) _drafts.Remove(on); // sent, or looked up
        // A file dropped or pasted into a chat waits to be sent as well.
        if (name == "type_text" && Json.Str(input["text"]) is { Length: > 0 } || name == "drag" && place.From is { } from && from != place.Front || name == "press_keys" && AgentGuard.IsPaste(input)) _drafts.Add(on);
        if (name == "press_keys") _tabbed = AgentGuard.Split(Json.Str(input["keys"]) ?? "").Contains("tab");
        else if (press) _tabbed = false;
        return null;
    }

    /// <summary>What the user allowed once and for all.</summary>
    private bool Allowed(AgentKind k) => k switch
    {
        AgentKind.Send => !Settings.ConfirmSending,
        AgentKind.Delete => !Settings.ConfirmDeletes,
        AgentKind.Call => !Settings.ConfirmCalls,
        AgentKind.Run => !Settings.ConfirmReach,
        AgentKind.Unknown => !Settings.ConfirmOther,
        _ => false,
    };

    /// <summary>Where it lands: asked on the computer itself, since something may have come up after the last picture. Else the last picture.</summary>
    private async Task<AgentPlace> PlaceAsync(string name, bool press, JsonObject input, CancellationToken ct)
    {
        var seen = _lastScreen?.InFront ?? _lastScreen?.App ?? "";
        if (seen == "unknown") seen = "";
        if (_using is not { } c) return new AgentPlace(seen);
        async Task<JsonObject> What(string? x, string? y)
        {
            var at = new JsonObject();
            if (x is not null) (at["x"], at["y"]) = (Json.Number(input[x]), Json.Number(input[y!]));
            var r = await AskAsync(c, "what", at, ct);
            return Json.Bool(r["ok"]) == true ? r : new JsonObject(); // an older H.I.B there doesn't know
        }
        string? Front(JsonObject r) => r["front"] is null ? null : string.Join(", ", new[] { Json.Str(r["front"]), Json.Str(r["title"]) }.Where(s => !string.IsNullOrEmpty(s)));
        var there = name == "drag" ? await What("x2", "y2") : press ? await What("x", "y") : await What(null, null);
        return new AgentPlace(Front(there) ?? seen, Json.Str(there["label"]), Json.Bool(there["search"]) == true, name == "drag" ? Front(await What("x1", "y1")) : null);
    }
}
