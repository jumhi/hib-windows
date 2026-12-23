// H.I.B Roam overlays (docs/SPACE.md §9.5–§9.6), in the Flick look (ink #090C21, cyan #5CD4FF, lime #5CDB73):
//  - RoamEdgeWindow: near a shared edge, a thin cyan glow runs along it with a small pill "PC-INTERN →".
//  - RoamGhostWindow: a file dragged in from the other computer, as a small card under the cursor.
//  - RoamNoticeWindow: "PC-INTERN is on this side now · Undo" when a moved computer was learned.
//  - RoamDropCatcherWindow: an invisible drop target under the cursor at the edge; it tells whether a file drag
//    is on, and the local drag stays parked on it while the files go across.
//  - RoamPillWindow (SPACE.md §12): game mode, the gate, "Locked to …" and the admin-app warning.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using HIB.Core.Roam;
using HIB.Services;
using HIB.Views.Flick;

namespace HIB.Views.Roam;

/// <summary>§9.6 edge glow: click-through, above everything, along the shared edge of one monitor.</summary>
public sealed class RoamEdgeWindow : OverlayWindow
{
    /// <summary>The click-through strip is this deep (DIPs) beside a left/right edge (room for the pill), and above/below.</summary>
    public const double SideDepth = 300;
    public const double TopDepth = 96;
    const double Glow = 44;
    const double PillHeight = 32;

    readonly Border _wash;
    readonly Border _line;
    readonly Border _hot;
    readonly Border _pill;
    readonly TextBlock _text;
    double _along;
    double _length;
    double _segStart, _segEnd;

