// H.I.B (docs/SPACE.md §27, §28): one line at the bottom of the screen the mouse is on: something can be carried on here, something is on its
// way, or H.I.B did something by itself. It takes no focus, and only its buttons take the mouse. It springs up, and leaves quicker than it came.
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using HIB.Services;
using HIB.Views.Controls;
using HIB.Views.Flick;

namespace HIB.Views;

public sealed partial class HintPillWindow : Window
{
    /// <summary>One at a time.</summary>
    public sealed class Host(AppController app)
    {
        HintPillWindow? _window;
        DispatcherTimer? _until;
        Action? _no;
        public HintPillWindow? Window => _window;

        /// <summary>A question with one button. <paramref name="no"/>: waved away, or nobody answered.</summary>
        public void Ask(string text, string icon, string button, double seconds, Action run, Action? no = null, double size = 1)
        {
            if (_window is { Busy: true }) { no?.Invoke(); return; }
            Show(text, icon, button, seconds, run, no, false, size);
        }
        public void Say(string text, string icon, double seconds, string? button = null, Action? run = null) => Show(text, icon, button, seconds, run, null, false);
        public void Working(string text) => Show(text, HIB.ViewModels.Icons.Download, null, null, null, null, true);
        public void Part(double p) { if (_window is { Busy: true } w) w.Part = p; }
        public void End() { if (_window is { Busy: true }) Close(); }

        void Show(string text, string icon, string? button, double? seconds, Action? run, Action? no, bool busy, double size = 1)
        {
            Close();
            if (app.Playing() && !busy) { no?.Invoke(); return; }
            var at = GlobalCursor.Position;
            var screen = at is { } p ? app.Screens.All.FirstOrDefault(s => s.Bounds.Contains(p)) ?? app.Screens.Primary : app.Screens.Primary;
            if (screen is null) { no?.Invoke(); return; }
            _no = no;
            _window = new HintPillWindow(text, icon, button, busy, () => { _no = null; Close(); run?.Invoke(); }, Close, size);
            _window.ShowOn(screen);
            if (seconds is { } s)
            {
                _until = new DispatcherTimer { Interval = TimeSpan.FromSeconds(s) };
                _until.Tick += (_, _) => Close();
                _until.Start();
            }
        }

        public void Close()
        {
            _until?.Stop();
            (_until, var w, _window, var no, _no) = (null, _window, null, _no, null);
            w?.Leave();
            no?.Invoke();
        }
    }

    const long WS_EX_TRANSPARENT = 0x20;
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _pill;
    readonly Arc? _ring;
    readonly DispatcherTimer _hover;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly ScaleTransform _grow = new(0.86, 0.86);
    readonly TranslateTransform _lift = new(0, 26);
    double? _left;
    bool _solid, _closed;
    double _part, _shown;
    Screen? _screen;

