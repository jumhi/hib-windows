// H.I.B (docs/SPACE.md §25.2): the marks of the assistant on one screen, drawn like the Mac's InkViews
// and InkDashboard: a brush whose line lives, sparks when it comes to rest, words in a bubble, a card, and a dashboard that builds itself. Everything
// follows from the time, so a picture at any moment is the same picture.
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
        double _until, _drawn;
        string _last = "";
        bool Calm => window._ink.Calm;

        /// <summary>Every picture while something is drawn, a few a second while a line lives, none once it is at rest: the window is as large as the screen.</summary>
        public bool Moves(double now)
        {
            var marks = window._ink.Marks;
            var what = window._ink.Moves + string.Join(",", marks.Select(m => $"{m.Id}{m.Pressed}{m.ChangedAt}"));
            if (what != _last) { _last = what; _until = now + 0.9; }
            var rate = 0.0;
            foreach (var m in marks)
            {
                var over = now - m.Begins - (m.Card ? 0 : InkBoard.Reach) - m.Draws;
                if (now >= m.Begins && over < 0.8 || now > m.Ends - 0.4) rate = 60;
                else if (now < m.Begins || Calm || m.Card || m.Kind == InkKind.Spotlight) continue;
                else if (m.Waits || m.Kind == InkKind.Arrow && over < 14) rate = Math.Max(rate, 24);
                else if (over < 14) rate = Math.Max(rate, 7);
            }
            if (now < _until) rate = 60;
            if (rate == 0 || rate < 60 && now - _drawn < 1 / rate) return false;
            _drawn = now;
            return true;
        }

        static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        /// <summary>Over its aim and back again.</summary>
        static double Spring(double t) => t <= 0 ? 0 : t > 1.2 ? 1 : 1 - Math.Exp(-t * 9) * Math.Cos(t * 13);
        static Color Of(InkTone t) { var (r, g, b) = t.Rgb(); return Color.FromRgb(r, g, b); }
        static readonly Color Blue = Color.FromRgb(0x42, 0x87, 0xFF);
        static IDisposable Around(DrawingContext d, Point c, double scale) => d.PushTransform(Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(c.X, c.Y));

        public override void Render(DrawingContext d)
        {
            var now = window._ink.Now;
            // Under a card over the whole screen the other marks aren't drawn: they would only shine through.
            var all = window._ink.Marks;
            var whole = all.Any(m => m.Full && now - m.ChangedAt > 0.25);
            foreach (var m in all.Where(m => !whole || m.Full).OrderBy(m => m.Kind != InkKind.Spotlight))
                using (d.PushOpacity(Math.Clamp((m.Ends - now) / 0.3, 0, 1) * window._ink.Seen(m.Id)))
                    if (m.Kind == InkKind.Write) Card(d, m, now); else if (m.Kind == InkKind.Board) Board(d, m, now); else Mark(d, m, now);
        }

        // ---------------- lines ----------------

        static Geometry Filled(IReadOnlyList<IReadOnlyList<InkPoint>> shapes)
        {
            var g = new StreamGeometry();
            using var c = g.Open();
            c.SetFillRule(FillRule.NonZero);
            foreach (var p in shapes)
            {
                c.BeginFigure(new Point(p[0].X, p[0].Y), true);
                for (var i = 1; i < p.Count; i++) c.LineTo(new Point(p[i].X, p[i].Y));
                c.EndFigure(true);
            }
            return g;
        }

        void Mark(DrawingContext d, InkMark m, double now)
        {
            var (frame, grown) = m.At(now);
            m = m with { Frame = frame };
            double k = Math.Clamp(grown, 0.8, 3), w = Bounds.Width, h = Bounds.Height, t = now - m.Begins - InkBoard.Reach, over = t - m.Draws;
            if (Calm && t > 0) (t, over) = (1e6, 1e6);
            if (t <= 0) return;
            var tone = m.Pressed ? FlickTheme.Lime : m.Tone is { } own ? Of(own) : Blue;
            if (m.Kind == InkKind.Spotlight) { Dark(d, m, t, m.Tone is null && !m.Pressed ? FlickTheme.Cyan : tone); Label(d, m, w, h, InkRules.Letters(grown), Calm ? 1 : t, now); return; }

            var strokes = InkRules.Strokes(m, w, h);
            if (strokes.All(s => s.Count < 2)) return;
            var part = Ease(t / Math.Max(0.01, m.Draws));
            var seed = Calm || over > 14 && !m.Waits ? 1 : (int)(t * 7) % 3 + 1; // three lines in turn: it lives
            Geometry Line(double width, IReadOnlyList<IReadOnlyList<InkPoint>> s, double p, bool even = false) => Filled(InkRules.Brush(s, p, width, seed, even));
            if (m.Kind == InkKind.Highlight)
            {
                d.DrawGeometry(FlickTheme.Solid(m.Pressed ? FlickTheme.Lime : Of(m.Tone ?? InkTone.Yellow), 0.42), null, Line(m.Frame.H / strokes.Count * 1.12, strokes, part, true));
                Label(d, m, w, h, InkRules.Letters(grown), Calm ? 1 : over + m.Draws * 0.15, now);
                return;
            }
            // An arrow doesn't lie still: it knocks at what it means
            double kx = 0, ky = 0;
            var all = new List<(IReadOnlyList<IReadOnlyList<InkPoint>> Lines, double Part)> { (strokes, part) };
            if (m.Kind == InkKind.Arrow)
            {
                InkPoint tip = strokes[0][^1], b = strokes[0][^4];
                double a = Math.Atan2(tip.Y - b.Y, tip.X - b.X), l = 21 * k * (Calm ? 1 : Spring(over + 0.06));
                InkPoint[] Side(double s) => [tip, new InkPoint(tip.X - Math.Cos(a + s) * l, tip.Y - Math.Sin(a + s) * l)];
                if (l > 1) { all.Add(([Side(-0.55)], 1)); all.Add(([Side(0.55)], 1)); }
                if (over > 0.5 && !Calm && (over < 14 || m.Waits)) { var u = Math.Pow(Math.Sin((over - 0.5) * 4.4), 2) * 6; (kx, ky) = (-Math.Cos(a) * u, -Math.Sin(a) * u); }
            }
            using (d.PushTransform(Matrix.CreateTranslation(kx, ky)))
            {
                if (m.Waits && over > 0.3 && !Calm)
                {
                    var u = (over - 0.3) / 1.25 % 1; // it calls until you press
                    using (Around(d, new Point(m.Frame.MidX, m.Frame.MidY), 1 + 0.16 * u * Math.Min(1, 90 / Math.Max(m.Frame.W, 1))))
                    using (d.PushOpacity(0.75 * (1 - u))) d.DrawGeometry(FlickTheme.Solid(m.Tone is null ? FlickTheme.Cyan : tone), null, Line(3.4 * k, strokes, 1));
                }
                void Layer(double width, IBrush brush) { foreach (var (s, p) in all) d.DrawGeometry(brush, null, Line(width * k, s, p)); }
                Layer(17, FlickTheme.Solid(tone, 0.10));
                Layer(12.5, FlickTheme.Solid(tone, 0.20));
                Layer(7.6, FlickTheme.Solid(m.Tone == InkTone.White ? FlickTheme.Ink : Colors.White, m.Tone == InkTone.White ? 0.85 : 0.96)); // white underneath, so it can be seen on anything
                Layer(4.4, m.Tone is not null || m.Pressed ? FlickTheme.Solid(tone) : new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(m.Frame.X, m.Frame.Y, RelativeUnit.Absolute), EndPoint = new RelativePoint(m.Frame.Right, m.Frame.Bottom, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(FlickTheme.Cyan, 0), new GradientStop(Blue, 0.5), new GradientStop(FlickTheme.Lavender, 1) },
                });
            }
            if (!Calm && m.Kind != InkKind.Sketch)
            {
                Sparks(d, InkRules.Sparks(m.Kind == InkKind.Underline ? new InkRect(m.Frame.X, m.Frame.Bottom - 4, m.Frame.W, 8) : m.Frame, over / 0.5), tone, k);
                if (m.Pressed) Sparks(d, InkRules.Sparks(m.Frame, (now - m.PressedAt) / 0.55), FlickTheme.Lime, k);
            }
            Label(d, m, w, h, InkRules.Letters(grown), Calm ? 1 : over + m.Draws * 0.15, now);
        }

        static void Sparks(DrawingContext d, IReadOnlyList<(InkPoint A, InkPoint B)> all, Color tone, double k)
        {
            foreach (var (a, b) in all)
            {
                Point p = new(a.X, a.Y), q = new(b.X, b.Y);
                d.DrawLine(new Pen(FlickTheme.Solid(Colors.White, 0.95), 6 * k, null, PenLineCap.Round), p, q);
                d.DrawLine(new Pen(FlickTheme.Solid(tone), 3.2 * k, null, PenLineCap.Round), p, q);
            }
        }

        /// <summary>Everything but the thing goes dark.</summary>
        void Dark(DrawingContext d, InkMark m, double t, Color tone)
        {
            var open = Calm ? 0 : 420 * (1 - Spring(t * 0.8));
            var hole = new Rect(m.Frame.X, m.Frame.Y, m.Frame.W, m.Frame.H).Inflate(Math.Max(0, 10 + open));
            double round = 14 + Math.Max(0, open) * 0.6;
            using (d.PushOpacity(Ease(t / 0.25)))
            {
                d.DrawGeometry(FlickTheme.Solid(Colors.Black, 0.6), null, new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { new RectangleGeometry(new Rect(Bounds.Size)), new RectangleGeometry(hole) { RadiusX = round, RadiusY = round } } });
                d.DrawRectangle(null, new Pen(FlickTheme.Solid(tone, 0.95), 3), new RoundedRect(hole, round));
            }
        }

        /// <summary>The words, in a bubble with a small tail towards what it is about. <paramref name="t"/>: seconds since it came.</summary>
        void Label(DrawingContext d, InkMark m, double w, double h, double k, double t, double now)
        {
            if (t <= 0 || m.Says.Length == 0 && m.Number == 0) return;
            var ground = m.Tone is { } own ? Of(own) : FlickTheme.Ink;
            var ink = m.Tone is { } o && o.Bright() ? FlickTheme.Ink : Colors.White;
            var text = Text(m.Says, 15 * k, FontWeight.SemiBold, FlickTheme.Solid(ink), 300 * k);
            double badge = m.Pressed || m.Number > 0 ? 25 * k : 0, gap = badge > 0 && m.Says.Length > 0 ? 8 * k : 0;
            double lw = 28 * k + badge + gap + (m.Says.Length > 0 ? text.Width : 0), lh = Math.Max(42 * k, text.Height + 20 * k);
            var about = InkRules.Labelled(m, w, h);
            var f = InkRules.Label(lw, lh, about, w, h);
            bool below = f.Y > about.MidY, beside = f.X > about.Right || f.Right < about.X;
            var z = Calm ? 1 : Spring(t);
            var from = new Point(Math.Clamp(about.MidX, f.X, f.Right), below ? f.Y : f.Bottom);
            using var see = d.PushOpacity(Ease(t / 0.18));
            using var turn = d.PushTransform(Matrix.CreateTranslation(-from.X, -from.Y) * Matrix.CreateScale(0.3 + 0.7 * z, 0.3 + 0.7 * z) * Matrix.CreateRotation((1 - z) * (below ? -0.12 : 0.12)) * Matrix.CreateTranslation(from.X, from.Y));
            var box = new Rect(f.X, f.Y, f.W, f.H);
            var edge = new Pen(FlickTheme.Solid(m.Pressed ? FlickTheme.Lime : m.Tone is null ? FlickTheme.Cyan : ink, m.Tone is null || m.Pressed ? 0.55 : 0.25));
            d.DrawRectangle(FlickTheme.Solid(ground, 0.97), edge, new RoundedRect(box, Math.Min(16, f.H / 2)), new BoxShadows(new BoxShadow { Blur = 18, OffsetY = 5, Color = Color.FromArgb(82, 0, 0, 0) }));
            if (!beside)
            {
                double x = Math.Clamp(about.MidX, f.X + 24, Math.Max(f.X + 24, f.Right - 24)), y = below ? f.Y + 1 : f.Bottom - 1, up = below ? -9 : 9;
                var tail = new StreamGeometry();
                using (var c = tail.Open())
                {
                    c.BeginFigure(new Point(x - 9, y), true);
                    c.QuadraticBezierTo(new Point(x - 2, y + up * 0.3), new Point(x + 2, y + up));
                    c.QuadraticBezierTo(new Point(x + 3, y + up * 0.3), new Point(x + 9, y));
                    c.EndFigure(true);
                }
                d.DrawGeometry(FlickTheme.Solid(ground), null, tail);
            }
            var left = f.X + 14 * k;
            if (badge > 0)
            {
                var mid = new Point(left + 12.5 * k, f.MidY);
                d.DrawEllipse(m.Pressed || m.Tone is null ? FlickTheme.Solid(FlickTheme.Lime) : Brushes.White, null, mid, 12.5 * k, 12.5 * k);
                if (m.Pressed) Tick(d, new Point(mid.X - 9 * k, mid.Y - 9 * k), k, FlickTheme.Ink, Calm ? 1 : Ease((now - m.PressedAt - 0.08) / 0.28));
                else { var n = Text(m.Number.ToString(CultureInfo.InvariantCulture), 13 * k, FontWeight.ExtraBold, FlickTheme.Solid(FlickTheme.Ink)); d.DrawText(n, new Point(mid.X - n.Width / 2, mid.Y - n.Height / 2)); }
                left += badge + gap;
            }
            if (m.Says.Length > 0) d.DrawText(text, new Point(left, f.MidY - text.Height / 2));
        }

        /// <summary>Done, drawn as if with the pen, in a square of 18.</summary>
        static void Tick(DrawingContext d, Point at, double k, Color c, double part)
        {
            var way = InkRules.Part([new(at.X + 4.4 * k, at.Y + 9.4 * k), new(at.X + 7.6 * k, at.Y + 12.6 * k), new(at.X + 13.6 * k, at.Y + 5.6 * k)], part);
            var pen = new Pen(FlickTheme.Solid(c), 2.4 * k, null, PenLineCap.Round, PenLineJoin.Round);
            if (part > 0) for (var i = 1; i < way.Count; i++) d.DrawLine(pen, new Point(way[i - 1].X, way[i - 1].Y), new Point(way[i].X, way[i].Y));
        }

        // ---------------- paper ----------------

        static void Sheet(DrawingContext d, InkMark m, Rect f, double round)
        {
            var ground = m.Tone is { } own ? Of(own) : FlickTheme.Ink;
            d.DrawRectangle(FlickTheme.Solid(ground, m.Full ? m.Tone is null ? 0.9 : 0.97 : 0.96), m.Full ? null : new Pen(FlickTheme.Solid(m.Tone is null ? FlickTheme.Cyan : Colors.White, 0.4)), new RoundedRect(f, round),
                m.Full ? default : new BoxShadows(new BoxShadow { Blur = 26, OffsetY = 10, Color = Color.FromArgb(90, 0, 0, 0) }));
        }

        void Card(DrawingContext d, InkMark m, double now)
        {
            var (frame, k) = m.At(now);
            var f = new Rect(frame.X, frame.Y, frame.W, frame.H);
            var ink = m.Tone is { } own && own.Bright() ? FlickTheme.Ink : Colors.White;
            var big = k >= 1.8 || m.Full;
            var q = Math.Clamp(k, 1, 2.6);
            using var o = d.PushOpacity(Ease((now - m.Begins) / 0.25));
            using var z = Around(d, f.Center, Calm || m.Full ? 1 : 0.86 + 0.14 * Spring(now - m.Begins));
            var round = m.Full ? 0 : 20 * Math.Clamp(k, 1, 2);
            Sheet(d, m, f, round);
            using var clip = d.PushClip(new RoundedRect(f, round));
            var side = m.Full ? f.Width * 0.06 : 18 * q;
            var width = Math.Max(10, f.Width - 2 * side);
            var lines = m.Says.Split('\n').Select(l => { var (s, size, weight) = Line(l, k); return (s, Text(s, size, weight, FlickTheme.Solid(ink), width)); }).ToList();
            double top = f.Y + 18 * q;
            if (!m.Full)
            {
                Sign(d, new Point(f.X + side + 5, top + 7), ink, m.Tone is null);
                top += 17 + Lead(k);
            }
            else top = f.Y + (f.Height - lines.Sum(l => l.Item2.Height + Lead(k)) + Lead(k)) / 2;
            var left = Calm ? int.MaxValue : (int)Math.Max(0, (now - m.Begins - 0.2) * 90);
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

        static void Sign(DrawingContext d, Point dot, Color ink, bool own)
        {
            d.DrawEllipse(FlickTheme.Solid(own ? FlickTheme.Cyan : ink), null, dot, 5.5, 5.5);
            d.DrawText(Text("H.I.B", 12, FontWeight.SemiBold, FlickTheme.Solid(ink, 0.65)), new Point(dot.X + 13, dot.Y - 8));
        }

        // ---------------- a dashboard ----------------

        /// <summary>As large as it may be and no wider than its place.</summary>
        static FormattedText Fit(string s, double size, FontWeight weight, IBrush brush, double width, double least = 0.45)
        {
            var t = Text(s, size, weight, brush);
            if (t.Width <= width || width <= 0) return t;
            t = Text(s, size * Math.Max(least, width / t.Width), weight, brush);
            if (t.Width > width) { t.MaxTextWidth = width; t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
            return t;
        }

        void Board(DrawingContext d, InkMark m, double now)
        {
            var (frame, k) = m.At(now);
            var sheet = new InkSheet(m.Says);
            var (w, h, frames) = sheet.Layout();
            var t = Calm || m.ChangedAt > m.Begins ? 1e6 : now - m.Begins;
            var ink = m.Tone is { } own && own.Bright() ? FlickTheme.Ink : Colors.White;
            var paint = m.Tone is null ? FlickTheme.Cyan : ink;
            using var o = d.PushOpacity(Ease((now - m.Begins) / 0.2));
            using var z = Around(d, new Point(frame.MidX, frame.MidY), Calm ? 1 : 0.8 + 0.2 * Spring((now - m.Begins) * 0.9));
            using var place = d.PushTransform(Matrix.CreateScale(frame.W / w, frame.H / h) * Matrix.CreateTranslation(frame.X, frame.Y));
            Sheet(d, m, new Rect(0, 0, w, h), 22);
            d.DrawText(Fit(sheet.Title.Length == 0 ? "H.I.B" : sheet.Title, 16, FontWeight.Bold, FlickTheme.Solid(ink), w - 2 * InkSheet.Edge - 74), new Point(InkSheet.Edge + 2, 16));
            Sign(d, new Point(w - InkSheet.Edge - 50, 26), ink, m.Tone is null);
            for (var i = 0; i < sheet.Parts.Count; i++)
            {
                var u = t - 0.35 - i * 0.14;
                if (u <= 0) continue;
                var pop = u > 1.2 ? 1 : 1 - Math.Exp(-u * 8) * Math.Cos(u * 12);
                var grown = 1 - Math.Pow(1 - Math.Clamp((t - 0.5 - i * 0.14) / 0.8, 0, 1), 3);
                var f = new Rect(frames[i].X, frames[i].Y + 18 * (1 - pop), frames[i].W, frames[i].H);
                using var seen = d.PushOpacity(Math.Min(1, pop * 1.6));
                using var jump = Around(d, f.Center, 0.7 + 0.3 * pop);
                d.DrawRectangle(FlickTheme.Solid(ink, 0.075), null, new RoundedRect(f, 14));
                Part(d, sheet.Parts[i], f, grown, ink, paint, m.Tone is null);
            }
        }

        static void Part(DrawingContext d, InkPart part, Rect f, double g, Color ink, Color paint, bool own)
        {
            IBrush Ink(double a = 1) => FlickTheme.Solid(ink, a);
            var r = f.Deflate(14);
            FormattedText Name(string s, double width) => Fit(s, 12, FontWeight.Medium, Ink(0.68), width, 0.8);
            switch (part)
            {
                case InkPart.Number n:
                {
                    var name = Name(n.Name, r.Width);
                    var value = Fit(n.Value, 21, FontWeight.Bold, Ink(), r.Width);
                    var now = g < 1 ? Fit(InkSheet.Counting(n.Value, g), 21 * Math.Min(1, r.Width / Math.Max(1, Text(n.Value, 21, FontWeight.Bold, Ink()).Width)), FontWeight.Bold, Ink(), r.Width) : value;
                    var note = n.Note.Length > 0 ? Fit(n.Note, 12, FontWeight.Medium, Ink(0.8), r.Width - (n.Up is null ? 0 : 14), 0.7) : null;
                    var y = f.Center.Y - (name.Height + 3 + value.Height + (note is null ? 0 : 3 + note.Height)) / 2;
                    d.DrawText(name, new Point(r.X, y));
                    d.DrawText(now, new Point(r.X, y += name.Height + 3));
                    if (note is null) break;
                    y += value.Height + 3;
                    using var o = d.PushOpacity(Math.Clamp(g * 1.4 - 0.4, 0, 1));
                    if (n.Up is { } up)
                    {
                        double x = r.X + 1, mid = y + note.Height / 2;
                        var pen = new Pen(FlickTheme.Solid(paint), 2, null, PenLineCap.Round, PenLineJoin.Round);
                        Point a = new(x, mid + (up ? 3.5 : -3.5)), b = new(x + 8, mid + (up ? -3.5 : 3.5));
                        d.DrawLine(pen, a, b); d.DrawLine(pen, new Point(b.X - 5, b.Y), b); d.DrawLine(pen, new Point(b.X, b.Y + (up ? 5 : -5)), b);
                    }
                    d.DrawText(note, new Point(r.X + (n.Up is null ? 0 : 14), y));
                    break;
                }
                case InkPart.Ring c:
                {
                    var mid = new Point(r.X + 25, f.Center.Y);
                    d.DrawEllipse(null, new Pen(Ink(0.14), 8), mid, 21, 21);
                    Arc(d, mid, 21, c.Share * g, new Pen(FlickTheme.Solid(own && c.Share >= 1 ? FlickTheme.Lime : paint), 8, null, PenLineCap.Round));
                    var name = Name(c.Name, r.Width - 62);
                    var text = Fit(InkSheet.Counting(c.Text, g), 15, FontWeight.Bold, Ink(), r.Width - 62);
                    var y = f.Center.Y - (name.Height + 2 + text.Height) / 2;
                    d.DrawText(name, new Point(r.X + 62, y));
                    d.DrawText(text, new Point(r.X + 62, y + name.Height + 2));
                    break;
                }
                case InkPart.Bars b:
                {
                    var name = Name(b.Name, r.Width);
                    d.DrawText(name, r.TopLeft);
                    Bars(d, b.All, new Rect(r.X, r.Y + name.Height + 6, r.Width, r.Height - name.Height - 6), g, Ink, paint);
                    break;
                }
                case InkPart.Line l:
                {
                    var name = Name(l.Name, r.Width);
                    d.DrawText(name, r.TopLeft);
                    Way(d, l.All, new Rect(r.X, r.Y + name.Height + 6, r.Width, r.Height - name.Height - 6), g, Ink, paint);
                    break;
                }
                case InkPart.List l:
                    for (var i = 0; i < l.All.Count; i++)
                    {
                        var (text, done) = l.All[i];
                        double mine = Math.Clamp(g * (l.All.Count + 1) * 0.8 - i * 0.8, 0, 1), y = f.Y + 11 + i * 30;
                        if (g >= 1) mine = 1;
                        var box = new Rect(r.X, y + 6, 18, 18);
                        d.DrawRectangle(null, new Pen(Ink(0.45), 1.8), new RoundedRect(box.Deflate(0.9), 6));
                        if (done && mine > 0)
                        {
                            using (Around(d, box.Center, Math.Min(1, mine * 1.6))) d.DrawRectangle(FlickTheme.Solid(own ? FlickTheme.Lime : ink), null, new RoundedRect(box, 6));
                            Tick(d, box.TopLeft, 1, own ? FlickTheme.Ink : ink == Colors.White ? Colors.Black : Colors.White, Math.Max(0, mine * 2 - 1));
                        }
                        var t = Fit(text, 14, FontWeight.Normal, Ink(done ? 0.6 : 0.95), r.Width - 28, 0.7);
                        d.DrawText(t, new Point(r.X + 28, y + 15 - t.Height / 2));
                    }
                    break;
                case InkPart.Words w:
                {
                    var t = Text(w.Text, 14, FontWeight.Normal, Ink(0.92), r.Width);
                    t.MaxTextHeight = Math.Max(20, f.Height);
                    d.DrawText(t, new Point(r.X, f.Center.Y - t.Height / 2));
                    break;
                }
            }
        }

        static void Arc(DrawingContext d, Point c, double r, double share, IPen pen)
        {
            if (share <= 0.001) return;
            if (share >= 0.999) { d.DrawEllipse(null, pen, c, r, r); return; }
            var a = share * 2 * Math.PI - Math.PI / 2;
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(new Point(c.X, c.Y - r), false);
                s.ArcTo(new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r), new Size(r, r), 0, share > 0.5, SweepDirection.Clockwise);
                s.EndFigure(false);
            }
            d.DrawGeometry(null, pen, g);
        }

        /// <summary>From one ground line; a value below nothing goes down from it.</summary>
        static void Bars(DrawingContext d, IReadOnlyList<InkBar> b, Rect r, double g, Func<double, IBrush> ink, Color paint)
        {
            const double words = 15;
            double top = Math.Max(b.Max(x => x.Value), 0), low = Math.Min(b.Min(x => x.Value), 0), one = r.Width / b.Count, w = Math.Min(26, one * 0.62);
            double per = (r.Height - words * 2 - (low < 0 ? words : 0)) / Math.Max(top - low, 0.0001), ground = r.Y + words + top * per;
            for (var i = 0; i < b.Count; i++)
            {
                double x = r.X + one * (i + 0.5), mine = Math.Clamp(g * 1.5 - (double)i / b.Count * 0.5, 0, 1), tall = Math.Max(2, Math.Abs(b[i].Value) * per * mine);
                var down = b[i].Value < 0;
                d.DrawRectangle(FlickTheme.Solid(paint), null, new RoundedRect(new Rect(x - w / 2, down ? ground : ground - tall, w, tall), down ? new CornerRadius(0, 0, 4, 4) : new CornerRadius(4, 4, 0, 0)));
                var value = Fit(b[i].Text, 10.5, FontWeight.SemiBold, ink(0.9), one, 0.6);
                using (d.PushOpacity(Math.Clamp(mine * 2 - 1, 0, 1))) d.DrawText(value, new Point(x - value.Width / 2, down ? ground + tall + 1 : ground - tall - value.Height - 1));
                var name = Fit(b[i].Name, 10.5, FontWeight.Normal, ink(0.68), one - 2, 0.6);
                d.DrawText(name, new Point(x - name.Width / 2, r.Bottom - name.Height + 2));
            }
            d.DrawLine(new Pen(ink(0.22)), new Point(r.X, ground), new Point(r.Right, ground));
        }

        static void Way(DrawingContext d, IReadOnlyList<InkBar> b, Rect r, double g, Func<double, IBrush> ink, Color paint)
        {
            var named = b.Any(x => x.Name.Length > 0);
            double top = b.Max(x => x.Value), low = b.Min(x => x.Value), h = r.Height - 15 - (named ? 15 : 6);
            var at = b.Select((v, i) => new InkPoint(r.X + (r.Width - 44) * i / (b.Count - 1) + 4, r.Y + 9 + h * (top > low ? (top - v.Value) / (top - low) : 0.5))).ToList();
            var under = new StreamGeometry();
            using (var c = under.Open())
            {
                c.BeginFigure(new Point(at[0].X, r.Y + 9 + h), true);
                foreach (var p in at) c.LineTo(new Point(p.X, p.Y));
                c.LineTo(new Point(at[^1].X, r.Y + 9 + h));
                c.EndFigure(true);
            }
            using (d.PushOpacity(Math.Max(0, g * 2 - 1))) d.DrawGeometry(FlickTheme.Linear(FlickTheme.Top, FlickTheme.Bottom, (paint, 0.28, 0), (paint, 0, 1)), null, under);
            var way = InkRules.Part(at, g);
            var line = new StreamGeometry();
            using (var c = line.Open())
            {
                c.BeginFigure(new Point(way[0].X, way[0].Y), false);
                foreach (var p in way.Skip(1)) c.LineTo(new Point(p.X, p.Y));
                c.EndFigure(false);
            }
            d.DrawGeometry(null, new Pen(FlickTheme.Solid(paint), 2.5, null, PenLineCap.Round, PenLineJoin.Round), line);
            if (g > 0.02) d.DrawEllipse(FlickTheme.Solid(paint), null, new Point(way[^1].X, way[^1].Y), 4.5, 4.5);
            var last = Text(b[^1].Text, 11, FontWeight.Bold, ink(1));
            using (d.PushOpacity(Math.Max(0, g * 4 - 3))) d.DrawText(last, new Point(Math.Min(at[^1].X + 9, r.Right + 8 - last.Width), at[^1].Y - last.Height / 2));
            if (!named) return;
            FormattedText first = Text(b[0].Name, 10.5, FontWeight.Normal, ink(0.68)), end = Text(b[^1].Name, 10.5, FontWeight.Normal, ink(0.68));
            d.DrawText(first, new Point(at[0].X - 2, r.Bottom - first.Height + 2));
            d.DrawText(end, new Point(Math.Min(at[^1].X - end.Width / 2, r.Right - end.Width), r.Bottom - end.Height + 2));
        }
    }
}