    public RoamEdgeWindow(RoamSide side, string screenId) : base("Roam edge", screenId)
    {
        Side = side;
        var horizontal = RoamSides.IsHorizontal(side);
        // Gradients run from the edge inward.
        var (from, to) = side switch
        {
            RoamSide.Left => (new RelativePoint(0, 0.5, RelativeUnit.Relative), new RelativePoint(1, 0.5, RelativeUnit.Relative)),
            RoamSide.Right => (new RelativePoint(1, 0.5, RelativeUnit.Relative), new RelativePoint(0, 0.5, RelativeUnit.Relative)),
            RoamSide.Above => (FlickTheme.Top, FlickTheme.Bottom),
            _ => (FlickTheme.Bottom, FlickTheme.Top),
        };
        _wash = new Border
        {
            Background = FlickTheme.Linear(from, to, (FlickTheme.Cyan, 0.5, 0), (FlickTheme.Cyan, 0.16, 0.4), (FlickTheme.Cyan, 0, 1)),
        };
        var alongStart = horizontal ? FlickTheme.Top : new RelativePoint(0, 0.5, RelativeUnit.Relative);
        var alongEnd = horizontal ? FlickTheme.Bottom : new RelativePoint(1, 0.5, RelativeUnit.Relative);
        _line = new Border
        {
            Background = FlickTheme.Linear(alongStart, alongEnd, (FlickTheme.Cyan, 0.45, 0), (FlickTheme.Cyan, 1, 0.5), (FlickTheme.Cyan, 0.45, 1)),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, Spread = 1, Color = FlickTheme.A(FlickTheme.Cyan, 0.95) }),
        };
        // A brighter spot where the cursor meets the edge.
        _hot = new Border
        {
            Background = new RadialGradientBrush
            {
                Center = new RelativePoint(side == RoamSide.Left ? 0 : side == RoamSide.Right ? 1 : 0.5, side == RoamSide.Above ? 0 : side == RoamSide.Below ? 1 : 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(side == RoamSide.Left ? 0 : side == RoamSide.Right ? 1 : 0.5, side == RoamSide.Above ? 0 : side == RoamSide.Below ? 1 : 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(horizontal ? 1 : 0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(horizontal ? 0.5 : 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(FlickTheme.A(FlickTheme.Cyan, 0.7), 0),
                    new GradientStop(FlickTheme.A(FlickTheme.Cyan, 0.24), 0.5),
                    new GradientStop(FlickTheme.A(FlickTheme.Cyan, 0), 1),
                },
            },
        };
        _text = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var mouse = new HIB.Views.Controls.Icon
        {
            Data = HIB.ViewModels.Icons.Mouse,
            Size = 14,
            StrokeThickness = 2.2,
            Foreground = FlickTheme.Solid(FlickTheme.Cyan),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _pill = new Border
        {
            Height = PillHeight,
            CornerRadius = new CornerRadius(PillHeight / 2),
            Background = FlickTheme.Solid(FlickTheme.Ink, 0.9),
            BorderBrush = FlickTheme.Solid(FlickTheme.Cyan, 0.65),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 24, Color = FlickTheme.A(FlickTheme.Cyan, 0.45) },
                new[] { new BoxShadow { OffsetY = 3, Blur = 12, Color = FlickTheme.A(Colors.Black, 0.35) } }),
            Padding = new Thickness(14, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { mouse, _text } },
        };
        Root.Children.Add(_wash);
        Root.Children.Add(_hot);
        Root.Children.Add(_line);
        Root.Children.Add(_pill);
        Arrange(side);
    }

    public RoamSide Side { get; }
    public string PillText => _text.Text ?? "";
    /// <summary>Where the pill sits along the edge, DIPs from the monitor's top (left/right) or left (top/bottom).</summary>
    public double Along => _along;

    void Arrange(RoamSide side)
    {
        var horizontal = RoamSides.IsHorizontal(side);
        var hAlign = side == RoamSide.Left ? HorizontalAlignment.Left : side == RoamSide.Right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        var vAlign = side == RoamSide.Above ? VerticalAlignment.Top : side == RoamSide.Below ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        foreach (var b in new[] { _wash, _line, _hot })
        {
            b.HorizontalAlignment = hAlign;
            b.VerticalAlignment = vAlign;
        }
        if (horizontal)
        {
            _wash.Width = Glow;
            _line.Width = 4;
            _hot.Width = Glow * 2.4;
            _pill.HorizontalAlignment = hAlign;
            _pill.VerticalAlignment = VerticalAlignment.Top;
        }
        else
        {
            _wash.Height = Glow;
            _line.Height = 4;
            _hot.Height = Glow * 2.4;
            _pill.VerticalAlignment = vAlign;
            _pill.HorizontalAlignment = HorizontalAlignment.Left;
        }
    }

    /// <summary>
    /// Shows <paramref name="pillText"/> beside the edge at <paramref name="along"/> DIPs. With a room (SPACE.md §10.3) the glow covers
    /// only the portal, <paramref name="segStart"/>…<paramref name="segEnd"/> DIPs along the edge (both 0: the whole edge).
    /// </summary>
    public void Update(string pillText, double along, double segStart = 0, double segEnd = 0)
    {
        _text.Text = pillText;
        _along = along;
        _segStart = segStart;
        _segEnd = segEnd;
        Layout();
    }

    /// <summary>The lit part of the edge (DIPs along it).</summary>
    public (double Start, double End) Segment => _segEnd > _segStart ? (_segStart, _segEnd) : (0, _length > 0 ? _length : 800);

    void Layout()
    {
        var len = _length > 0 ? _length : 800;
        var (s0, s1) = _segEnd > _segStart ? (Math.Clamp(_segStart, 0, len), Math.Clamp(_segEnd, 0, len)) : (0, len);
        var tail = Math.Max(0, len - s1);
        var seg = RoamSides.IsHorizontal(Side) ? new Thickness(0, s0, 0, tail) : new Thickness(s0, 0, tail, 0);
        _wash.Margin = seg;
        _line.Margin = seg;
        var lo = Math.Max(PillHeight, s0 + PillHeight / 2);
        var hi = Math.Min(len - PillHeight, s1 - PillHeight / 2);
        var pos = hi >= lo ? Math.Clamp(_along, lo, hi) : (s0 + s1) / 2;
        const double hotLength = 260;
        switch (Side)
        {
            case RoamSide.Left:
                _pill.Margin = new Thickness(16, pos - PillHeight / 2, 0, 0);
                _hot.Height = hotLength;
                _hot.VerticalAlignment = VerticalAlignment.Top;
                _hot.Margin = new Thickness(0, pos - hotLength / 2, 0, 0);
                break;
            case RoamSide.Right:
                _pill.Margin = new Thickness(0, pos - PillHeight / 2, 16, 0);
                _hot.Height = hotLength;
                _hot.VerticalAlignment = VerticalAlignment.Top;
                _hot.Margin = new Thickness(0, pos - hotLength / 2, 0, 0);
                break;
            case RoamSide.Above:
                _pill.Margin = new Thickness(Math.Max(8, pos - 90), 16, 0, 0);
                _hot.Width = hotLength;
                _hot.HorizontalAlignment = HorizontalAlignment.Left;
                _hot.Margin = new Thickness(pos - hotLength / 2, 0, 0, 0);
                break;
            default:
                _pill.Margin = new Thickness(Math.Max(8, pos - 90), 0, 0, 16);
                _hot.Width = hotLength;
                _hot.HorizontalAlignment = HorizontalAlignment.Left;
                _hot.Margin = new Thickness(pos - hotLength / 2, 0, 0, 0);
                break;
        }
    }

    protected override PixelRect AreaOn(Screen screen)
    {
        var b = screen.Bounds;
        var scale = screen.Scaling > 0 ? screen.Scaling : 1;
        var side = (int)Math.Round(SideDepth * scale);
        var top = (int)Math.Round(TopDepth * scale);
        return Side switch
        {
            RoamSide.Left => new PixelRect(b.X, b.Y, Math.Min(side, b.Width), b.Height),
            RoamSide.Right => new PixelRect(b.Right - Math.Min(side, b.Width), b.Y, Math.Min(side, b.Width), b.Height),
            RoamSide.Above => new PixelRect(b.X, b.Y, b.Width, Math.Min(top, b.Height)),
            _ => new PixelRect(b.X, b.Bottom - Math.Min(top, b.Height), b.Width, Math.Min(top, b.Height)),
        };
    }

    protected override void OnPlaced(Screen screen, double scaling)
    {
        _length = RoamSides.IsHorizontal(Side) ? screen.Bounds.Height / scaling : screen.Bounds.Width / scaling;
        Layout();
    }

    protected override void Animate(double time, double dt)
    {
        var breath = 0.5 - 0.5 * Math.Cos(time * Math.PI / 1.1);
        _line.Opacity = 0.82 + 0.18 * breath;
        _hot.Opacity = 0.75 + 0.25 * breath;
    }
}

