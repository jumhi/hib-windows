// H.I.B: one monitor, two computers (docs/SPACE.md §18) in the Roam engine. A monitor cabled to this PC and to another
// computer (the same EDID key in both computers' screens) is one physical screen that shows one computer at a time:
//  - §18.1 ctlHello / screensInfo carry each monitor's key, this PC's input on it and whether it shows this PC;
//  - §18.2 this PC reads VCP 0x60 of each shared monitor (at start, on display changes, 2 s after a switch, every 60 s), learns
//    its input and what is shown, and everyone computes the same "which computer does it show";
//  - §18.3 switching writes VCP 0x60 here and sends monitorSwitch (hotkey Ctrl+Alt+Shift+M, tray, Devices row, Room chip), the
//    cursor goes with it, and the monitor follows the cursor to a computer with no screen shown;
//  - §18.4 the two copies are glued in the room, dark screens are left out of portals and §9.2 edges, and the cursor that lands
//    on a dark screen crosses into the computer the monitor shows.
// DDC/CI calls (50–200 ms) run in order on their own chain — never on the UI thread, never under the engine's lock.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Roam;

/// <summary>One computer's copy of a shared monitor: its screen there (DIPs), its input (0 = unknown) and whether it says it is shown.</summary>
public sealed record SharedCopy(string Computer, string Name, string Screen, RoamRect Dips, int Input, bool? Shown, bool IsSelf)
{
    /// <summary>The EDID key that computer reports for its copy (§18.1: each input of a monitor may carry its own).</summary>
    public string OwnKey { get; init; } = "";
}

/// <summary>
/// A monitor two or more computers report (§18.1) and everything the Devices row, the tray, the Room view and the hotkey need: its
/// copies (in id order), the computer it shows (null = unknown), the computer a switch goes to next, and the words for its status.
/// <see cref="Key"/> is its id on the wire and in settings: the key the lowest computer id among its copies reports.
/// </summary>
public sealed record SharedMonitorState(string Key, string Name, IReadOnlyList<SharedCopy> Copies, string? Shows, string? Next)
{
    public bool HasSelf => Copies.Any(c => c.IsSelf);
    public SharedCopy? Self => Copies.FirstOrDefault(c => c.IsSelf);
    public IEnumerable<SharedCopy> Others => Copies.Where(c => !c.IsSelf);
    public SharedCopy? Copy(string computer) => Copies.FirstOrDefault(c => SpaceIds.Same(c.Computer, computer));
    /// <summary>The copy the Room draws: the computer it shows, unknown → the first computer's (§18.4).</summary>
    public SharedCopy Drawn => (Shows is { } s ? Copy(s) : null) ?? Copies[0];
    /// <summary>A copy on a computer the monitor doesn't show (known, not unknown).</summary>
    public bool IsDark(SharedCopy c) => Shows is { } s && !SpaceIds.Same(c.Computer, s);
    public string ShowsName => Shows is { } s ? Copy(s)?.Name ?? s : "";
    /// <summary>"Showing PC-INTERN · VGA 1".</summary>
    public string Status { get; init; } = "";
    /// <summary>"Choose which input Mac uses" / "Turn on DDC/CI in the monitor's menu to switch it from here", or null.</summary>
    public string? Hint { get; init; }
    /// <summary>The computer whose input isn't known (a switch to it can't write), or null.</summary>
    public string? NeedsInput { get; init; }
}

public sealed partial class RoamEngine
{
    sealed class OwnMonitor
    {
        public int Learned;
        /// <summary>What was learned before <see cref="Learned"/>; 0 = nothing else.</summary>
        public int Before;
        public bool? Shown;
        /// <summary>The last switch set <see cref="Shown"/>; a failed read keeps it (only a good read replaces it).</summary>
        public bool ShownBySwitch;
        public bool? ReadOk;
        public bool EverRead;
        public bool? WriteOk;
    }

    /// <summary>A reading 2 s after a switch confirms it (§18.3).</summary>
    public static readonly TimeSpan ConfirmAfterSwitch = TimeSpan.FromSeconds(2);
    /// <summary>Every shared monitor is read again this often (§18.2).</summary>
    public static readonly TimeSpan MonitorReadEvery = TimeSpan.FromSeconds(1);

    readonly MonitorWatch _watch = new();
    /// <summary>What H.I.B is switching a monitor to right now, until the monitor says so.</summary>
    readonly Dictionary<string, (string To, DateTime Since, bool Again)> _switching = new(StringComparer.Ordinal);

    /// <summary>Something to tell the person: a monitor is changing, has changed, or didn't (§18.7).</summary>
    public event Action<MonitorNews>? MonitorTold;

