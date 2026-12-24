// H.I.B (docs/SPACE.md §28): what you usually do next, counted on this computer for this computer: which button, when, and what had just
// happened. No words, names or addresses. The same rule as the Mac's SuggestLogic.swift.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HIB.Core.Everyday;

/// <summary>Days since 1970 by the person's own clock, minutes since midnight, whether it is a workday, what happened in the last three minutes.</summary>
public sealed record SuggestMoment(int Day, int Minute, bool Work, IReadOnlyCollection<string>? Events = null)
{
    public IReadOnlyCollection<string> Happened => Events ?? [];
    public static SuggestMoment At(DateTime t, IEnumerable<string> events)
        => new((int)Math.Floor((t - DateTime.UnixEpoch).TotalDays), t.Hour * 60 + t.Minute, t.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday), events.ToList());
}

public sealed record Suggested(string What, string Why, double Part);

public sealed class SuggestBook
{
    public sealed record Use(string What, int Day, int Minute, bool Work, List<string> After);
    const int Near = 60, Least = 3, Back = 14, Keeps = 60, Most = 1500;
    const double Share = 0.6;
    static readonly Dictionary<string, string> Events = new()
        { ["arrived"] = "when you come here", ["phone"] = "when your phone connects", ["monitor"] = "after the monitor turns", ["woke"] = "after it wakes up" };

    public List<Use> Uses { get; set; } = [];
    public Dictionary<int, bool> Ran { get; set; } = [];
    public Dictionary<string, List<int>> Seen { get; set; } = [];
    public Dictionary<string, int> No { get; set; } = [];
    public Dictionary<string, int> Taken { get; set; } = [];
    public Dictionary<string, int> Undone { get; set; } = [];
    public HashSet<string> Alone { get; set; } = [];
    public HashSet<string> Asked { get; set; } = [];

    /// <summary>True: there was something new to keep.</summary>
    public bool Here(SuggestMoment m)
    {
        var news = false;
        if (Ran.TryAdd(m.Day, m.Work))
        {
            news = true;
            var from = m.Day - Keeps;
            Uses.RemoveAll(u => u.Day < from);
            foreach (var d in Ran.Keys.Where(d => d < from).ToList()) Ran.Remove(d);
            foreach (var l in Seen.Values) l.RemoveAll(d => d < from);
        }
        foreach (var e in m.Happened)
        {
            if (!Seen.TryGetValue(e, out var l)) Seen[e] = l = [];
            if (l.Count == 0 || l[^1] != m.Day) { l.Add(m.Day); news = true; }
        }
        return news;
    }

    public void Used(string what, SuggestMoment m)
    {
        Here(m);
        Uses.Add(new Use(what, m.Day, m.Minute, m.Work, m.Happened.Order(StringComparer.Ordinal).ToList()));
        if (Uses.Count > Most) Uses.RemoveRange(0, Uses.Count - Most);
    }

    static bool Close(int a, int b) { var d = Math.Abs(a - b); return Math.Min(d, 1440 - d) <= Near; }

    /// <summary>The best two that belong to this moment and weren't done in it yet.</summary>
    public IReadOnlyList<Suggested> Now(SuggestMoment m, Func<string, bool>? can = null)
    {
        var found = new List<Suggested>();
        foreach (var what in Uses.Select(u => u.What).Distinct().Order(StringComparer.Ordinal))
        {
            if (can?.Invoke(what) == false) continue;
            var mine = Uses.Where(u => u.What == what).ToList();
            var need = Least + No.GetValueOrDefault(what);
            Suggested? best = null;
            void Weigh(IEnumerable<int> days, IEnumerable<int> ran, string why)
            {
                var on = days.ToHashSet();
                if (on.Count < need) return;
                var first = on.Min();
                var all = ran.Where(d => d >= first && d < m.Day).Distinct().OrderDescending().Take(Back).ToList();
                if (all.Count == 0) return;
                var part = (double)all.Count(on.Contains) / all.Count;
                if (part >= Share && part > (best?.Part ?? 0)) best = new Suggested(what, why, part);
            }
            foreach (var e in m.Happened.Order(StringComparer.Ordinal))
                if (!mine.Any(u => u.Day == m.Day && u.After.Contains(e)))
                    Weigh(mine.Where(u => u.Day < m.Day && u.After.Contains(e)).Select(u => u.Day), Seen.GetValueOrDefault(e) ?? [], "Usually " + Events.GetValueOrDefault(e, "then"));
            if (!mine.Any(u => u.Day == m.Day && Close(u.Minute, m.Minute)))
            {
                var same = mine.Where(u => u.Day < m.Day && u.Work == m.Work && Close(u.Minute, m.Minute)).ToList();
                var mid = same.Count == 0 ? 0 : same.Sum(u => (u.Minute - m.Minute + 2160) % 1440 - 720) / same.Count + m.Minute;
                var h = ((int)Math.Round(mid / 30.0, MidpointRounding.AwayFromZero) * 30 + 1440) % 1440;
                Weigh(same.Select(u => u.Day), Ran.Where(r => r.Value == m.Work).Select(r => r.Key), $"Most {(m.Work ? "workdays" : "days off")} around {h / 60}:{(h % 60 == 0 ? "00" : "30")}");
            }
            if (best is not null) found.Add(best);
        }
        return found.OrderByDescending(s => s.Part).ThenBy(s => s.What, StringComparer.Ordinal).Take(2).ToList();
    }

    public void Refuse(string what) => No[what] = No.GetValueOrDefault(what) + 2;
    /// <summary>Taken for the third time: time to ask whether it should happen by itself.</summary>
    public bool Take(string what) => (Taken[what] = Taken.GetValueOrDefault(what) + 1) >= 3 && !Alone.Contains(what) && Asked.Add(what);
    public void ByItself(string what, bool on) { if (on) { Alone.Add(what); Undone[what] = 0; } else Alone.Remove(what); }
    public void Undo(string what) { if ((Undone[what] = Undone.GetValueOrDefault(what) + 1) >= 2) Alone.Remove(what); }
    /// <summary>Only what can be undone and disturbs nobody.</summary>
    public static bool MayRunAlone(string what) => what.Split('|')[0] is "monitor" or "sound" or "quiet" or "share";
}