    public HintPillWindow(string text, string icon, string? button, bool busy, Action press, Action wave, double size = 1)
    {
        Busy = busy;
        SizeToContent = SizeToContent.WidthAndHeight;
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
        Title = "H.I.B";
        Icon = ImageUtil.WindowIcon();

        var badge = new Panel { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        if (busy)
        {
            badge.Children.Add(new Ellipse { Stroke = FlickTheme.Solid(Colors.White, 0.16), StrokeThickness = 2.5 });
            badge.Children.Add(_ring = new Arc { Stroke = FlickTheme.Solid(FlickTheme.Cyan), StrokeThickness = 2.5, StrokeLineCap = PenLineCap.Round, StartAngle = -90, SweepAngle = 22 });
        }
        badge.Children.Add(new Icon { Data = icon, Size = busy ? 12 : 17, Foreground = FlickTheme.Solid(FlickTheme.Cyan), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (button is not null)
        {
            Main = new Button
            {
                Content = button, Padding = new Thickness(14, 0), Height = 28, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, Background = FlickTheme.Solid(Color.FromRgb(0x2F, 0x6B, 0xFF)),
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14), VerticalContentAlignment = VerticalAlignment.Center,
            };
            Main.Click += (_, _) => press();
            var no = new Button { Content = new Icon { Data = HIB.ViewModels.Icons.X, Size = 13 }, Width = 28, Height = 28, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = FlickTheme.Solid(Colors.White, 0.6), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(no, "Not now");
            no.Click += (_, _) => wave();
            _buttons.Children.Add(Main);
            _buttons.Children.Add(no);
        }
        var line = new TextBlock { Text = text, FontSize = 13.5, FontWeight = FontWeight.Medium, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 400, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        Content = _pill = new Border
        {
            Margin = new Thickness(26, 30, 26, 26),
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = FlickTheme.Solid(FlickTheme.Ink, 0.95),
            BorderBrush = FlickTheme.Linear(new RelativePoint(0, 0.5, RelativeUnit.Relative), new RelativePoint(1, 0.5, RelativeUnit.Relative), (FlickTheme.Cyan, 0.55, 0), (Colors.White, 0.12, 0.5), (Color.FromRgb(0xB8, 0xA6, 0xFF), 0.4, 1)),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 5, Blur = 18, Color = FlickTheme.A(Colors.Black, 0.35) }),
            Padding = new Thickness(13, 0, button is null ? 18 : 7, 0),
            Opacity = 0,
            RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = new TransformGroup { Children = { _grow, _lift } },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 11, Children = { badge, line, _buttons } },
        };
        // Larger, to be seen from two steps away.
        if (size != 1) { Content = null; Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(size, size), Child = _pill }; }
        ClickThrough.Apply(this);
        _hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _hover.Tick += (_, _) => FollowCursor();
        Opened += (_, _) => { ClickThrough.AfterOpen(this); if (button is not null) _hover.Start(); Frame(); };
        Closed += (_, _) => { _closed = true; _hover.Stop(); };
    }

    public bool Busy { get; }
    public Button? Main { get; }
    public double Part { get => _part; set { _part = Math.Clamp(value, 0, 1); Frame(); } }

    public void ShowOn(Screen screen)
    {
        _screen = screen;
        Place();
        SizeChanged += (_, _) => Place();
        Show();
        Place();
    }

    /// <summary>It goes a little down and fades.</summary>
    public void Leave() { if (_left is null) { _left = _clock.Elapsed.TotalSeconds; Frame(); } }

    void Place()
    {
        if (_screen is not { } s) return;
        var k = s.Scaling > 0 ? s.Scaling : 1;
        Position = new PixelPoint(s.WorkingArea.X + (int)((s.WorkingArea.Width - ClientSize.Width * k) / 2), s.WorkingArea.Bottom - (int)((ClientSize.Height - 8) * k));
    }

    bool _asked;
    void Frame()
    {
        if (_closed || _asked) return;
        _asked = true;
        RequestAnimationFrame(_ =>
        {
            _asked = false;
            var now = _clock.Elapsed.TotalSeconds;
            if (_left is { } left)
            {
                var t = Math.Min(1, (now - left) / 0.18);
                (_pill.Opacity, _lift.Y) = (1 - t, 14 * t * t);
                if (t >= 1) { Close(); return; }
                Frame();
                return;
            }
            var u = Math.Min(1, now / 0.6);
            var e = 1 - Math.Exp(-7 * u) * Math.Cos(6 * u); // a spring: a little too far, once
            _pill.Opacity = Math.Min(1, now / 0.16);
            _grow.ScaleX = _grow.ScaleY = u >= 1 ? 1 : 0.86 + 0.14 * e;
            _lift.Y = u >= 1 ? 0 : 26 * (1 - e);
            _shown += (_part - _shown) * 0.25;
            if (_ring is not null) _ring.SweepAngle = 360 * Math.Max(0.06, _shown);
            if (u < 1 || Math.Abs(_part - _shown) > 0.002) Frame(); // then it stands still and costs nothing
        });
    }

    /// <summary>Only its buttons take the mouse; the rest lets every click through.</summary>
    void FollowCursor()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero || GlobalCursor.Position is not { } p) return;
        PixelPoint a = _buttons.PointToScreen(default), b = _buttons.PointToScreen(new Point(_buttons.Bounds.Width, _buttons.Bounds.Height));
        var over = p.X >= a.X && p.X < b.X && p.Y >= a.Y && p.Y < b.Y;
        if (over == _solid) return;
        _solid = over;
        var ex = (long)GetWindowLongPtrW(hwnd, -20);
        SetWindowLongPtrW(hwnd, -20, (nint)(over ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT));
    }

    [LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(nint hwnd, int index);
    [LibraryImport("user32.dll")] private static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);
}