    IMonitorControl? _monitorsField;
    readonly object _ddcGate = new();
    Task _ddcChain = Task.CompletedTask;
    readonly MonitorWriteLimiter _writeLimit = new();
    readonly Dictionary<string, (int Value, string To, string Local)> _pendingWrite = new(StringComparer.Ordinal);
    /// <summary>This PC's own key of a shared monitor → the monitor's id (the lowest computer id's key, §18.1).</summary>
    readonly Dictionary<string, string> _canon = new(StringComparer.Ordinal);
    readonly Dictionary<string, OwnMonitor> _ownMon = new(StringComparer.Ordinal);
    /// <summary>The newest switch per monitor and when this PC started or received it (its own clock: every window counts from here).</summary>
    readonly Dictionary<string, (MonitorSwitch Sw, DateTime Received)> _switches = new(StringComparer.Ordinal);
    IReadOnlyList<SharedMonitorState> _monitorGroups = Array.Empty<SharedMonitorState>();
    readonly HashSet<(string Computer, string Screen)> _darkScreens = new();
    string _monitorSignature = "";
    DateTime _lastMonitorReads = DateTime.MinValue;

    IMonitorControl Monitors => _monitorsField ??= CreateMonitorControl();

    IMonitorControl CreateMonitorControl()
    {
        try { return _options.Monitors(); }
        catch { return new NullMonitorControl(); }
    }

    /// <summary>This PC's input or shown changed on a monitor (any thread): screensInfo goes again.</summary>
    public event Action? MonitorStateChanged;

    /// <summary>The monitors this PC shares with another computer (the Devices row, the tray, the hotkey).</summary>
    public IReadOnlyList<SharedMonitorState> SharedMonitors { get { lock (_gate) return _monitorGroups.Where(m => m.HasSelf).ToList(); } }

    /// <summary>Every monitor two linked computers report, this PC's or not (the Room view glues and draws them).</summary>
    public IReadOnlyList<SharedMonitorState> MonitorGroups { get { lock (_gate) return _monitorGroups; } }

    public IMonitorControl MonitorControl => Monitors;

    /// <summary>§18.1: this PC's input and shown on a monitor, by this PC's own key for it (screensInfo).</summary>
    public (int Input, bool? Shown) MonitorState(string monitor)
    {
        lock (_gate) return (OwnInput(Canon(monitor)), OwnShown(Canon(monitor)));
    }

    /// <summary>A key this PC reports for one of its screens → the id of the shared monitor it is (itself when not shared).</summary>
    string Canon(string localKey) => _canon.TryGetValue(localKey, out var id) ? id : localKey;

    /// <summary>The shared monitor's id → this PC's own key for it (DDC/CI and the screen it is here).</summary>
    string LocalKey(string monitor)
    {
        if (Group(monitor)?.Self is { OwnKey.Length: > 0 } me) return me.OwnKey;
        foreach (var (local, id) in _canon)
            if (id == monitor) return local;
        return monitor;
    }

    /// <summary>§18.3 "Switch the monitor when I move to a computer with no screen" (default on).</summary>
    public void SetMonitorFollows(bool on) => SetOptions(o => o with { MonitorFollows = on });

    /// <summary>Waits until the DDC/CI calls queued so far are done (tests).</summary>
    public bool WaitMonitors(TimeSpan timeout)
    {
        Task t;
        lock (_ddcGate) t = _ddcChain;
        return t.Wait(timeout);
    }

    /// <summary>The user switches a shared monitor to <paramref name="to"/> (Devices row, Room chip, tray): the cursor goes with it.</summary>
    public void SwitchMonitor(string monitor, string to)
        => Locked(() =>
        {
            if (Group(monitor) is { HasSelf: true } g) StartSwitch(g, to, byUser: true, "chosen here");
        });

    /// <summary>
    /// The hotkey (and the tray): switch the shared monitor the cursor is on — else the first — to the next computer that shares it.
    /// </summary>
    public void SwitchMonitorNext(string? monitor = null) => Locked(() => SwitchNext(monitor, "hotkey"));

    /// <summary>
    /// §18.2 the Room's input picker: <paramref name="computer"/> uses <paramref name="value"/> on this monitor (0 = forget the choice).
    /// For this PC the choice wins over reads and guesses and is sent as its input; for another computer it is used only while that
    /// computer reports none.
    /// </summary>
    public void SetMonitorInput(string monitor, string computer, int value)
    {
        Locked(() =>
        {
            var id = IsSelf(computer) ? Own : computer;
            if (!_store.SetMonitorInput(id, monitor, value > 0 ? MonitorInputs.Low(value) : 0)) return;
            WriteLog($"Roam: monitor {NameOf(monitor)} — {(IsSelf(computer) ? "this PC" : computer)} uses {MonitorInputs.Name(value)} (chosen)");
            MonitorStateMaybeChanged();
            Recompute();
        });
    }

