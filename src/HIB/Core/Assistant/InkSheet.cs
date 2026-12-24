// H.I.B (docs/SPACE.md §37.2): a dashboard the assistant puts over the apps: numbers, bars, a line, a ring, a list to tick off. It writes plain
// lines, this reads them and gives every part its place. Also the brush, and what a sketch is made of. The same rules as the Mac's InkSheet.swift
// and InkLogic.swift.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace HIB.Core.Assistant;

public sealed record InkBar(string Name, double Value, string Text);
public abstract record InkPart
{
    /// <summary><paramref name="Up"/>: whether the small note is good news, bad news or neither.</summary>
    public sealed record Number(string Name, string Value, string Note, bool? Up) : InkPart;
    public sealed record Bars(string Name, IReadOnlyList<InkBar> All) : InkPart;
    public sealed record Line(string Name, IReadOnlyList<InkBar> All) : InkPart;
    public sealed record Ring(string Name, double Share, string Text) : InkPart;
    public sealed record List(IReadOnlyList<(string Text, bool Done)> All) : InkPart;
    public sealed record Words(string Text) : InkPart;
}

public sealed partial class InkSheet
{
    public const int Most = 9, Longest = 1400;
    public const double Gap = 12, Edge = 18, Head = 52, Cell = 176;
    public string Title { get; } = "";
    public List<InkPart> Parts { get; } = [];

    /// <summary>One line each: <c># Title</c>, <c>Sales = 12,400 | +8%</c>, <c>bars Steps: Mon 4200, Tue 8000</c>, <c>line Visits: 3, 5, 8</c>,
    /// <c>ring Battery: 72%</c>, <c>[x] Done</c>, <c>[ ] Not yet</c>, or a sentence.</summary>
    public InkSheet(string text)
    {
        foreach (var raw in text.Replace("\\n", "\n").Split('\n'))
        {
            var l = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (l.Length == 0) continue;
            if (l[0] == '#')
            {
                var t = l.TrimStart('#', ' ');
                if (Title.Length == 0) Title = Cut(t, 60); else if (t.Length > 0) Add(new InkPart.Words(Cut(t, 200)));
            }
            else Add(Read(l));
        }
    }

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;
    void Add(InkPart p)
    {
        if (p is InkPart.List n && Parts.LastOrDefault() is InkPart.List old) { if (old.All.Count < 10) Parts[^1] = new InkPart.List([.. old.All, .. n.All]); return; }
        if (Parts.Count < Most) Parts.Add(p);
    }

    static InkPart Read(string s)
    {
        var plain = new InkPart.Words(Cut(s, 200));
        if (Ticked().Match(s) is { Success: true } t) return new InkPart.List([(Cut(t.Groups[2].Value, 70), t.Groups[1].Value.Trim().Length > 0)]);
        if (Chart().Match(s) is { Success: true } c)
        {
            string kind = c.Groups[1].Value.ToLowerInvariant(), name = Cut(c.Groups[2].Value, 40), rest = c.Groups[3].Value;
            if (kind == "ring")
            {
                if (Value(rest) is not { } v) return plain;
                // "72%", "3 of 4", "3/4"
                var share = Of().Match(rest) is { Success: true } o && Value(o.Groups[1].Value) is { } of ? of > 0 ? v / of : 0 : rest.Contains('%') || v > 1 ? v / 100 : v;
                return new InkPart.Ring(name, Math.Clamp(share, 0, 1), Cut(rest, 14));
            }
            var all = Items(rest).Select(Bar).OfType<InkBar>().ToList();
            return all.Count < 2 ? plain : kind == "line" ? new InkPart.Line(name, all.TakeLast(40).ToList()) : new InkPart.Bars(name, all.Take(8).ToList());
        }
        if (s.StartsWith("- ") || s.StartsWith("• ")) s = s[2..];
        if (Fact().Match(s) is { Success: true } f)
        {
            var note = Cut(f.Groups[3].Value, 40);
            return new InkPart.Number(f.Groups[1].Value, f.Groups[2].Value.TrimEnd(), note, note.Length == 0 ? null : note[0] is '+' or '↑' ? true : note[0] is '-' or '−' or '↓' ? false : null);
        }
        return new InkPart.Words(Cut(s, 200));
    }

