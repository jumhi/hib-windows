// H.I.B (docs/SPACE.md §25.2): "where is that?", "how do I…" on this PC's screen. The assistant's light flies over and draws a box, a circle,
// a line or an arrow around the real thing, or a card is written, with why. Clicks go through all of it, the assistant's own pictures of the
// screen don't have it, and it goes by itself. Marked "waits", it stays until the person pressed there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Threading;
using HIB.Core.Assistant;
using HIB.Views;

namespace HIB.Services;

public sealed partial class ScreenInk : IAssistantInk, IDisposable
{
    readonly AppController _app;
    readonly AssistantVisit _visit;
    readonly object _gate = new();
    readonly InkBoard _board = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    bool _down;

    public ScreenInk(AppController app, AssistantVisit visit) { (_app, _visit) = (app, visit); }

    public double Now => _clock.Elapsed.TotalSeconds;
    public InkWindow? Window { get; private set; }
    public InkMark[] Marks { get { lock (_gate) return _board.Marks.ToArray(); } }
    /// <summary>Where the pointer is (desktop pixels) and whether its button is down. Tests give their own.</summary>
    public Func<(int X, int Y, bool Down)?> Pointer { get; set; } = RealPointer;

    public Task<int> ShowAsync(InkAsk ask) => Dispatcher.UIThread.InvokeAsync(() => Show(ask)).GetTask();

    int Show(InkAsk ask)
    {
        var d = ask.Display;
        var screen = _app.Screens.All.FirstOrDefault(s => s.Bounds.X == d.X && s.Bounds.Y == d.Y) ?? _app.Screens.Primary;
        if (screen is null) return 0;
        var k = screen.Scaling > 0 ? screen.Scaling : 1;
        InkPoint P((int X, int Y) p) => new((p.X - screen.Bounds.X) / k, (p.Y - screen.Bounds.Y) / k);
        InkRect R(PixelBoxed b) => new((b.X - screen.Bounds.X) / k, (b.Y - screen.Bounds.Y) / k, b.W / k, b.H / k);
        double w = screen.Bounds.Width / k, h = screen.Bounds.Height / k;
        if (Window is { } old && (old.IsFadingOut || old.IsClosed || old.On != screen.Bounds)) { Close(); lock (_gate) _board.Clear(); }
        InkMark m;
        lock (_gate)
        {
            if (ask.Kind == InkKind.Change)
            {
                if (_board.Change(ask.Scale, ask.Says, ask.Stays, w, h, Now, x => Lay(x, new InkPoint(x.Frame.X, x.Frame.Y), ask.Place, w, h, true), ask.Tone) is not { } changed) return 0;
                m = changed;
            }
            else
            {
                m = new InkMark(ask.Kind, default, ask.Says, ask.From is { } from ? P(from) : null, ask.Waits && ask.Kind is not (InkKind.Write or InkKind.Board or InkKind.Sketch)) { K = InkRules.Scale(ask.Scale), Tone = ask.Tone, Stays = ask.Stays };
                if (ask.Kind == InkKind.Sketch) { var (frame, lines) = InkRules.Unit(ask.Lines.Select(l => (IReadOnlyList<InkPoint>)l.Select(P).ToList()).ToList()); m = m with { Frame = frame, Lines = lines }; }
                else m = m.Card ? Lay(m, ask.At is { } c ? P(c) : null, ask.Place, w, h, false)
                    : m with { Frame = InkRules.Around(P(ask.At!.Value), ask.Asked is { } a ? R(a) : null, ask.Thing is { } t ? R(t) : null, w, h) };
                m = _board.Add(m, w, h, Now);
                if (ask.Follow is { } follow) _held[m.Id] = new Held(follow);
            }
        }
        if (Window is null)
        {
            _down = true; // a press that is on already isn't one on the mark
            Window = new InkWindow(this, screen);
            Window.ShowOn(screen);
        }
        return m.Id;
    }

    /// <summary>A card's size and place for its letters.</summary>
    InkMark Lay(InkMark old, InkPoint? p, InkPlace? place, double w, double h, bool keep)
    {
        if (old.Kind == InkKind.Board)
        {
            var (bw, bh, _) = new InkSheet(old.Says).Layout();
            var bk = Math.Min(old.K, Math.Min((w - 40) / bw, (h - 150) / bh));
            return old with { K = bk, Full = false, Frame = Put(old, bw * bk, bh * bk, bk, p, place, w, h, keep) };
        }
        var s = InkRules.Sheet(old.K, w, h, (k, width) => InkWindow.Measure(old.Says, k, width));
        return old with { K = s.K, Full = s.Full, Frame = s.Full ? new InkRect(0, 0, w, h) : Put(old, s.W, s.H, s.K, p, place, w, h, keep) };
    }

    InkRect Put(InkMark old, double cw, double ch, double k, InkPoint? p, InkPlace? place, double w, double h, bool keep)
    {
        InkRect f;
        if (place is { } at) f = InkRules.Spot(cw, ch, at, w, h);
        else if (k >= 1.8 && (!keep || old.Frame.W < 400)) f = InkRules.Spot(cw, ch, InkPlace.Middle, w, h);
        else if (keep) f = InkRules.Card(cw, ch, new InkPoint(old.Frame.MidX - cw / 2, old.Frame.MidY - ch / 2), [], w, h); // grown around its own middle
        else f = InkRules.Card(cw, ch, p, _board.Marks.Where(x => !x.Card).Select(x => x.Frame).ToList(), w, h);
        return f;
    }

    public (bool Pressed, bool There) State(int id) { lock (_gate) return (_board.WasPressed(id), _board.Marks.Any(m => m.Id == id && m.Ends > Now)); }