    /// <summary>Reads every shared monitor again now (display changes; tests).</summary>
    public void RefreshMonitors() => Locked(() => ReadAllShared(TimeSpan.Zero));

    // ---------------- under the lock ----------------

    /// <summary>A shared monitor by its id — or by any computer's own key for it (a monitorSwitch from an older computer).</summary>
    SharedMonitorState? Group(string monitor)
        => _monitorGroups.FirstOrDefault(g => g.Key == monitor) ?? _monitorGroups.FirstOrDefault(g => g.Copies.Any(c => c.OwnKey == monitor));

    string NameOf(string monitor) => Group(monitor)?.Name is { Length: > 0 } n ? n
        : _displays.FirstOrDefault(d => d.Monitor == LocalKey(monitor))?.Name is { Length: > 0 } dn ? dn : "monitor";

    /// <summary>This PC's input on a monitor (by its id).</summary>
    int OwnInput(string monitor)
    {
        var learned = _ownMon.TryGetValue(monitor, out var m) ? m.Learned : 0;
        var local = LocalKey(monitor);
        var guess = _displays.FirstOrDefault(d => d.Monitor == local)?.InputGuess ?? 0;
        return MonitorLogic.Effective(_store.MonitorInput(Own, monitor), learned, guess);
    }

    /// <summary>
    /// This PC's <c>shown</c>: what reads say; a PC that has never read the monitor (no DDC) says whether the newest switch went to it
    /// (the hand-set "It shows" chip works that way).
    /// </summary>
    bool? OwnShown(string monitor)
    {
        if (_ownMon.TryGetValue(monitor, out var m) && m.EverRead) return m.Shown;
        return _switches.TryGetValue(monitor, out var sw) ? IsSelf(sw.Sw.To) : null;
    }

    /// <summary>The input a switch to <paramref name="computer"/> writes: its own report, else the user's choice for it here.</summary>
    int InputOf(string computer, string monitor)
    {
        if (IsSelf(computer)) return OwnInput(monitor);
        var reported = Group(monitor)?.Copy(computer)?.Input ?? 0;
        return reported > 0 ? reported : _store.MonitorInput(computer, monitor);
    }

    bool IsDarkScreen(string computer, string screen) => _darkScreens.Contains((computer.ToLowerInvariant(), screen));