    [GeneratedRegex(@"^(?:[-*•] ?)?\[([ xX✓]?)\] ?(.+)$")] private static partial Regex Ticked();
    [GeneratedRegex(@"^(bars?|line|ring) ([^:]*): ?(.+)$", RegexOptions.IgnoreCase)] private static partial Regex Chart();
    [GeneratedRegex(@"(?:of|/) ?([\d.,]+)")] private static partial Regex Of();
    [GeneratedRegex(@"^([^=]{1,40}?) ?= ?([^|]{1,40}?)(?: ?\| ?(.+))?$")] private static partial Regex Fact();
    [GeneratedRegex(@"(\d),(\d{3})(?!\d)")] private static partial Regex Thousands();
    [GeneratedRegex(@"^(.*?)[ =]*([-−]?[^\d\s=−-]?\d[\d.\u2009]*[^\d\s]{0,3})$")] private static partial Regex OneBar();
    [GeneratedRegex(@"-?\d[\d,]*(?:\.\d+)?")] private static partial Regex Figure();
    [GeneratedRegex(@"\d[\d,]*(?:\.\d+)?")] private static partial Regex Bare();

    /// <summary>Commas part the items, but not the thousands of a number.</summary>
    static IEnumerable<string> Items(string s) => (s.Contains(';') ? s.Split(';') : Thousands().Replace(s, "$1\u2009$2").Split(',')).Select(x => x.Trim()).Where(x => x.Length > 0);
    static InkBar? Bar(string s) => OneBar().Match(s) is { Success: true } m && Value(m.Groups[2].Value) is { } v ? new InkBar(Cut(m.Groups[1].Value.Trim(), 14), v, m.Groups[2].Value.Replace('\u2009', ',')) : null;
    static double? Value(string s)
        => Figure().Match(s.Replace("\u2009", "").Replace('−', '-')) is { Success: true } m && double.TryParse(m.Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>A number on its way to what it is: the same signs around it, counting up.</summary>
    public static string Counting(string text, double t)
    {
        if (t >= 1 || Bare().Match(text) is not { Success: true } m || !double.TryParse(m.Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return text;
        var places = m.Value.IndexOf('.') is >= 0 and var i ? m.Value.Length - i - 1 : 0;
        return text[..m.Index] + (v * Math.Max(0, t)).ToString((m.Value.Contains(',') ? "N" : "F") + places, CultureInfo.InvariantCulture) + text[(m.Index + m.Length)..];
    }

    /// <summary>Everything the marks of a dashboard say, to check what is asked for.</summary>
    public string Said => string.Join('\n', Parts.SelectMany(p => p switch
    {
        InkPart.Number n => [n.Name, n.Value, n.Note], InkPart.Bars b => b.All.Select(x => x.Name).Prepend(b.Name), InkPart.Line l => l.All.Select(x => x.Name).Prepend(l.Name),
        InkPart.Ring r => [r.Name, r.Text], InkPart.List l => l.All.Select(x => x.Text), InkPart.Words w => new[] { w.Text }, _ => [],
    }).Prepend(Title));

    /// <summary>Small parts stand side by side, charts take two places, and no row has a hole at its end. For letters of the normal size.</summary>
    public (double W, double H, IReadOnlyList<InkRect> Frames) Layout()
    {
        var small = Parts.Count(p => p is InkPart.Number or InkPart.Ring);
        int columns = small >= 3 || Parts.Count > 5 ? 3 : 2;
        var wide = columns * Cell + (columns - 1) * Gap;
        (int Places, double High) Wants(InkPart p) => p switch
        {
            InkPart.Number or InkPart.Ring => (1, 92), InkPart.Bars or InkPart.Line => (2, 150), InkPart.List l => (2, l.All.Count * 30 + 22),
            InkPart.Words w => (columns, Math.Ceiling(w.Text.Length * 7.6 / (wide - 28)) * 21 + 20), _ => (1, 92),
        };
        var rows = new List<List<int>>();
        var used = columns;
        for (var i = 0; i < Parts.Count; i++)
        {
            var n = Wants(Parts[i]).Places;
            if (used + n > columns) { rows.Add([]); used = 0; }
            rows[^1].Add(i);
            used += n;
        }
        var frames = new InkRect[Parts.Count];
        var y = Head;
        foreach (var r in rows)
        {
            double sum = r.Sum(i => Wants(Parts[i]).Places), h = r.Max(i => Wants(Parts[i]).High), one = (wide - (r.Count - 1) * Gap) / sum, x = Edge; // what is over is shared out
            foreach (var i in r) { var w = one * Wants(Parts[i]).Places; frames[i] = new InkRect(x, y, w, h); x += w + Gap; }
            y += h + Gap;
        }
        return (wide + Edge * 2, y - Gap + Edge, frames);
    }

    /// <summary>How long it builds itself up.</summary>
    public double Time => 0.5 + Parts.Count * 0.14 + 0.8;

    /// <summary>The light's way over a dashboard while it builds it: to every part, in turn.</summary>
    public IEnumerable<InkPoint> Tour(InkMark m)
    {
        yield return new InkPoint(m.Frame.X + 30 * m.K, m.Frame.Y + 6);
        foreach (var f in Layout().Frames) yield return new InkPoint(m.Frame.X + f.MidX * m.K, m.Frame.Y + (f.Y + Math.Min(f.H * 0.4, 50)) * m.K);
    }
}

public static class InkTones
{
    static readonly (string Word, InkTone Tone)[] Other = [("green", InkTone.Lime), ("gold", InkTone.Yellow), ("violet", InkTone.Purple), ("cyan", InkTone.Blue), ("dark", InkTone.Black), ("light", InkTone.White),
        ("أحمر", InkTone.Red), ("أزرق", InkTone.Blue), ("أخضر", InkTone.Lime), ("أصفر", InkTone.Yellow), ("برتقالي", InkTone.Orange), ("أبيض", InkTone.White), ("أسود", InkTone.Black)];
    public static InkTone? Of(string? s)
    {
        var t = (s ?? "").ToLowerInvariant();
        foreach (var c in Enum.GetValues<InkTone>()) if (t.Contains(c.ToString().ToLowerInvariant())) return c;
        foreach (var (w, c) in Other) if (t.Contains(w)) return c;
        return null;
    }
    public static (byte R, byte G, byte B) Rgb(this InkTone t) => t switch
    {
        InkTone.Blue => (66, 153, 255), InkTone.Lime => (92, 219, 115), InkTone.Yellow => (255, 214, 56), InkTone.Orange => (255, 148, 51), InkTone.Red => (255, 77, 82),
        InkTone.Pink => (255, 112, 179), InkTone.Purple => (158, 122, 255), InkTone.White => (250, 250, 255), _ => (9, 12, 33),
    };
    /// <summary>Dark words on it, or light ones.</summary>
    public static bool Bright(this InkTone t) { var (r, g, b) = t.Rgb(); return (r * 0.3 + g * 0.59 + b * 0.11) / 255 > 0.56; }
}

public static partial class InkRules
{
    // ---------------- a sketch ----------------

    /// <summary>A sketch from "10,10 40,60; 80,20 90,40": a list of points, a semicolon between the lines. Empty: nothing to draw.</summary>
    public static IReadOnlyList<IReadOnlyList<InkPoint>> Points(string? s)
    {
        var left = 700;
        var all = new List<IReadOnlyList<InkPoint>>();
        foreach (var l in (s ?? "").Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries).Take(60))
        {
            var n = Coordinate().Matches(l).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
            var p = n.Chunk(2).Where(c => c.Length == 2).Take(left).Select(c => new InkPoint(c[0], c[1])).ToList();
            left -= p.Count;
            if (p.Count > 0) all.Add(p);
        }
        return all;
    }
    [GeneratedRegex(@"-?\d{1,6}(?:\.\d{1,6})?")] private static partial Regex Coordinate();

    /// <summary>The frame of a sketch, and its lines within it.</summary>
    public static (InkRect Frame, IReadOnlyList<IReadOnlyList<InkPoint>> Lines) Unit(IReadOnlyList<IReadOnlyList<InkPoint>> l)
    {
        var all = l.SelectMany(p => p).ToList();
        if (all.Count == 0) return (default, []);
        double x = all.Min(p => p.X), y = all.Min(p => p.Y);
        var f = new InkRect(x, y, Math.Max(all.Max(p => p.X) - x, 1), Math.Max(all.Max(p => p.Y) - y, 1));
        return (f, l.Select(s => (IReadOnlyList<InkPoint>)s.Select(p => new InkPoint((p.X - f.X) / f.W, (p.Y - f.Y) / f.H)).ToList()).ToList());
    }

    static double Far(InkPoint a, InkPoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>A soft way through points that lie far apart; corners that are meant as corners stay corners.</summary>
    public static IReadOnlyList<InkPoint> Smooth(IReadOnlyList<InkPoint> p)
    {
        if (p.Count < 3) return p.Count == 1 ? [p[0], new InkPoint(p[0].X + 0.6, p[0].Y + 0.6)] : p;
        var closed = p[0] == p[^1];
        bool Sharp(int i)
        {
            var end = i == 0 || i == p.Count - 1;
            if (end && !closed) return true;
            InkPoint was = p[end ? p.Count - 2 : i - 1], next = p[end ? 1 : i + 1];
            double ax = p[i].X - was.X, ay = p[i].Y - was.Y, bx = next.X - p[i].X, by = next.Y - p[i].Y, l = Math.Sqrt(ax * ax + ay * ay) * Math.Sqrt(bx * bx + by * by);
            return l > 0 && (ax * bx + ay * by) / l < 0.35;
        }
        var way = new List<InkPoint> { p[0] };
        for (var i = 0; i < p.Count - 1; i++)
        {
            InkPoint a = p[i], b = p[i + 1], before = Sharp(i) ? a : i > 0 ? p[i - 1] : p[^2], after = Sharp(i + 1) ? b : i + 2 < p.Count ? p[i + 2] : p[1];
            var n = Math.Clamp((int)(Far(a, b) / 7), 1, 12);
            for (var k = 1; k <= n; k++)
            {
                double t = (double)k / n, t2 = t * t, t3 = t2 * t;
                double C(double w, double x, double y, double z) => 0.5 * (2 * x + (y - w) * t + (2 * w - 5 * x + 4 * y - z) * t2 + (3 * x - w - 3 * y + z) * t3);
                way.Add(new InkPoint(C(before.X, a.X, b.X, after.X), C(before.Y, a.Y, b.Y, after.Y)));
            }
        }
        return way;
    }

    /// <summary>The lines of a mark, each drawn without lifting the pen.</summary>
    public static IReadOnlyList<IReadOnlyList<InkPoint>> Strokes(InkMark m, double w, double h)
    {
        if (m.Kind == InkKind.Sketch) return m.Lines.Select(l => Smooth(l.Select(p => new InkPoint(m.Frame.X + p.X * m.Frame.W, m.Frame.Y + p.Y * m.Frame.H)).ToList())).ToList();
        var way = Path(m, w, h);
        return m.Kind == InkKind.Highlight ? way.Chunk(11).Select(c => (IReadOnlyList<InkPoint>)c).ToList() : [way];
    }

    // ---------------- the brush ----------------

    /// <summary>The line of a brush up to <paramref name="part"/> of its way: thick in the middle, thin where the pen goes down and up, never quite
    /// even. The same <paramref name="seed"/> gives the same line; three of them in turn make it live, as in a drawn film.</summary>
    public static IReadOnlyList<IReadOnlyList<InkPoint>> Brush(IReadOnlyList<IReadOnlyList<InkPoint>> strokes, double part, double width, int seed, bool even = false)
    {
        var left = strokes.Sum(Length) * Math.Clamp(part, 0, 1);
        var done = new List<IReadOnlyList<InkPoint>>();
        for (var n = 0; n < strokes.Count && left > 0.01; n++)
        {
            var s = strokes[n];
            if (s.Count < 2) continue;
            // Points at even distances, up to where the pen is
            double all = Length(s), end = Math.Min(all, left), step = Math.Max(2.5, Math.Min(6, all / 6)), gone = 0, next = step;
            left -= all;
            var way = new List<InkPoint> { s[0] };
            for (var i = 0; i < s.Count - 1; i++)
            {
                InkPoint a = s[i], b = s[i + 1];
                var d = Far(a, b);
                InkPoint On(double at) { var t = d > 0 ? (at - gone) / d : 0; return new InkPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }
                while (d > 0 && gone + d >= next && next < end) { way.Add(On(next)); next += step; }
                if (gone + d >= end) { way.Add(On(end)); break; }
                gone += d;
            }
            if (way.Count < 2) continue;
            var one = new InkPoint[way.Count * 2];
            for (var k = 0; k < way.Count; k++)
            {
                InkPoint p = way[k], a = way[Math.Max(0, k - 1)], b = way[Math.Min(way.Count - 1, k + 1)];
                double d = Math.Max(Far(a, b), 0.001), ux = -(b.Y - a.Y) / d, uy = (b.X - a.X) / d, at = Math.Min(k * step, end);
                var thin = even ? 1 : Math.Min(1, 0.35 + Math.Min(at, all - at) / Math.Max(0.001, Math.Min(26, all / 4)) * 0.65);
                double half = width / 2 * thin * (1 + (even ? 0.06 : 0.20) * Wave(at / 34, seed + n * 7)), off = Wave(at / 48, seed + n * 7 + 91) * Math.Min(1.1, width * 0.22);
                one[k] = new InkPoint(p.X + ux * (off + half), p.Y + uy * (off + half));
                one[^(k + 1)] = new InkPoint(p.X + ux * (off - half), p.Y + uy * (off - half));
            }
            done.Add(one);
        }
        return done;
    }

    /// <summary>A calm up and down between -1 and 1 that never repeats.</summary>
    public static double Wave(double x, int seed)
    {
        static double At(int i, int seed)
        {
            unchecked { var h = (ulong)(i * 374_761_393L + seed * 668_265_263L); h = (h ^ (h >> 13)) * 1_274_126_177; h ^= h >> 16; return (h & 0xFFFF) / 32767.5 - 1; }
        }
        var n = (int)Math.Floor(x);
        double t = x - n, s = t * t * (3 - 2 * t);
        return At(n, seed) * (1 - s) + At(n + 1, seed) * s;
    }

    /// <summary>The short lines that jump off a thing when the pen comes to rest, or when it was pressed. <paramref name="t"/> from 0 to 1.</summary>
    public static IReadOnlyList<(InkPoint A, InkPoint B)> Sparks(InkRect f, double t)
    {
        if (t is <= 0 or >= 1) return [];
        double jump = 1 - Math.Pow(1 - t, 3);
        var n = f.W > 160 ? 12 : 9;
        return Enumerable.Range(0, n).Select(i =>
        {
            double a = (i + 0.5 + 0.25 * Wave(i + 0.5, 5)) / n * 2 * Math.PI, c = Math.Cos(a), s = Math.Sin(a);
            // From the edge of the frame outwards, wherever that is
            double k = Math.Min(Math.Abs(c) > 0.001 ? f.W / 2 / Math.Abs(c) : double.MaxValue, Math.Abs(s) > 0.001 ? f.H / 2 / Math.Abs(s) : double.MaxValue) + 9, far = 6 + 15 * jump, len = 9 * (1 - t) * (i % 2 == 0 ? 1.25 : 0.8);
            InkPoint P(double d) => new(f.MidX + c * (k + d), f.MidY + s * (k + d));
            return (P(far), P(far + len));
        }).ToList();
    }

    /// <summary>The cross that takes a mark away: at its upper left corner, always on the screen.</summary>
    public static InkPoint Cross(InkRect f, double w, double h) => new(Math.Clamp(f.X - 4, 18, Math.Max(18, w - 18)), Math.Clamp(f.Y - 4, 24, Math.Max(24, h - 18)));
}
