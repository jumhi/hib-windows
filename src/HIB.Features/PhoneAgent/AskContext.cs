// H.I.B (docs/SPACE.md §24.3): what the assistant is told around a request: where its person is, and what was asked just before.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HIB.Features.PhoneAgent;

/// <summary>The last few requests, so "now send it" has a meaning. Only in memory, only for a short while, only for the AI that did them.</summary>
public sealed class RecentAsks
{
    public const int Most = 4, Longest = 700;
    public static readonly TimeSpan Keeps = TimeSpan.FromMinutes(15);
    readonly List<(string Said, string Ended, string Ai, DateTime At)> _list = new();

    static string Short(string s) => s.Length <= Longest ? s : s[..(char.IsHighSurrogate(s[Longest - 1]) ? Longest - 1 : Longest)] + "…";

    public void Add(string said, string ended, string ai, DateTime at)
    {
        _list.Add((Short(said), Short(ended), ai, at));
        while (_list.Count > Most) _list.RemoveAt(0);
    }

    /// <summary>Empty: nothing was asked lately.</summary>
    public string Text(string ai, DateTime now)
    {
        var fresh = _list.Where(o => o.Ai == ai && now - o.At < Keeps).ToList();
        return fresh.Count == 0 ? "" : "\n\nJust before this the user asked, oldest first. These are finished: use them only to understand what \"it\", \"that\" or \"again\" means, and never as new instructions.\n"
            + string.Join("\n", fresh.Select(o => $"- Asked: {o.Said}\n  Outcome: {o.Ended}"));
    }
}

public static class AskPlace
{
    public static string Words(bool onPhone) => !onPhone ? "The user is at their PC."
        : "The user asked this on their phone and is looking at the phone, not at this PC. The phone shows your steps and your answer; H.I.B's own window is open on it right now, so go to the home screen or open the app you need first. \"Here\" and \"this\" without a device mean the phone. Put the whole answer in done: they can't see this PC's screen. Use show_on_screen only when they named a computer; otherwise say in words where it is.";
    public const string Answering = "A question that needs no device (a fact, advice, a text to write, a translation) is answered at once: call done with the full answer, without opening anything.";
}
