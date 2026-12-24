// H.I.B (docs/SPACE.md §27, §28): what can be carried on here, and the buttons you usually press about now. They stand on the desk, and only
// what you said yes to happens by itself. It stays on this PC.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using HIB.Core.Everyday;
using HIB.Core.Roam;
using HIB.Core.Space;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.Services;

/// <summary>One chip on the desk.</summary>
public sealed record NextItem(string Id, string Label, string Why, string Icon, bool IsMain, Action Run, Action? No)
{
    public CommunityToolkit.Mvvm.Input.IRelayCommand Press { get; } = new CommunityToolkit.Mvvm.Input.RelayCommand(Run);
    public CommunityToolkit.Mvvm.Input.IRelayCommand Refuse { get; } = new CommunityToolkit.Mvvm.Input.RelayCommand(No ?? (() => { }));
    public bool HasNo => No is not null;
    public string Spoken => $"{Label}. {Why}";
    public string SpokenNo => $"Don't suggest {Label}";
    public bool Equals(NextItem? o) => o is not null && (Id, Label, Why) == (o.Id, o.Label, o.Why);
    public override int GetHashCode() => HashCode.Combine(Id, Label, Why);
}

public sealed class Suggestions : IDisposable
{
    readonly AppController _app;
    readonly Dictionary<string, DateTime> _events = [];
    readonly DispatcherTimer _timer;
    readonly DispatcherTimer _use;
    DateTime _tickedAt = DateTime.UtcNow;
    HandoffOffer? _standing;
    bool _mine;

    public Suggestions(AppController app)
    {
        _app = app;
        Pill = new HintPillWindow.Host(app);
        var core = app.Core;
        core.Handoff.Offered += (o, loud) => Ui.Post(() =>
        {
            if (loud) Pill.Ask($"Continue from {o.Name}: {o.What}", o.IsFile ? Icons.File : Icons.Globe, "Continue", o.Follows ? 20 : 10, () => Take(o), core.Handoff.Refuse, o.Follows ? 1.5 : 1);
        });
        core.Handoff.Changed += () => Ui.Post(() => { _standing = core.Handoff.Standing; Look(); });
        core.Handoff.Arrived += () => Ui.Post(() => Happened("arrived"));
        core.ClipPeers.Bringing += (what, from, part) => Ui.Post(() => Bringing(what, from, part));
        core.Care.NearlyFull += gb => Ui.Post(() => app.Toasts.Show(new ToastViewModel { Key = "care", Caption = "H.I.B", Title = "This PC is nearly full", Body = $"{gb} GB are left.", Icon = ImageUtil.AppIcon(), Seconds = 14 }));
        core.Care.Seen = () => Dispatcher.UIThread.Invoke(() => app.MainWindow is { IsVisible: true, WindowState: not Avalonia.Controls.WindowState.Minimized });
        core.Link.ConnectionChanged += (_, on) => { if (on) Ui.Post(() => Happened("phone")); };
        core.Roam.MonitorStateChanged += () => Ui.Post(Turned);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += (_, _) =>
        {
            // A minute that took five: this PC slept.
            if (DateTime.UtcNow - _tickedAt > TimeSpan.FromMinutes(5)) Happened("woke");
            _tickedAt = DateTime.UtcNow;
            Look();
        };
        _use = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _use.Tick += (_, _) => core.Handoff.InUse(core.SpaceEngine.OwnActivity.InUse && core.Roam.Mode != RoamMode.Away);
    }

    public void Start() { _timer.Start(); _use.Start(); Look(); }

    public HintPillWindow.Host Pill { get; }
    /// <summary>The desk's page of a device: what it can do now (the main window gives it).</summary>
    public Func<string, IReadOnlyList<DeskAction>>? ActionsOf { get; set; }
    public IReadOnlyList<NextItem> Items { get; private set; } = [];
    public event Action? Changed;

    static readonly HashSet<string> Known = ["mirror", "desktop", "snap", "clip", "mouse", "play", "here", "camera", "sound"];
    /// <summary>The same thing under one name on every system.</summary>
    static readonly Dictionary<string, string> Named = new() { ["play"] = "sound", ["here"] = "sound" };

    EverydayStore Store => _app.Core.Everyday;
    public bool On { get => !Store.Data.NoSuggest; set { Store.Change(d => d.NoSuggest = !value); Look(); } }
    public int ByThemselves => Store.Read(d => d.Book.Alone.Count);
    public void Forget() { Store.Change(d => d.Book = new SuggestBook()); _events.Clear(); Look(); }

    SuggestMoment Moment => SuggestMoment.At(DateTime.Now, _events.Where(e => DateTime.UtcNow - e.Value < TimeSpan.FromMinutes(3)).Select(e => e.Key));
    void Happened(string e) { _events[e] = DateTime.UtcNow; Look(); }
    string? _shown;
    void Turned()
    {
        var now = string.Join(",", _app.Core.Roam.SharedMonitors.Select(m => m.Shows));
        if (_shown is not null && now != _shown) Happened("monitor");
        _shown = now;
    }

    /// <summary>The person pressed it, anywhere in H.I.B.</summary>
    public void Used(string action, string device, bool? value = null)
    {
        if (!On || _mine || !(Known.Contains(action) || action is "monitor" or "quiet" or "share")) return;
        var what = Name(action, device, value);
        Store.Change(d => d.Book.Used(what, Moment));
        Look();
    }
    static string Name(string a, string id, bool? v) => $"{Named.GetValueOrDefault(a, a)}|{id}{(v is { } b ? b ? "|on" : "|off" : "")}";

