// H.I.B (docs/SPACE.md §25.2): what the assistant draws on a screen to show something. Where a mark goes, what makes room for what, what may
// be written. No Avalonia. The same rules as the Mac's InkLogic.swift.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HIB.Core.Assistant;

public enum InkKind { Box, Circle, Underline, Arrow, Step, Write, Clear }

public readonly record struct InkPoint(double X, double Y);

public readonly record struct InkRect(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
    public double MidX => X + W / 2;
    public double MidY => Y + H / 2;
    public bool Has(InkPoint p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;
    public InkRect Grow(double by) => new(X - by, Y - by, W + 2 * by, H + 2 * by);
    /// <summary>Null when they don't meet.</summary>
    public InkRect? With(InkRect o)
    {
        double x = Math.Max(X, o.X), y = Math.Max(Y, o.Y), r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
        return r > x && b > y ? new InkRect(x, y, r - x, b - y) : null;
    }
}

/// <summary>One mark, in DIPs of its screen. Seconds: when its drawing begins, how long that takes, when it goes.</summary>
public sealed record InkMark(InkKind Kind, InkRect Frame, string Says = "", InkPoint? From = null, bool Waits = false)
{
    public int Id { get; init; }
    public int Number { get; init; }
    public double Begins { get; init; }
    public double Draws { get; init; }
    public double Ends { get; init; }
    public bool Pressed { get; init; }
    public bool Points => Kind is InkKind.Box or InkKind.Circle or InkKind.Underline or InkKind.Arrow;
}

public static partial class InkRules
{
    public const int Most = 8, Longest = 600;

    public static InkKind Kind(string? s) => Enum.TryParse<InkKind>(s, true, out var k) && Enum.IsDefined(k) ? k : InkKind.Circle;

    /// <summary>The words on a mark; null: nothing on the screen in H.I.B's name asks for a password or a code.</summary>
    public static string? Words(string? s, InkKind kind)
    {
        var lines = (s ?? "").Replace("\\n", "\n").Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0);
        var t = string.Join(kind == InkKind.Write ? "\n" : " ", lines);
        var most = kind == InkKind.Write ? Longest : 90;
        if (t.Length > most) t = t[..(char.IsHighSurrogate(t[most - 1]) ? most - 1 : most)];
        return Secret().IsMatch(t) || SecretArabic().IsMatch(t) ? null : t;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\b(enter|type|give|send|share|tell|provide|paste|write|confirm|submit|say|put in|fill in)\b[^.\n]{0,40}\b(password|passcode|passphrase|pin|cvv|card number|(verification|security|one[- ]time|login|sms|2fa) code)s?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
    [GeneratedRegex(@"(اكتب|ادخل|أدخل|ارسل|أرسل|اعطني|أعطني)[^.\n]{0,40}(كلمة السر|كلمة المرور|الرمز السري|رمز التحقق|رمز الدخول)")]
    private static partial Regex SecretArabic();

    /// <summary>Around the real thing there, when Windows knows it; the model's own guess is only close.</summary>
    public static InkRect Around(InkPoint p, InkRect? asked, InkRect? thing, double w, double h)
    {
        var all = new InkRect(0, 0, w, h);
        InkRect Room(InkRect r, double by) => r.Grow(by).With(all.Grow(-2)) ?? new InkRect(2, 2, 76, 52);
        var t = thing?.With(all);
        if (t is { } r0 && (r0.W < 5 || r0.H < 5 || r0.W * r0.H > w * h * 0.3)) t = null;
        if (asked is { W: > 8, H: > 8 } a)
        {
            if (t is { } x) { var both = a.With(x) is { } i ? i.W * i.H : 0; if (both / (a.W * a.H + x.W * x.H - both) > 0.3) return Room(x, 6); }
            return Room(a, 2);
        }
        if (t is { } n && n.Grow(8).Has(p)) return Room(n, 6);
        return Room(new InkRect(p.X - 38, p.Y - 26, 76, 52), 0);
    }

    public static (InkPoint From, InkPoint To) Arrow(InkRect f, InkPoint? from, double w, double h)
    {
        var a = from ?? new InkPoint(f.MidX + (f.MidX < w / 2 ? 1 : -1) * (f.W / 2 + 120), f.MidY + (f.MidY < h / 2 ? 1 : -1) * (f.H / 2 + 90));
        a = new InkPoint(Math.Clamp(a.X, 24, Math.Max(24, w - 24)), Math.Clamp(a.Y, 24, Math.Max(24, h - 24)));
        var (dx, dy) = (a.X - f.MidX, a.Y - f.MidY);
        var k = Math.Min(1, Math.Min(Math.Abs(dx) > 0.5 ? (f.W / 2 + 7) / Math.Abs(dx) : double.MaxValue, Math.Abs(dy) > 0.5 ? (f.H / 2 + 7) / Math.Abs(dy) : double.MaxValue));
        return (a, new InkPoint(f.MidX + dx * k, f.MidY + dy * k));
    }

    /// <summary>Under the mark, else over it, else beside it, and always on the screen.</summary>
    public static InkRect Label(double lw, double lh, InkRect f, double w, double h)
    {
        var x = Math.Clamp(f.MidX - lw / 2, 12, Math.Max(12, w - lw - 12));
        if (f.Bottom + 12 + lh < h - 12) return new InkRect(x, f.Bottom + 12, lw, lh);
        if (f.Y - 12 - lh > 30) return new InkRect(x, f.Y - 12 - lh, lw, lh);
        return new InkRect(f.Right + 12 + lw < w ? f.Right + 12 : Math.Max(12, f.X - 12 - lw), Math.Min(Math.Max(f.MidY - lh / 2, 30), h - lh - 12), lw, lh);
    }

    /// <summary>What a label stands beside: the thing, or where an arrow begins, so it never covers the tip.</summary>
    public static InkRect Labelled(InkMark m, double w, double h)
        => m.Kind == InkKind.Arrow && Arrow(m.Frame, m.From, w, h).From is var a ? new InkRect(a.X - 4, a.Y - 4, 8, 8) : m.Frame;

    /// <summary>The card: where it was asked for, else at the right, and never on what is being shown.</summary>
    public static InkRect Card(double cw, double ch, InkPoint? at, IReadOnlyList<InkRect> clear, double w, double h)
    {
        InkRect Put(double x, double y) => new(Math.Min(Math.Max(x, 20), Math.Max(20, w - cw - 20)), Math.Min(Math.Max(y, 40), Math.Max(40, h - ch - 110)), cw, ch);
        double right = w - cw - 28, low = h - ch - 120;
        var all = new List<InkRect>();
        if (at is { } p) all.Add(Put(p.X, p.Y));
        all.AddRange([Put(right, 60), Put(right, low), Put(28, 60), Put(28, low)]);
        foreach (var c in all) if (!clear.Any(r => r.Grow(14).With(c) is not null)) return c;
        return all[0];
    }

    /// <summary>The way the light takes around it, so the line follows it.</summary>
    public static IReadOnlyList<InkPoint> Path(InkMark m, double w, double h)
    {
        var f = m.Frame;
        var list = new List<InkPoint>();
        switch (m.Kind)
        {
            case InkKind.Box or InkKind.Step:
                var r = Math.Min(11, Math.Min(f.W / 2, f.H / 2));
                void Bow(double cx, double cy, double a, double b) { for (var i = 0; i <= 6; i++) { var t = a + (b - a) * i / 6; list.Add(new InkPoint(cx + Math.Cos(t) * r, cy + Math.Sin(t) * r)); } }
                const double q = Math.PI / 2;
                Bow(f.X + r, f.Bottom - r, q, 2 * q); Bow(f.X + r, f.Y + r, 2 * q, 3 * q); Bow(f.Right - r, f.Y + r, 3 * q, 4 * q); Bow(f.Right - r, f.Bottom - r, 0, q);
                list.Add(list[0]);
                break;
            case InkKind.Circle:
                for (var i = 0; i <= 64; i++) { double t = Math.PI * 0.75 + i / 64.0 * Math.PI * 2.16, g = 1 + i / 64.0 * 0.05; list.Add(new InkPoint(f.MidX + Math.Cos(t) * f.W / 2 * 1.16 * g, f.MidY + Math.Sin(t) * f.H / 2 * 1.22 * g)); }
                break;
            case InkKind.Underline:
                for (var i = 0; i <= 20; i++) list.Add(new InkPoint(f.X + f.W * i / 20, f.Bottom + 1 + Math.Sin(i / 20.0 * Math.PI * 2) * 1.6));
                break;
            case InkKind.Arrow:
                var (from, to) = Arrow(f, m.From, w, h);
                var (dx, dy) = (to.X - from.X, to.Y - from.Y);
                var up = dx < 0 ? 0.18 : -0.18;
                var c = new InkPoint((from.X + to.X) / 2 - dy * up, (from.Y + to.Y) / 2 + dx * up);
                for (var i = 0; i <= 24; i++) { double u = i / 24.0, v = 1 - u; list.Add(new InkPoint(v * v * from.X + 2 * v * u * c.X + u * u * to.X, v * v * from.Y + 2 * v * u * c.Y + u * u * to.Y)); }
                break;
        }
        return list;
    }

    public static double Length(IReadOnlyList<InkPoint> p) { var s = 0.0; for (var i = 1; i < p.Count; i++) s += Math.Sqrt(Math.Pow(p[i].X - p[i - 1].X, 2) + Math.Pow(p[i].Y - p[i - 1].Y, 2)); return s; }

    public static double Time(IReadOnlyList<InkPoint> p) => p.Count == 0 ? 0 : Math.Clamp(Length(p) / 1100, 0.4, 1.1);

    /// <summary>The first <paramref name="part"/> (0…1) of a way, by its length.</summary>
    public static IReadOnlyList<InkPoint> Part(IReadOnlyList<InkPoint> p, double part)
    {
        if (part >= 1 || p.Count < 2) return p;
        var left = Length(p) * Math.Max(0, part);
        var list = new List<InkPoint> { p[0] };
        for (var i = 1; i < p.Count; i++)
        {
            var d = Length([p[i - 1], p[i]]);
            if (d >= left) { var u = d <= 0 ? 0 : left / d; list.Add(new InkPoint(p[i - 1].X + (p[i].X - p[i - 1].X) * u, p[i - 1].Y + (p[i].Y - p[i - 1].Y) * u)); break; }
            left -= d;
            list.Add(p[i]);
        }
        return list;
    }
}

/// <summary>What is on the screen now. One thread at a time.</summary>
public sealed class InkBoard
{
    public const double Reach = 0.42;
    readonly List<InkMark> _marks = [];
    readonly HashSet<int> _pressed = [];
    int _last, _steps;
    double _stepAt = -1000, _penFree;

    public IReadOnlyList<InkMark> Marks => _marks;
    public bool WasPressed(int id) => _pressed.Contains(id);

    public InkMark Add(InkMark m, double w, double h, double now)
    {
        if (m.Kind == InkKind.Step)
        {
            if (now - _stepAt > 120) _steps = 0;
            (_steps, _stepAt) = (_steps + 1, now);
            m = m with { Number = _steps };
        }
        // One thing at a time: what was pointed at before makes room. Several in one breath stay together.
        _marks.RemoveAll(x => x.Points && m.Kind != InkKind.Write && now - x.Begins > 3 || x.Kind == InkKind.Write && m.Kind == InkKind.Write || x.Ends <= now || x.Waits && m.Waits);
        while (_marks.Count >= InkRules.Most) _marks.RemoveAt(0);
        var card = m.Kind == InkKind.Write;
        var begins = Math.Max(now, _penFree);
        var draws = card ? Math.Min(3.5, m.Says.Length / 90.0) : InkRules.Time(InkRules.Path(m, w, h));
        var seen = begins + draws + (card ? 0 : Reach);
        _penFree = card ? begins : seen + 0.15;
        m = m with { Id = ++_last, Begins = begins, Draws = draws, Ends = seen + (m.Waits ? 60 : card ? Math.Min(60, Math.Max(14, m.Says.Length / 11.0)) : m.Kind == InkKind.Step ? 30 : 12) };
        _marks.Add(m);
        return m;
    }

    public void Clear() { _marks.Clear(); _steps = 0; _penFree = 0; }
    public void Tidy(double now) => _marks.RemoveAll(m => m.Ends <= now);

    /// <summary>The person pressed there. A mark around it did its work and goes.</summary>
    public bool Press(InkPoint p, double now)
    {
        var any = false;
        for (var i = 0; i < _marks.Count; i++)
        {
            var m = _marks[i];
            if (m.Kind is InkKind.Write or InkKind.Clear || m.Pressed || now <= m.Begins || !m.Frame.Grow(6).Has(p)) continue;
            _pressed.Add(m.Id);
            _marks[i] = m with { Pressed = true, Waits = false, Ends = Math.Min(m.Ends, now + 0.7) };
            any = true;
        }
        return any;
    }
}

/// <summary>What to show, in desktop pixels of <paramref name="Display"/>.</summary>
public sealed record InkAsk(InkKind Kind, string Says, bool Waits, (int X, int Y)? At, PixelBoxed? Asked, PixelBoxed? Thing, (int X, int Y)? From, HIB.Core.Remote.PixelBox Display);

/// <summary>A box in desktop pixels.</summary>
public readonly record struct PixelBoxed(int X, int Y, int W, int H);

/// <summary>Draws on this computer's screen (the app has one; tests and no screen: none).</summary>
public interface IAssistantInk
{
    System.Threading.Tasks.Task<int> ShowAsync(InkAsk ask);
    (bool Pressed, bool There) State(int id);
    void Hide();
}