/// <summary>
/// A click-through card under the cursor while a file drag from the other computer is over this one (SPACE.md §9.5.1):
/// the file's own icon (this PC's icon for that type, or the picture of the one image), its name and size; several files
/// show as a stack with the count.
/// </summary>
public sealed class RoamGhostWindow : Window
{
    public const double CardWidth = 248;
    public const double CardHeight = 62;
    const double IconSize = 40;

    readonly TextBlock _name;
    readonly TextBlock _sub;
    readonly Border _iconHost;
    readonly Border _count;
    readonly TextBlock _countText;
    readonly Border _back1;
    readonly Border _back2;
    string? _shownKey;

    public RoamGhostWindow()
    {
        Width = CardWidth + 24;
        Height = CardHeight + 24;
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
        Title = "Roam drag";
        Icon = ImageUtil.WindowIcon();
        _name = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        _sub = new TextBlock { FontSize = 11.5, Foreground = FlickTheme.Solid(FlickTheme.Lime, 0.9), Text = "Drop to save it here", TextTrimming = TextTrimming.CharacterEllipsis };
        _iconHost = new Border { Width = IconSize, Height = IconSize, ClipToBounds = true, CornerRadius = new CornerRadius(8) };
        _countText = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = FlickTheme.Solid(Color.Parse("#06101F")), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _count = new Border
        {
            MinWidth = 18,
            Height = 18,
            Padding = new Thickness(5, 0),
            CornerRadius = new CornerRadius(9),
            Background = FlickTheme.Solid(FlickTheme.Cyan),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -5, -7, 0),
            IsVisible = false,
            Child = _countText,
        };
        Border Layer(double dx, double dy, double angle, double opacity) => new()
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(16),
            Background = FlickTheme.CardFill(),
            BorderBrush = FlickTheme.CardStroke(false),
            BorderThickness = new Thickness(1),
            Opacity = opacity,
            RenderTransform = new TransformGroup { Children = { new RotateTransform(angle), new TranslateTransform(dx, dy) } },
            IsVisible = false,
        };
        _back2 = Layer(7, -7, 2.4, 0.55);
        _back1 = Layer(3.5, -3.5, 1.2, 0.8);
        var front = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(16),
            Background = FlickTheme.CardFill(),
            BorderBrush = FlickTheme.CardStroke(false),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 18, Color = FlickTheme.A(FlickTheme.Cyan, 0.35) },
                new[] { new BoxShadow { OffsetY = 4, Blur = 14, Color = FlickTheme.A(Colors.Black, 0.45) } }),
            Padding = new Thickness(10, 8),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Children =
                {
                    new Panel { Width = IconSize, Height = IconSize, VerticalAlignment = VerticalAlignment.Center, Children = { _iconHost, _count } },
                    new StackPanel
                    {
                        Margin = new Thickness(11, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Spacing = 2,
                        Children = { _name, _sub },
                        [Grid.ColumnProperty] = 1,
                    },
                },
            },
        };
        Content = new Panel
        {
            Margin = new Thickness(12),
            Width = CardWidth,
            Height = CardHeight,
            Opacity = 0.95,
            IsHitTestVisible = false,
            Children = { _back2, _back1, front },
        };
        ClickThrough.Apply(this);
        Opened += (_, _) => ClickThrough.AfterOpen(this);
    }

    public string NameText => _name.Text ?? "";
    public string SubText => _sub.Text ?? "";
    /// <summary>The kind whose icon shows ("pdf"), "image" for a picture, "" for none.</summary>
    public string IconKind { get; private set; } = "";
    public bool IsStack => _back1.IsVisible;

    public void Update(RoamGhost ghost)
    {
        var many = ghost.Count > 1;
        _name.Text = string.IsNullOrEmpty(ghost.Name) ? (many ? $"{ghost.Count} files" : "File") : ghost.Name;
        var size = ghost.Size > 0 ? AppController.FormatSize(ghost.Size) + " · " : "";
        _sub.Text = size + "Drop to save it here";
        _back1.IsVisible = _back2.IsVisible = many;
        _back2.IsVisible = ghost.Count > 2;
        _count.IsVisible = many;
        _countText.Text = ghost.Count.ToString();
        var kind = KindOf(ghost);
        var key = ghost.Thumb is { Length: > 0 } ? "thumb:" + ghost.Id : "kind:" + kind;
        if (key == _shownKey) return;
        _shownKey = key;
        if (ghost.Thumb is { Length: > 0 } && ImageUtil.FromBytes(ghost.Thumb) is { } pic)
        {
            IconKind = "image";
            _iconHost.Child = new Image { Source = pic, Stretch = Stretch.UniformToFill, Width = IconSize, Height = IconSize };
        }
        else
        {
            IconKind = kind;
            _iconHost.Child = FileIcons.View(kind, IconSize);
        }
    }

    /// <summary>The kind to show: the controller's (§9.5.1), else the name's extension (an older controller).</summary>
    public static string KindOf(RoamGhost ghost)
    {
        if (ghost.Kinds.Count > 0) return ghost.Kinds[0]; // a stack shows its first file's icon on top
        var ext = System.IO.Path.GetExtension(ghost.Name);
        return ghost.Count == 1 && ext.Length > 1 ? ext[1..].ToLowerInvariant() : "";
    }

    /// <summary>Puts the card just below-right of the cursor at pixel (<paramref name="px"/>, <paramref name="py"/>).</summary>
    public void MoveTo(double px, double py, double scaling)
    {
        Position = new PixelPoint((int)Math.Round(px + 6 * scaling), (int)Math.Round(py + 10 * scaling));
    }
}

