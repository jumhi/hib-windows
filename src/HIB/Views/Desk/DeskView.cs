// H.I.B Desk: the desk in the window. It feeds the scene, draws it, puts the names above the devices and takes the mouse. It draws only
// when something changes or while the desk is alive in front of the user; hidden, minimised or behind a full-screen game it gives its
// graphics memory back and stops altogether.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using HIB.Desk;
using HIB.Services;
using HIB.ViewModels;

namespace HIB.Views.Desk;

/// <summary>Where the page and the devices are in a window of this size.</summary>
public static class DeskLayout
{
    public const double Top = 66, Edge = 18;

    /// <summary>
    /// How much larger everything that's written and pressed is than usual: in a window that is both tall and very wide the desk grows, and
    /// tiny words would stand beside it. Up to 1050 high or 2000 wide nothing changes; his G9 (5120×1440) gets 1.3. In steps, so
    /// words don't shimmer while the window is pulled larger.
    /// </summary>
    public static double Zoom(Size win) => Math.Floor(Math.Clamp(Math.Min(win.Height / 1050, win.Width / 2000), 1, 1.6) * 20 + 0.001) / 20;

    /// <summary>How much of a very wide window a device and its page use: as much as its height can fill.</summary>
    static double Wide(Size win) => Math.Min(win.Width, Math.Max(1900, win.Height * 2.1));

    /// <summary>Where the page is, in the page's own measure (the window's divided by <see cref="Zoom"/>).</summary>
    public static Rect Page(Size win, Stand stand, bool settings)
    {
        double h = Math.Min(win.Height - Top - Edge, 1080), y = Top + (win.Height - Top - Edge - h) / 2;
        if (stand == Stand.Wide)
        {
            var w = Math.Min(win.Width - 2 * Edge, settings ? 1080 : 840);
            return new((win.Width - w) / 2, y, w, h);
        }
        double all = Wide(win), page = Math.Clamp(all * 0.52, 470, 800);
        return new((win.Width + all) / 2 - Edge - page, y, page, h);
    }

    /// <summary>What the devices may use. <paramref name="foot"/>: how much at the bottom is taken by the ask bar and what's above it.</summary>
    public static Rect Room(Size win, Stand stand, double foot)
    {
        var z = Zoom(win);
        var r = Plain(win / z, stand, foot / z);
        return new(r.X * z, r.Y * z, r.Width * z, r.Height * z);
    }

    static Rect Plain(Size win, Stand stand, double foot)
    {
        if (stand != Stand.Beside) return new(36, Top + 62, Math.Max(60, win.Width - 72), Math.Max(60, win.Height - Top - 62 - foot));
        var page = Page(win, stand, false);
        var left = (win.Width - Wide(win)) / 2 + 26;
        return new(left, Top + 40, Math.Max(60, page.X - left - 26), Math.Max(60, win.Height - Top - 40 - 60));
    }
}

public sealed partial class DeskView : Panel
{
    /// <summary>Without the mouse for this long the desk falls asleep (its picture stays).</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromSeconds(45);

    readonly DeskScene _scene = new();
    readonly Canvas _names = new();
    readonly Dictionary<string, Control> _labels = new();
    Avalonia.Media.ScaleTransform _larger = new(1, 1);
    readonly DispatcherTimer _slow, _game;
    Control? _surface;
    MainViewModel? _main;
    Window? _window;
    DateTime _last, _touched = DateTime.UtcNow;
    double _foot = 96;
    bool _running, _dirty = true, _playing;
    PixelRect? _gameOn;
    string? _pressed;
    Point _pressedAt, _dragAt;
    DateTime _dragTime;
    bool _spinning;

