// H.I.B (docs/SPACE.md §36.3, §36.4): follow me. Whoever walks away from this computer is offered the page he had in front on the one he comes
// to. This PC has no ear for the phone and no eye: how near somebody is it knows only from its own mouse and keyboard, and it says so. Asked
// which screen is looked at, it answers at once that it can't tell. Only times, no list of when somebody was where.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Music;
using HIB.Core.Space;

namespace HIB.Core.Everyday;

public enum Near { Unknown, Away, Room, Here }
public readonly record struct NearSaid(Near Near, int Sure, string By)
{
    public static NearSaid? Read(JsonElement d) => d.Str("near") switch
    {
        "here" => new(Near.Here, Of(d), d.Str("by") ?? ""),
        "room" => new(Near.Room, Of(d), d.Str("by") ?? ""),
        "away" => new(Near.Away, Of(d), d.Str("by") ?? ""),
        "unknown" => new(Near.Unknown, 0, ""),
        _ => null,
    };
    static int Of(JsonElement d) => Math.Clamp(d.Int("sure") ?? 0, 0, 100);
}

/// <summary>The decisions, without anything around them. Times in seconds.</summary>
public static class FollowRules
{
    public const double HandsFor = 10, GoneAfter = 20, AskEvery = 30, AskFor = 600, Between = 60, Holds = 1.5;
    public const int Lead = 15, AskMs = 30_000, MostMs = 60_000;

    /// <summary>What this PC says about itself: a hand on it now, or it doesn't know.</summary>
    public static NearSaid Here(double? idle, bool locked, bool steered) => !locked && !steered && idle is < HandsFor ? new(Near.Here, 100, "hands") : new(Near.Unknown, 0, "");

    /// <summary>Its person is gone: no hand for so long, or it was just locked. While the mouse is on another computer he sits here.</summary>
    public static bool Gone(double? idle, bool justLocked, bool steers) => !steers && (justLocked || idle is >= GoneAfter);

    /// <summary>
    /// Who he came to: the best that is "here", far enough before the next. That the phone is near another computer says little here, because
    /// this PC can't tell whether it isn't just as near to itself: it counts only once this PC is locked.
    /// </summary>
    public static string? To(IReadOnlyDictionary<string, NearSaid> said, bool locked)
    {
        var here = said.Where(s => s.Value.Near == Near.Here && (locked || s.Value.By is "hands" or "face")).OrderByDescending(s => s.Value.Sure).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
        return here.Count == 0 || here[0].Value.Sure <= 0 || here.Count > 1 && here[0].Value.Sure - here[1].Value.Sure < Lead ? null : here[0].Key;
    }
}

/// <summary>What stays the best for a moment. Passing by isn't arriving.</summary>
public sealed class StaysBest
{
    string? _who;
    double _since;
    public string? Take(string? who, double now)
    {
        if (who != _who) (_who, _since) = (who, now);
        return who is not null && now - _since >= FollowRules.Holds ? who : null;
    }
    public void Forget() => _who = null;
}

public sealed class FollowMe : IDisposable
{
    readonly LinkBus _bus;
    readonly Abilities _can;
    readonly EverydayStore _store;
    readonly Handoff _handoff;
    readonly MusicHost _music;
    readonly object _gate = new();
    readonly Dictionary<string, (string Id, double Until, NearSaid Said, double At)> _askers = [];
    readonly Dictionary<string, NearSaid> _said = [];
    readonly StaysBest _best = new();
    string? _ask;
    double _askedAt = -1e9, _goneAt = -1e9, _movedAt = -1e9, _lockedAt = -1e9;
    bool _gone, _looked, _wasLocked;
    string? _movedTo;
    int _busy;

