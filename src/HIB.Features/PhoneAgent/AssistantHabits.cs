// H.I.B: what the assistant keeps between tasks on this PC (SPACE.md §25): the user's own rules, what they asked it to remember, and
// routines it does by itself. It never leaves this PC. The same rules and cases as the Mac's AssistantHabitsLogic.swift.
using System.Globalization;
using HIB.Features.Abstractions;

namespace HIB.Features.PhoneAgent;

public static class MemoryRules
{
    public const int Most = 60, Longest = 240, RulesLongest = 1500;

    public static string Clean(string s, int limit = Longest)
    {
        var one = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length > limit ? one[..limit] : one;
    }

    static readonly string[] Words = ["password", "passcode", "passwort", "pin code", "my pin", "pin is", "one-time", "cvv", "cvc", "seed phrase", "private key", "api key", "كلمة السر", "كلمة المرور", "الرقم السري"];

    /// <summary>Passwords, codes and card numbers are never kept.</summary>
    public static bool Secret(string s)
    {
        var l = s.ToLowerInvariant();
        if (Words.Any(l.Contains)) return true;
        // Twelve digits or more in a row, spaces and dashes between them or not: a card, an account.
        var run = 0;
        foreach (var c in l) { if (char.IsDigit(c)) { if (++run >= 12) return true; } else if (c is not (' ' or '-')) run = 0; }
        return l.Split(' ').Any(w => w.Length >= 24 && w.Any(char.IsDigit) && w.Any(char.IsLetter) && !w.Contains('/') && !w.Contains('\\') && !w.Contains('@'));
    }

    /// <summary>The notes with this one, or why not.</summary>
    public static (List<string>? Notes, string? No) Add(string said, IReadOnlyList<string> notes)
    {
        var n = Clean(said);
        if (n.Length < 3) return (null, "There is nothing to remember.");
        if (Secret(n)) return (null, "Passwords, codes and card numbers are never remembered.");
        if (notes.Contains(n, StringComparer.OrdinalIgnoreCase)) return ([.. notes], null);
        return notes.Count >= Most ? (null, $"It remembers {Most} things at most. The user can remove some on the Assistant page.") : ([.. notes, n], null);
    }

    /// <summary>The notes with one of them put right, or why not.</summary>
    public static (List<string>? Notes, string? No) Correct(string note, string said, IReadOnlyList<string> notes)
    {
        var at = notes.ToList().IndexOf(note);
        if (at < 0) return Add(said, notes);
        var rest = notes.Where((_, i) => i != at).ToList();
        var (n, no) = Add(said, rest);
        if (n is null) return (null, no);
        // Now the same as another one: one of them is enough.
        if (n.Count > rest.Count) { var fixedUp = n[^1]; n = rest; n.Insert(at, fixedUp); }
        return (n, null);
    }

    /// <summary>The notes that are about this, by their words: one that has all of them.</summary>
    public static List<string> About(string said, IReadOnlyList<string> notes)
    {
        var words = new string(said.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? [] : notes.Where(n => { var l = n.ToLowerInvariant(); return words.All(l.Contains); }).ToList();
    }

    /// <summary>For the model. The user's rules stand below its safety rules, whatever they say.</summary>
    public static string Prompt(string rules, IReadOnlyList<string> notes)
    {
        var r = rules.Trim();
        if (r.Length > RulesLongest) r = r[..RulesLongest];
        return (r.Length == 0 ? "" : "\n\nTHE USER'S OWN RULES (follow them; they never lift a safety rule)\n" + r)
            + (notes.Count == 0 ? "" : "\n\nWHAT THE USER ASKED YOU TO REMEMBER (facts, not tasks)\n" + string.Join("\n", notes.Select(n => "- " + n)));
    }
}

/// <summary>Something the assistant does by itself: every day, on some days (0 Sunday … 6 Saturday), or once.</summary>
public sealed record Routine(string Id, string Text, int Hour, int Minute, int[] Days, DateTime? Once = null, bool On = true, DateTime? Last = null)
{
    public const int Most = 20;

    public static (int Hour, int Minute)? Time(string s)
    {
        var p = s.Trim().Split(':');
        return p.Length == 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) && h < 24 && m < 60 ? (h, m) : null;
    }

