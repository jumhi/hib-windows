// H.I.B (docs/SPACE.md §18.7): a monitor takes two or three seconds to change what it shows. So nobody wonders whether anything
// happens: "Switching to MacBook Pro" with something that moves, until the monitor says it has changed. Clicks go through it.
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using HIB.Core.Roam;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views.Controls;
using HIB.Views.Flick;

namespace HIB.Views.Roam;

public sealed class SwitchPillWindow : Window
{
    readonly TextBlock _text = new() { FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    readonly Icon _spin = new() { Data = Icons.LoaderCircle, Size = 17, Foreground = FlickTheme.Solid(FlickTheme.Cyan), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _mark = new() { FontSize = 16, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _end = new();
    Screen? _screen;

    public SwitchPillWindow()
    {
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
        Title = "Monitor";
        Icon = ImageUtil.WindowIcon();
        _spin.Classes.Add("spin");
        Content = new Border
        {
            Margin = new Thickness(16),
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = FlickTheme.Solid(FlickTheme.Ink, 0.94),
            BorderBrush = FlickTheme.Solid(FlickTheme.Cyan, 0.55),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 3, Blur = 14, Color = FlickTheme.A(Colors.Black, 0.35) }),
            Padding = new Thickness(18, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 11, Children = { _spin, _mark, _text } },
        };
        ClickThrough.Apply(this);
        Opened += (_, _) => { ClickThrough.AfterOpen(this); Place(); };
        SizeChanged += (_, _) => Place();
        _end.Tick += (_, _) => { _end.Stop(); Close(); };
        Closed += (_, _) => _end.Stop();
    }

    public string Text => _text.Text ?? "";
    public MonitorTurn Turn { get; private set; }

    public void Tell(MonitorNews news, Screen? screen)
    {
        Turn = news.Turn;
        _text.Text = news.Text;
        _spin.IsVisible = news.Turn == MonitorTurn.Working;
        _mark.IsVisible = news.Turn != MonitorTurn.Working;
        (_mark.Text, _mark.Foreground) = news.Turn == MonitorTurn.Done ? ("✓", FlickTheme.Solid(FlickTheme.Lime)) : ("!", FlickTheme.Solid(Color.FromRgb(0xFF, 0xB0, 0x40)));
        _screen = screen ?? _screen;
        _end.Stop();
        // Even if the monitor never answers, it doesn't stand there for ever.
        _end.Interval = TimeSpan.FromSeconds(news.Turn switch { MonitorTurn.Working => 9, MonitorTurn.Done => 1.3, _ => 3.5 });
        _end.Start();
        Place();
        if (!IsVisible) Show();
    }

    void Place()
    {
        if (_screen is not { } s) return;
        var scale = s.Scaling > 0 ? s.Scaling : 1;
        var (w, h) = (ClientSize.Width * scale, ClientSize.Height * scale);
        Position = new PixelPoint(s.WorkingArea.X + (int)Math.Round((s.WorkingArea.Width - w) / 2), s.WorkingArea.Bottom - (int)Math.Round(h + 54 * scale));
    }
}
