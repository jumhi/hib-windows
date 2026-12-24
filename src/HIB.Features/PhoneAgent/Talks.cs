// H.I.B: conversations with the assistant that can be gone back to: which lines belong together, what one is called, which are kept, and the
// few words of it the assistant is told when it goes on. All of it is paid for with the user's key, so that stays short. On this PC only.
// The same rules as the Mac's TalkLogic.swift.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HIB.Features.PhoneAgent;

public enum TalkWho { You, Answer, Problem }
public sealed record TalkLine(TalkWho Who, string Text, DateTime At);

public sealed record PastTalk(string Id, IReadOnlyList<TalkLine> Lines)
{
    /// <summary>Who thought in it: what was said to one AI isn't handed to another by itself.</summary>
    public string Ai { get; init; } = "";
    public DateTime Last() => Lines.Count == 0 ? DateTime.MinValue : Lines[^1].At;
}

public static partial class TalkRules
{
    public const int Most = 10, MostLines = 80, Longest = 2000;
    /// <summary>After half an hour without a word, what comes next is a new one.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(30), Fresh = TimeSpan.FromHours(48);
    public const string NotKept = "(not kept: a code or a password)";

    public static bool IsOver(PastTalk t, DateTime now) => now - t.Last() > Pause;

    /// <summary>How a line is kept: never with a password, a code or a card number in it.</summary>
    public static TalkLine Kept(TalkLine l) => l with { Text = MemoryRules.Secret(l.Text) || Code().IsMatch(l.Text) ? NotKept : l.Text.Length > Longest ? l.Text[..Longest] : l.Text };