/// <summary>The small cross on a drawing. Only this takes a click; everything else the assistant draws lets it through.</summary>
sealed partial class InkCross : Window
{
    const double Whole = 40, R = 13;
    readonly double _scale;
    public int Id { get; }
    public PixelPoint At { get; }
    public Button Button { get; }

    public InkCross(int id, PixelPoint at, double scale, Action take)
    {
        (Id, At, _scale) = (id, at, scale);
        (Width, Height, CanResize, WindowDecorations) = (Whole, Whole, false, WindowDecorations.None);
        (Topmost, ShowInTaskbar, ShowActivated, Focusable) = (true, false, false, false);
        Background = TransparencyBackgroundFallback = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "Assistant";
        Position = new PixelPoint(at.X - (int)Math.Round(Whole / 2 * scale), at.Y - (int)Math.Round(Whole / 2 * scale));
        Content = Button = new Button
        {
            Width = 2 * R, Height = 2 * R, Padding = default, CornerRadius = new CornerRadius(R), BorderThickness = new Thickness(1), BorderBrush = FlickTheme.Solid(Colors.Black, 0.12), Background = Brushes.White, Focusable = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Content = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M1,1 L9,9 M9,1 L1,9"), Stroke = FlickTheme.Solid(FlickTheme.Ink), StrokeThickness = 2.4, StrokeLineCap = PenLineCap.Round, Width = 10, Height = 10 },
        };
        Avalonia.Automation.AutomationProperties.SetName(Button, "Take this drawing away");
        ToolTip.SetTip(Button, "Take this away");
        Button.Click += (_, _) => take();
        if (OperatingSystem.IsWindows()) try { Win32Properties.AddWindowStylesCallback(this, (style, ex) => (style, ex | 0x08000000 | 0x80 /* never takes the focus, not in Alt+Tab */)); } catch { }
        Opened += (_, _) =>
        {
            if (!OperatingSystem.IsWindows()) return;
            if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero) SetWindowDisplayAffinity(hwnd, 0x11);
            ClickThrough.Raise(this);
        };
    }

    /// <summary>Is this desktop pixel on the cross?</summary>
    public bool Has(int x, int y) { double dx = x - At.X, dy = y - At.Y; return Math.Sqrt(dx * dx + dy * dy) < (R + 5) * _scale; }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
}