/// <summary>"PC-INTERN is on this side now · Undo" for 5 s at the edge Roam just learned (clickable, never activates).</summary>
public sealed class RoamNoticeWindow : Window
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);
    readonly DispatcherTimer _timer;

    public RoamNoticeWindow(string text, Action undo)
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        TransparencyBackgroundFallback = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "Roam";
        Icon = ImageUtil.WindowIcon();
        Text = text;
        Content = Pill(text, () =>
        {
            undo();
            Close();
        });
        FlickCardWindow.ApplyNoActivate(this);
        _timer = new DispatcherTimer { Interval = Lifetime };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Close();
        };
        Opened += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public string Text { get; }

    public static string TextFor(RoamLearnedNotice n) => $"{n.Name} is on this side now";

    /// <summary>The notice pill: a lime-edged ink capsule with the text and an "Undo" button.</summary>
    public static Border Pill(string text, Action onUndo)
    {
        var undoButton = new Button
        {
            Content = "Undo",
            Padding = new Thickness(10, 3),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = FlickTheme.Solid(FlickTheme.Cyan),
            Background = FlickTheme.Solid(FlickTheme.Cyan, 0.14),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(999),
            VerticalAlignment = VerticalAlignment.Center,
        };
        undoButton.Click += (_, _) => onUndo();
        return new Border
        {
            Margin = new Thickness(16),
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = FlickTheme.Solid(FlickTheme.Ink, 0.92),
            BorderBrush = FlickTheme.Solid(FlickTheme.Lime, 0.6),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 24, Color = FlickTheme.A(FlickTheme.Lime, 0.35) }),
            Padding = new Thickness(14, 0, 5, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new HIB.Views.Controls.Icon { Data = HIB.ViewModels.Icons.Mouse, Size = 14, StrokeThickness = 2.2, Foreground = FlickTheme.Solid(FlickTheme.Lime), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    undoButton,
                },
            },
        };
    }
}