    public void Hide() => Dispatcher.UIThread.Post(() => { lock (_gate) _board.Clear(); Close(); });

    /// <summary>Every frame of the window: the person's click, the light's next line, and the end.</summary>
    internal void Tick()
    {
        if (Window is not { } window) return;
        if (Pointer() is { } p)
        {
            var b = window.On;
            var at = new InkPoint((p.X - b.X) / window.Scale, (p.Y - b.Y) / window.Scale);
            if (p.Down && !_down && _cross?.Has(p.X, p.Y) != true) lock (_gate) _board.Press(at, Now);
            _down = p.Down;
            Hover(window, at, p.X, p.Y);
        }
        StayOn(window);
        bool empty;
        lock (_gate) { _board.Tidy(Now); empty = _board.Marks.Count == 0; }
        if (empty) Close();
    }

    // ---------------- the cross that takes one away ----------------

    InkCross? _cross;
    double _left;
    /// <summary>The cross on the screen now, or null.</summary>
    internal InkCross? Cross => _cross;

    /// <summary>The pointer rests on something it drew: a small cross takes that one away.</summary>
    void Hover(InkWindow window, InkPoint p, int x, int y)
    {
        if (_cross?.Has(x, y) == true) { _left = 0; return; }
        InkMark? m;
        lock (_gate) m = _board.Marks.LastOrDefault(m => Now > m.Begins + 0.4 && !IsAway(m.Id) && m.Frame.Grow(14).Has(p));
        if (m is null)
        {
            if (_cross is null) return;
            if (_left == 0) _left = Now; else if (Now - _left > 0.45) CloseCross(); // a moment to come back to it
            return;
        }
        _left = 0;
        var c = InkRules.Cross(m.Frame, window.On.Width / window.Scale, window.On.Height / window.Scale);
        var there = new Avalonia.PixelPoint(window.On.X + (int)Math.Round(c.X * window.Scale), window.On.Y + (int)Math.Round(c.Y * window.Scale));
        if (_cross is { } old && old.Id == m.Id && old.At == there) return;
        CloseCross();
        _cross = new InkCross(m.Id, there, window.Scale, () => Drop(m.Id));
        _cross.Show();
    }
    void CloseCross() { _cross?.Close(); _cross = null; _left = 0; }

    public void Drop(int id)
    {
        CloseCross();
        lock (_gate) _board.Drop(id);
        _held.Remove(id);
    }

    // ---------------- with its window ----------------

    sealed class Held(Func<(int Dx, int Dy, bool Seen)?> follow) { public readonly Func<(int Dx, int Dy, bool Seen)?> Follow = follow; public int Dx, Dy; public bool Away; public double AwayAt = -10; }
    readonly Dictionary<int, Held> _held = [];
    double _asked, _quick;
    bool IsAway(int id) => _held.TryGetValue(id, out var h) && h.Away;
    /// <summary>How much of a mark is to be seen: less when its window is away or something lies on it.</summary>
    internal double Seen(int id) => !_held.TryGetValue(id, out var h) ? 1 : h.Away ? 1 - Math.Clamp((Now - h.AwayAt) / 0.16, 0, 1) : Math.Clamp((Now - h.AwayAt) / 0.16, 0, 1);
    /// <summary>Changes when a mark was moved, hidden or brought back.</summary>
    internal int Moves { get; private set; }

    /// <summary>The window was moved, or put away: the mark stays on the thing.</summary>
    void StayOn(InkWindow window)
    {
        if (_held.Count == 0 || Now - _asked < (Now < _quick ? 0.012 : 0.12)) return;
        _asked = Now;
        lock (_gate)
        {
            foreach (var gone in _held.Keys.Where(id => _board.Marks.All(m => m.Id != id)).ToList()) _held.Remove(gone);
            foreach (var (id, h) in _held)
            {
                var now = h.Follow();
                var seen = now is { Seen: true };
                if (now is { } n && seen && (n.Dx, n.Dy) != (h.Dx, h.Dy))
                {
                    _board.Move(id, (n.Dx - h.Dx) / window.Scale, (n.Dy - h.Dy) / window.Scale);
                    (h.Dx, h.Dy, _quick) = (n.Dx, n.Dy, Now + 0.6);
                    Moves++;
                }
                if (seen == h.Away) { (h.Away, h.AwayAt) = (!seen, Now); Moves++; }
            }
        }
    }

    internal bool Calm => _visit.Calm();

    /// <summary>This mark's turn: the light that is here, or one that comes for it.</summary>
    internal void Trace(InkMark m, double w, double h, Avalonia.Platform.Screen screen)
    {
        var beside = new InkPoint(m.Frame.Right + 40 < w ? m.Frame.Right + 26 : m.Frame.X - 26, m.Frame.Y > 60 ? m.Frame.Y - 16 : m.Frame.Bottom + 16);
        _visit.LightFor(screen)?.Trace(InkRules.Path(m, w, h), beside, InkBoard.Reach, m.Draws, m.Ends - Now);
    }

    void Close()
    {
        CloseCross();
        _held.Clear();
        Window?.FadeOutAndClose();
        Window = null;
        _visit.LightDone();
    }

    static (int, int, bool)? RealPointer()
        => OperatingSystem.IsWindows() && GetCursorPos(out var p) ? (p.X, p.Y, (GetAsyncKeyState(1) & 0x8000) != 0) : null;

    [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Pt p);
    [LibraryImport("user32.dll")] private static partial short GetAsyncKeyState(int key);

    public void Dispose() { lock (_gate) _board.Clear(); Close(); }
}
