// H.I.B (docs/SPACE.md §34.6): what plays, as a small round picture in a corner of the desk. Press it and it opens where it is; go through
// every device's music; pull it onto a device and it plays there. It draws only while it moves, and once a second while a song goes on.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using HIB.Desk;
using HIB.ViewModels;
using HIB.Views.Controls;

namespace HIB.Views.Desk;

public sealed class MusicBubble : Canvas
{
    public const double Small = 56, Wide = 316;

    readonly LayoutTransformControl _zoom = new() { ClipToBounds = false };
    readonly Canvas _body = new() { Focusable = true, ClipToBounds = false };
    readonly Border _shell = new() { ClipToBounds = true, BorderThickness = new(0.8) };
    readonly Border _cover = new() { ClipToBounds = true };
    readonly Image _picture = new() { Stretch = Stretch.UniformToFill };
    readonly Icon _noPicture = new() { Data = Icons.Music, Size = 20, Foreground = Brushes.White, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    readonly Border _paused = new() { Background = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0)), Child = new Icon { Data = Icons.Pause, Size = 17, Foreground = Brushes.White, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } };
    readonly Border _next = new() { Width = 38, Height = 38, CornerRadius = new(19), ClipToBounds = true, BorderThickness = new(1.5), BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), Background = Usual };
    readonly Border _sign = new() { Width = 22, Height = 22, CornerRadius = new(11), Background = new SolidColorBrush(Color.Parse("#2969F2")), BorderBrush = new SolidColorBrush(Color.Parse("#0B0F2C")), BorderThickness = new(1.5) };
    readonly Icon _signIcon = new() { Size = 11, Foreground = Brushes.White, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    readonly MusicRing _ring = new() { IsHitTestVisible = false };
    readonly MusicCard _card = new();
    readonly Border _note, _tag;
    readonly TextBlock _tagWords = new() { FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    readonly List<Border> _verdicts = [];
    readonly DispatcherTimer _beat = new() { Interval = TimeSpan.FromSeconds(1) };

    static readonly IBrush Usual = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight, GradientStops = { new(Color.Parse("#8A7BFF"), 0), new(Color.Parse("#2969F2"), 1) } };

    // Where it is, how far it's open, how large and how clear: springs, so it can be caught in the middle of anything.
    DeskSpring _x = new(16, 0.8f), _y = new(16, 0.8f), _open = new(16, 0.82f), _tall = new(16, 0.85f), _size = new(18, 0.7f), _clear = new(14), _side = new(15, 0.85f);
    bool _placed, _running;
    DateTime _last;
    MusicViewModel? _music;
    DeskView? _desk;
    Point? _pressed;
    bool _carried;
    double _pushed;
    string? _over;

    public MusicBubble()
    {
        _cover.Child = new Panel { Children = { _noPicture, _picture, _paused } };
        _cover.Background = Usual;
        _sign.Child = _signIcon;
        _shell.Background = this.FindResource("HibPanelFill") as IBrush;
        _body.Children.AddRange([_next, _shell, _cover, _ring, _sign]);
        _shell.Child = new Canvas { Children = { _card } };
        _zoom.Child = _body;
        _tag = Pill(_tagWords);
        var button = new Button { Classes = { "primary" }, Padding = new(12, 4), FontSize = 12.5, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, CornerRadius = new(13) };
        button.Bind(ContentControl.ContentProperty, new Avalonia.Data.Binding("NoteButton"));
        button.Bind(Button.CommandProperty, new Avalonia.Data.Binding("RunNoteCommand"));
        button.Bind(IsVisibleProperty, new Avalonia.Data.Binding("HasNoteButton"));
        var words = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.Medium, Foreground = Brushes.White, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, [AutomationProperties.LiveSettingProperty] = AutomationLiveSetting.Polite };
        words.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("Note"));
        _note = Pill(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { words, button } });
        _note.Height = 38;
        _note.CornerRadius = new(19);
        Children.AddRange([_zoom, _tag, _note]);
        _tag.IsVisible = _note.IsVisible = false;
        IsVisible = false;
        AutomationProperties.SetControlTypeOverride(_body, Avalonia.Automation.Peers.AutomationControlType.Button);

        _body.Cursor = new Cursor(StandardCursorType.Hand);
        _body.PointerPressed += Pressed;
        _body.PointerMoved += Moved;
        _body.PointerReleased += Released;
        _body.PointerCaptureLost += (_, _) => { if (_carried) Drop(false); (_pressed, _pushed) = (null, 0); };
        _body.PointerWheelChanged += Wheel;
        _body.KeyDown += Keys;
        _beat.Tick += (_, _) => Beat();
    }

    static Border Pill(Control child) => new()
    {
        Child = child, Height = 28, CornerRadius = new(14), Padding = new(13, 0, 13, 0), Background = new SolidColorBrush(Color.Parse("#F2141C41")), BorderBrush = new SolidColorBrush(Color.Parse("#4D5CD4FF")), BorderThickness = new(0.8),
    };

    /// <summary>The desk it lies on, and what plays.</summary>
    public void Attach(DeskView desk, MusicViewModel music)
    {
        (_desk, _music, DataContext) = (desk, music, music);
        music.Changed += () => { Look(); };
        desk.SizeChanged += (_, _) => { Aim(); Settle(); };
        Look();
    }

    /// <summary>The desk is the page that is looked at.</summary>
    public bool OnDesk { get; set { if (field == value) return; field = value; if (!value && _music is { } m) m.IsOpen = false; Look(); } }

    /// <summary>What it needs of the desk while it's open, from the side it is on; the devices make room.</summary>
    public event Action? RoomChanged;
    public (bool Left, double Width) Room => _music is { IsOpen: true } m && IsVisible && _desk is { } d && d.Bounds.Width > 1150 * Zoom ? (m.Corner.EndsWith("Left"), (Wide + 24) * Zoom) : (false, 0);
    /// <summary>Where it lies when nobody holds it: no name goes there.</summary>
    public Rect Taken => IsVisible && _placed && !_carried ? new Rect(_x.Home - Now.Width / 2 * Zoom, _y.Home - Now.Height / 2 * Zoom, Now.Width * Zoom, Now.Height * Zoom) : default;

    // ---------------- where it belongs ----------------

    double Zoom => _desk is null ? 1 : DeskLayout.Zoom(_desk.Bounds.Size);
    bool Calm => _desk?.WantsCalm() ?? false;
    bool Going => _music?.Moving is { State: "going" };
    bool Opened => _music is { IsOpen: true } && !_carried && !Going;
    Size Now => Opened ? new(Wide, _tall.Home) : new(Small, Small);

    Point Corner()
    {
        if (_desk is null || _music is null) return default;
        double z = Zoom, w = _desk.Bounds.Width, h = _desk.Bounds.Height;
        var c = _music.Corner;
        // Below the window's own buttons and the strip it is dragged by; beside what is asked at the bottom, or above it where that has no room.
        var low = w > (660 + 2 * (Now.Width + 36)) * z ? 18 * z : _desk.Foot + 6;
        return new(c.EndsWith("Left") ? 18 * z + Now.Width / 2 * z : w - 18 * z - Now.Width / 2 * z, c.StartsWith("top") ? (DeskLayout.Top + 6) * z + Now.Height / 2 * z : h - low - Now.Height / 2 * z);
    }

    /// <summary>Gives every spring its home for what is so now.</summary>
    void Aim()
    {
        if (_music is null || _desk is null) return;
        if (Opened) { _card.Measure(new Size(Wide, double.PositiveInfinity)); _tall.Home = (float)_card.DesiredSize.Height; }
        _open.Home = Opened ? 1 : 0;
        if (_carried) return;
        var there = Going || _music.Moving is { State: "playing" } ? Middle(_music.Moving!.To) : null;
        var p = there ?? Corner();
        (_x.Home, _y.Home) = ((float)p.X, (float)p.Y);
        // On its way it lies on the other device; once it plays there it sinks into its screen.
        var sinks = _music.Moving is { State: "playing" } && there is not null;
        _size.Home = sinks ? 0.2f : Going ? 0.9f : 1;
        _clear.Home = _music.Shows && !sinks ? 1 : 0;
        _side.Home = 0;
    }
    Point? Middle(string device) => _desk?.Scene.Things.FirstOrDefault(t => t.Device == device) is { } t && _desk.Scene.Bounds(t.Id) is { Width: > 1 } r ? r.Center : null;

    // ---------------- looking ----------------

    void Look()
    {
        if (_music is null || _desk is null) return;
        var on = OnDesk && (_music.Shows || _clear.At > 0.01f);
        if (on && !IsVisible)
        {
            IsVisible = true;
            if (!_music.Shows) return;
            if (!_placed) { Aim(); (_x.At, _y.At, _size.At, _clear.At) = (_x.Home, _y.Home, Calm ? 1 : 0.3f, 0); _placed = true; }
        }
        if (!OnDesk) { IsVisible = false; _placed = false; _beat.Stop(); RoomChanged?.Invoke(); return; }
        _picture.Source = _music.Cover;
        _noPicture.IsVisible = _music.Cover is null;
        _paused.IsVisible = !_music.IsPlaying && !Going;
        _next.Child = _music.NextCover is { } n ? new Image { Source = n, Stretch = Stretch.UniformToFill } : null;
        _signIcon.Data = _music.WhereIcon;
        AutomationProperties.SetName(_body, _music.Spoken);
        Beat();
        var beats = _music.IsPlaying && _music.Shows;
        if (beats != _beat.IsEnabled) _beat.IsEnabled = beats;
        _note.IsVisible = _music.HasNote && !_carried && _music.Shows;
        Aim();
        RoomChanged?.Invoke();
        Run();
    }

    void Beat()
    {
        // Nobody sees it: the next look has the right place anyway.
        if (_music is null || TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized } or Window { IsVisible: false }) return;
        _ring.Part = _music.Place().Part;
        if (Opened) _card.Line.InvalidateVisual();
    }

    void Run()
    {
        if (_running || TopLevel.GetTopLevel(this) is not { } top) { if (!_running) { Settle(); } return; }
        _running = true;
        _last = DateTime.UtcNow;
        top.RequestAnimationFrame(Tick);
    }
    void Tick(TimeSpan _)
    {
        var now = DateTime.UtcNow;
        Step((now - _last).TotalSeconds);
        _last = now;
        if (Still && !Going || !IsVisible || TopLevel.GetTopLevel(this) is not { } top || top is Window { WindowState: WindowState.Minimized }) { _running = false; return; }
        top.RequestAnimationFrame(Tick);
    }
    bool Still => _x.Still && _y.Still && _open.Still && _tall.Still && _size.Still && _clear.Still && _side.Still && !_carried;

    /// <summary>Everything where it ends up (tests, and a window of another size).</summary>
    public void Settle()
    {
        Aim();
        static DeskSpring There(DeskSpring s) { (s.At, s.Speed) = (s.Home, 0); return s; }
        (_x, _y, _open, _tall, _size, _clear, _side) = (There(_x), There(_y), There(_open), There(_tall), There(_size), There(_clear), There(_side));
        Step(0);
    }

    /// <summary>Lets time go by (tests call it themselves).</summary>
    public void Step(double dt)
    {
        var t = (float)Math.Clamp(dt, 0, 0.1);
        if (Calm)
        {
            // Without motion: it's there, and it fades.
            (_x.At, _y.At, _open.At, _tall.At, _size.At, _side.At) = (_x.Home, _y.Home, _open.Home, _tall.Home, _size.Home, _side.Home);
            _clear.Step(t);
        }
        else { _x.Step(t); _y.Step(t); _open.Step(t); _tall.Step(t); _size.Step(t); _clear.Step(t); _side.Step(t); }
        _ring.Turn += t * 0.95;
        _ring.Runs = Going;
        if (_clear.At <= 0.01f && _clear.Home == 0 && _music is { Shows: false }) { IsVisible = false; _placed = false; return; }
        Arrange();
    }

    static double Mix(double a, double b, double t) => a + (b - a) * t;

    void Arrange()
    {
        double z = Zoom, o = _open.At, w = Mix(Small, Wide, o), h = Mix(Small, Math.Max(Small, _tall.At), o), k = Math.Max(0.05, _size.At);
        if ((_zoom.LayoutTransform as ScaleTransform)?.ScaleX != z) _zoom.LayoutTransform = new ScaleTransform(z, z);
        (_body.Width, _body.Height, _shell.Width, _shell.Height) = (w, h, w, h);
        _shell.CornerRadius = new(Math.Min(Mix(Small / 2, 24, Math.Clamp(o, 0, 1)), h / 2));
        _shell.BorderBrush = o > 0.3 ? this.FindResource("HibPanelStroke") as IBrush : null;
        _shell.BoxShadow = new BoxShadows(new BoxShadow { OffsetY = _carried ? 14 : 7, Blur = _carried ? 30 : 20, Color = Color.FromArgb(115, 0, 0, 0) });
        _card.Opacity = Math.Clamp((o - 0.35) / 0.5, 0, 1);
        _card.IsVisible = o > 0.02;
        _card.IsHitTestVisible = Opened;
        _card.RenderTransform = new TranslateTransform(_side.At + _pushed, 0);
        // The picture is one and the same, small and large.
        double c = Mix(Small - 7, 62, o), at = Mix(3.5, 14, o);
        (_cover.Width, _cover.Height, _cover.CornerRadius) = (c, c, new(Mix(c / 2, 12, Math.Clamp(o, 0, 1))));
        _cover.RenderTransform = new TranslateTransform(at + (_side.At + _pushed) * Math.Clamp(o, 0, 1), at);
        _cover.Opacity = 1 - Math.Min(0.6, Math.Abs(_side.At + _pushed) / 260);
        _paused.Opacity = 1 - Math.Clamp(o * 2, 0, 1);
        (_ring.Width, _ring.Height, _ring.Opacity) = (Small, Small, 1 - Math.Clamp(o * 3, 0, 1));
        _ring.IsVisible = o < 0.4;
        var small = 1 - Math.Clamp(o * 3, 0, 1);
        (_sign.Opacity, _sign.IsVisible) = (small, small > 0.01 && !_carried && !Going);
        (_next.Opacity, _next.IsVisible) = (small * 0.9, small > 0.01 && _music is { HasNext: true } && !_carried && !Going);
        _sign.RenderTransform = new TranslateTransform(Small - 19, Small - 19);
        var left = _music?.Corner.EndsWith("Left") == true;
        _next.RenderTransform = new TranslateTransform(left ? Small - 14 : -24, 9);
        _body.RenderTransformOrigin = RelativePoint.Center;
        _body.RenderTransform = new ScaleTransform(k, k);
        _zoom.Opacity = _clear.At;
        SetLeft(_zoom, _x.At - w / 2 * z);
        SetTop(_zoom, _y.At - h / 2 * z);
        if (_note.IsVisible && _desk is { } d)
        {
            _note.Measure(Size.Infinity);
            var half = _note.DesiredSize.Width / 2;
            SetLeft(_note, Math.Clamp(_x.Home, 18 + half, Math.Max(18 + half, d.Bounds.Width - 18 - half)) - half);
            SetTop(_note, _y.Home < d.Bounds.Height / 2 ? _y.Home + Now.Height / 2 * z + 12 : _y.Home - Now.Height / 2 * z - 50);
        }
        if (_tag.IsVisible)
        {
            _tag.Measure(Size.Infinity);
            SetLeft(_tag, _x.At - _tag.DesiredSize.Width / 2);
            SetTop(_tag, _y.At - Small / 2 * z - 38);
        }
    }

    // ---------------- in the hand ----------------

    void Pressed(object? s, PointerPressedEventArgs e)
    {
        if (e.Handled || _music is null || Going || !e.GetCurrentPoint(_body).Properties.IsLeftButtonPressed) return;
        _pressed = e.GetPosition(this);
        e.Pointer.Capture(_body);
        e.Handled = true;
    }

    void Moved(object? s, PointerEventArgs e)
    {
        if (_pressed is not { } from || _music is null || _desk is null) return;
        var p = e.GetPosition(this);
        var by = p - from;
        if (!_carried)
        {
            if (Math.Abs(by.X) < 5 && Math.Abs(by.Y) < 5) return;
            // Open and pulled sideways it goes to the next one; pulled any other way it comes along.
            if (Opened && _music.HasNext && Math.Abs(by.Y) < 34 && Math.Abs(by.X) < 150) { _pushed = by.X * 0.8 / Zoom; Arrange(); return; }
            _pushed = 0;
            _carried = true;
            _music.IsOpen = false;
            _size.Home = 1.12f;
            _note.IsVisible = false;
            Offer(true);
        }
        Carry(p);
    }

    /// <summary>It is under the hand here.</summary>
    void Carry(Point p)
    {
        if (_desk is null || _music is null) return;
        (_x.Home, _y.Home, _open.Home) = ((float)p.X, (float)p.Y, 0);
        if (Calm) (_x.At, _y.At) = (_x.Home, _y.Home);
        var over = _desk.Scene.Hit(p) is { } hit ? _desk.Scene.Things.First(t => t.Id == hit).Device : null;
        if (over != _over)
        {
            _over = over;
            _size.Home = over is null ? 1.12f : 0.94f;
            _desk.Scene.Hover(over is null || !_music.DropOn(over).Takes ? null : _desk.Scene.Things.First(t => t.Device == over).Id);
            _desk.Wake();
            _tag.IsVisible = over is not null && _music.DropOn(over).Words.Length > 0;
            if (over is not null) _tagWords.Text = _music.DropOn(over).Words;
        }
        Run();
    }

    void Released(object? s, PointerReleasedEventArgs e)
    {
        if (_pressed is null) return;
        _pressed = null;
        if (_carried) { Drop(true); e.Pointer.Capture(null); return; }
        e.Pointer.Capture(null);
        if (_pushed != 0)
        {
            var far = _pushed;
            _pushed = 0;
            Slide(Math.Abs(far) > 56 ? far < 0 ? 1 : -1 : 0, far);
        }
        else if (!Opened) { _music!.IsOpen = true; }
    }

    /// <summary>To the next one: it comes in from the side it was pulled from.</summary>
    void Slide(int by, double from)
    {
        if (by != 0) _music!.Step(by);
        _side.At = (float)(by == 0 ? from : by * 110);
        _side.Home = 0;
        Run();
    }

    void Drop(bool meant)
    {
        var over = _over;
        (_carried, _pressed, _over) = (false, null, null);
        _tag.IsVisible = false;
        Offer(false);
        if (_music is null || _desk is null) return;
        _desk.Scene.Hover(null);
        if (meant && over is not null)
        {
            var d = _music.DropOn(over);
            if (d.Takes) _music.Move(over);
            else if (d.Words != Core.Music.MusicRules.Here) _music.Tell($"{_music.Name(over)}: {d.Words}");
        }
        // Beside every device: near another corner it stays there, else it swims back.
        else if (meant)
        {
            double x = _x.Home / _desk.Bounds.Width, y = _y.Home / _desk.Bounds.Height;
            if (x is < 0.22 or > 0.78 && y is < 0.32 or > 0.68) _music.Put((y < 0.5 ? "top" : "bottom") + (x < 0.5 ? "Left" : "Right"));
        }
        Look();
    }

    /// <summary>Those that can take it lean forward, the others go dark and say why.</summary>
    void Offer(bool on)
    {
        foreach (var v in _verdicts) Children.Remove(v);
        _verdicts.Clear();
        if (_desk is null || _music is null) return;
        if (!on) { _desk.Scene.Offer(null); _desk.Wake(); return; }
        var all = _desk.Scene.Things.Select(t => t.Device).Distinct().ToDictionary(d => d, d => _music.DropOn(d));
        var from = _music.Seat?.Device;
        _desk.Scene.Offer(all.Where(d => d.Key != from || d.Value.Takes).ToDictionary(d => d.Key, d => d.Value.Takes));
        foreach (var (device, drop) in all.Where(d => !d.Value.Takes && d.Key != from && d.Value.Words.Length > 0))
        {
            if (Middle(device) is not { } m) continue;
            var v = Pill(new TextBlock { Text = drop.Words, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            v.IsHitTestVisible = false;
            v.Measure(Size.Infinity);
            SetLeft(v, m.X - v.DesiredSize.Width / 2);
            SetTop(v, m.Y - 14);
            _verdicts.Add(v);
            Children.Insert(0, v);
        }
        _desk.Wake();
    }

    DateTime _stepped = DateTime.MinValue;
    void Wheel(object? s, PointerWheelEventArgs e)
    {
        if (!Opened || _music is not { HasNext: true }) return;
        e.Handled = true;
        var by = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        if (by == 0 || DateTime.UtcNow - _stepped < TimeSpan.FromMilliseconds(260)) return;
        _stepped = DateTime.UtcNow;
        Slide(by < 0 ? 1 : -1, 0);
    }

    void Keys(object? s, KeyEventArgs e)
    {
        if (_music is null) return;
        if (e.Key == Key.Escape && Opened) _music.IsOpen = false;
        else if (e.Source == _body && !Opened && e.Key is Key.Enter or Key.Space) _music.IsOpen = true;
        else if (e.Source == _body && Opened && e.Key is Key.Left or Key.Right) Slide(e.Key == Key.Right ? 1 : -1, 0);
        else return;
        e.Handled = true;
    }

    internal bool IsBeating => _beat.IsEnabled;
    /// <summary>For tests: as a hand would, without one.</summary>
    internal void Hold(Point p) { if (_carried) { Carry(p); return; } (_carried, _music!.IsOpen) = (true, false); _size.Home = 1.12f; Offer(true); Carry(p); }
    internal void LetGo() => Drop(true);
}

/// <summary>How far the song is, round its picture. On its way somewhere it runs round.</summary>
public sealed class MusicRing : Control
{
    static readonly IPen Back = new Pen(new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)), 2.6), Front = new Pen(new SolidColorBrush(Color.Parse("#5CD4FF")), 2.6, lineCap: PenLineCap.Round);
    public double Part { get; set { if (Math.Abs(field - value) < 0.0005) return; field = value; InvalidateVisual(); } }
    public double Turn { get; set { field = value; if (Runs) InvalidateVisual(); } }
    public bool Runs { get; set { if (field == value) return; field = value; InvalidateVisual(); } }

    public override void Render(DrawingContext c)
    {
        var r = Math.Min(Bounds.Width, Bounds.Height) / 2 - 1.8;
        var m = new Point(Bounds.Width / 2, Bounds.Height / 2);
        c.DrawEllipse(null, Back, m, r, r);
        var (from, part) = Runs ? (Turn % 1, 0.28) : (0, Math.Min(Part, 0.9999));
        if (part < 0.002) return;
        Point At(double t) => new(m.X + Math.Sin(t * Math.Tau) * r, m.Y - Math.Cos(t * Math.Tau) * r);
        var g = new StreamGeometry();
        using (var s = g.Open()) { s.BeginFigure(At(from), false); s.ArcTo(At(from + part), new Size(r, r), 0, part > 0.5, SweepDirection.Clockwise); s.EndFigure(false); }
        c.DrawGeometry(null, Front, g);
    }
}