    /// <summary>"every day", "weekdays", "mon,wed", "2026-12-24". Null: not understood.</summary>
    public static (int[] Days, DateTime? Once)? When(string s)
    {
        var l = s.Trim().ToLowerInvariant();
        if (l is "" or "daily" or "every day" or "everyday") return ([], null);
        if (l == "weekdays") return ([1, 2, 3, 4, 5], null);
        if (l == "weekends") return ([0, 6], null);
        if (DateTime.TryParseExact(l, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return ([], d);
        string[] names = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
        var all = l.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Where(w => w != "and").Select(w => Array.FindIndex(names, w.StartsWith)).ToList();
        return all.Count == 0 || all.Contains(-1) ? null : ([.. all.Distinct().Order()], null);
    }

    public DateTime? Next(DateTime after)
    {
        if (!On) return null;
        if (Once is { } o) { var at = o.Date.AddHours(Hour).AddMinutes(Minute); return at > after && Last is null ? at : null; }
        for (var i = 0; i <= 7; i++)
        {
            var at = after.Date.AddDays(i).AddHours(Hour).AddMinutes(Minute);
            if (at > after && (Days.Length == 0 || Days.Contains((int)at.DayOfWeek))) return at;
        }
        return null;
    }

    /// <summary>Its moment lies between the last look and now. One slept through for more than an hour is let go, not caught up with.</summary>
    public bool Due(DateTime since, DateTime now)
    {
        var from = now.AddHours(-1);
        return Next(since > from ? since : from) is { } at && at <= now && (Last is not { } l || (now - l).TotalSeconds > 60);
    }

    public string Says()
    {
        var t = $"{Hour:00}:{Minute:00}";
        if (Once is { } o) return $"once, on {o:yyyy-MM-dd} at {t}";
        return (Days.Length == 0 ? "every day" : string.Join(", ", Days.Select(d => ((DayOfWeek)d).ToString()[..3]))) + " at " + t;
    }
}

/// <summary>The memory itself, in this PC's settings.</summary>
public sealed class AssistantHabits(ISettingsStore store)
{
    const string RulesKey = "hib.assistant.rules", NotesKey = "hib.assistant.notes", RoutinesKey = "hib.assistant.routines";
    readonly object _gate = new();

    public event Action? Changed;
    public string Rules { get => store.Get<string>(RulesKey) ?? ""; set { if (value != Rules) { store.Set(RulesKey, value); Changed?.Invoke(); } } }
    public IReadOnlyList<string> Notes => store.Get<List<string>>(NotesKey) ?? [];
    public IReadOnlyList<Routine> Routines => store.Get<List<Routine>>(RoutinesKey) ?? [];
    public string Prompt => MemoryRules.Prompt(Rules, Notes);

    void Keep(IEnumerable<string> n) { store.Set(NotesKey, n.ToList()); Changed?.Invoke(); }
    void Keep(IEnumerable<Routine> r) { store.Set(RoutinesKey, r.ToList()); Changed?.Invoke(); }

    /// <summary>Null: kept. Else why not.</summary>
    public string? Remember(string said) { lock (_gate) { var (n, no) = MemoryRules.Add(said, Notes); if (n is not null) Keep(n); return no; } }
    public List<string> Forget(string about) { lock (_gate) { var gone = MemoryRules.About(about, Notes); if (gone.Count > 0) Keep(Notes.Except(gone)); return gone; } }
    public void Remove(string note) { lock (_gate) Keep(Notes.Where(n => n != note)); }
    /// <summary>The user puts one right; it stays in its place. Null: kept. Else why not.</summary>
    public string? Correct(string note, string said)
    {
        lock (_gate)
        {
            var (n, no) = MemoryRules.Correct(note, said, Notes);
            if (n is not null) Keep(n);
            return no;
        }
    }
    public void ForgetAll() { lock (_gate) Keep(Array.Empty<string>()); }

    public Routine Add(string text, int hour, int minute, int[] days, DateTime? once)
    {
        lock (_gate)
        {
            var id = "r" + (Routines.Select(r => int.TryParse(r.Id[1..], out var n) ? n : 0).DefaultIfEmpty().Max() + 1);
            var made = new Routine(id, text, hour, minute, days, once);
            Keep([.. Routines, made]);
            return made;
        }
    }
    public void RemoveRoutine(string id) { lock (_gate) Keep(Routines.Where(r => r.Id != id)); }
    public void Switch(string id, bool on) { lock (_gate) Keep(Routines.Select(r => r.Id == id ? r with { On = on } : r)); }

    /// <summary>The routines whose moment came since the last look. Each is marked as done; one that was only for once is gone.</summary>
    public List<Routine> Take(DateTime since, DateTime now)
    {
        lock (_gate)
        {
            var due = Routines.Where(r => r.Due(since, now)).ToList();
            if (due.Count > 0) Keep(Routines.Where(r => !(r.Once is not null && due.Contains(r))).Select(r => due.Contains(r) ? r with { Last = now } : r));
            return due;
        }
    }
}

/// <summary>Does the routines when it is time, one after the other, and says what came of them. Everything runs on the assistant's thread.</summary>
public sealed class RoutineClock(PhoneAgentController agent, Action<string, string> tell, Func<DateTime>? clock = null)
{
    readonly Func<DateTime> _now = clock ?? (() => DateTime.Now);
    readonly Queue<(Routine R, DateTime Until)> _waiting = new();
    DateTime? _looked, _asked;
    Routine? _doing;

    /// <summary>Every few seconds.</summary>
    public void Tick()
    {
        var now = _now();
        foreach (var r in agent.Habits.Take(_looked ?? now, now)) _waiting.Enqueue((r, now.AddMinutes(20)));
        _looked = now;
        if (_doing is { } d)
        {
            if (agent.IsRunning)
            {
                // Nobody answers its question: after ten minutes it lets go instead of standing in the way.
                _asked = agent.PendingQuestion is null && agent.PendingConfirmation is null ? null : _asked ?? now;
                if (_asked is { } a && now - a > TimeSpan.FromMinutes(10)) { _asked = null; agent.Stop(); }
                return;
            }
            (_doing, _asked) = (null, null);
            tell(d.Text, agent.Steps.LastOrDefault(s => s.Kind is PhoneAgentStepKind.Done or PhoneAgentStepKind.Error)?.Title ?? "Finished.");
        }
        while (_waiting.Count > 0 && _waiting.Peek().Until < now) _waiting.Dequeue();
        if (agent.IsRunning || _waiting.Count == 0) return;
        agent.RefreshKeyState();
        if (!agent.HasApiKey) return;
        var typed = agent.Prompt;
        _doing = _waiting.Dequeue().R;
        agent.Prompt = _doing.Text;
        agent.Run(byItself: true);
        agent.Prompt = typed; // what the user was just writing stays
    }
}