    /// <summary>
    /// Finds the shared monitors (every screen with an EDID key that two linked computers report), what each shows and which screens
    /// are dark. Called by Recompute before the room is rebuilt.
    /// </summary>
    void RecomputeMonitors()
    {
        // Every screen with an EDID key: this PC's first, then each linked computer's (id order), each in screen order.
        var copies = new List<(string Key, string Name, SharedCopy Copy)>();
        foreach (var d in _displays)
            if (!string.IsNullOrEmpty(d.Monitor))
                copies.Add((d.Monitor, d.Name, new SharedCopy(Own, Own, d.Id, d.Dips, 0, null, true) { OwnKey = d.Monitor }));
        foreach (var p in _peers.Values.OrderBy(p => p.Id, RoomGeometry.IdOrder))
        {
            if (p.Link is not { IsOpen: true } || p.Remote is not { } r || IsSelf(p.Id)) continue;
            foreach (var s in r.Screens)
                if (!string.IsNullOrEmpty(s.Monitor))
                    copies.Add((s.Monitor, s.Name, new SharedCopy(p.Id, p.Name, s.Id, s.Rect, s.Input, s.Shown, false) { OwnKey = s.Monitor }));
        }
        var now = _clock();
        var sets = new List<(string Name, List<SharedCopy> Set)>();
        var used = new HashSet<SharedCopy>();
        foreach (var (key, name, first) in copies)
        {
            if (used.Contains(first)) continue;
            // §18.1: the same maker and the same non-zero serial or the same name; each computer pairs at most one of its screens
            // with one of the other's, the first match in screen order.
            var set = new List<SharedCopy> { first };
            foreach (var (k2, n2, c2) in copies)
            {
                if (used.Contains(c2) || ReferenceEquals(c2, first) || set.Any(x => SpaceIds.Same(x.Computer, c2.Computer))) continue;
                if (MonitorLogic.SameMonitor(key, name, k2, n2)) set.Add(c2);
            }
            if (set.Count < 2) continue;
            foreach (var c in set) used.Add(c);
            sets.Add((name, set.OrderBy(c => c.Computer, RoomGeometry.IdOrder).ToList()));
        }
        // §18.1: the monitor's id is the key the lowest computer id reports; this PC's state follows it when it changes.
        var canon = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, set) in sets)
            if (set.FirstOrDefault(c => c.IsSelf) is { } me) canon[me.OwnKey] = set[0].OwnKey;
        foreach (var (local, id) in canon)
        {
            var old = _canon.TryGetValue(local, out var o) ? o : local;
            if (old == id) continue;
            if (_ownMon.Remove(old, out var state) && !_ownMon.ContainsKey(id)) _ownMon[id] = state;
            if (_switches.Remove(old, out var last) && !_switches.ContainsKey(id)) _switches[id] = (last.Sw with { Monitor = id }, last.Received);
        }
        _canon.Clear();
        foreach (var (local, id) in canon) _canon[local] = id;

        var groups = new List<SharedMonitorState>();
        _darkScreens.Clear();
        foreach (var (name, raw) in sets)
        {
            var key = raw[0].OwnKey;
            Unlearn(key, raw);
            // This PC's input and shown; a computer that reports no input: the user's choice for it here fills in (§18.2).
            var set = raw.Select(c => c.IsSelf ? c with { Input = OwnInput(key), Shown = OwnShown(key) }
                : c.Input == 0 && _store.MonitorInput(c.Computer, key) is var chosen and > 0 ? c with { Input = chosen } : c).ToList();
            var reports = set.Select(c => new MonitorReport(c.Computer, c.Input, c.Shown)).ToList();
            var shows = _switches.TryGetValue(key, out var sw)
                ? MonitorLogic.Shows(reports, sw.Sw, (long)(now - sw.Received).TotalMilliseconds)
                : MonitorLogic.Shows(reports, null, 0);
            var next = MonitorLogic.Next(set.Select(c => c.Computer).ToList(), shows, Own);
            var display = set.FirstOrDefault(c => c.IsSelf) is { } mine ? _displays.FirstOrDefault(d => d.Id == mine.Screen)?.Name : null;
            var g = new SharedMonitorState(key, display is { Length: > 0 } ? display : name is { Length: > 0 } ? name : "Monitor", set, shows, next);
            groups.Add(Worded(g));
            TimeSpan? ago = _switches.TryGetValue(key, out var last) ? now - last.Received : null;
            if (_watch.Turned(key, shows, ago) && g.HasSelf) { var (k, to) = (key, shows!); After(() => Locked(() => ButtonPressed(k, to))); }
            if (shows is not null)
                foreach (var c in set)
                    if (!SpaceIds.Same(c.Computer, shows)) _darkScreens.Add((c.Computer.ToLowerInvariant(), c.Screen));
        }
        _monitorGroups = groups;
        foreach (var g in groups)
        {
            if (!g.HasSelf || _ownMon.ContainsKey(g.Key)) continue;
            _ownMon[g.Key] = new OwnMonitor();
            WriteLog($"Roam: monitor {g.Name} is shared with {string.Join(", ", g.Others.Select(o => $"{o.Name} ({o.OwnKey})"))} — id {g.Key}");
            ScheduleRead(g.Key, TimeSpan.Zero); // §18.2: read at start
        }
    }

    /// <summary>
    /// Two computers never use the same input of one monitor. One read here before the other computer said it is its own was taken for
    /// this PC's: what was learned before it holds again, and the monitor showed the other computer.
    /// </summary>
    void Unlearn(string monitor, IEnumerable<SharedCopy> copies)
    {
        if (!_ownMon.TryGetValue(monitor, out var m) || m.Before == 0) return;
        var others = copies.Where(c => !c.IsSelf && c.Input > 0).Select(c => MonitorInputs.Low(c.Input)).ToHashSet();
        if (!others.Contains(m.Learned) || others.Contains(m.Before)) return;
        (m.Learned, m.Before) = (m.Before, 0);
        if (m.Shown == true && !m.ShownBySwitch) m.Shown = false;
        WriteLog($"Roam: monitor {NameOf(monitor)} — that input is another computer's; this PC's is {MonitorInputs.Name(m.Learned)}");
    }

    /// <summary>§18.1: a linked computer's external screens and their keys, logged when they change (a mismatch shows in the log).</summary>
    void LogPeerMonitors(Peer p, CtlHello hello)
    {
        var external = hello.Screens.Where(s => !s.BuiltIn).ToList();
        var lines = external.Count == 0 ? new List<string>()
            : external.All(s => string.IsNullOrEmpty(s.Monitor)) ? new List<string> { $"Roam: monitor {p.Name}: no monitor ids — update H.I.B there" }
            : external.Select(s => $"Roam: monitor {p.Name}: {(s.Name.Length > 0 ? s.Name : s.Id)} {(string.IsNullOrEmpty(s.Monitor) ? "(no id)" : s.Monitor)}").ToList();
        var sig = string.Join("\n", lines);
        if (sig == p.LastMonitorLog) return;
        p.LastMonitorLog = sig;
        foreach (var l in lines) WriteLog(l);
    }

    string? _ownMonitorLog;

    /// <summary>This PC's external screens: name, key, input guess and connector (at start and on display changes).</summary>
    void LogOwnMonitors()
    {
        var lines = _displays.Where(d => !d.BuiltIn).Select(d =>
            $"Roam: monitor this PC: {(d.Name.Length > 0 ? d.Name : d.Id)} {(string.IsNullOrEmpty(d.Monitor) ? "(no EDID id)" : d.Monitor)}"
            + $" · guess {MonitorInputs.Name(d.InputGuess)} · {(d.Connector.Length > 0 ? d.Connector : "connector unknown")}").ToList();
        var sig = string.Join("\n", lines);
        if (sig == _ownMonitorLog) return;
        _ownMonitorLog = sig;
        foreach (var l in lines) WriteLog(l);
    }

    /// <summary>The Devices row's words: "Showing PC-INTERN · VGA 1", and what's missing to switch it from here.</summary>
    SharedMonitorState Worded(SharedMonitorState g)
    {
        string status;
        if (g.Shows is { } s)
        {
            var input = g.Copy(s)?.Input ?? 0;
            status = $"Showing {(IsSelf(s) ? "this PC" : g.ShowsName)}" + (input > 0 ? $" · {MonitorInputs.Name(input)}" : "");
        }
        else status = "Can't tell which computer it shows";
        string? needs = null, hint = null;
        if (g.Copies.FirstOrDefault(c => c.Input == 0) is { } unknown)
        {
            needs = unknown.Computer;
            hint = $"Choose which input {(unknown.IsSelf ? "this PC" : unknown.Name)} uses";
        }
        else if (!Monitors.IsAvailable) hint = "Switching it needs DDC/CI, which this computer can't use";
        else if (_ownMon.TryGetValue(g.Key, out var m) && m.ReadOk == false && !m.EverRead && m.WriteOk != true)
            hint = "Turn on DDC/CI in the monitor's menu to switch it from here";
        return g with { Status = status, Hint = hint, NeedsInput = needs };
    }

    /// <summary>The glue pairs (§18.4): each shared monitor's copies, as (computer, screen).</summary>
    IReadOnlyList<IReadOnlyList<(string Computer, string Screen)>> GlueSets()
        => _monitorGroups.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (IReadOnlyList<(string, string)>)g.Copies.Select(c => (c.Computer, c.Screen)).ToList()).ToList();

    /// <summary>§18.4: this PC's dark screens and where their monitor is on the computer it shows.</summary>
    IReadOnlyList<RoamDarkScreen> LocalDark()
    {
        var list = new List<RoamDarkScreen>();
        foreach (var g in _monitorGroups)
        {
            if (g.Self is not { } me || !g.IsDark(me) || g.Shows is not { } s || g.Copy(s) is not { } shown) continue;
            list.Add(new RoamDarkScreen(me.Screen, shown.Computer, shown.Dips));
        }
        return list;
    }

    /// <summary>ctlHello goes again when this PC's input or shown changed (§18.1); screensInfo too.</summary>
    void MonitorStateMaybeChanged()
    {
        var sig = string.Join("|", _displays.Where(d => !string.IsNullOrEmpty(d.Monitor)).Select(d => $"{d.Monitor}={OwnInput(Canon(d.Monitor!))}/{OwnShown(Canon(d.Monitor!))}"));
        if (sig == _monitorSignature) return;
        _monitorSignature = sig;
        foreach (var p in _peers.Values) SendHello(p);
        After(() => MonitorStateChanged?.Invoke());
    }

    void ReadAllShared(TimeSpan delay)
    {
        foreach (var g in _monitorGroups)
            if (g.HasSelf) ScheduleRead(g.Key, delay);
    }

    /// <summary>The hotkey's monitor: the one the cursor is on (here or on the computer it drives), else the first shared one.</summary>
    void SwitchNext(string? monitor, string why)
    {
        var mine = _monitorGroups.Where(g => g.HasSelf).ToList();
        if (mine.Count == 0) return;
        var g = monitor is not null ? mine.FirstOrDefault(x => x.Key == monitor) : null;
        if (g is null && _controller.Target is { } t)
        {
            var (vx, vy) = _controller.Virtual;
            g = mine.FirstOrDefault(x => x.Copy(t.PeerId) is { } c && c.Dips.Contains(vx, vy));
        }
        if (g is null && _controller.Target is null && _displays.Count > 0)
        {
            var (px, py) = _controller.LastPointer;
            var i = RoamGeometry.ScreenAt(px, py, _displays.Select(d => d.Pixels).ToList());
            if (i >= 0 && _displays[i].Monitor is { } key) g = mine.FirstOrDefault(x => x.Self?.OwnKey == key);
        }
        g ??= mine[0];
        if (g.Next is { } to) StartSwitch(g, to, byUser: true, why);
    }

    /// <summary>
    /// §18.3: this PC starts a switch — the monitor shows <paramref name="to"/> from now on everywhere (no waiting for reads), this PC
    /// writes VCP 0x60 = that computer's input and tells every computer sharing it (each writes the same value). A switch the user
    /// started takes the cursor along: a Roam jump to the centre of that monitor on the computer it now shows.
    /// </summary>
    void StartSwitch(SharedMonitorState g, string to, bool byUser, string why)
    {
        if (g.Copy(to) is not { } target) return;
        var nowMs = new DateTimeOffset(DateTime.SpecifyKind(_clock(), DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var at = Math.Max(nowMs, (_switches.TryGetValue(g.Key, out var last) ? last.Sw.At : 0) + 1);
        var sw = new MonitorSwitch(g.Key, target.IsSelf ? Own : target.Computer, at);
        RecordSwitch(sw);
        WriteLog($"Roam: monitor {g.Name} → {(target.IsSelf ? "this PC" : target.Name)} ({why})");
        foreach (var c in g.Others)
            if (PeerFor(c.Computer) is { Link.IsOpen: true } p) Enqueue(p, MonitorSwitch.Type, sw.ToWire());
        ApplySwitch(g.Key, sw);
        if (byUser && Group(g.Key) is { } now && now.Copy(to) is { } copy) CursorFollowsMonitor(copy);
    }

    /// <summary>
    /// The newest switch is the one started or received last, timed by this PC's clock (never the sender's <c>at</c>). The computer shown
    /// is worked out again when its 4 s and 10 min windows end.
    /// </summary>
    void RecordSwitch(MonitorSwitch sw)
    {
        _switches[sw.Monitor] = (sw, _clock());
        foreach (var window in new[] { MonitorLogic.FreshSwitch, MonitorLogic.RecentSwitch })
            _ = Task.Delay(window + TimeSpan.FromMilliseconds(100)).ContinueWith(_ =>
            {
                if (_disposed) return;
                Locked(() =>
                {
                    MonitorStateMaybeChanged();
                    Recompute();
                });
            }, TaskScheduler.Default);
    }

    /// <summary>
    /// A monitorSwitch from another computer: received now, so it is the newest (a repeat of the one known is ignored). Its
    /// <c>monitor</c> may be the monitor's id or any computer's own key for it.
    /// </summary>
    void OnMonitorSwitch(Peer p, MonitorSwitch sw)
    {
        if (Group(sw.Monitor) is { } known) sw = sw with { Monitor = known.Key };
        if (_switches.TryGetValue(sw.Monitor, out var old) && (old.Sw == sw || MonitorLogic.GivesWay(sw, old.Sw, _clock() - old.Received))) return;
        RecordSwitch(sw);
        var g = Group(sw.Monitor);
        var toName = IsSelf(sw.To) ? "this PC" : g?.Copy(sw.To)?.Name ?? sw.To;
        WriteLog($"Roam: monitor {g?.Name ?? "monitor"} → {toName} (switched on {p.Name})");
        if (g is { HasSelf: true }) ApplySwitch(sw.Monitor, sw);
        else Recompute();
    }

    void ApplySwitch(string monitor, MonitorSwitch sw)
    {
        if (!_ownMon.TryGetValue(monitor, out var m)) _ownMon[monitor] = m = new OwnMonitor();
        m.Shown = IsSelf(sw.To);
        m.ShownBySwitch = true;
        var value = InputOf(sw.To, monitor);
        if (value > 0) QueueWrite(monitor, value, IsSelf(sw.To) ? "this PC" : Group(monitor)?.Copy(sw.To)?.Name ?? sw.To);
        else
        {
            lock (_ddcGate) _pendingWrite.Remove(monitor); // what waits is for the switch before this one
            WriteLog($"Roam: monitor {NameOf(monitor)} — which input {(IsSelf(sw.To) ? "this PC" : sw.To)} uses isn't known; not switched here");
        }
        BeginSwitching(monitor, sw.To);
        ScheduleRead(monitor, ConfirmAfterSwitch);
        MonitorStateMaybeChanged();
        Recompute();
    }

    /// <summary>§18.3 "the cursor goes with it": to the centre of that monitor on the computer it now shows.</summary>
    void CursorFollowsMonitor(SharedCopy shown)
    {
        if (shown.IsSelf)
        {
            if (_displays.FirstOrDefault(d => d.Id == shown.Screen) is not { } d) return;
            _controller.JumpTo(null, Math.Round(d.Pixels.X + d.Pixels.W / 2), Math.Round(d.Pixels.Y + d.Pixels.H / 2));
            return;
        }
        _controller.JumpTo(shown.Computer, Math.Round(shown.Dips.X + shown.Dips.W / 2), Math.Round(shown.Dips.Y + shown.Dips.H / 2));
    }

    /// <summary>
    /// §18.3 follows the cursor: it arrived (crossing or jump) on a computer none of whose screens is shown — the shared monitor switches to
    /// it. Never while a mouse button is held.
    /// </summary>
    void FollowCursor(string? peerId, bool buttonHeld)
    {
        if (!_store.Options.MonitorFollows || buttonHeld) return;
        var computer = peerId ?? Own;
        IReadOnlyList<string> screens = peerId is null ? _displays.Select(d => d.Id).ToList()
            : PeerFor(peerId)?.Remote?.Screens.Select(s => s.Id).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();
        if (screens.Count == 0 || !screens.All(s => IsDarkScreen(computer, s))) return;
        var g = _monitorGroups.FirstOrDefault(x => x.HasSelf && x.Copy(computer) is not null);
        if (g is null) return;
        StartSwitch(g, computer, byUser: false, "the cursor went there");
    }

    string Called(SharedCopy c) => c.IsSelf ? "This PC" : c.Name.Length > 0 ? c.Name : c.Computer;

    void TellMonitor(SharedMonitorState g, string text, MonitorTurn turn)
    {
        var news = new MonitorNews(text, turn, g.Self?.Screen);
        After(() => MonitorTold?.Invoke(news));
    }

    /// <summary>The monitor was switched by hand. The mouse and keyboard go where the eyes are, if it is this PC's that are in use.</summary>
    void ButtonPressed(string monitor, string to)
    {
        if (Group(monitor) is not { Shows: { } shows } g || !SpaceIds.Same(shows, to) || g.Copy(to) is not { } copy) return;
        var away = _controller.Target is not null;
        var mine = _controlledBy is null && (away || _clock() - _controller.LastHands < TimeSpan.FromSeconds(20));
        WriteLog($"Roam: monitor {g.Name}: switched by hand to {Called(copy)}{(mine ? ", the mouse goes along" : "")}");
        if (!mine) return;
        CursorFollowsMonitor(copy);
        TellMonitor(g, $"{Called(copy)} is on {g.Name}", MonitorTurn.Done);
    }

    /// <summary>H.I.B switches it: say so at once, then read until the monitor has really changed.</summary>
    void BeginSwitching(string monitor, string to)
    {
        if (Group(monitor) is not { HasSelf: true } g || g.Copy(to) is not { } copy) return;
        if (InputOf(to, monitor) == 0) { TellMonitor(g, $"Choose what {(copy.IsSelf ? "this PC" : Called(copy))} is plugged into, in Arrange screens", MonitorTurn.Failed); return; }
        var since = _clock();
        _switching[monitor] = (to, since, false);
        TellMonitor(g, $"Switching to {(copy.IsSelf ? "this PC" : Called(copy))}", MonitorTurn.Working);
        _ = Task.Delay(TimeSpan.FromSeconds(6.5)).ContinueWith(_ =>
        {
            if (_disposed) return;
            Locked(() =>
            {
                if (!_switching.TryGetValue(monitor, out var s) || s.Since != since || Group(monitor) is not { } now) return;
                _switching.Remove(monitor);
                // No answer isn't a no: many monitors only speak to the computer they show.
                if (_ownMon.TryGetValue(monitor, out var m) && !m.ShownBySwitch && m.Shown is { } shown && shown != IsSelf(to)) TellMonitor(now, "The monitor didn't change. Try its own button", MonitorTurn.Failed);
                else TellMonitor(now, $"{Called(copy)} is on {now.Name}", MonitorTurn.Done);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>What a read of VCP 0x60 says (§18.2).</summary>
    void ApplyRead(string monitor, int? read)
    {
        switch (_watch.Read(monitor, read))
        {
            case MonitorWatch.Take.Ignore: return;
            case MonitorWatch.Take.Again: ScheduleRead(monitor, TimeSpan.FromMilliseconds(250)); return;
        }
        if (read is { } got && _switching.TryGetValue(monitor, out var sw) && _clock() - sw.Since > TimeSpan.FromMilliseconds(600)
            && MonitorInputs.Low(got) == MonitorInputs.Low(InputOf(sw.To, monitor)) && Group(monitor) is { } there && there.Copy(sw.To) is { } now)
        {
            _switching.Remove(monitor);
            TellMonitor(there, $"{Called(now)} is on {there.Name}", MonitorTurn.Done);
        }
        // Still not there: the monitor lost the command, or another computer's older one came after it. Once more, once.
        else if (read is > 0 && _switching.TryGetValue(monitor, out sw) && !sw.Again && _clock() - sw.Since > TimeSpan.FromSeconds(1.5)
            && InputOf(sw.To, monitor) is > 0 and var wanted)
        {
            _switching[monitor] = sw with { Again = true };
            WriteLog($"Roam: monitor {NameOf(monitor)} is still on {MonitorInputs.Name(read.Value)}: once more");
            QueueWrite(monitor, wanted, IsSelf(sw.To) ? "this PC" : Group(monitor)?.Copy(sw.To)?.Name ?? sw.To);
        }
        if (!_ownMon.TryGetValue(monitor, out var m)) _ownMon[monitor] = m = new OwnMonitor();
        var others = Group(monitor)?.Others.Select(c => c.Input).Where(v => v > 0).ToList() ?? new List<int>();
        var choice = _store.MonitorInput(Own, monitor);
        var (learned, shown) = MonitorLogic.Learn(read, m.Learned, choice, others);
        var before = (OwnInput(monitor), m.Shown);
        if (shown is null)
        {
            m.ReadOk = false;
            if (!m.ShownBySwitch) m.Shown = null;
        }
        else
        {
            m.ReadOk = true;
            m.EverRead = true;
            if (m.Learned != learned) (m.Before, m.Learned) = (m.Learned, learned);
            m.Shown = shown;
            m.ShownBySwitch = false;
        }
        if (before != (OwnInput(monitor), m.Shown))
            WriteLog(read is { } v and > 0
                ? $"Roam: monitor {NameOf(monitor)} is on {MonitorInputs.Name(v)} — {(shown == true ? "shows this PC" : "shows another computer")}"
                : $"Roam: monitor {NameOf(monitor)} didn't answer a DDC/CI read");
        MonitorStateMaybeChanged();
        Recompute();
    }

    // ---------------- DDC/CI, off the lock ----------------

    /// <summary>Runs <paramref name="action"/> after the DDC/CI calls queued before it, off the UI, input and network threads.</summary>
    void DdcDo(Action action)
    {
        lock (_ddcGate)
        {
            _ddcChain = _ddcChain.ContinueWith(_ =>
            {
                if (_disposed) return;
                try { action(); }
                catch (Exception ex) { WriteLog("Roam: monitor " + ex.Message); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Reads the monitor with this id (under the lock: this PC's own key for it is looked up now).</summary>
    void ScheduleRead(string monitor, TimeSpan delay)
    {
        if (_disposed) return;
        var local = LocalKey(monitor);
        if (delay <= TimeSpan.Zero) DdcDo(() => ReadNow(monitor, local));
        else _ = Task.Delay(delay).ContinueWith(_ => DdcDo(() => ReadNow(monitor, local)), TaskScheduler.Default);
    }

    void ReadNow(string monitor, string local)
    {
        int? v = null;
        try { v = Monitors.ReadInput(local); }
        catch (Exception ex) { WriteLog("Roam: monitor read: " + ex.Message); }
        Locked(() => ApplyRead(monitor, v));
    }

    void QueueWrite(string monitor, int value, string toName)
    {
        var local = LocalKey(monitor);
        lock (_ddcGate) _pendingWrite[monitor] = (value, toName, local);
        DdcDo(() => WriteNow(monitor));
    }

    /// <summary>One write per monitor per 500 ms (§18.3); a newer request made meanwhile replaces the waiting one.</summary>
    void WriteNow(string monitor)
    {
        (int Value, string To, string Local) w;
        lock (_ddcGate)
            if (!_pendingWrite.Remove(monitor, out w)) return;
        var wait = _writeLimit.Wait(w.Local, DateTime.UtcNow);
        if (wait > TimeSpan.Zero)
        {
            Thread.Sleep(wait);
            lock (_ddcGate)
                if (_pendingWrite.Remove(monitor, out var newer)) w = newer;
        }
        var ok = false;
        try { ok = Monitors.WriteInput(w.Local, w.Value); }
        catch (Exception ex) { WriteLog("Roam: monitor write: " + ex.Message); }
        _writeLimit.Wrote(w.Local, DateTime.UtcNow);
        Locked(() =>
        {
            WriteLog(ok ? $"Roam: monitor {NameOf(monitor)} switched to {MonitorInputs.Name(w.Value)} ({w.To})"
                : $"Roam: monitor {NameOf(monitor)} didn't take {MonitorInputs.Name(w.Value)} — DDC/CI may be off in its menu");
            if (_ownMon.TryGetValue(monitor, out var m) && m.WriteOk != ok)
            {
                m.WriteOk = ok;
                Recompute();
            }
        });
    }

    /// <summary>The housekeeping timer: every shared monitor is read again every second: someone may press its own button.</summary>
    void MonitorHousekeep(DateTime now)
    {
        if (now - _lastMonitorReads < MonitorReadEvery) return;
        _lastMonitorReads = now;
        ReadAllShared(TimeSpan.Zero);
    }
}