/// <summary>
/// §9.5 drop catcher: an all-but-invisible drop target (alpha 1/255, so it still takes drops) under the cursor at the
/// edge. A file drag over it reports its paths; the drop itself is ignored (the files go across instead).
/// </summary>
public sealed class RoamDropCatcherWindow : Window
{
    public const double Size = 56;

    public RoamDropCatcherWindow(Action<IReadOnlyList<string>> files)
    {
        Width = Size;
        Height = Size;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = new SolidColorBrush(Color.FromArgb(1, 0x09, 0x0C, 0x21));
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        TransparencyBackgroundFallback = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "Roam drop";
        Icon = ImageUtil.WindowIcon();
        DragDrop.SetAllowDrop(this, true);
        var surface = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0x09, 0x0C, 0x21)) };
        DragDrop.SetAllowDrop(surface, true);
        Content = surface;
        void Over(object? sender, DragEventArgs e)
        {
            var paths = FileDrag.LocalPaths(e);
            e.DragEffects = paths.Count > 0 && !FileDrag.IsDraggingOut ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            if (paths.Count > 0 && !FileDrag.IsDraggingOut) files(paths);
        }
        AddHandler(DragDrop.DragEnterEvent, Over);
        AddHandler(DragDrop.DragOverEvent, Over);
        AddHandler(DragDrop.DropEvent, (_, e) => e.Handled = true); // the files already went across
        FlickCardWindow.ApplyNoActivate(this);
    }

    /// <summary>Under the cursor at the edge described by <paramref name="hint"/> (pixels).</summary>
    public void Place(RoamEdgeHint hint, double scaling)
    {
        var px = (int)Math.Round(Size * scaling);
        var s = hint.Screen;
        var along = (int)Math.Round(hint.Along);
        Position = hint.Side switch
        {
            RoamSide.Left => new PixelPoint((int)s.X, along - px / 2),
            RoamSide.Right => new PixelPoint((int)(s.Right - px), along - px / 2),
            RoamSide.Above => new PixelPoint(along - px / 2, (int)s.Y),
            _ => new PixelPoint(along - px / 2, (int)(s.Bottom - px)),
        };
    }
}

/// <summary>
/// SPACE.md §12 pills: a short click-through capsule that never activates — "Game running — push again here to leave" at the
/// gate, "Game mode · the mouse stays on …", "Locked to …", and "The app in front runs as administrator — …". Beside the edge
/// it is about (gate, game mode), else at the bottom of the screen above the taskbar. It fades by itself.
/// </summary>
public sealed class RoamPillWindow : Window
{
    readonly DispatcherTimer _timer;