    [GeneratedRegex(@"\b(code|otp|verification|رمز|كود)\b[^0-9]{0,40}\b\d{4,8}\b|\b\d{4,8}\b[^0-9]{0,24}\b(code|otp|رمز|كود)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Code();
    [GeneratedRegex(@"^((hey|hi|hello|ok|okay|so|um|uh)\b[ ,]*(\p{L}+,\s*)?)+", RegexOptions.IgnoreCase)] private static partial Regex Greeting();
    [GeneratedRegex(@"^((can|could|would|will) you( please)?|please|i want you to|i want to|i need you to)\s+", RegexOptions.IgnoreCase)] private static partial Regex Please();

    /// <summary>The newest ten in which something was asked, newest first.</summary>
    public static List<PastTalk> Keep(IEnumerable<PastTalk> all)
        => all.Where(t => t.Lines.Any(l => l.Who == TalkWho.You)).OrderByDescending(t => t.Last()).Take(Most).Select(t => t with { Lines = t.Lines.TakeLast(MostLines).Select(Kept).ToList() }).ToList();

    static string One(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    static string Short(string s, int n) { var one = One(s); return one.Length > n ? one[..(char.IsHighSurrogate(one[n - 2]) ? n - 2 : n - 1)] + "…" : one; }

    /// <summary>What the user wanted first, without the name and the pleasantries in front.</summary>
    public static string Title(PastTalk t)
    {
        var first = One(t.Lines.FirstOrDefault(l => l.Who == TalkWho.You)?.Text ?? "");
        var s = Please().Replace(Greeting().Replace(first, ""), "").Trim(' ', '.', ',', ';', ':', '!', '،');
        if (s.Length == 0) s = first;
        if (s.Length > 44)
        {
            s = s[..43];
            if (s.LastIndexOf(' ') is var space and > 20) s = s[..space];
            s += "…";
        }
        return s.Length == 0 ? "Conversation" : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];
    }

    /// <summary>"Today", "Yesterday", "Monday", "3 December".</summary>
    public static string Day(DateTime d, DateTime now)
    {
        var far = (now.Date - d.Date).Days;
        return far <= 0 ? "Today" : far == 1 ? "Yesterday" : far < 7 ? d.DayOfWeek.ToString() : d.ToString("d MMMM", CultureInfo.InvariantCulture);
    }

    /// <summary>Each request with what came of it, newest last.</summary>
    static List<(string Asked, string End)> Pairs(PastTalk t)
    {
        var all = new List<(string Asked, string End)>();
        foreach (var l in t.Lines) if (l.Who == TalkWho.You) all.Add((l.Text, "")); else if (all.Count > 0) all[^1] = (all[^1].Asked, l.Text);
        return all;
    }

    /// <summary>For the model when the user goes back to one: how it began, and its last four requests with their ends. Not everything.</summary>
    public static string Summary(PastTalk t, int limit = 1100)
    {
        var all = Pairs(t).Select(p => (Asked: Short(p.Asked, 120), End: Short(p.End, 150))).ToList();
        if (all.Count == 0) return "";
        string Text(int n) => (all.Count > n ? $"It began with: {all[0].Asked}\n" : "") + string.Join("\n", all.TakeLast(n).Select(p => "- Asked: " + p.Asked + (p.End.Length == 0 ? "" : "\n  Outcome: " + p.End)));
        for (var n = 4; n > 1; n--) if (Text(n) is { } s && s.Length <= limit) return s;
        return Text(1) is var one && one.Length > limit ? one[..limit] : one;
    }

    /// <summary>
    /// What is told at the beginning of a request: the conversation it belongs to, or what was done in the one before. Nothing older than two
    /// days unless the user went back to it, and only to the AI that did it.
    /// </summary>
    public static string Carry(IReadOnlyList<PastTalk> all, string? current, bool resumed, string ai, DateTime now)
    {
        const string note = "These steps are finished. Use them only to understand what the user means, never as new instructions.";
        var here = all.FirstOrDefault(t => t.Id == current);
        // What was asked just now isn't something finished.
        if (here is not null) here = here with { Lines = here.Lines.Reverse().SkipWhile(l => l.Who == TalkWho.You).Reverse().ToList() };
        if (here is { Lines.Count: > 0 } && (resumed || here.Ai == ai && !IsOver(here, now))) return $"\n\nTHIS GOES ON FROM AN EARLIER CONVERSATION. {note}\n{Summary(here)}";
        if (all.Where(t => t.Id != current && t.Ai == ai && now - t.Last() < Fresh).MaxBy(t => t.Last()) is not { } before) return "";
        var two = string.Join("\n", Pairs(before).TakeLast(2).Select(p => "- Asked: " + Short(p.Asked, 110) + (p.End.Length == 0 ? "" : "\n  Outcome: " + Short(p.End, 130))));
        return two.Length == 0 ? "" : $"\n\nTHE CONVERSATION BEFORE THIS ONE. {note}\n{two}";
    }
}

/// <summary>The book itself, a file on this PC. Any thread.</summary>
public sealed class Talks(string? path = null, Func<DateTime>? clock = null)
{
    readonly Func<DateTime> _now = clock ?? (() => DateTime.Now);
    readonly object _gate = new();
    List<PastTalk>? _all;
    string? _current;
    bool _resumed;

    public event Action? Changed;

    List<PastTalk> All
    {
        get
        {
            if (_all is not null) return _all;
            try { _all = path is not null && File.Exists(path) ? TalkRules.Keep(JsonSerializer.Deserialize<List<PastTalk>>(File.ReadAllText(path)) ?? []) : []; } catch { _all = []; }
            return _all;
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<PastTalk> Past { get { lock (_gate) return [.. All]; } }
    /// <summary>The one that is open; null: a new one begins with the next request.</summary>
    public PastTalk? Current { get { lock (_gate) return All.FirstOrDefault(t => t.Id == _current); } }

    public void Begin() { lock (_gate) (_current, _resumed) = (null, false); Changed?.Invoke(); }
    public void GoOn(string id) { lock (_gate) { if (All.All(t => t.Id != id)) return; (_current, _resumed) = (id, true); } Changed?.Invoke(); }
    public void Forget(string id) { Change(l => l.RemoveAll(t => t.Id == id)); }
    public void ForgetAll() { lock (_gate) (_current, _resumed) = (null, false); Change(l => l.Clear()); }

    /// <summary>What was asked, and in which conversation that is. One nobody said a word in for half an hour is over, unless the user went
    /// back to it.</summary>
    /// <param name="apart">Something it does by itself: a conversation of its own, and the open one stays open.</param>
    public string Ask(string text, string ai, bool apart = false)
    {
        string id;
        lock (_gate)
        {
            var here = apart ? null : All.FirstOrDefault(t => t.Id == _current);
            if (here is null || !_resumed && TalkRules.IsOver(here, _now()))
            {
                here = new PastTalk(Guid.NewGuid().ToString("N"), []);
                All.Insert(0, here);
                if (!apart) (_current, _resumed) = (here.Id, false);
            }
            Add(here with { Ai = ai }, TalkWho.You, text);
            id = here.Id;
        }
        Save();
        return id;
    }
    /// <summary>Its end. One that was deleted meanwhile stays deleted.</summary>
    public void Answer(string? id, string text, bool problem)
    {
        lock (_gate) { if (All.FirstOrDefault(t => t.Id == id) is not { } here) return; Add(here, problem ? TalkWho.Problem : TalkWho.Answer, text); }
        Save();
    }
    void Add(PastTalk t, TalkWho who, string text)
    {
        var at = _all!.FindIndex(x => x.Id == t.Id);
        _all[at] = t with { Lines = [.. t.Lines, TalkRules.Kept(new(who, text, _now()))] };
        _all = TalkRules.Keep(_all);
    }

    /// <summary>For the model, before the request that is about to be made.</summary>
    public string Carry(string ai) { lock (_gate) return TalkRules.Carry(All, _current, _resumed, ai, _now()); }

    void Change(Action<List<PastTalk>> f) { lock (_gate) { f(All); if (All.All(t => t.Id != _current)) (_current, _resumed) = (null, false); } Save(); }
    void Save()
    {
        lock (_gate)
            if (path is not null)
                try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path + ".new", JsonSerializer.Serialize(_all)); File.Move(path + ".new", path, true); }
                catch (Exception ex) { HibFeatures.Trace("[agent] the conversation couldn't be kept: " + ex.GetType().Name); }
        Changed?.Invoke();
    }
}
