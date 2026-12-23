using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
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
        AddHandler(KeyDownEvent, Keys, Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel main) return;
        main.Moved += () =>
        {
            Arrange();
            // The keyboard goes with you: to the page, or to the devices' names on the desk.
            if (main.HasPage) PageContent.Focus();
        };
        Arrange();
    }

    /// <summary>Places the page for this size of window.</summary>
    void Arrange()
    {
        if (DataContext is not MainViewModel main || ClientSize.Width < 10) return;
        var size = ClientSize;
        Classes.Set("narrow", size.Width < 1120);
        var r = DeskLayout.Page(size, main.Stand, main.IsSettings);
        (PageRoom.Width, PageRoom.Height, PageRoom.Margin) = (r.Width, r.Height, new Thickness(r.X, r.Y, 0, 0));
        // A page ends where its content ends, at the height of the device. Settings stays the same size from page to page.
        Page.Height = main.IsSettings ? r.Height : double.NaN;
        Page.MinHeight = main.IsWide ? Math.Min(r.Height, 440) : 0;
        Desk.Foot = Foot.Bounds.Height > 10 ? Foot.Bounds.Height + 34 : 96;
        NewsLine.Margin = new Thickness(0, 0, 0, main.IsDesk ? Desk.Foot - 4 : 24);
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
        if (!AllowClose && HideOnClose?.Invoke() == true)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
