// H.I.B (docs/SPACE.md §25.2): "where is that?", "how do I…" on this PC's screen. The assistant's light flies over and draws a box, a circle,
// a line or an arrow around the real thing, or a card is written, with why. Clicks go through all of it, the assistant's own pictures of the
// screen don't have it, and it goes by itself. Marked "waits", it stays until the person pressed there.
using System;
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
                if (_board.Change(ask.Scale, ask.Says, ask.Stays, w, h, Now, x => Lay(x, new InkPoint(x.Frame.X, x.Frame.Y), ask.Place, w, h, true)) is not { } changed) return 0;
                m = changed;
            }
            else
            {
                m = new InkMark(ask.Kind, default, ask.Says, ask.From is { } from ? P(from) : null, ask.Waits && ask.Kind != InkKind.Write) { K = InkRules.Scale(ask.Scale), Stays = ask.Stays };
                m = ask.Kind == InkKind.Write ? Lay(m, ask.At is { } c ? P(c) : null, ask.Place, w, h, false)
                    : m with { Frame = InkRules.Around(P(ask.At!.Value), ask.Asked is { } a ? R(a) : null, ask.Thing is { } t ? R(t) : null, w, h) };
                m = _board.Add(m, w, h, Now);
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
        var s = InkRules.Sheet(old.K, w, h, (k, width) => InkWindow.Measure(old.Says, k, width));
        var big = s.K >= 1.8 || s.Full;
        InkRect f;
        if (s.Full) f = new InkRect(0, 0, w, h);
        else if (place is { } at) f = InkRules.Spot(s.W, s.H, at, w, h);
        else if (big && (!keep || old.Frame.W < 400)) f = InkRules.Spot(s.W, s.H, InkPlace.Middle, w, h);
        else if (keep) f = InkRules.Card(s.W, s.H, new InkPoint(old.Frame.MidX - s.W / 2, old.Frame.MidY - s.H / 2), [], w, h); // grown around its own middle
        else f = InkRules.Card(s.W, s.H, p, _board.Marks.Where(x => x.Kind != InkKind.Write).Select(x => x.Frame).ToList(), w, h);
        return old with { K = s.K, Full = s.Full, Frame = f };
    }

    public (bool Pressed, bool There) State(int id) { lock (_gate) return (_board.WasPressed(id), _board.Marks.Any(m => m.Id == id && m.Ends > Now)); }

    public void Hide() => Dispatcher.UIThread.Post(() => { lock (_gate) _board.Clear(); Close(); });

    /// <summary>Every frame of the window: the person's click, the light's next line, and the end.</summary>
    internal void Tick()
    {
        if (Window is not { } window) return;
        if (Pointer() is { } p)
        {
            if (p.Down && !_down)
            {
                var b = window.On;
                lock (_gate) _board.Press(new InkPoint((p.X - b.X) / window.Scale, (p.Y - b.Y) / window.Scale), Now);
            }
            _down = p.Down;
        }
        bool empty;
        lock (_gate) { _board.Tidy(Now); empty = _board.Marks.Count == 0; }
        if (empty) Close();
    }

    /// <summary>This mark's turn: the light that is here, or one that comes for it.</summary>
    internal void Trace(InkMark m, double w, double h, Avalonia.Platform.Screen screen)
    {
        var beside = new InkPoint(m.Frame.Right + 40 < w ? m.Frame.Right + 26 : m.Frame.X - 26, m.Frame.Y > 60 ? m.Frame.Y - 16 : m.Frame.Bottom + 16);
        _visit.LightFor(screen)?.Trace(InkRules.Path(m, w, h), beside, InkBoard.Reach, m.Draws, m.Ends - Now);
    }

    void Close()
    {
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
