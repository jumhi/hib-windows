// H.I.B (docs/SPACE.md §25.1): "go to JARVIS". Another computer's assistant says its light is here; this PC draws it until that computer says
// it left, says nothing for a while, or its link ends. It only shows: what the assistant may do here is asked and checked elsewhere (§20).
using System;
using System.Text.Json;
using Avalonia.Threading;
using HIB.Core.Link;
using HIB.Core.Space;
using HIB.Views;

namespace HIB.Services;

public sealed class AssistantVisit : IDisposable
{
    public const string Type = "assistantHere";
    /// <summary>It says so again every 4 s; after this long without a word it goes.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(13);

    readonly AppController _app;
    readonly DispatcherTimer _quiet = new() { Interval = Silence };
    string? _from;

    public AssistantVisit(AppController app)
    {
        _app = app;
        _quiet.Tick += (_, _) => Go();
        app.Core.Bus.Heard += OnHeard;
        app.Core.Bus.Linked += OnLinked;
    }

    /// <summary>Tests and "Animation effects" off in Windows.</summary>
    public Func<bool> Calm { get; set; } = HIB.Views.Desk.DeskView.SystemWantsCalm;
    public AssistantLightWindow? Light { get; private set; }

    void OnHeard(string from, string type, JsonElement d)
    {
        // Only a computer of this space: the phone has no assistant of its own.
        if (type != Type || from == SpaceIds.Phone || d.ValueKind != JsonValueKind.Object) return;
        var on = d.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
        var (left, mood) = (d.Str("side") != "right", d.Str("mood") ?? "listening");
        var at = Fraction(d, "x") is { } x && Fraction(d, "y") is { } y ? (x, y) : ((double, double)?)null;
        Dispatcher.UIThread.Post(() => { if (on) Come(from, left, mood, at); else if (from == _from) Go(); });
    }

    static double? Fraction(JsonElement d, string key) => d.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n is >= 0 and <= 1 ? n : null;

    void OnLinked(string id, bool on) { if (!on) Dispatcher.UIThread.Post(() => { if (id == _from) Go(); }); }

    void Come(string from, bool left, string mood, (double X, double Y)? at)
    {
        _from = from;
        _quiet.Stop();
        _quiet.Start();
        if (Light is null or { IsLeaving: true })
        {
            if (_app.Screens.Primary is not { } screen) return;
            var w = new AssistantLightWindow(screen, left, Calm());
            w.Closed += (_, _) => { if (ReferenceEquals(Light, w)) Light = null; };
            Light = w;
            w.Mood = mood;
            w.Arrive();
        }
        else Light.Mood = mood;
        if (at is { } p) Light.Point(p.X, p.Y);
    }

    // ---------------- drawing (§25.2) ----------------

    bool _own;

    /// <summary>The light to draw with: another computer's that is here, or one of this PC's own assistant that comes up for it.</summary>
    internal AssistantLightWindow? LightFor(Avalonia.Platform.Screen screen)
    {
        if (Light is { IsLeaving: false } there) return there;
        var w = new AssistantLightWindow(screen, true, Calm());
        w.Closed += (_, _) => { if (ReferenceEquals(Light, w)) Light = null; };
        (Light, _own) = (w, true);
        w.Mood = "speaking";
        w.Arrive();
        return w;
    }

    /// <summary>Nothing left to show.</summary>
    internal void LightDone()
    {
        if (_own && _from is null) Light?.Leave();
        _own = false;
    }

    void Go()
    {
        _quiet.Stop();
        _from = null;
        Light?.Leave();
    }

    public void Dispose()
    {
        _app.Core.Bus.Heard -= OnHeard;
        _app.Core.Bus.Linked -= OnLinked;
        _quiet.Stop();
        Light?.Close();
    }
}
