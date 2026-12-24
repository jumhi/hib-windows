// The assistant's computers (docs/SPACE.md §20, the asking side): what the controller needs from the app to use this PC and
// the user's other computers, and the words around it. The app implements IAgentComputers over the peer link.
using System.Text;
using System.Text.Json.Nodes;

namespace HIB.Features.PhoneAgent;

/// <summary>A computer the assistant could use. <see cref="Problem"/>: "away" / "update" when it can't be used now.</summary>
public sealed record AgentComputer(string Id, string Name, string Platform, bool IsThis, string? Problem = null)
{
    public bool IsWindows => Platform == "windows";
    /// <summary>How the user is told about it.</summary>
    public string Called => IsThis ? "this PC" : Name;
}

public interface IAgentComputers
{
    /// <summary>This PC first, then the user's others.</summary>
    IReadOnlyList<AgentComputer> All();
    /// <summary>One op of §20.1; the answer has <c>ok</c>, and <c>error</c> when it isn't. Throws only when cancelled.</summary>
    Task<JsonObject> DoAsync(string id, string run, string op, JsonObject fields, CancellationToken ct);
    /// <summary>Sends a file that lies here to another computer, the way a dropped one goes. Null: it arrived; else why not.</summary>
    Task<string?> SendAsync(string path, string id, CancellationToken ct);
    /// <summary>Wakes a computer that sleeps; a sentence about how it went.</summary>
    Task<string> WakeAsync(string id, CancellationToken ct) => Task.FromResult("It can't be woken from here.");
    /// <summary>What it should know about H.I.B before it is asked (a monitor two computers share), or "".</summary>
    string Note => "";
    /// <summary>The person pressed Stop on this PC for that run.</summary>
    event Action<string>? Stopped;
    /// <summary>H.I.B's own window goes out of the way of what has to be looked at…</summary>
    void StepAside();
    /// <summary>…and comes back when the task is over.</summary>
    void ComeBack();
}

internal static class AgentWords
{
    public static string Problem(string? code, string name) => code switch
    {
        "off" => $"{name} doesn't let the assistant use it. It's a switch in H.I.B's settings there: “Let my assistant use this computer”.",
        "busy" => $"{name} is being used by someone or busy with another task.",
        "locked" => $"{name} is locked. It has to be unlocked first.",
        "permission" => $"{name} doesn't let H.I.B see or use that.",
        "stopped" => $"Stopped on {name}.",
        "secure" => "That's a password field. The user has to type it.",
        "notFound" => $"{name} has no app like that.",
        "update" => $"H.I.B on {name} is an older version that the assistant can't use yet. It needs the newest one.",
        "away" => $"{name} isn't connected directly right now. H.I.B has to be running there, on the same network.",
        _ => $"That didn't work on {name}.",
    };

    static readonly string[] ComputerWords =
        ["mac", "macbook", "laptop", "windows", "pc", "computer", "desktop", "safari", "finder", "ماك", "الماك", "الكمبيوتر", "كمبيوتر", "اللابتوب"];

    /// <summary>Is a request about a computer's own screen or apps, so the phone shouldn't be looked at first?</summary>
    public static bool AboutComputer(string said, IEnumerable<string> names)
    {
        var s = " " + Words(said) + " ";
        return ComputerWords.Any(w => s.Contains(" " + w + " ", StringComparison.Ordinal))
               || names.Select(Words).Any(n => n.Length > 0 && s.Contains(" " + n + " ", StringComparison.Ordinal));
    }

    internal static string Words(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Replace("'", "").Replace("’", ""))
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    /// <summary>The device meant by what the model said: "phone", a computer, or null when it isn't clear.</summary>
    public static (bool Phone, AgentComputer? Computer) Find(string said, string phoneName, IReadOnlyList<AgentComputer> computers)
    {
        var s = Words(said);
        if (s.Length == 0) return (false, null);
        if (computers.FirstOrDefault(c => Words(c.Name) == s) is { } exact) return (false, exact);
        if (s == Words(phoneName)) return (true, null);
        var plain = s.StartsWith("my ", StringComparison.Ordinal) ? s[3..] : s.StartsWith("the ", StringComparison.Ordinal) ? s[4..] : s;
        if (plain is "phone" or "android" or "android phone") return (true, null);
        if (plain is "this pc" or "this computer" or "here") return (false, computers.FirstOrDefault(c => c.IsThis));
        // "Mac" or "PC" names one when there is only one of its kind.
        bool? windows = plain switch { "pc" or "windows" or "windows pc" => true, "mac" or "macbook" => false, _ => null };
        var some = (windows is { } w ? computers.Where(c => c.IsWindows == w) : computers.Where(c => Words(c.Name).Contains(plain, StringComparison.Ordinal))).ToList();
        if (some.Count == 1) return (false, some[0]);
        if (some.Count == 0 && Words(phoneName).Contains(plain, StringComparison.Ordinal)) return (true, null);
        return (false, null);
    }

    /// <summary>What <c>apps</c> answered, as the model reads it.</summary>
    public static string AppList(JsonObject reply)
    {
        var open = new List<string>();
        var rest = new List<string>();
        foreach (var a in (reply["apps"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var windows = string.Join(" | ", (a["windows"] as JsonArray ?? []).Select(Json.Str).Where(t => !string.IsNullOrEmpty(t)).Take(6));
            var line = $"{Json.Str(a["name"])}{(Json.Bool(a["front"]) == true ? " (in front)" : "")}{(windows.Length == 0 ? "" : ": " + windows)}";
            (Json.Bool(a["running"]) == true ? open : rest).Add(line);
        }
        return "Open now:\n" + (open.Count == 0 ? "nothing" : string.Join("\n", open))
               + (rest.Count == 0 ? "" : "\n\nInstalled, not open:\n" + string.Join("\n", rest));
    }
}