    public void Look()
    {
        var items = new List<NextItem>();
        if (_standing is { } o) items.Add(new NextItem("hand|" + o.Key, $"Continue from {o.Name}", o.What, o.IsFile ? Icons.File : Icons.Globe, true, () => Take(o), null));
        var found = new List<(Suggested S, Do Do)>();
        if (On)
        {
            var m = Moment;
            if (Store.Data.Book is var b && (!b.Ran.ContainsKey(m.Day) || m.Happened.Any(e => !(b.Seen.GetValueOrDefault(e)?.Contains(m.Day) ?? false)))) Store.Change(d => d.Book.Here(m));
            found = Store.Read(d => d.Book.Now(m, w => Make(w) is not null)).Select(s => (S: s, Do: Make(s.What))).Where(x => x.Do is not null).Select(x => (x.S, x.Do!)).ToList();
            items.AddRange(found.Select(x => new NextItem(x.S.What, x.Do.Label, x.S.Why, x.Do.Icon, false, () => Press(x.S), () => { Store.Change(d => d.Book.Refuse(x.S.What)); Look(); })));
        }
        if (!items.SequenceEqual(Items)) { Items = items; Changed?.Invoke(); }
        if (_app.Core.SpaceEngine.OwnActivity.InUse)
            foreach (var (s, _) in found.Where(x => Store.Data.Book.Alone.Contains(x.S.What)).ToList()) Alone(s);
    }

    void Take(HandoffOffer o)
    {
        _ = _app.Core.Handoff.TakeAsync(o);
        if (o.IsFile) Pill.Say("Bringing " + o.What, Icons.File, 4);
    }

    sealed record Do(string Label, string Icon, Action Run, Action? Back);

    /// <summary>What it would do now. Null: it can't be done, or it is so already.</summary>
    Do? Make(string what)
    {
        var p = what.Split('|');
        if (p.Length < 2) return null;
        var (action, id, want) = (p[0], p[1], p.Length > 2 ? p[2] == "on" : (bool?)null);
        var core = _app.Core;
        if (action == "monitor")
        {
            if (core.Roam.SharedMonitors.FirstOrDefault(m => m.Shows is { } s && s != id && m.Copy(id) is not null) is not { } m || m.Copy(id) is not { } c || m.Copy(m.Shows!) is not { } now) return null;
            if (!c.IsSelf && core.Space.Find(c.Computer) is not { Online: true }) return null;
            return new($"Show {(c.IsSelf ? "this PC" : c.Name)} on the monitor", Icons.Monitor, () => core.Roam.SwitchMonitor(m.Key, c.Computer), () => core.Roam.SwitchMonitor(m.Key, now.Computer));
        }
        var device = id == DeskViewModel.Self ? null : core.Space.Find(id);
        if (id != DeskViewModel.Self && device is not { Online: true }) return null;
        if (ActionsOf?.Invoke(id).FirstOrDefault(a => Named.GetValueOrDefault(a.Id, a.Id) == action) is not { } act) return null;
        if (want is { } w)
        {
            if (act.IsGoing == w) return null;
            return new(act.Label, act.Icon, act.Run, () => ActionsOf?.Invoke(id).FirstOrDefault(a => a.Id == act.Id)?.Run());
        }
        return act.IsGoing ? null : new(device is null or { IsPhone: true } ? act.Label : $"{act.Label}: {device.Name}", act.Icon, act.Run, null);
    }

    void Quietly(Action a) { _mine = true; try { a(); } finally { _mine = false; } }

    void Press(Suggested s)
    {
        if (Make(s.What) is not { } d) { Look(); return; }
        Quietly(d.Run);
        var ask = false;
        Store.Change(k => { k.Book.Used(s.What, Moment); ask = k.Book.Take(s.What) && SuggestBook.MayRunAlone(s.What); });
        if (ask) Pill.Ask($"{s.Why}. Do this by itself?", d.Icon, "Yes, by itself", 14, () => Store.Change(k => k.Book.ByItself(s.What, true)));
        Look();
    }

    void Alone(Suggested s)
    {
        if (!SuggestBook.MayRunAlone(s.What) || Make(s.What) is not { } d) return;
        Quietly(d.Run);
        Store.Change(k => k.Book.Used(s.What, Moment));
        Items = Items.Where(i => i.Id != s.What).ToList();
        Changed?.Invoke();
        _app.Core.AddLog($"[suggest] did {s.What.Split('|')[0]} by itself");
        Pill.Say(d.Label, d.Icon, 7, d.Back is null ? null : "Undo", () => { Quietly(d.Back!); Store.Change(k => k.Book.Undo(s.What)); });
    }

    void Bringing(string what, string from, double? part)
    {
        var name = _app.Core.Space.Find(from)?.Name ?? from;
        if (part is 0) Pill.Working($"Bringing {what} from {name}");
        else if (part is { } p) Pill.Part(p);
        else if (what.Length > 0) Pill.Say($"{what} {(what.EndsWith(" files", StringComparison.Ordinal) ? "are" : "is")} ready to paste", Icons.Clipboard, 4);
        else Pill.End();
    }

    /// <summary>Tests and pictures: what stands on the desk.</summary>
    internal void Pretend(IReadOnlyList<NextItem> items) { Items = items; Changed?.Invoke(); }

    public void Dispose() { _timer.Stop(); _use.Stop(); Pill.Close(); }
}
