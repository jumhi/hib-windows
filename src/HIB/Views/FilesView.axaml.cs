using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.Services;
using HIB.ViewModels;

namespace HIB.Views;

public partial class FilesView : UserControl
{
    readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(120) };
    PointerPressedEventArgs? _press;
    Point _at;
    FilesViewModel? _shown;

    public FilesView()
    {
        InitializeComponent();
        for (var i = 0; i < 7; i++)
        {
            var line = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14 };
            line.Children.Add(new Border { Classes = { "breathes" }, Width = 42, Height = 42, CornerRadius = new(9), Background = Brush.Parse("#4DFFFFFF") });
            line.Children.Add(new Border { Classes = { "breathes" }, Width = 330 - i * 37 % 120, Height = 13, CornerRadius = new(6.5), Background = Brush.Parse("#3DFFFFFF"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            line.Opacity = 1 - i * 0.12;
            Shapes.Children.Add(line);
        }
        foreach (var list in new[] { Lines, Tiles })
        {
            list.SelectionChanged += (_, _) => { if (list.IsVisible) _shown?.Choose(list.SelectedItems!.OfType<FileRow>().ToList()); };
            list.DoubleTapped += (_, e) => { if (RowOf(e.Source) is { } r) _shown?.Open(r); };
            list.AddHandler(PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) (_press, _at) = (e, e.GetPosition(this)); }, RoutingStrategies.Tunnel);
            list.AddHandler(PointerReleasedEvent, (_, _) => _press = null, RoutingStrategies.Tunnel);
            list.PointerMoved += Drag;
            list.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => Scrolled());
            list.LayoutUpdated += (_, _) => { if (list.IsVisible && list.ItemCount != _counted) { _counted = list.ItemCount; Scrolled(); } };
        }
        // As many pictures beside each other as fit, and nothing left over at the side.
        Tiles.SizeChanged += (_, e) => { var room = e.NewSize.Width - 14; if (room > 100) Tiles.Tag = Math.Floor(room / Math.Max(2, Math.Floor(room / 164))) - 12; };
        _rest.Tick += (_, _) => { _rest.Stop(); Look(); };
        DetachedFromVisualTree += (_, _) => _rest.Stop();
        KeyDown += OnKey;
    }

    int _counted = -1;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shown is not null) { _shown.Unchosen -= LetGo; _shown.PropertyChanged -= Changed; }
        _shown = DataContext as FilesViewModel;
        if (_shown is null) return;
        _shown.Unchosen += LetGo;
        _shown.PropertyChanged += Changed;
    }

    void LetGo() { Lines.UnselectAll(); Tiles.UnselectAll(); }
    void Changed(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(FilesViewModel.AsPictures) or nameof(FilesViewModel.IsRoots)) { _counted = -1; Scrolled(); } }

    static FileRow? RowOf(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext as FileRow;

    // ---------------- what is in sight ----------------

    void Scrolled() { _rest.Stop(); _rest.Start(); }

    /// <summary>Scrolling came to rest: pictures for what's in sight, and more lines when the end is near.</summary>
    void Look()
    {
        var list = Lines.IsVisible ? Lines : Tiles;
        if (_shown is null || !list.IsVisible) return;
        var seen = new List<FileRow>();
        foreach (var item in list.GetRealizedContainers())
            if (item.DataContext is FileRow r && item.TranslatePoint(default, list) is { } p && p.Y < list.Bounds.Height + 120 && p.Y + item.Bounds.Height > -120) seen.Add(r);
        _shown.Seen(seen);
        if (list.Scroll is { } s && s.Offset.Y + s.Viewport.Height > s.Extent.Height - 700) _ = _shown.MoreAsync();
    }

    // ---------------- hands ----------------

    void OnRoot(object? s, RoutedEventArgs e) { if (s is Control { DataContext: FileRow r }) _shown?.Open(r); }
    void OnClear(object? s, RoutedEventArgs e) { if (_shown is { } f) f.Query = ""; Search.Focus(); }
    /// <summary>One more, without letting go of the others.</summary>
    void OnTick(object? s, PointerPressedEventArgs e)
    {
        if ((s as Visual)?.FindAncestorOfType<ListBoxItem>() is not { } item) return;
        item.IsSelected = !item.IsSelected;
        e.Handled = true;
    }
    void OnTarget(object? s, RoutedEventArgs e) { SendChosen.Flyout?.Hide(); SendPicked.Flyout?.Hide(); }

    void OnKey(object? s, KeyEventArgs e)
    {
        if (_shown is not { } f) return;
        var typing = Search.IsFocused;
        if (e.Key == Key.Enter && !typing && f.Chosen is [var one]) { f.Open(one); e.Handled = true; }
        else if (e.Key == Key.Back && !typing || e is { Key: Key.Left or Key.Up, KeyModifiers: KeyModifiers.Alt }) e.Handled = f.Up();
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Search.Focus(); e.Handled = true; }
        else if (e.Key == Key.Escape && f.HasChosen) { f.Choose([]); e.Handled = true; }
        else if (e.Key == Key.Escape && f.IsSearch) { f.Query = ""; e.Handled = true; }
        else if (e.Key == Key.Down && typing && f.Rows.Count > 0) { Lines.SelectedIndex = 0; Lines.ContainerFromIndex(0)?.Focus(); e.Handled = true; }
    }

    /// <summary>What's on this PC goes straight out of the window into any app.</summary>
    async void Drag(object? s, PointerEventArgs e)
    {
        if (_press is not { } press || _shown is null || s is not ListBox list || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _at.X) + Math.Abs(p.Y - _at.Y) < 8 || RowOf(press.Source) is not { } row) return;
        _press = null;
        var paths = _shown.Paths(row);
        if (paths.Count == 0) return;
        try { await FileDrag.StartAsync(list, press, paths); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"File drag failed: {ex.GetType().Name}"); }
    }
}
