// The assistant on a computer (docs/SPACE.md §20): which device it uses now, looking at it, and the computer tools.
using System.Text.Json.Nodes;

namespace HIB.Features.PhoneAgent;

public sealed partial class PhoneAgentController
{
    internal const string PhoneOffText = "The phone's screen can't be used right now: wireless debugging isn't connected.";
    const int LookWidth = 1280;
    const int MaxPictureBytes = 12_000_000;

    private IAgentComputers? _computers;
    private bool _usingPhone;
    private AgentComputer? _using;
    private string _run = "";
    private readonly HashSet<string> _opened = new();
    private bool _aside;

    /// <summary>This PC and the user's other computers; null: only the phone (as before §20).</summary>
    public IAgentComputers? Computers
    {
        get => _computers;
        set
        {
            if (_computers is not null) _computers.Stopped -= OnStoppedHere;
            _computers = value;
            if (value is not null) value.Stopped += OnStoppedHere;
        }
    }

    private void OnStoppedHere(string run)
    {
        if (IsRunning && run == _run) Stop();
    }

    private IReadOnlyList<AgentComputer> AllComputers()
    {
        try { return _computers?.All() ?? []; }
        catch { return []; }
    }

    private string PhoneName => _link?.DeviceName ?? "Phone";

    /// <summary>The device list and where the assistant starts, for its first message.</summary>
    private string Introduction(string instruction, PhoneAgentScreen? phone, string? phoneProblem)
    {
        var lines = new List<string> { $"- {PhoneName}: the user's Android phone{(_adb is null || phoneProblem is not null ? " (its screen can't be used right now)" : "")}" };
        foreach (var c in AllComputers())
            lines.Add($"- {c.Name}: {(c.IsWindows ? "a Windows PC" : "a Mac")}{(c.IsThis ? _fromPhone ? ", the one you run on" : ", the one the user is at (“this PC”)" : "")}"
                      + (c.Problem is null ? "" : $" (can't be used right now: {AgentWords.Problem(c.Problem, c.Name)})"));
        if (_computers?.Note is { Length: > 0 } note) lines.Add(note);
        var now = phone is not null
            ? $"You are using the phone now; its screenshot is {phone.Width}×{phone.Height} pixels. If the task is on another device, call use_device first."
            : "You aren't using a device yet. Call use_device with the one the task is on.";
        return $"Task from the user: {instruction}\n\nThe user's devices:\n{string.Join("\n", lines)}\n\n{now}";
    }

    // MARK: - Looking

    private async Task<PhoneAgentScreen?> SeeAsync(CancellationToken ct)
    {
        if (_using is not { } c)
            return _usingPhone && _adb is { } adb ? await Task.Run(() => adb.CaptureScreenAsync(true, ct), ct) : null;
        var r = await AskAsync(c, "look", new JsonObject { ["maxW"] = LookWidth }, ct);
        // It stopped listening after 90 quiet seconds: take it up again (a Stop there stays a Stop).
        if (Json.Str(r["error"]) == "failed" && Json.Bool((await AskAsync(c, "begin", Begin(), ct))["ok"]) == true)
            r = await AskAsync(c, "look", new JsonObject { ["maxW"] = LookWidth }, ct);
        if (Json.Bool(r["ok"]) != true) throw new PhoneAgentAdbException(Explain(r, c));
        return ScreenOf(r) ?? throw new PhoneAgentAdbException(AgentWords.Problem("failed", c.Called));
    }

    internal static PhoneAgentScreen? ScreenOf(JsonObject r)
    {
        int w = Json.Int(r["w"]), h = Json.Int(r["h"]);
        if (w <= 0 || h <= 0 || Json.Str(r["image"]) is not { Length: > 0 and < MaxPictureBytes / 3 * 4 } b64) return null;
        byte[] jpeg;
        try { jpeg = Convert.FromBase64String(b64); }
        catch (FormatException) { return null; }
        // One line per element; an array of lines, or one text.
        var elements = r["elements"] is JsonArray lines
            ? string.Join("\n", lines.Select(Json.Str).Where(l => !string.IsNullOrEmpty(l)).Take(150))
            : Json.Str(r["elements"]) ?? "";
        var front = string.Join(", ", new[] { Json.Str(r["front"]), Json.Str(r["title"]) }.Where(s => !string.IsNullOrEmpty(s)));
        return new PhoneAgentScreen(jpeg, PhoneAgentAdb.ThumbnailOf(jpeg), w, h, 1, elements) { InFront = front.Length == 0 ? "unknown" : front };
    }

    // MARK: - Doing

    private Task<JsonObject> AskAsync(AgentComputer c, string op, JsonObject fields, CancellationToken ct)
        => _computers is { } all ? all.DoAsync(c.Id, _run, op, fields, ct) : Task.FromResult(new JsonObject { ["ok"] = false, ["error"] = "away" });

    private static string Explain(JsonObject r, AgentComputer c)
    {
        var said = Json.Str(r["text"]);
        return AgentWords.Problem(Json.Str(r["error"]), c.Called) + (string.IsNullOrWhiteSpace(said) ? "" : " " + (said.Length > 300 ? said[..300] : said));
    }

    private static readonly HashSet<string> ForComputers = ["click", "double_click", "right_click", "drag", "scroll", "press_keys", "open_page", "show_on_screen"];
    private static readonly HashSet<string> ForThePhone = ["tap", "long_press", "swipe", "key"];
    private static readonly HashSet<string> OnEither = ["type_text", "open_app", "list_apps", "screenshot"];

    /// <summary>Which computer it draws on: the one that was named, the one in use, or this PC. It takes hold of it by itself, so "write that on
    /// my Mac" is one step.</summary>
    private async Task<ToolResult> DrawAsync(JsonObject input, CancellationToken ct)
    {
        string Str(string k) => (Json.Str(input[k]) ?? "").Trim();
        var on = _using;
        if (Str("device") is { Length: > 0 } said)
        {
            var (phone, c) = AgentWords.Find(said, PhoneName, AllComputers());
            if (phone) return new ToolResult("Drawing works on the computers, not on the phone's screen yet. Offer to draw it on a computer.", IsError: true);
            if (c is null) return NoSuchDevice();
            on = c;
        }
        on ??= AllComputers().FirstOrDefault(c => c.IsThis);
        if (on is null) return NoSuchDevice();
        if (on.Problem is not null) return new ToolResult(AgentWords.Problem(on.Problem, on.Called), IsError: true);
        // Something written needs no look at that screen, so nothing of it is seen either.
        if (Str("kind") is "write" or "board" or "change" or "clear")
        {
            if (_opened.Add(on.Id) && await AskAsync(on, "begin", Begin(), ct) is var b && Json.Bool(b["ok"]) != true)
            {
                _opened.Remove(on.Id);
                return Json.Str(b["error"]) == "stopped" ? StoppedByUser(on) : new ToolResult(Explain(b, on), IsError: true);
            }
            return await ShowAsync(on, input, ct);
        }
        if (_using?.Id == on.Id) return await ShowAsync(on, input, ct);
        var use = await UseAsync(on.Name, ct);
        if (use.IsError) return use;
        if (Str("kind") == "sketch" || Str("on").Length == 0) return new ToolResult($"You are on {on.Called} now and this is its screen. Nothing is drawn yet: call show_on_screen again with the words on the thing, or its place in this picture.", ChangesScreen: true);
        foreach (var k in new[] { "x", "y", "x2", "y2" }) input[k] = 0; // a place in another screen's picture
        await SeeAsync(ct); // that computer finds it by its words in what it shows now
        return await ShowAsync(on, input, ct) with { ChangesScreen = true };
    }

    /// <summary>Draws on that computer's screen. With <c>wait</c> it comes back when the person has pressed there or let a minute pass.</summary>
    private async Task<ToolResult> ShowAsync(AgentComputer c, JsonObject input, CancellationToken ct)
    {
        string kind = Json.Str(input["kind"]) ?? "circle", says = Json.Str(input["says"]) ?? "";
        var wait = Json.Bool(input["wait"]) == true;
        if (kind != "clear") AppendAction(kind switch { "write" => "Write on the screen", "board" => "Build a dashboard", "sketch" => "Draw a picture", "change" => "Change what it drew", _ => null } ?? $"Show {(says.Length == 0 ? "where" : says.Length > 60 ? says[..60] + "…" : says)}");
        var fields = new JsonObject { ["kind"] = kind, ["says"] = says, ["wait"] = wait };
        foreach (var k in new[] { "x", "y", "x2", "y2", "size" }) if (input[k] is not null) fields[k] = JsonValue.Create(Json.Number(input[k]));
        foreach (var k in new[] { "on", "place", "color", "points" }) if (Json.Str(input[k]) is { Length: > 0 } v) fields[k] = v;
        if (Json.Bool(input["stay"]) == true) fields["stay"] = true;
        var r = await AskAsync(c, "show", fields, ct);
        if (Json.Str(r["error"]) == "stopped") return StoppedByUser(c);
        if (Json.Bool(r["ok"]) != true) return new ToolResult(Json.Str(r["text"]) ?? "H.I.B there can't draw on its screen yet: it needs the newest version. Say in words where it is.", IsError: true);
        var on = Json.Str(r["on"]) is { Length: > 0 } label ? $" It is around “{label}”." : "";
        if (kind == "clear") return new ToolResult("The screen is clear again.");
        if (kind == "change") return new ToolResult("Changed. The user sees it now.");
        if (kind == "sketch") return new ToolResult("The user sees the drawing now. It stays half a minute, or until they say so with stay.");
        if (kind is "write" or "board") return new ToolResult("The user can read it on the screen now.");
        if (!wait || r["id"] is null) return new ToolResult($"The user sees it now.{on} It goes by itself. If that isn't the right thing, look again and show the right one.");
        for (var i = 0; i < 150; i++)
        {
            var s = await AskAsync(c, "shown", new JsonObject { ["id"] = r["id"]!.DeepClone() }, ct);
            if (Json.Str(s["error"]) == "stopped") return StoppedByUser(c);
            if (Json.Bool(s["pressed"]) is not { } pressed) break;
            if (pressed) { await Task.Delay(500, ct); return new ToolResult($"The user pressed it.{on} Look at the new screen and show the next step, or say that it's done.", ChangesScreen: true); }
            if (Json.Bool(s["there"]) != true) break;
            await Task.Delay(350, ct);
        }
        return new ToolResult($"The user hasn't pressed it yet.{on} Ask if they need help.");
    }

    /// <summary>A tool for the computer in use, or a word about using the wrong one; null: the phone (or no device) does it.</summary>
    private async Task<ToolResult?> OnComputerAsync(string name, JsonObject input, CancellationToken ct)
    {
        string Str(string k) => Json.Str(input[k]) ?? "";
        JsonNode N(string k) => JsonValue.Create(Json.Number(input[k]))!;

        if (name == "use_device") return await UseAsync(Str("device"), ct);
        if (name == "wake_device")
        {
            if (_computers is not { } all || AgentWords.Find(Str("device"), PhoneName, AllComputers()).Computer is not { IsThis: false } sleeper) return new ToolResult("That isn't one of the user's other computers.", IsError: true);
            AppendAction($"Wake {sleeper.Name}");
            return new ToolResult(await all.WakeAsync(sleeper.Id, ct));
        }
        if (name == "show_on_screen") return await DrawAsync(input, ct);
        if (_using is not { } c)
        {
            if (ForComputers.Contains(name))
                return new ToolResult(_usingPhone ? "You are using the phone. For a computer, call use_device first." : "Call use_device first.", IsError: true);
            if (!_usingPhone && (ForThePhone.Contains(name) || OnEither.Contains(name))) return new ToolResult("Call use_device first.", IsError: true);
            return null;
        }

        string op, line;
        JsonObject fields;
        switch (name)
        {
            case "tap": // what it says for the phone, meant for here
            case "click":
            case "double_click":
            case "right_click":
                op = "click";
                fields = new JsonObject { ["x"] = N("x"), ["y"] = N("y"), ["button"] = name == "right_click" ? "right" : "left", ["count"] = name == "double_click" ? 2 : 1 };
                line = $"{(name switch { "double_click" => "Double-click", "right_click" => "Right-click", _ => "Click" })} ({(int)Json.Number(input["x"])}, {(int)Json.Number(input["y"])})";
                break;
            case "drag":
                op = "drag";
                fields = new JsonObject { ["x1"] = N("x1"), ["y1"] = N("y1"), ["x2"] = N("x2"), ["y2"] = N("y2") };
                line = $"Drag ({(int)Json.Number(input["x1"])}, {(int)Json.Number(input["y1"])}) → ({(int)Json.Number(input["x2"])}, {(int)Json.Number(input["y2"])})";
                break;
            case "scroll":
                op = "scroll";
                fields = new JsonObject { ["x"] = N("x"), ["y"] = N("y"), ["dx"] = N("dx"), ["dy"] = N("dy") };
                line = "Scroll";
                break;
            case "type_text":
                if (Str("text").Length == 0) return new ToolResult("Nothing to type.");
                op = "type";
                fields = new JsonObject { ["text"] = Str("text") };
                line = $"Type “{(Str("text").Length > 60 ? Str("text")[..60] + "…" : Str("text"))}”";
                break;
            case "press_keys":
                op = "press";
                fields = new JsonObject { ["keys"] = Str("keys") };
                line = $"Press {Str("keys")}";
                break;
            case "open_app":
                op = "open";
                fields = new JsonObject { ["app"] = Str("package") };
                line = $"Open {Str("package")} on {c.Called}";
                break;
            case "open_page":
                op = "open";
                fields = new JsonObject { ["url"] = Str("url") };
                line = $"Open a page on {c.Called}";
                break;
            case "list_apps":
                op = "apps";
                fields = new JsonObject { ["query"] = Str("query") };
                line = $"See the apps on {c.Called}";
                break;
            case "screenshot":
                AppendAction($"Look at {c.Called}");
                return new ToolResult("Fresh screenshot attached.", ChangesScreen: true);
            case "key": return new ToolResult("That's a phone key. On a computer use press_keys.", IsError: true);
            case "long_press":
            case "swipe": return new ToolResult("That's for the phone. On a computer use click, right_click, drag or scroll.", IsError: true);
            default: return null;
        }

        AppendAction(line);
        var r = await AskAsync(c, op, fields, ct);
        if (Json.Bool(r["ok"]) == true)
        {
            if (op == "apps") return new ToolResult(AgentWords.AppList(r));
            var front = op == "open" ? Json.Str(r["front"]) : null;
            return new ToolResult(string.IsNullOrEmpty(front) ? "Done." : $"{front} is in front now.", ChangesScreen: true);
        }
        var error = Json.Str(r["error"]);
        if (error == "stopped") return StoppedByUser(c);
        // A computer stops listening after 90 quiet seconds (someone thought about a question for longer): it is taken up
        // again, but nothing is pressed on a screen that may have changed meanwhile.
        if (error == "failed" && string.IsNullOrEmpty(Json.Str(r["text"])))
        {
            var again = await AskAsync(c, "begin", Begin(), ct);
            if (Json.Str(again["error"]) == "stopped") return StoppedByUser(c);
            return new ToolResult(Explain(r, c) + (Json.Bool(again["ok"]) == true ? " This is how its screen looks now; try again from there." : ""),
                IsError: true, ChangesScreen: Json.Bool(again["ok"]) == true);
        }
        return new ToolResult(Explain(r, c), IsError: true);
    }

    private ToolResult StoppedByUser(AgentComputer c)
    {
        if (!_stopSaid)
        {
            _stopSaid = true;
            Append(PhoneAgentStepKind.Info, $"Stopped on {c.Called}.");
        }
        Status = "Stopped";
        return new ToolResult("Stopped by the user.", IsError: true, Finished: true);
    }

    /// <summary>Once per computer: what is on it goes to the model's maker.</summary>
    private async Task<ToolResult?> MaySeeAsync(AgentComputer c, CancellationToken ct, bool files = false)
    {
        if (files ? Settings.MayRead(Provider, c) : Settings.MaySee(Provider, c)) return null;
        var whose = c.IsThis ? "this PC’s" : c.Name + "’s";
        if (!await ApproveAsync($"Let {Provider.Company()}’s {Provider.Label()} see {whose} screen and the files you ask about while it works? They are sent to {Provider.Company()}.", ct, own: true))
            return ct.IsCancellationRequested
                ? new ToolResult("Cancelled.", IsError: true, Finished: true)
                : new ToolResult($"denied: the user doesn't want {c.Called} to be seen. Don't ask again; call done.", IsError: true);
        Settings.AllowReading(Provider, c);
        return null;
    }

    private JsonObject Begin() => new()
    {
        ["from"] = AllComputers().FirstOrDefault(c => c.IsThis)?.Name ?? "",
        ["task"] = "", // what the user asked stays here
    };

    private async Task<ToolResult> UseAsync(string said, CancellationToken ct)
    {
        var all = AllComputers();
        var (phone, c) = AgentWords.Find(said, PhoneName, all);
        if (phone)
        {
            if (_adb is null) return new ToolResult(PhoneOffText, IsError: true);
            AppendAction($"Use {PhoneName}");
            _using = null;
            _usingPhone = true;
            return new ToolResult($"You are using {PhoneName}, the phone. Its screenshot is attached.", ChangesScreen: true);
        }
        if (c is null)
            return new ToolResult("There is no such device, or it isn't clear which one. The devices are: "
                                  + string.Join(", ", new[] { PhoneName }.Concat(all.Select(d => d.Name))) + ".", IsError: true);
        if (c.Problem is not null) return new ToolResult(AgentWords.Problem(c.Problem, c.Called), IsError: true);

        if (await MaySeeAsync(c, ct) is { } unseen) return unseen;

        AppendAction($"Use {c.Called}");
        var apps = "";
        if (_opened.Add(c.Id)) // before it is asked: cancelled halfway, it still gets its `end`
        {
            var r = await AskAsync(c, "begin", Begin(), ct);
            if (Json.Bool(r["ok"]) != true)
            {
                _opened.Remove(c.Id);
                return Json.Str(r["error"]) == "stopped" ? StoppedByUser(c) : new ToolResult(Explain(r, c), IsError: true);
            }
            apps = "\n" + AgentWords.AppList(r);
        }
        _using = c;
        _usingPhone = false;
        if (c.IsThis) StepAside();
        return new ToolResult($"You are using {c.Name}, {(c.IsWindows ? "a Windows PC (shortcuts use ctrl and win)" : "a Mac (shortcuts use cmd)")}. Its screenshot is attached.{apps}", ChangesScreen: true);
    }

    // MARK: - H.I.B's own window

    private void StepAside()
    {
        _aside = true;
        _computers?.StepAside();
    }

    /// <summary>A question brought H.I.B's window back over the app being used: out of the way again.</summary>
    private void BackToWork()
    {
        if (_using is { IsThis: true }) StepAside();
    }

    private void LeaveComputers()
    {
        var opened = _opened.ToList();
        _opened.Clear();
        _using = null;
        _usingPhone = false;
        var run = _run;
        if (_computers is { } all)
            foreach (var id in opened)
                _ = Task.Run(async () => { try { await all.DoAsync(id, run, "end", new JsonObject(), CancellationToken.None); } catch { } });
        if (!_aside) return;
        _aside = false;
        _computers?.ComeBack();
    }
}