    public FollowMe(LinkBus bus, Abilities can, EverydayStore store, Handoff handoff, MusicHost music)
    {
        (_bus, _can, _store, _handoff, _music) = (bus, can, store, handoff, music);
        can.Add(Abilities.Near, () => On);
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
        handoff.Taken += OnTaken;
        _tick = new Timer(_ => _ = TickAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
    readonly Timer _tick;

    /// <summary>Seconds since the last hand on this computer; null: it can't be told.</summary>
    public Func<double?> Idle { get; set; } = DesktopActivity.Idle;
    public Func<bool> Locked { get; set; } = () => false;
    /// <summary>This computer's mouse is on another one now; or another one's mouse is on this one.</summary>
    public Func<bool> Steers { get; set; } = () => false;
    public Func<bool> Steered { get; set; } = () => false;
    public Func<double> Clock { get; set; } = () => Environment.TickCount64 / 1000.0;
    public event Action<string>? Log;

    public bool On { get => _store.Data.Follow; set { if (value == On) return; _store.Change(d => d.Follow = value); Rest(); _can.Tell(); Start(); } }
    public bool WithMusic { get => _store.Data.FollowMusic; set => _store.Change(d => d.FollowMusic = value); }

    /// <summary>It looks at its own times only: nothing is asked and nothing is read while somebody works here.</summary>
    public void Start() => _tick.Change(On ? TimeSpan.FromSeconds(1) : Timeout.InfiniteTimeSpan, On ? TimeSpan.FromSeconds(1) : Timeout.InfiniteTimeSpan);

    IReadOnlyList<string> Others => _bus.Devices.Select(d => d.Id).Where(d => _can.Has(d, Abilities.Near)).ToList();

    void OnHeard(string from, string type, JsonElement d)
    {
        switch (type)
        {
            // This PC has no camera part: it says so at once, so nobody waits for it.
            case "gazeAsk" when d.Str("id") is { Length: > 0 and <= 80 } g:
                _ = _bus.SendAsync(from, "gazeIs", new JsonObject { ["id"] = g, ["facing"] = false, ["sure"] = 0, ["why"] = "off" });
                break;
            case "nearAsk" when On && d.Str("id") is { Length: > 0 and <= 80 } id:
                var ms = Math.Min(d.Int("ms") ?? 0, FollowRules.MostMs);
                if (ms <= 0) { lock (_gate) if (_askers.TryGetValue(from, out var a) && a.Id == id) _askers.Remove(from); return; }
                var here = Own();
                lock (_gate) _askers[from] = (id, Clock() + ms / 1000.0, here, Clock());
                _handoff.Expect(from, TimeSpan.FromMilliseconds(ms) + TimeSpan.FromSeconds(10));
                Tell(from, id, here);
                break;
            case "nearIs" when NearSaid.Read(d) is { } said:
                lock (_gate) if (_ask is not null && d.Str("id") == _ask) _said[from] = said;
                break;
        }
    }
    void OnLinked(string id, bool on) { if (on) return; lock (_gate) { _askers.Remove(id); _said.Remove(id); } }

    NearSaid Own() => FollowRules.Here(Idle(), Locked(), Steered());
    void Tell(string to, string id, NearSaid s)
    {
        var o = new JsonObject { ["id"] = id, ["near"] = s.Near == Near.Here ? "here" : "unknown", ["sure"] = s.Sure };
        if (s.By.Length > 0) o["by"] = s.By;
        _ = _bus.SendAsync(to, "nearIs", o);
    }

    /// <summary>Once a second while it is on.</summary>
    public async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var (now, idle, locked, steers) = (Clock(), Idle(), Locked(), Steers());
            Answer(now);
            if (locked != _wasLocked) { _wasLocked = locked; if (locked) _lockedAt = now; }
            var gone = FollowRules.Gone(idle, locked && now - _lockedAt < FollowRules.AskFor, steers);
            if (!gone)
            {
                if (_gone) Rest();
                // One look at what is in front in every pause: behind the lock nothing can be read any more.
                if (idle is < 4) _looked = false; else if (!_looked && !locked && !steers && idle is not null && Others.Count > 0) { _looked = true; await _handoff.LookAsync().ConfigureAwait(false); }
                return;
            }
            if (!_gone) { (_gone, _goneAt, _movedTo) = (true, now, null); if (!locked && !_looked) { _looked = true; await _handoff.LookAsync().ConfigureAwait(false); } }
            if (_movedTo is not null || now - _goneAt > FollowRules.AskFor || !_handoff.HasLeft || now - _movedAt < FollowRules.Between) return;
            if (now - _askedAt >= FollowRules.AskEvery) Ask(now);
            string? to;
            lock (_gate) to = _best.Take(FollowRules.To(_said, locked), now);
            if (to is null) return;
            (_movedTo, _movedAt) = (to, now);
            End();
            if (await _handoff.BringAsync(to).ConfigureAwait(false)) Log?.Invoke("[follow] offered");
        }
        catch (Exception ex) { Log?.Invoke("[follow] " + ex.GetType().Name); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>Whoever asked hears of every change, at most once a second.</summary>
    void Answer(double now)
    {
        var changed = new List<(string To, string Id, NearSaid S)>();
        lock (_gate)
        {
            if (_askers.Count == 0) return;
            var here = Own();
            foreach (var (from, a) in _askers.ToList())
                if (now >= a.Until) _askers.Remove(from);
                else if (here != a.Said && now - a.At >= 1) { _askers[from] = a with { Said = here, At = now }; changed.Add((from, a.Id, here)); }
        }
        foreach (var (to, id, s) in changed) Tell(to, id, s);
    }

    void Ask(double now)
    {
        var all = Others;
        _askedAt = now;
        if (all.Count == 0) return;
        string id;
        lock (_gate) { _ask = id = Guid.NewGuid().ToString(); foreach (var gone in _said.Keys.Except(all).ToList()) _said.Remove(gone); }
        foreach (var d in all) _ = _bus.SendAsync(d, "nearAsk", new JsonObject { ["id"] = id, ["ms"] = FollowRules.AskMs });
    }
    void End()
    {
        string? id;
        lock (_gate) { (id, _ask) = (_ask, null); _said.Clear(); _best.Forget(); }
        if (id is not null) foreach (var d in Others) _ = _bus.SendAsync(d, "nearAsk", new JsonObject { ["id"] = id, ["ms"] = 0 });
    }
    void Rest() { End(); (_gone, _looked, _askedAt, _movedTo) = (false, false, -1e9, null); }

    /// <summary>The page was taken there: what plays here comes along.</summary>
    void OnTaken(string to)
    {
        if (!On || !WithMusic || to != _movedTo || !_can.Has(to, Abilities.Music)) return;
        if (!_music.All.TryGetValue(MusicHost.Self, out var s) || s.Players.FirstOrDefault(p => p.Playing && p.On is null) is not { } player) return;
        if (MusicRules.Drop(player, _music.About(MusicHost.Self), _music.About(to)) is { Takes: true } drop) _ = _music.MoveAsync(MusicHost.Self, player, to, drop.Kind);
    }

    public void Dispose() { _tick.Dispose(); _bus.Heard -= OnHeard; _bus.Linked -= OnLinked; _handoff.Taken -= OnTaken; }
}
