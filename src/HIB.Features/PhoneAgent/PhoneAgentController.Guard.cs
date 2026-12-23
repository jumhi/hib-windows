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
    /// <summary>Something was done since the last picture.</summary>
    private bool _stale;
    /// <summary>What the user said for this task: an app they named themself.</summary>
    private string _said = "";
    /// <summary>The web page in front on each device, kept while a file window is over it.</summary>
    private readonly Dictionary<string, string> _pages = new();
    /// <summary>Devices whose clipboard holds a file the assistant copied.</summary>
    private readonly HashSet<string> _copied = new();

    private static readonly HashSet<string> Presses = ["click", "double_click", "right_click", "tap", "long_press"];
    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>Something that can't be taken back, without a yes: it doesn't happen, whatever the model thinks it heard.</summary>
    private async Task<ToolResult?> HeldAsync(string name, JsonObject input, CancellationToken ct)
    {
        var press = Presses.Contains(name);
        if (!press && name is not ("drag" or "swipe" or "type_text" or "press_keys" or "key" or "open_page"))
        {
            if (name is "open_app" or "use_device") _tabbed = false;
            return null;
        }
        var on = _using?.Id ?? "phone";
        // Several steps in one go: the picture may be from before the first. Looked at again, or it is judged by the wrong page.
        if (_stale && name != "open_page") await LookAgainAsync(wait: true, ct);
        var place = await PlaceAsync(name, press, input, ct);
        var tree = _lastScreen?.UiTree ?? "";
        // Another page came up meanwhile.
        if (name is not ("drag" or "swipe" or "open_page") && _using is not null && tree.Length > 0 && place.Front.Length > 0 && _lastScreen?.InFront is { } was && was != place.Front)
        {
            // The point is read on the new picture then, so it's asked once more what is there.
            if (await LookAgainAsync(wait: false, ct)) (tree, place) = (_lastScreen?.UiTree ?? "", await PlaceAsync(name, press, input, ct));
            else tree = "";
        }
        Seen(on, _lastScreen?.InFront ?? _lastScreen?.App ?? "");
        Seen(on, place.Front);
        place = place with { Page = _pages.GetValueOrDefault(on), File = _copied.Contains(on), Said = _said };
        var k = AgentGuard.Risk(name, input, tree, place, _drafts.Contains(on), _tabbed);
        // Attaching in a chat belongs to the yes for sending, and leaves it for the sending itself.
        var attaches = k == AgentKind.Upload && _guard.Agreed(AgentKind.Send, Now) && AgentGuard.IsChat(place.Page ?? place.Front);
        if (k != AgentKind.None && !attaches && !Allowed(k) && !_guard.Allows(k, Now, tree, What(press, input, place, tree), place.Front))
        {
            HibFeatures.Trace($"[agent] held back: {k}, without a yes");
            return new ToolResult(AgentGuard.Refusal(k, k == AgentKind.Pay ? _guard.Looked(Now) : null), IsError: true);
        }
        if (k == AgentKind.Send || k == AgentKind.None && name is "press_keys" or "key" && AgentGuard.IsEnter(input)) _drafts.Remove(on); // sent, or looked up
        // A copy in a file window puts a file on the clipboard, one anywhere else takes it away again.
        if (name == "press_keys" && AgentGuard.IsCopy(input)) { if (AgentGuard.IsFiles(place.Front)) _copied.Add(on); else _copied.Remove(on); }
        // A file chosen, dropped or pasted into a chat waits to be sent as well.
        if (name == "type_text" && Json.Str(input["text"]) is { Length: > 0 } || name == "drag" && place.From is { } from && from != place.Front || name == "press_keys" && AgentGuard.IsPaste(input)
            || AgentGuard.IsFileWindow(place.Front) && (press || name == "press_keys" && AgentGuard.IsEnter(input))) _drafts.Add(on);
        if (name == "press_keys") _tabbed = AgentGuard.Split(Json.Str(input["keys"]) ?? "").Contains("tab");
        else if (press || name == "open_page") _tabbed = false;
        return null;
    }

    /// <summary>What is pressed, in its own words, for a yes to one purchase; empty: nobody knows.</summary>
    private static string What(bool press, JsonObject input, AgentPlace place, string tree)
        => place.Label is { Length: > 0 } said ? said : (press ? AgentGuard.Label(tree, Json.Number(input["x"]), Json.Number(input["y"])) : null) ?? "";

    /// <summary>A new picture for the check itself. False: none came, and the old one stays.</summary>
    private async Task<bool> LookAgainAsync(bool wait, CancellationToken ct)
    {
        try
        {
            if (wait) await Task.Delay(SettleDelay, ct);
            if (await SeeAsync(ct) is not { } now) return false;
            _lastScreen = now;
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            HibFeatures.Trace("[agent] no picture before the step: " + ex.Message);
            return false;
        }
    }

    private void Seen(string on, string front)
    {
        if (front.Length == 0 || AgentGuard.IsFileWindow(front)) return;
        if (AgentGuard.IsWeb(front)) _pages[on] = front; else _pages.Remove(on);
    }

    /// <summary>What the user allowed once and for all.</summary>
    private bool Allowed(AgentKind k) => k switch
    {
        AgentKind.Send => !Settings.ConfirmSending,
        AgentKind.Delete => !Settings.ConfirmDeletes,
        AgentKind.Call => !Settings.ConfirmCalls,
        AgentKind.Run or AgentKind.Upload => !Settings.ConfirmReach,
        AgentKind.Unknown => !Settings.ConfirmOther,
        _ => false,
    };

    /// <summary>Where it lands: asked on the computer itself, since something may have come up after the last picture. Else the last picture.</summary>
    private async Task<AgentPlace> PlaceAsync(string name, bool press, JsonObject input, CancellationToken ct)
    {
        var seen = _lastScreen?.InFront ?? _lastScreen?.App ?? "";
        if (seen == "unknown") seen = "";
        if (_using is not { } c || name == "open_page") return new AgentPlace(seen);
        async Task<JsonObject> What(params string[] points)
        {
            var at = new JsonObject();
            foreach (var (p, i) in points.Select((p, i) => (p, i))) at[new[] { "x", "y", "x2", "y2" }[i]] = Json.Number(input[p]);
            var r = await AskAsync(c, "what", at, ct);
            return Json.Bool(r["ok"]) == true ? r : new JsonObject(); // an older H.I.B there doesn't know
        }
        static string? Front(JsonObject r, string app, string title) => r[app] is null ? null : string.Join(", ", new[] { Json.Str(r[app]), Json.Str(r[title]) }.Where(s => !string.IsNullOrEmpty(s)));
        if (name == "drag")
        {
            var both = await What("x1", "y1", "x2", "y2");
            var from = Front(both, "front", "title") ?? seen;
            return new AgentPlace(Front(both, "to", "toTitle") ?? from, Json.Str(both["toLabel"]), From: from, Role: Json.Str(both["toRole"]));
        }
        var there = press ? await What("x", "y") : await What();
        return new AgentPlace(Front(there, "front", "title") ?? seen, Json.Str(there["label"]), Json.Bool(there["search"]) == true, Role: Json.Str(there["role"]));
    }
}
