// H.I.B (docs/SPACE.md §34.6): a line to pull along: how far the song is, or how loud. It answers the hand at once and sends when let go
// (the volume: while it moves).
using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using HIB.ViewModels;

namespace HIB.Views.Desk;

public sealed class MusicLine : Control
{
    static readonly IBrush Back = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), Front = new SolidColorBrush(Color.Parse("#5CD4FF")), Words = new SolidColorBrush(Color.Parse("#B8C0DC"));
    public bool IsVolume { get; set; }
    double? _hand;
    bool _over;
    MusicViewModel? Music => DataContext as MusicViewModel;

    public MusicLine()
    {
        Focusable = true;
        PointerEntered += (_, _) => { _over = true; InvalidateVisual(); };
        PointerExited += (_, _) => { _over = false; InvalidateVisual(); };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Music is { } m) m.Changed += () => { InvalidateVisual(); };
    }

    bool Can => IsVolume || Music?.CanSeek == true;
    double Part => _hand ?? (Music is not { } m ? 0 : IsVolume ? m.Volume / 100 : m.Place().Part);
    const double Knob = 6, Text = 38;
    (double From, double To) Track => IsVolume ? (Knob, Bounds.Width - Knob) : (Text, Bounds.Width - Text);

    public override void Render(DrawingContext c)
    {
        c.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (Music is not { } m) return;
        var (from, to) = Track;
        double y = Bounds.Height / 2, h = _hand is not null || _over && Can ? 5 : 3.5, x = from + (to - from) * Part;
        if (!IsVolume)
        {
            var (_, at, length) = m.Place();
            if (_hand is { } hand && m.Seat is { } s) at = Core.Music.MusicRules.Clock((long)(s.Player.Long * hand));
            Write(at, 0, false);
            Write(length, Bounds.Width, true);
            if (!m.HasLength) { c.DrawRectangle(Back, null, new RoundedRect(new Rect(from, y - h / 2, to - from, h), h / 2)); return; }
        }
        c.DrawRectangle(Back, null, new RoundedRect(new Rect(from, y - h / 2, Math.Max(0, to - from), h), h / 2));
        if (x > from + 0.5) c.DrawRectangle(Front, null, new RoundedRect(new Rect(from, y - h / 2, x - from, h), h / 2));
        if (Can && (IsVolume || _over || _hand is not null || IsKeyboardFocusWithin)) c.DrawEllipse(Brushes.White, null, new Point(x, y), _hand is null ? 5 : 6.5, _hand is null ? 5 : 6.5);

        void Write(string t, double edge, bool right)
        {
            if (t.Length == 0) return;
            var f = new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(TextElementFont, weight: FontWeight.Medium), 11, Words);
            c.DrawText(f, new Point(right ? edge - f.Width : edge, y - f.Height / 2));
        }
    }
    FontFamily TextElementFont => Avalonia.Controls.Documents.TextElement.GetFontFamily(this);

    void Follow(PointerEventArgs e)
    {
        var (from, to) = Track;
        _hand = Math.Clamp((e.GetPosition(this).X - from) / Math.Max(1, to - from), 0, 1);
        if (IsVolume && Music is { } m) m.Volume = Math.Round(_hand.Value * 100);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true; // also where it can't be pulled: the bubble shouldn't come along by accident
        if (!Can) return;
        e.Pointer.Capture(this);
        Follow(e);
    }
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (_hand is not null) Follow(e); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); LetGo(); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); LetGo(); }
    void LetGo()
    {
        if (_hand is not { } part) return;
        _hand = null;
        if (!IsVolume) Music?.Seek(part);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Can || Music is not { } m || e.Key is not (Key.Left or Key.Right)) return;
        By(e.Key == Key.Right ? 1 : -1);
        e.Handled = true;
    }
    void By(int way)
    {
        if (Music is not { } m || !Can) return;
        // Five of a hundred, or ten seconds.
        if (IsVolume) m.Volume = Math.Clamp(m.Volume + 5 * way, 0, 100); else m.Seek(m.Place().Part + way * 10_000.0 / m.Seat!.Player.Long);
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(MusicLine line) : ControlAutomationPeer(line), IRangeValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetNameCore() => line.IsVolume ? "Volume" : "Place in the song";
        public bool IsReadOnly => !line.Can;
        public double Minimum => 0;
        public double Maximum => 100;
        public double Value => line.Part * 100;
        public double LargeChange => 10;
        public double SmallChange => 5;
        public void SetValue(double value) { if (line.Music is not { } m || !line.Can) return; if (line.IsVolume) m.Volume = value; else m.Seek(value / 100); }
    }
}
