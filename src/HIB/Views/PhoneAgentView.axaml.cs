using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HIB.ViewModels;
using HIB.Views.Desk;

namespace HIB.Views;

public partial class PhoneAgentView : UserControl
{
    PhoneAgentViewModel? _page;
    bool _narrow, _earlier;

    public PhoneAgentView()
    {
        InitializeComponent();
        Classes.Set("moves", !DeskView.SystemWantsCalm());
        // A press beside the earlier conversations puts them away again.
        AddHandler(PointerPressedEvent, (_, e) => { if (_narrow && _earlier && !new Rect(Side.Bounds.Size).Contains(e.GetPosition(Side))) Earlier(false); }, RoutingStrategies.Tunnel, true);
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
    }

    /// <summary>In a small window the earlier conversations come over the page when they are asked for.</summary>
    void Fit(double width)
    {
        _narrow = width < 860;
        Classes.Set("narrow", _narrow);
        Head.IsVisible = _narrow;
        SideLine.IsVisible = !_narrow;
        Grid.SetColumnSpan(Side, _narrow ? 2 : 1);
        Side.HorizontalAlignment = _narrow ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch;
        Earlier(false);
    }
    void Earlier(bool open) { _earlier = open; Side.IsVisible = !_narrow || open; }
    void OnEarlier(object? sender, RoutedEventArgs e) => Earlier(!_earlier);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null) { _page.PropertyChanged -= Changed; _page.Writes -= Write; _page.Lines.CollectionChanged -= More; }
        _page = DataContext as PhoneAgentViewModel;
        if (_page is null) return;
        _page.PropertyChanged += Changed;
        _page.Writes += Write;
        _page.Lines.CollectionChanged += More;
        Down();
    }

    void Write() => Dispatcher.UIThread.Post(() => Ask.Focus(), DispatcherPriority.Background);
    void More(object? sender, EventArgs e) => Down();
    void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PhoneAgentViewModel.IsNew) && _narrow) Earlier(false);
        if (e.PropertyName is nameof(PhoneAgentViewModel.HasPicture) or nameof(PhoneAgentViewModel.Works) or nameof(PhoneAgentViewModel.ShowSteps)) Down();
    }
    /// <summary>The newest is always in sight, once it has its place.</summary>
    void Down() => Dispatcher.UIThread.Post(Scroll.ScrollToEnd, DispatcherPriority.Background);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); Down(); }
}