    public DeskView()
    {
        ClipToBounds = true;
        Background = Avalonia.Media.Brush.Parse("#0B0F2C");
        Children.Add(_names);
        AutomationProperties.SetName(this, "Your desk");
        _slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _slow.Tick += (_, _) => { _slow.Stop(); Tick(); };
        _game = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _game.Tick += (_, _) => LookForGame();
        PointerMoved += Moved;
        PointerPressed += Pressed;
        PointerReleased += Released;
        PointerExited += (_, _) => { if (_pressed is null) { _scene.Hover(null); Wake(); } };
        PointerCaptureLost += (_, _) => EndSpin();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => { _scene.Hover(null); Wake(); });
        AddHandler(DragDrop.DropEvent, Drop);
    }

    Control? _glass;
    /// <summary>What lies on the phone's own screen while the window is at the phone.</summary>
    public Control? Glass
    {
        get => _glass;
        set
        {
            if (_glass is not null) Children.Remove(_glass);
            _glass = value;
            if (value is null) return;
            (value.HorizontalAlignment, value.VerticalAlignment, value.IsVisible) = (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top, false);
            value.RenderTransformOrigin = RelativePoint.TopLeft;
            Children.Add(value);
        }
    }

    /// <summary>It's on the glass once the camera has arrived, and only while the phone faces you and stands still.</summary>
    void PlaceGlass()
    {
        if (_glass is null || _main is null) return;
        var phone = _main.ShowsPhoneGlass ? _scene.Things.FirstOrDefault(t => t.Device == _main.AtDevice) : null;
        var show = phone is { On: true } && !_scene.Moving && _scene.Faces(phone.Id);
        if (show)
        {
            var r = _scene.Glass(phone!.Id, StillDesk.ModelOf(phone.Body.Model));
            show = r.Width > 40;
            var k = r.Width / _glass.Width;
            _glass.Height = r.Height / k;
            _glass.Margin = new Thickness(r.X, r.Y, 0, 0);
            _glass.RenderTransform = new Avalonia.Media.ScaleTransform(k, k);
        }
        _glass.IsVisible = show;
    }

    public DeskScene Scene => _scene;
    /// <summary>The names stand this far from their place (ScreenCare).</summary>
    public Vector Nudge { set => _names.RenderTransform = new Avalonia.Media.TranslateTransform(value.X, value.Y); }
    /// <summary>Drawing right now (tests).</summary>
    public bool IsRunning => _running;
    public bool HasSurface => _surface is not null;
    public Control? Surface => _surface;
    /// <summary>The monitor a full-screen app fills, or null. Tests replace it.</summary>
    public Func<PixelRect?> FullScreen { get; set { field = value; LookForGame(); } } = Shelf.FullScreenDetector.InFront;
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    public Func<bool> WantsCalm { get; set { field = value; Check(); } } = SystemWantsCalm;

    /// <summary>How much at the bottom of the whole desk is taken.</summary>
    public double Foot { get => _foot; set { if (Math.Abs(_foot - value) < 1) return; _foot = value; Place(); } }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is null) return;
        _window.Activated += Touched;
        _window.Deactivated += Checked;
        _window.PropertyChanged += WindowChanged;
        _game.Start();
        DeskSurfaces.WhyChanged += TriesAgain;
        Check();
    }

    void TriesAgain() => Ui.Post(() => { if (DeskSurfaces.Why is null && _surface is IDeskSurface { Moves: false } && !WantsStill) { Release(); Check(); } });

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is { } w) { w.Activated -= Touched; w.Deactivated -= Checked; w.PropertyChanged -= WindowChanged; }
        _game.Stop();
        DeskSurfaces.WhyChanged -= TriesAgain;
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    void Touched(object? s, EventArgs e) { _touched = Clock(); LookForGame(); Check(); }
    void Checked(object? s, EventArgs e) => Check();
    void WindowChanged(object? s, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) Check();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel main || _main == main) return;
        _main = main;
        main.Moved += () => { _touched = Clock(); Place(); Check(); };
        main.Desk.ThingsChanged += () => { Feed(); };
        main.Desk.Sent += (a, b) => { _scene.Fly(a, b); Wake(); };
        main.Desk.Cheered += d => { _scene.Cheer(d); Wake(); };
        main.Desk.Labels.CollectionChanged += (_, _) => Names();
        if (AppController.Current is { } app) app.Desk.Changed += () => Ui.Post(() => { if (_surface is not null && WantsStill != _asked) Release(); Check(); });
        if (_glass is not null) _glass.DataContext = main.Home;
        Names();
        Feed();
        Place();
        Check();
    }

    // ---------------- whether it draws ----------------

    bool Visible => _window is { IsVisible: true, WindowState: not WindowState.Minimized } && !Covered;
    /// <summary>The game fills the monitor H.I.B is on: nobody sees the desk.</summary>
    bool Covered => _gameOn is { } on && _window is { } w && on.Contains(w.Position + PixelPoint.FromPoint(new Point(w.ClientSize.Width / 2, w.ClientSize.Height / 2), w.RenderScaling));
    /// <summary>The game is on another monitor: the last picture stays, and nothing is drawn unless something on the desk changes.</summary>
    bool Holds => _playing && Visible;
    bool Alive => Visible && !_playing && _window!.IsActive && _main is { IsWide: false } && !_scene.Calm && Clock() - _touched < Rest;

    void LookForGame()
    {
        var on = _window is { IsVisible: true } ? FullScreen() : null;
        if (on != _gameOn)
        {
            (_gameOn, _playing) = (on, on is not null);
            _dirty = true;
            Check();
        }
        if (Holds && _dirty) OnePicture();
    }

    /// <summary>Everything where it ends up, in one sharp picture; looked at every three seconds, so a busy desk can't take from the game.</summary>
    void OnePicture()
    {
        if (_surface is null) return;
        var calm = _scene.Calm;
        _scene.Calm = true;
        _scene.Alive = false;
        for (var i = 0; i < 40 && _scene.Busy; i++) _scene.Step(0.1);
        Step(0);
        _scene.Calm = calm;
    }

    /// <summary>Starts, stops or gives everything back, whichever is right now.</summary>
    void Check()
    {
        if (_window is null) return;
        if (!Visible) { Release(); return; }
        _scene.Calm = WantsCalm() || _surface is IDeskSurface { Moves: false };
        if (_surface is null) Make(_asked = WantsStill);
        // Once per run: the last start ended before its first picture. What Setup found was on Setup's last page.
        if (_main is not null && AppController.Current is { DeskStart: { Why: HIB.Services.StillReason.LastStart or HIB.Services.StillReason.Twice } start, Desk.Flat: false } app && _told != app)
        {
            _told = app;
            Tell(start.Line, true);
        }
        Wake();
    }

    /// <summary>Still pictures by choice, or because 3D ended the app before.</summary>
    static bool WantsStill => AppController.Current is { } app && (app.Desk.Flat || app.DeskStart.StaysStill);
    bool _asked;

    void Make(bool flat)
    {
        _surface = DeskSurfaces.Create(flat);
        var s = (IDeskSurface)_surface;
        _scene.Calm |= !s.Moves;
        if (s.Moves && AppController.Current?.DeskStart is { } start) { start.Trying(); s.Drew += start.Drew; }
        s.Failed += why =>
        {
            if (s.Moves) DeskSurfaces.GiveUp(why, s.Trouble);
            AppController.Current?.Core.AddLog($"[desk] still pictures {(DeskSurfaces.TriesLater ? "for now" : "from here on")}: {why}");
            if (s.Moves) Tell(DeskSurfaces.Says, DeskSurfaces.Trouble != DeskTrouble.Processor);
            Release();
            Make(true);
            Wake();
        };
        _surface.IsHitTestVisible = false;
        Children.Insert(0, _surface);
    }

    /// <summary>3D doesn't go without a word: one line on the desk, with the way back.</summary>
    void Tell(string what, bool again) => _main?.Say(what, again ? "Try again" : null, () => { AppController.Current?.DeskStart.TryAgain(); DeskSurfaces.TryAgain(); }, seconds: 30);
    static AppController? _told;

    void Release()
    {
        _running = false;
        _slow.Stop();
        if (_surface is null) return;
        AppController.Current?.DeskStart.Left();
        Children.Remove(_surface); // leaving the window frees its graphics memory
        (_surface as IDisposable)?.Dispose();
        _surface = null;
    }

    /// <summary>Something changed: draw, and go on while it moves.</summary>
    public void Wake()
    {
        _dirty = true;
        if (_running || _surface is null || _playing) return;
        _running = true;
        _last = DateTime.UtcNow;
        Next(true);
    }

    void Next(bool now)
    {
        if (now && _window is not null) _window.RequestAnimationFrame(_ => Tick());
        else { _slow.Stop(); _slow.Start(); }
    }

    void Tick()
    {
        if (_playing) _running = false;
        if (!_running || _surface is null) return;
        var now = DateTime.UtcNow;
        var dt = (now - _last).TotalSeconds;
        _last = now;
        Step(dt);
        if (_scene.Busy || _pressed is not null) Next(true);
        else if (Alive) Next(false);
        else _running = false;
    }

    /// <summary>Lets time go by and draws (tests call it themselves).</summary>
    public void Step(double dt)
    {
        var moving = _scene.Busy || _dirty;
        _scene.Alive = Alive;
        _scene.Step(dt);
        if (_surface is not IDeskSurface s) return;
        var still = !_scene.Busy && _pressed is null;
        s.Show(_scene.Frame() with { Still = still, Last = still && !Alive });
        PlaceGlass();
        if (moving) PlaceNames();
        _dirty = false;
    }

    void Feed()
    {
        if (_main is null) return;
        _scene.Set(_main.Desk.Things);
        Names();
        Wake();
    }

    /// <summary>Goes where the window stands.</summary>
    void Place()
    {
        if (_main is null || Bounds.Width < 10) return;
        var stand = _main.Stand;
        var z = DeskLayout.Zoom(Bounds.Size);
        if (_larger.ScaleX != z)
        {
            _larger = new(z, z);
            foreach (var c in _labels.Values) { ((LayoutTransformControl)c).LayoutTransform = _larger; c.Measure(Size.Infinity); }
        }
        var room = DeskLayout.Room(Bounds.Size, stand, _foot);
        _scene.Room(Bounds.Size, stand == Stand.Wide ? DeskLayout.Room(Bounds.Size, Stand.Desk, _foot) : room);
        _scene.Go(stand == Stand.Beside ? _main.AtDevice : null, stand == Stand.Wide ? DeskLayout.Room(Bounds.Size, Stand.Desk, _foot) : room,
            _main.Place == "pair" ? [DeskViewModel.Self, HIB.Core.Space.SpaceIds.Phone] : null); // beside the code only the two it is about
        _names.IsVisible = stand != Stand.Wide;
        PlaceGlass();
        Wake();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Place();
    }

    // ---------------- names ----------------

    void Names()
    {
        if (_main is null) return;
        var want = _main.Desk.Labels;
        foreach (var gone in _labels.Keys.Where(k => want.All(l => l.Thing != k)).ToList()) { _names.Children.Remove(_labels[gone]); _labels.Remove(gone); }
        foreach (var l in want)
        {
            if (_labels.TryGetValue(l.Thing, out var had)) { had.DataContext = l; continue; }
            var c = new LayoutTransformControl { Child = new DeskLabelView(), DataContext = l, LayoutTransform = _larger };
            c.SizeChanged += (_, _) => { _dirty = true; Wake(); };
            c.GotFocus += (_, _) => { _scene.Hover(l.Thing); Wake(); };
            c.LostFocus += (_, _) => { _scene.Hover(null); Wake(); };
            _labels[l.Thing] = c;
            _names.Children.Add(c);
        }
    }

    /// <summary>Each name above its device, pushed aside where two would touch.</summary>
    void PlaceNames()
    {
        if (_main is null || Bounds.Width < 10) return;
        var beside = _main.Stand == Stand.Beside;
        // In steps, so a battery going from 9 to 10 doesn't move the desk.
        foreach (var c in _labels.Values) if (c.DesiredSize.Width < 1) { c.IsVisible = true; c.Measure(Size.Infinity); }
        _scene.Names = _labels.Where(l => l.Value.DesiredSize.Width > 1).ToDictionary(l => l.Key, l => new Size(Math.Ceiling(l.Value.DesiredSize.Width / 24) * 24, Math.Ceiling(l.Value.DesiredSize.Height / 12) * 12));
        var at = new List<(Control C, double X, double Y, double W, double H)>();
        foreach (var (thing, c) in _labels)
        {
            var seen = _scene.Seen(thing);
            // At a device its page says who it is; beside "Add a phone" the whole desk still has its names.
            var show = seen > 0.02 && !(beside && _main.AtDevice is not null);
            c.IsVisible = show;
            if (!show) continue;
            c.Opacity = seen;
            if (c.DesiredSize.Width < 1) c.Measure(Size.Infinity);
            var p = _scene.Above(thing);
            at.Add((c, p.X - c.DesiredSize.Width / 2, p.Y - c.DesiredSize.Height - 8, c.DesiredSize.Width, c.DesiredSize.Height));
        }
        foreach (var (c, x, y) in Spread(at.Select(a => (a.C, new Rect(a.X, a.Y, a.W, a.H))).ToList(), new Rect(8, (DeskLayout.Top - 6) * _larger.ScaleX, Bounds.Width - 16, Bounds.Height)))
        {
            Canvas.SetLeft(c, Math.Round(x));
            Canvas.SetTop(c, Math.Round(y));
        }
    }

    /// <summary>Moves boxes at about the same height apart until none touch, and keeps them inside.</summary>
    public static IReadOnlyList<(T Item, double X, double Y)> Spread<T>(IReadOnlyList<(T Item, Rect R)> boxes, Rect room, double gap = 12)
    {
        var x = boxes.Select(b => b.R.X).ToArray();
        for (var round = 0; round < 40; round++)
        {
            var moved = false;
            for (var i = 0; i < boxes.Count; i++)
                for (var j = i + 1; j < boxes.Count; j++)
                {
                    Rect a = boxes[i].R, b = boxes[j].R;
                    if (a.Y > b.Bottom + 2 || b.Y > a.Bottom + 2) continue;
                    var (l, r) = x[i] + a.Width / 2 <= x[j] + b.Width / 2 ? (i, j) : (j, i);
                    var over = x[l] + boxes[l].R.Width + gap - x[r];
                    if (over <= 0.5) continue;
                    x[l] -= over / 2;
                    x[r] += over / 2;
                    moved = true;
                }
            for (var i = 0; i < boxes.Count; i++) x[i] = Math.Clamp(x[i], room.X, Math.Max(room.X, room.Right - boxes[i].R.Width));
            if (!moved) break;
        }
        return boxes.Select((b, i) => (b.Item, x[i], Math.Max(room.Y, b.R.Y))).ToList();
    }

    // ---------------- the mouse ----------------

    void Moved(object? s, PointerEventArgs e)
    {
        var slept = !_running;
        _touched = Clock();
        var p = e.GetPosition(this);
        if (_pressed is { } thing)
        {
            if (!_spinning && Point.Distance(p, _pressedAt) < 6) return;
            if (!_spinning) { _spinning = true; e.Pointer.Capture(this); _dragAt = p; _dragTime = DateTime.UtcNow; return; }
            var now = DateTime.UtcNow;
            _scene.Spin(thing, p.X - _dragAt.X, p.Y - _dragAt.Y, (now - _dragTime).TotalSeconds);
            (_dragAt, _dragTime) = (p, now);
            Wake();
            return;
        }
        var over = _main is { IsWide: false } ? _scene.Hit(p) : null;
        Cursor = over is null ? Cursor.Default : new Cursor(_main!.IsDesk ? StandardCursorType.Hand : StandardCursorType.SizeWestEast);
        if (over != _scene.Hovered) { _scene.Hover(over); Wake(); }
        else if (slept && Alive) Wake();
    }

    void Pressed(object? s, PointerPressedEventArgs e)
    {
        if (_main is null or { IsWide: true } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressedAt = e.GetPosition(this);
        _pressed = _scene.Hit(_pressedAt);
        _spinning = false;
        if (_pressed is not null) { e.Handled = true; Wake(); }
    }

    void Released(object? s, PointerReleasedEventArgs e)
    {
        if (_pressed is not { } thing) return;
        var spun = _spinning;
        EndSpin();
        e.Pointer.Capture(null);
        if (spun) return;
        if (_main is { Place: "desk" or "pair" } && _scene.Things.FirstOrDefault(t => t.Id == thing) is { } t) _main.Navigate("device:" + t.Device);
    }

    void EndSpin()
    {
        if (_pressed is { } thing && _spinning) _scene.LetGo(thing);
        _pressed = null;
        _spinning = false;
        Wake();
    }

    /// <summary>Turns the device the user is at, or the one whose name has the keyboard, a quarter.</summary>
    public bool Turn(int way)
    {
        var thing = _main?.AtDevice is { } d ? _scene.Things.FirstOrDefault(t => t.Device == d)?.Id : _labels.FirstOrDefault(l => l.Value.IsKeyboardFocusWithin).Key;
        if (thing is null) return false;
        _scene.Nudge(thing, way);
        Wake();
        return true;
    }

    /// <summary>The next name to the left or right gets the keyboard.</summary>
    public bool NextName(int way)
    {
        var row = _labels.Where(l => l.Value.IsVisible).OrderBy(l => Canvas.GetLeft(l.Value)).Select(l => l.Value).ToList();
        if (row.Count == 0) return false;
        var at = row.FindIndex(c => c.IsKeyboardFocusWithin);
        var next = row[at < 0 ? 0 : (at + way + row.Count) % row.Count];
        return ((next as LayoutTransformControl)?.Child as DeskLabelView)?.Take() ?? false;
    }

    // ---------------- files dropped ----------------

    /// <summary>Who gets it when it's let go here: the device under it, else the one files go to by themselves.</summary>
    string? Target(Point p)
    {
        var hit = _scene.Hit(p);
        var device = hit is null ? null : _scene.Things.First(t => t.Id == hit).Device;
        if (device == DeskViewModel.Self) return null;
        return device ?? _main?.AtDevice ?? AppController.Current?.Core.Space.DefaultTarget?.Id;
    }

    void DragOver(object? s, DragEventArgs e)
    {
        if (FileDrag.IsDraggingOut || FileDrag.LocalPaths(e).Count == 0) { e.DragEffects = DragDropEffects.None; e.Handled = true; return; }
        var to = Target(e.GetPosition(this));
        var can = to is not null && AppController.Current?.Core.Space.Find(to) is { CanReceive: true };
        e.DragEffects = can ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        _touched = Clock();
        // What lights up is what gets it.
        _scene.Hover(can ? _scene.Things.FirstOrDefault(t => t.Device == to)?.Id : null);
        Wake();
    }

    void Drop(object? s, DragEventArgs e)
    {
        e.Handled = true;
        _scene.Hover(null);
        var paths = FileDrag.LocalPaths(e);
        if (!FileDrag.IsDraggingOut && paths.Count > 0 && Target(e.GetPosition(this)) is { } to && _main is not null) _ = _main.SendTo(to, paths);
        Wake();
    }

    // ---------------- less motion ----------------

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, ref int value, uint flags);

    /// <summary>Windows › Accessibility › Visual effects › Animation effects is off.</summary>
    internal static bool SystemWantsCalm()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { var on = 1; return SystemParametersInfo(0x1042, 0, ref on, 0) && on == 0; }
        catch { return false; }
    }
}