    public RoamPillWindow(RoamPill pill)
    {
        Pill = pill;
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
        Title = "Roam";
        Icon = ImageUtil.WindowIcon();
        Content = Capsule(pill);
        ClickThrough.Apply(this);
        Opened += (_, _) => ClickThrough.AfterOpen(this);
        _timer = new DispatcherTimer { Interval = LifetimeOf(pill.Kind) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Close();
        };
        Opened += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public RoamPill Pill { get; }
    public string Text => Pill.Text;

    /// <summary>The capsule's size (DIPs, with its margin) before the window is laid out.</summary>
    public Size MeasuredSize()
    {
        if (Content is not Control c) return default;
        c.Measure(Size.Infinity);
        return c.DesiredSize;
    }

    public static TimeSpan LifetimeOf(RoamPillKind kind) => kind switch
    {
        RoamPillKind.Gate => TimeSpan.FromSeconds(1.6),
        RoamPillKind.GameMode => TimeSpan.FromSeconds(5),
        RoamPillKind.AdminApp => TimeSpan.FromSeconds(6),
        _ => TimeSpan.FromSeconds(2.5),
    };

    /// <summary>The pill itself: an ink capsule with an icon, edged in the colour of what it says.</summary>
    public static Border Capsule(RoamPill pill)
    {
        var (accent, icon) = pill.Kind switch
        {
            RoamPillKind.AdminApp => (Color.FromRgb(0xFF, 0xC1, 0x4D), HIB.ViewModels.Icons.ShieldCheck),
            RoamPillKind.Locked => (FlickTheme.Lime, HIB.ViewModels.Icons.Lock),
            RoamPillKind.Unlocked => (FlickTheme.Cyan, HIB.ViewModels.Icons.ArrowRightLeft),
            RoamPillKind.Gate => (FlickTheme.Cyan, HIB.ViewModels.Icons.ChevronUp),
            _ => (FlickTheme.Lime, HIB.ViewModels.Icons.Mouse),
        };
        return new Border
        {
            Margin = new Thickness(16),
            MinHeight = 38,
            MaxWidth = 560,
            CornerRadius = new CornerRadius(19),
            Background = FlickTheme.Solid(FlickTheme.Ink, 0.92),
            BorderBrush = FlickTheme.Solid(accent, 0.65),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 24, Color = FlickTheme.A(accent, 0.38) },
                new[] { new BoxShadow { OffsetY = 3, Blur = 12, Color = FlickTheme.A(Colors.Black, 0.35) } }),
            Padding = new Thickness(14, 8, 16, 8),
            IsHitTestVisible = false,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children =
                {
                    new HIB.Views.Controls.Icon { Data = icon, Size = 14, StrokeThickness = 2.2, Foreground = FlickTheme.Solid(accent), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = pill.Text,
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 500,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
    }

    /// <summary>
    /// Where the pill goes (pixels) for a window of <paramref name="width"/>×<paramref name="height"/> pixels: beside a left/right edge
    /// at the hint (the gate's middle for the gate pill), else centred at the bottom of that screen, 64 points up.
    /// </summary>
    public static PixelPoint PlaceFor(RoamPill pill, RoamRect screen, double scaling, double width, double height)
    {
        var at = pill.At;
        double x, y;
        if (at is not null && RoamSides.IsHorizontal(at.Side))
        {
            var along = at.HasSegment ? (at.SegStart + at.SegEnd) / 2 : at.Along;
            x = at.Side == RoamSide.Left ? screen.X + 8 * scaling : screen.Right - width - 8 * scaling;
            y = Math.Clamp(along - height / 2, screen.Y, Math.Max(screen.Y, screen.Bottom - height));
        }
        else if (at is not null && at.Side == RoamSide.Above)
        {
            x = Math.Clamp((at.HasSegment ? (at.SegStart + at.SegEnd) / 2 : at.Along) - width / 2, screen.X, Math.Max(screen.X, screen.Right - width));
            y = screen.Y + 8 * scaling;
        }
        else
        {
            x = screen.X + (screen.W - width) / 2;
            y = screen.Bottom - height - 64 * scaling;
        }
        return new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
    }
}
