// H.I.B (docs/SPACE.md §25.2): the marks of the assistant on one screen, drawn like the Mac's InkView.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using HIB.Core.Assistant;
using HIB.Services;
using HIB.Views.Flick;

namespace HIB.Views;

public sealed partial class InkWindow : OverlayWindow
{
    readonly ScreenInk _ink;
    readonly Screen _screen;
    readonly Paper _paper;
    readonly HashSet<int> _traced = [];

    public InkWindow(ScreenInk ink, Screen screen) : base("Assistant", "")
    {
        (_ink, _screen) = (ink, screen);
        Root.Children.Add(_paper = new Paper(this));
        Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero) SetWindowDisplayAffinity(hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
        };
    }

    public PixelRect On => _screen.Bounds;
    public double Scale => _screen.Scaling > 0 ? _screen.Scaling : 1;
    protected override PixelRect AreaOn(Screen screen) => screen.Bounds;
    /// <summary>What it shows has to be seen, also over a game.</summary>
    protected override bool StaysOnTop => true;

    protected override void Animate(double time, double dt)
    {
        _ink.Tick();
        if (IsFadingOut || IsClosed) return;
        var now = _ink.Now;
        foreach (var m in _ink.Marks)
            if (m.Kind != InkKind.Write && now >= m.Begins && _traced.Add(m.Id)) _ink.Trace(m, AreaWidth, AreaHeight, _screen);
        if (_paper.Moves(now)) _paper.InvalidateVisual();
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    static FormattedText Text(string s, double size, FontWeight weight, IBrush brush, double width = 0)
    {
        var t = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);
        if (width > 0) t.MaxTextWidth = width;
        return t;
    }

    static (string Text, double Size, FontWeight Weight) Line(string l, double k) => l.StartsWith('#') ? (l.TrimStart('#', ' '), 17 * k, FontWeight.Bold) : (l, 15 * k, FontWeight.Medium);
    static double Lead(double k) => 7 * Math.Min(k, 4);

    /// <summary>The widest word and the height of all of a card's words, at a letter size in a width.</summary>
    public static (double W, double H) Measure(string says, double k, double width)
    {
        double w = 0, h = 0;
        foreach (var l in says.Split('\n'))
        {
            var (t, s, weight) = Line(l, k);
            h += Text(t, s, weight, Brushes.White, width).Height + Lead(k);
            foreach (var word in t.Split(' ', StringSplitOptions.RemoveEmptyEntries)) w = Math.Max(w, Text(word, s, weight, Brushes.White).Width);
        }
        return (w, h);
    }

    sealed class Paper(InkWindow window) : Control
    {
        double _until;
        string _last = "";

        /// <summary>Only while something changes: a still mark isn't drawn again and again over the whole screen.</summary>
        public bool Moves(double now)
        {
            var marks = window._ink.Marks;
            var what = string.Join(",", marks.Select(m => $"{m.Id}{m.Pressed}{m.ChangedAt}"));
            if (what != _last) { _last = what; _until = now + 0.8; }
            return now < _until || marks.Any(m => m.Waits || now < m.Begins + InkBoard.Reach + m.Draws + 0.6 || now > m.Ends - 0.4);
        }

        static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

        public override void Render(DrawingContext d)
        {
            var now = window._ink.Now;
            // Under a card over the whole screen the other marks aren't drawn: they would only shine through.
            var all = window._ink.Marks;
            var whole = all.Any(m => m.Full && now - m.ChangedAt > 0.25);
            foreach (var m in all.Where(m => !whole || m.Full))
                using (d.PushOpacity(Math.Clamp((m.Ends - now) / 0.3, 0, 1)))
                    if (m.Kind == InkKind.Write) Card(d, m, now); else Mark(d, m, now);
        }

        static Geometry Shape(IReadOnlyList<InkPoint> p)
        {
            var g = new StreamGeometry();
            using var c = g.Open();
            c.BeginFigure(new Point(p[0].X, p[0].Y), false);
            foreach (var q in p.Skip(1)) c.LineTo(new Point(q.X, q.Y));
            c.EndFigure(false);
            return g;
        }

        /// <summary>White underneath, so it can be seen on anything.</summary>
        static void Ink(DrawingContext d, Geometry g, bool done, double k)
        {
            var color = done ? FlickTheme.Lime : Color.FromRgb(0x42, 0x87, 0xFF);
            d.DrawGeometry(null, new Pen(FlickTheme.Solid(color, 0.16), 15 * k, null, PenLineCap.Round, PenLineJoin.Round), g);
            d.DrawGeometry(null, new Pen(FlickTheme.Solid(color, 0.25), 10 * k, null, PenLineCap.Round, PenLineJoin.Round), g);
            d.DrawGeometry(null, new Pen(FlickTheme.Solid(Colors.White, 0.95), 6.5 * k, null, PenLineCap.Round, PenLineJoin.Round), g);
            d.DrawGeometry(null, new Pen(FlickTheme.Solid(color), 3.6 * k, null, PenLineCap.Round, PenLineJoin.Round), g);
        }

        void Mark(DrawingContext d, InkMark m, double now)
        {
            var (frame, grown) = m.At(now);
            m = m with { Frame = frame };
            double thick = Math.Clamp(grown, 0.8, 3), k = InkRules.Letters(grown);
            double w = Bounds.Width, h = Bounds.Height, at = m.Begins + InkBoard.Reach;
            var way = InkRules.Path(m, w, h);
            var line = Ease((now - at) / Math.Max(0.01, m.Draws));
            if (line <= 0 || way.Count < 2) return;
            Ink(d, Shape(InkRules.Part(way, line)), m.Pressed, thick);
            var words = Ease((now - at - m.Draws * 0.85) / 0.25);
            if (words <= 0) return;
            if (m.Kind == InkKind.Arrow)
            {
                InkPoint t = way[^1], b = way[^4];
                var a = Math.Atan2(t.Y - b.Y, t.X - b.X);
                InkPoint Back(double s) => new(t.X - Math.Cos(a + s) * 17 * thick, t.Y - Math.Sin(a + s) * 17 * thick);
                using (d.PushOpacity(words)) Ink(d, Shape([Back(-0.5), t, Back(0.5)]), m.Pressed, thick);
            }
            if (m.Waits)
            {
                var u = (now - at) / 1.1 % 1; // it breathes: press here
                d.DrawRectangle(null, new Pen(FlickTheme.Solid(FlickTheme.Cyan, 0.7 * (1 - u)), 3), new RoundedRect(new Rect(m.Frame.X, m.Frame.Y, m.Frame.W, m.Frame.H).Inflate(3 + 12 * u), 12 + 8 * u));
            }
            if (m.Says.Length == 0 && m.Number == 0) return;
            var text = Text(m.Says, 15 * k, FontWeight.SemiBold, Brushes.White, 300 * k);
            double badge = m.Pressed || m.Number > 0 ? 24 * k : 0, gap = badge > 0 && m.Says.Length > 0 ? 8 * k : 0;
            double lw = 26 * k + badge + gap + (m.Says.Length > 0 ? text.Width : 0), lh = Math.Max(40 * k, text.Height + 20 * k);
            var f = InkRules.Label(lw, lh, InkRules.Labelled(m, w, h), w, h);
            var c = new Point(f.MidX, f.MidY);
            using var o = d.PushOpacity(words);
            using var z = d.PushTransform(Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateScale(0.7 + 0.3 * words, 0.7 + 0.3 * words) * Matrix.CreateTranslation(c.X, c.Y));
            d.DrawRectangle(FlickTheme.Solid(FlickTheme.Ink, 0.95), new Pen(FlickTheme.Solid(m.Pressed ? FlickTheme.Lime : FlickTheme.Cyan, 0.55)), new RoundedRect(new Rect(f.X, f.Y, f.W, f.H), 14));
            var x = f.X + 13 * k;
            if (badge > 0)
            {
                var mid = new Point(x + 12 * k, f.MidY);
                d.DrawEllipse(m.Pressed ? FlickTheme.Solid(FlickTheme.Lime) : Brushes.White, null, mid, 12 * k, 12 * k);
                var n = Text(m.Pressed ? "✓" : m.Number.ToString(CultureInfo.InvariantCulture), 14 * k, FontWeight.Bold, FlickTheme.Solid(FlickTheme.Ink));
                d.DrawText(n, new Point(mid.X - n.Width / 2, mid.Y - n.Height / 2));
                x += badge + gap;
            }
            if (m.Says.Length > 0) d.DrawText(text, new Point(x, f.MidY - text.Height / 2));
        }

        static void Card(DrawingContext d, InkMark m, double now)
        {
            var here = Ease((now - m.Begins) / 0.25);
            var (frame, k) = m.At(now);
            var f = new Rect(frame.X, frame.Y, frame.W, frame.H);
            var big = k >= 1.8 || m.Full;
            var q = Math.Clamp(k, 1, 2.6);
            using var o = d.PushOpacity(here);
            var round = m.Full ? 0 : 20 * Math.Clamp(k, 1, 2);
            d.DrawRectangle(FlickTheme.Solid(FlickTheme.Ink, m.Full ? 0.9 : 0.96), m.Full ? null : new Pen(FlickTheme.Solid(FlickTheme.Cyan, 0.4)), new RoundedRect(f, round),
                m.Full ? default : new BoxShadows(new BoxShadow { Blur = 26, OffsetY = 10, Color = Color.FromArgb(90, 0, 0, 0) }));
            using var clip = d.PushClip(new RoundedRect(f, round));
            var side = m.Full ? f.Width * 0.06 : 18 * q;
            var width = Math.Max(10, f.Width - 2 * side);
            var lines = m.Says.Split('\n').Select(l => { var (s, size, weight) = Line(l, k); return (s, Text(s, size, weight, Brushes.White, width)); }).ToList();
            double top = f.Y + 18 * q;
            if (!m.Full)
            {
                d.DrawEllipse(FlickTheme.Solid(FlickTheme.Cyan), null, new Point(f.X + side + 5, top + 7), 5.5, 5.5);
                d.DrawText(Text("H.I.B", 12, FontWeight.SemiBold, FlickTheme.Solid(Colors.White, 0.65)), new Point(f.X + side + 18, top - 1));
                top += 17 + Lead(k);
            }
            else top = f.Y + (f.Height - lines.Sum(l => l.Item2.Height + Lead(k)) + Lead(k)) / 2;
            var left = (int)Math.Max(0, (now - m.Begins - 0.2) * 90);
            foreach (var (s, t) in lines)
            {
                if (big) t.TextAlignment = TextAlignment.Center;
                // All of it takes its place at once; what isn't written yet can't be seen.
                if (left < s.Length) t.SetForegroundBrush(Brushes.Transparent, Math.Max(0, left), s.Length - Math.Max(0, left));
                d.DrawText(t, new Point(f.X + side, top));
                left -= Math.Min(left, s.Length);
                top += t.Height + Lead(k);
            }
        }
    }
}
