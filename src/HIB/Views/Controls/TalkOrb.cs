// H.I.B: the place where talking with the assistant begins: a drop of light. It rests until it is pressed; then it follows the voice.
using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using HIB.Features.PhoneAgent;
using HIB.Views.Desk;

namespace HIB.Views.Controls;

public sealed class TalkOrb : Button
{
    public static readonly StyledProperty<TalkPhase> PhaseProperty = AvaloniaProperty.Register<TalkOrb, TalkPhase>(nameof(Phase));
    public static readonly StyledProperty<double> LevelProperty = AvaloniaProperty.Register<TalkOrb, double>(nameof(Level));
    public static readonly StyledProperty<bool> IsMutedProperty = AvaloniaProperty.Register<TalkOrb, bool>(nameof(IsMuted));
    public TalkPhase Phase { get => GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public double Level { get => GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool IsMuted { get => GetValue(IsMutedProperty); set => SetValue(IsMutedProperty, value); }
    protected override Type StyleKeyOverride => typeof(TalkOrb);

    static readonly bool Calm = DeskView.SystemWantsCalm();
    static readonly IBrush Halo = Radial(("#884287FF", 0), ("#3A5CD4FF", 0.55), ("#005CD4FF", 1)), Shine = Radial(("#B0FFFFFF", 0), ("#00FFFFFF", 1)), Low = Radial(("#7A5CE0FF", 0), ("#005CE0FF", 1));
    static readonly IBrush Body = Ball("#7CC4FF", "#3C7DFF", "#1B47C8", "#122A86"), Muted = Ball("#A7AFCC", "#6C76A3", "#3E4775", "#262D55");
    static readonly Geometry Mic = Geometry.Parse(ViewModels.Icons.Mic), Off = Geometry.Parse(ViewModels.Icons.MicOff);
    double _level, _speed, _time, _on, _press, _over;
    TimeSpan? _last;
    bool _asked;

    static RadialGradientBrush Radial(params (string Color, double At)[] stops)
    {
        var b = new RadialGradientBrush();
        foreach (var (c, at) in stops) b.GradientStops.Add(new(Color.Parse(c), at));
        return b;
    }
    static RadialGradientBrush Ball(params string[] colors)
    {
        var b = new RadialGradientBrush { Center = new(0.42, 0.34, RelativeUnit.Relative), GradientOrigin = new(0.36, 0.26, RelativeUnit.Relative), RadiusX = new(0.78, RelativeUnit.Relative), RadiusY = new(0.78, RelativeUnit.Relative) };
        for (var i = 0; i < colors.Length; i++) b.GradientStops.Add(new(Color.Parse(colors[i]), i / (colors.Length - 1.0)));
        return b;
    }

    public TalkOrb() => ClipToBounds = false; // its light goes beyond it
    static TalkOrb() => AffectsRender<TalkOrb>(PhaseProperty, LevelProperty, IsMutedProperty);
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == PhaseProperty || e.Property == LevelProperty || e.Property == IsMutedProperty || e.Property == IsPressedProperty || e.Property == IsPointerOverProperty) Next();
    }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _asked = false; _last = null; Next(); }

    bool On => Phase != TalkPhase.Off;
    /// <summary>It moves only while there is something to show, and never where nobody sees it.</summary>
    void Next()
    {
        if (_asked || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } top) return;
        _asked = true;
        top.RequestAnimationFrame(t =>
        {
            _asked = false;
            var dt = Math.Clamp((t - (_last ?? t)).TotalSeconds, 0, 0.05);
            _last = t;
            if (Step(dt)) Next(); else _last = null;
            InvalidateVisual();
        });
    }

    bool Step(double dt)
    {
        _time += dt;
        double Near(ref double v, double to, double speed) { v += (to - v) * (1 - Math.Exp(-dt * speed)); if (Math.Abs(v - to) < 0.002) v = to; return Math.Abs(v - to); }
        var want = Phase is TalkPhase.Listening or TalkPhase.Hearing && !IsMuted ? Level : Phase == TalkPhase.Speaking ? 0.35 + 0.25 * Math.Sin(_time * 7.3) * Math.Sin(_time * 3.1) : 0;
        // A spring: loud sounds push it, and it swings back.
        _speed += ((want - _level) * 190 - _speed * 17) * dt;
        _level = Math.Clamp(_level + _speed * dt, -0.1, 1.2);
        var rest = Near(ref _on, On ? 1 : 0, 9) + Near(ref _press, IsPressed ? 1 : 0, 26) + Near(ref _over, IsPointerOver ? 1 : 0, 14);
        return On && !Calm || rest > 0 || Math.Abs(_level) > 0.004 || Math.Abs(_speed) > 0.01;
    }

    /// <summary>For pictures: as it is after a while.</summary>
    internal void Settle(double seconds) { for (var t = 0.0; t < seconds; t += 1 / 60.0) Step(1 / 60.0); InvalidateVisual(); }

    public override void Render(DrawingContext c)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var mid = new Point(Bounds.Width / 2, Bounds.Height / 2);
        c.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        double calm = Calm ? 0 : 1, r = size * 0.36 * (1 + 0.03 * _over - 0.07 * _press + 0.09 * Math.Max(0, _level) * _on);
        using (c.PushOpacity(0.55 + 0.2 * _over + 0.45 * _on * (0.75 + 0.5 * Math.Clamp(_level, 0, 1)))) c.DrawEllipse(Halo, null, mid, r * (1.38 + 0.2 * _on * Math.Max(0, _level)), r * (1.38 + 0.2 * _on * Math.Max(0, _level)));
        // Its edge: round while it rests, and it flows while it listens or thinks.
        var thinks = Phase is TalkPhase.Understanding or TalkPhase.Working ? 1.0 : 0;
        var wave = _on * calm * (0.012 + 0.075 * Math.Clamp(_level, 0, 1) + 0.022 * thinks);
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            const int n = 72;
            for (var i = 0; i <= n; i++)
            {
                var a = i % n * Math.Tau / n;
                var d = r * (1 + wave * (Math.Sin(a * 3 + _time * 2.1) + 0.7 * Math.Sin(a * 2 - _time * 3.3) + 0.45 * Math.Sin(a * 5 + _time * 4.7)));
                var p = new Point(mid.X + Math.Cos(a) * d, mid.Y + Math.Sin(a) * d);
                if (i == 0) x.BeginFigure(p, true); else x.LineTo(p);
            }
            x.EndFigure(true);
        }
        var muted = On && IsMuted;
        c.DrawGeometry(muted ? Muted : Body, new Pen(new SolidColorBrush(Color.FromArgb(70, 190, 226, 255)), 1), g);
        using (c.PushGeometryClip(g))
        {
            // Light that wanders inside it, and where the light falls on it.
            var turn = _time * (0.9 + 1.6 * thinks) * calm;
            if (!muted) c.DrawEllipse(Low, null, new Point(mid.X + Math.Cos(turn + 1.2) * r * 0.42, mid.Y + r * 0.55 + Math.Sin(turn) * r * 0.12), r * 0.8, r * 0.55);
            c.DrawEllipse(Shine, null, new Point(mid.X - r * 0.32, mid.Y - r * 0.5), r * 0.5, r * 0.32);
        }
        // The glyph goes while it listens: the light itself answers then.
        var glyph = muted ? 1 : 1 - _on;
        if (glyph > 0.02)
            using (c.PushOpacity(glyph))
            {
                var k = r * 0.9 / 24;
                using (c.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(mid.X - 12 * k, mid.Y - 12 * k)))
                    c.DrawGeometry(null, new Pen(Brushes.White, 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), muted ? Off : Mic);
            }
        if (IsKeyboardFocusWithin && Classes.Contains(":focus-visible")) c.DrawEllipse(null, new Pen(Brushes.White, 2), mid, r + 5, r + 5);
    }
}
