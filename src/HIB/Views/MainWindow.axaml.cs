using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.VisualTree;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views.Desk;

namespace HIB.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Icon = ImageUtil.WindowIcon();
        // A small or a much enlarged screen (a laptop at 150 %) has less room than the window likes.
        if (Screens.Primary is { } screen)
        {
            var room = screen.WorkingArea.Size.ToSize(screen.Scaling > 0 ? screen.Scaling : 1);
            (Width, Height) = (Math.Max(MinWidth, Math.Min(Width, room.Width - 24)), Math.Max(MinHeight, Math.Min(Height, room.Height - 24)));
        }
        // The content is drawn under the title bar (like the Mac's full-size content view); the empty
        // strip at the top still drags the window. Caption buttons stay where the OS puts them.
        WindowDecorationProperties.SetElementRole(TitleStrip, WindowDecorationsElementRole.TitleBar);

        // Drop files anywhere on the window to send them to the phone (Devices cards pick a device).
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (e.Handled) return;
            e.DragEffects = !FileDrag.IsDraggingOut && FileDrag.LocalPaths(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        });
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.Handled || FileDrag.IsDraggingOut) return;
            var paths = FileDrag.LocalPaths(e);
            if (paths.Count == 0) return;
            // On a device's page they go to that device.
            if (DataContext is MainViewModel { AtDevice: { } at, CurrentContent: DevicePageViewModel } main && at != DeskViewModel.Self) _ = main.SendTo(at, paths);
            else AppController.Current?.SendDroppedFiles(paths);
        });
        Desk.Glass = new PhoneGlass();
        Activated += (_, _) => AppController.Current?.Core.SomeoneIsHere();
        SizeChanged += (_, _) => Arrange();
        Foot.SizeChanged += (_, _) => Arrange();
        _care.Tick += (_, _) => Care();
        Opened += (_, _) => { _opened = DateTime.UtcNow; _care.Start(); Untitle(this); };
        AddHandler(PointerMovedEvent, (_, _) => { if (Dim.IsVisible) { _movedAt = DateTime.UtcNow; Care(); } }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, Keys, Avalonia.Interactivity.RoutingStrategies.Bubble);
        PositionChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
    }

    /// <summary>
    /// On Windows, Avalonia writes the window's title over the page, on top of Back. The taskbar still has it. Looked for from the very top,
    /// since the title bar isn't inside the window's own content.
    /// </summary>
    internal static void Untitle(Visual v)
    {
        while (v.GetVisualParent() is { } up) v = up;
        foreach (var c in v.GetVisualDescendants().OfType<Control>().Where(c => c.Name == "PART_TitleTextPanel")) c.Opacity = 0;
    }

    // ---------------- it opens where it was, and always inside a monitor (WindowFit) ----------------

    DeskStore? _store;
    WindowSpot? _spot;

    /// <summary>Before it's shown: the place it had, as far as that still exists.</summary>
    public void Fit(DeskStore store)
    {
        _store = store;
        WindowFit.Keep(this, () => _spot = store.Window);
    }

    /// <summary>Filling the screen or put away it keeps the place it had before.</summary>
    void Remember()
    {
        if (_store is null) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsVisible && WindowState == WindowState.Normal) _spot = WindowFit.Where(this); }, Avalonia.Threading.DispatcherPriority.Background);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == IsVisibleProperty || change.Property == WindowStateProperty) && IsVisible && WindowState != WindowState.Minimized) (DataContext as MainViewModel)?.SeenAgain();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel main) return;
        Bubble.Attach(Desk, main.Music);
        Desk.Bubble = Bubble;
        main.Moved += () =>
        {
            Arrange();
            // The keyboard goes with you: to the page, or to the devices' names on the desk.
            if (main.HasPage) PageContent.Focus();
        };
        Arrange();
    }

    // ---------------- an OLED screen rests when nobody is there (ScreenCare) ----------------

    readonly Avalonia.Threading.DispatcherTimer _care = new() { Interval = TimeSpan.FromSeconds(5) };
    DateTime _opened = DateTime.UtcNow, _movedAt = DateTime.MinValue;
    /// <summary>Seconds without mouse or keyboard on this PC; tests set it.</summary>
    public Func<int> IdleSeconds { get; set; } = () => HIB.Core.Space.DesktopActivity.Sample().IdleSeconds;
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    /// <summary>Is the window on an OLED monitor?</summary>
    bool OnOled()
    {
        if (AppController.Current is not { } app) return false;
        var all = app.Screens.Current();
        var middle = Position + PixelPoint.FromPoint(new Point(ClientSize.Width / 2, ClientSize.Height / 2), RenderScaling);
        var here = all.Count == 1 ? all[0].Info : all.FirstOrDefault(s => s.Screen.Bounds.Contains(middle)).Info;
        return here is not null && ScreenCare.IsOled(here.Name);
    }

    internal void Care()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) { _care.Interval = TimeSpan.FromSeconds(5); return; }
        var oled = OnOled();
        var idle = TimeSpan.FromSeconds(Math.Max(0, IdleSeconds()));
        var moved = DateTime.UtcNow - _movedAt;
        var shade = oled ? ScreenCare.Shade(moved < idle ? moved : idle) : 0;
        if (shade > 0) Dim.IsVisible = true;
        if (Dim.Opacity != shade) Dim.Opacity = shade;
        if (shade == 0) Dim.IsVisible = false; // back at once, without fading
        // Dimmed it looks more often, so the first move anywhere brings the light back.
        _care.Interval = shade > 0 ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromSeconds(5);
        var (x, y) = oled ? ScreenCare.Nudge(Clock() - _opened) : (0, 0);
        var by = new Vector(x / RenderScaling, y / RenderScaling);
        if (by == _nudged) return;
        _nudged = by;
        foreach (var c in new Control[] { Bar, BackButton, Foot, NewsLine, Bubble }) c.RenderTransform = new Avalonia.Media.TranslateTransform(by.X, by.Y);
        Desk.Nudge = by;
    }
    Vector _nudged;

    /// <summary>Places the page for this size of window.</summary>
    void Arrange()
    {
        if (DataContext is not MainViewModel main || ClientSize.Width < 10) return;
        var z = DeskLayout.Zoom(ClientSize);
        if ((Larger.LayoutTransform as Avalonia.Media.ScaleTransform)?.ScaleX != z) Larger.LayoutTransform = z == 1 ? null : new Avalonia.Media.ScaleTransform(z, z);
        TitleStrip.Height = DeskLayout.Top * z;
        var size = ClientSize / z;
        Classes.Set("narrow", size.Width < 1120);
        var r = DeskLayout.Page(size, main.Stand, main.IsSettings || main.Place is "files" or "agent" or "agent.key" or "agent.memory");
        (PageRoom.Width, PageRoom.Height, PageRoom.Margin) = (r.Width, r.Height, new Thickness(r.X, r.Y, 0, 0));
        // A page ends where its content ends, at the height of the device. Settings stays the same size from page to page.
        Page.Height = main.IsSettings ? r.Height : double.NaN;
        Page.MinHeight = main.Place is "files" or "agent" or "agent.key" or "agent.memory" ? r.Height : main.IsWide ? Math.Min(r.Height, 440) : 0;
        Bubble.OnDesk = main.IsDesk;
        var foot = Foot.Bounds.Height > 10 ? Foot.Bounds.Height + 34 : 96;
        Desk.Foot = foot * z;
        NewsLine.Margin = new Thickness(0, 0, 0, main.IsDesk ? foot - 4 : main.IsArranging ? 84 : 24);
    }

    void Keys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not MainViewModel main) return;
        var typing = FocusManager?.GetFocusedElement() is TextBox;
        var ctrl = e.KeyModifiers == KeyModifiers.Control;
        if (e.Key == Key.Escape && main.CanGoBack || e is { Key: Key.Left, KeyModifiers: KeyModifiers.Alt } or { Key: Key.BrowserBack }) main.Back();
        else if (ctrl && e.Key is >= Key.D1 and <= Key.D9 && e.Key - Key.D1 < main.Tabs.Count) main.Navigate(main.Tabs[e.Key - Key.D1].Key);
        else if (ctrl && e.Key is Key.F or Key.OemComma) { if (!main.IsSettings) main.Navigate("settings"); Avalonia.Threading.Dispatcher.UIThread.Post(() => Search.Focus()); }
        else if (!typing && e is { Key: Key.Left or Key.Right, KeyModifiers: KeyModifiers.Shift }) { if (!Desk.Turn(e.Key == Key.Left ? -1 : 1)) return; }
        else if (!typing && main.IsArranging && e is { Key: Key.Left or Key.Right or Key.Up or Key.Down, KeyModifiers: KeyModifiers.None })
        {
            if (!Desk.Shove(e.Key == Key.Left ? -0.25 : e.Key == Key.Right ? 0.25 : 0, e.Key == Key.Up ? -0.25 : e.Key == Key.Down ? 0.25 : 0)) return;
        }
        else if (!typing && main.IsDesk && e is { Key: Key.Left or Key.Right, KeyModifiers: KeyModifiers.None }) { if (!Desk.NextName(e.Key == Key.Left ? -1 : 1)) return; }
        else return;
        e.Handled = true;
    }

    /// <summary>When true, closing the window really closes it (used by Quit).</summary>
    public bool AllowClose { get; set; }

    /// <summary>Returns true to hide instead of closing.</summary>
    public Func<bool>? HideOnClose { get; set; }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_store is not null && IsVisible && _spot is not null) _store.Window = _spot with { Max = WindowState == WindowState.Maximized };
        if (!AllowClose && HideOnClose?.Invoke() == true)
        {
            e.Cancel = true;
            (DataContext as MainViewModel)?.StopTalking(); // nobody is listened to behind a closed window
            Hide();
        }
        base.OnClosing(e);
    }
}
