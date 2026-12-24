// H.I.B (docs/SPACE.md §25.1): the assistant of another computer on this PC's screen. The same drop of light as on the Mac: it flies in
// through the side that computer stands on, waits above the taskbar, goes to where the assistant clicks, and leaves the way it came.
// A small window that moves, never takes the focus and lets every click through; the assistant's own pictures of the screen don't have it.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using HIB.Services;
using HIB.Views.Flick;

namespace HIB.Views;

public sealed partial class AssistantLightWindow : Window
{
    public const double W = 220, H = 150;
    static readonly Point Body = new(W / 2, 62); // the middle of the light in the window

    readonly Drop _drop = new() { Width = W, Height = H };
    readonly DispatcherTimer _frame = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Screen _screen;
    readonly bool _calm;
    Point _from, _to, _bend, _now; // DIPs on that screen, of the light's middle
    double _start, _length;
    double? _homeAt;
    bool _leaving;
    double _raised;

    public AssistantLightWindow(Screen screen, bool fromLeft, bool calm)
    {
        (_screen, FromLeft, _calm) = (screen, fromLeft, calm);
        (Width, Height) = (W, H);
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        TransparencyBackgroundFallback = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "Assistant";
        Icon = ImageUtil.WindowIcon();
        Content = _drop;
        ClickThrough.Apply(this);
        Opened += (_, _) =>
        {
            ClickThrough.AfterOpen(this);
            if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
                SetWindowDisplayAffinity(hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
        };
        _frame.Tick += (_, _) => Frame();
        Closed += (_, _) => _frame.Stop();
        _now = calm ? Home : Door;
        _drop.Text = "Here";
        Put();
    }

    public bool FromLeft { get; }
    public bool IsLeaving => _leaving;
    public string Mood { get => _drop.Mood; set { if (_drop.Mood != value) { _drop.Mood = value; _drop.Text = Words(value); } } }
    /// <summary>Where its middle is on the screen (DIPs).</summary>
    public Point At => _now;

    double Scale => _screen.Scaling > 0 ? _screen.Scaling : 1;
    Size Area => new(_screen.Bounds.Width / Scale, _screen.Bounds.Height / Scale);
    double Floor => (_screen.WorkingArea.Bottom - _screen.Bounds.Y) / Scale;
    /// <summary>Above the taskbar, in the middle.</summary>
    public Point Home => new(Area.Width / 2, Floor - (H - Body.Y) - 18);
    Point Door => new(FromLeft ? -60 : Area.Width + 60, Area.Height * 0.46);

    public static string Words(string mood) => mood switch { "working" => "Working", "thinking" => "Thinking", "speaking" => "Speaking", "asking" => "Waiting for you", "hearing" => "Listening", _ => "Here" };

    public void Arrive()
    {
        Show();
        Fly(Home, 0.75);
        _frame.Start();
    }

    /// <summary>To what the assistant clicks (0…1 of this screen), then back to its place.</summary>
    public void Point(double x, double y)
    {
        if (_leaving) return;
        Fly(new Point(Math.Clamp(x, 0, 1) * Area.Width + 24, Math.Clamp(y, 0, 1) * Area.Height - 26), 0.35);
        _homeAt = _clock.Elapsed.TotalSeconds + 2.6;
    }

    /// <summary>It draws: over there, along the line, and then it stands beside it for a while.</summary>
    public void Trace(System.Collections.Generic.IReadOnlyList<HIB.Core.Assistant.InkPoint> way, HIB.Core.Assistant.InkPoint beside, double reach, double draws, double stays)
    {
        if (_leaving || way.Count < 2) return;
        Fly(new Point(way[0].X, way[0].Y), reach);
        (_way, _wayStart, _wayLength, _beside) = (way, _clock.Elapsed.TotalSeconds + (_calm ? 0 : reach), Math.Max(0.01, draws), new Point(beside.X, beside.Y));
        _homeAt = _clock.Elapsed.TotalSeconds + Math.Max(1, stays);
        _drop.Text = "";
    }
    System.Collections.Generic.IReadOnlyList<HIB.Core.Assistant.InkPoint>? _way;
    double _wayStart, _wayLength;
    Point _beside;

    public void Leave()
    {
        if (_leaving) return;
        (_leaving, _homeAt, _way) = (true, null, null);
        _drop.Text = "";
        if (_calm || !IsVisible) { Close(); return; }
        Fly(Door, 0.6);
    }

    void Fly(Point to, double seconds)
    {
        (_from, _to, _start, _length) = (_now, to, _clock.Elapsed.TotalSeconds, _calm ? 0 : seconds);
        _bend = new Point((_from.X + to.X) / 2, Math.Min(_from.Y, to.Y) - 60);
    }

    void Frame()
    {
        var t = _clock.Elapsed.TotalSeconds;
        if (_clock.Elapsed.TotalSeconds - _raised > 0.5) { _raised = _clock.Elapsed.TotalSeconds; ClickThrough.Raise(this); } // a full-screen game goes on top again and again
        var was = _now;
        var q = _length <= 0 ? 1 : Math.Clamp((t - _start) / _length, 0, 1);
        var e = q * q * (3 - 2 * q);
        var u = 1 - e;
        _now = q >= 1 ? _to : new Point(u * u * _from.X + 2 * u * e * _bend.X + e * e * _to.X, u * u * _from.Y + 2 * u * e * _bend.Y + e * e * _to.Y);
        if (q >= 1 && _leaving) { Close(); return; }
        if (_way is { } way && t >= _wayStart)
        {
            var part = Math.Clamp((t - _wayStart) / _wayLength, 0, 1);
            var end = HIB.Core.Assistant.InkRules.Part(way, part * part * (3 - 2 * part))[^1];
            (_now, _to, q) = (new Point(end.X, end.Y), new Point(end.X, end.Y), 0);
            if (part >= 1) { _way = null; Fly(_beside, 0.3); }
        }
        if (q >= 1 && _homeAt is { } h && t > h) { _homeAt = null; _drop.Text = Words(Mood); Fly(Home, 0.5); }
        if (_now != was) Put();
        // Standing still it only breathes and blinks: a third of the pictures is enough for that.
        _frame.Interval = TimeSpan.FromMilliseconds(q < 1 ? 16 : _calm ? 500 : 45);
        _drop.Turn(t, _now - was, q < 1, _calm);
    }

    void Put() => Position = new PixelPoint(_screen.Bounds.X + (int)Math.Round((_now.X - Body.X) * Scale), _screen.Bounds.Y + (int)Math.Round((_now.Y - Body.Y) * Scale));

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    /// <summary>The light itself (the Mac's Wisp, its colours and its eyes) and one word under it.</summary>
    sealed class Drop : Control
    {
        const double R = 21;
        double _t, _lean, _blink;
        public string Mood { get; set; } = "listening";
        public string Text { get; set; } = "";

        public void Turn(double t, Vector moved, bool flying, bool calm)
        {
            _t = calm ? 0 : t;
            var lean = flying ? Math.Clamp(moved.X * 0.05, -0.9, 0.9) : Math.Sin(_t * 1.6) * 0.06;
            _lean += (lean - _lean) * 0.25;
            var b = _t % 3.7;
            _blink = b is > 3.5 and < 3.62 ? 0.12 : 1;
            InvalidateVisual();
        }

        static Color C(double r, double g, double b) => Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        (Color Top, Color Mid, Color Low, Color Glow) Colors => Mood switch
        {
            "working" => (C(0.45, 0.80, 1), C(0.27, 0.42, 1), C(0.20, 0.17, 0.84), C(0.40, 0.46, 1)),
            "thinking" or "asking" => (C(0.80, 0.74, 1), C(0.50, 0.40, 1), C(0.26, 0.16, 0.80), C(0.58, 0.48, 1)),
            "speaking" or "hearing" => (C(0.66, 0.98, 1), C(0.12, 0.70, 1), C(0.05, 0.36, 0.92), C(0.28, 0.80, 1)),
            _ => (C(0.42, 0.86, 1), C(0.16, 0.50, 1), C(0.12, 0.24, 0.86), C(0.24, 0.62, 1)),
        };

        static IBrush Round(params (Color C, double A, double At)[] stops)
        {
            var b = new RadialGradientBrush { RadiusX = RelativeScalar.Middle, RadiusY = RelativeScalar.Middle };
            foreach (var (c, a, at) in stops) b.GradientStops.Add(new GradientStop(FlickTheme.A(c, a), at));
            return b;
        }

        public override void Render(DrawingContext d)
        {
            var k = Colors;
            var p = new Point(Body.X, Body.Y + Math.Sin(_t * 2.1) * 2.5);
            d.DrawEllipse(Round((k.Glow, 0.5, 0), (k.Glow, 0.42, 0.42), (k.Glow, 0.13, 0.62), (k.Glow, 0, 1)), null, p, R * 2.3, R * 2.3);
            using (d.PushTransform(Matrix.CreateTranslation(-p.X, -p.Y) * Matrix.CreateRotation(_lean) * Matrix.CreateTranslation(p.X, p.Y)))
            {
                var tail = new StreamGeometry();
                using (var g = tail.Open())
                {
                    g.BeginFigure(new Point(p.X - R * 0.965, p.Y - R * 0.24), true);
                    g.CubicBezierTo(new Point(p.X - R * 0.80, p.Y - R * 0.96), new Point(p.X - R * 0.10, p.Y - R * 1.10), new Point(p.X + R * 0.42, p.Y - R * 1.86));
                    g.CubicBezierTo(new Point(p.X + R * 0.40, p.Y - R * 1.20), new Point(p.X + R * 0.95, p.Y - R * 0.90), new Point(p.X + R * 0.965, p.Y - R * 0.24));
                    g.EndFigure(true);
                }
                d.DrawGeometry(FlickTheme.Solid(k.Top), null, tail);
                d.DrawEllipse(Round((k.Low, 1, 0), (k.Low, 1, 0.30), (k.Mid, 1, 0.74), (k.Top, 1, 1)), null, p, R, R);
            }
            var eye = new Pen(Brushes.White, R * 0.25, lineCap: PenLineCap.Round);
            var (open, side) = (R * (Mood == "working" ? 0.13 : 0.21) * _blink, Math.Clamp(_lean, -0.5, 0.5) * R * 0.5);
            foreach (var x in new[] { -0.33, 0.33 })
                d.DrawLine(eye, new Point(p.X + x * R + side, p.Y - open), new Point(p.X + x * R + side, p.Y + open + 0.01));
            if (Text.Length == 0) return;
            var words = new FormattedText(Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 12.5, Brushes.White);
            var box = new Rect(Body.X - words.Width / 2 - 11, Body.Y + R * 2 + 6, words.Width + 22, 25);
            d.DrawRectangle(FlickTheme.Solid(FlickTheme.Ink, 0.9), new Pen(FlickTheme.Solid(FlickTheme.Cyan, 0.4)), new RoundedRect(box, 12.5));
            d.DrawText(words, new Point(box.X + 11, box.Y + (box.Height - words.Height) / 2));
        }
    }
}
