// H.I.B: the files of every device on one page (docs/SPACE.md §35.7): the devices as they look, their folders, a search through all of them at
// once, and what is on its way. This page only looks and fetches.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Files;
using HIB.Core.Phone;
using HIB.Core.Platform;
using HIB.Core.Space;
using HIB.Desk;
using HIB.Features.PhoneAgent;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>A device to look through, standing at the top as it stands on the desk.</summary>
public sealed partial class FileDevice(string id, Action<string> pick) : ObservableObject
{
    public string Id => id;
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>"Away", or that it needs a newer H.I.B.</summary>
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<DeskThing> Things { get; set; } = [];
    [ObservableProperty] public partial bool IsSelected { get; set; }
    /// <summary>It is still searching.</summary>
    [ObservableProperty] public partial bool IsLooking { get; set; }
    [ObservableProperty] public partial bool IsHere { get; set; } = true;
    public string Spoken => Note.Length > 0 ? $"{Name}, {Note}" : Name;
    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(Spoken));
    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Spoken));
    [RelayCommand] void Pick() => pick(id);
}

/// <summary>A file or folder in the list.</summary>
public sealed partial class FileRow(FileEntry entry, string where) : ObservableObject
{
    public FileEntry Entry => entry;
    public string Name => entry.Name;
    public string Where => where;
    public bool HasWhere => where.Length > 0;
    public string Kind { get; } = entry.IsFolder ? "folder" : Path.GetExtension(entry.Name).TrimStart('.');
    public string Size { get; } = entry.IsFolder ? "" : AppController.FormatSize(entry.Size);
    public string When { get; } = entry.Changed == default ? "" : FilesViewModel.Day(entry.Changed.ToLocalTime(), DateTime.Now);
    public bool IsFolder => entry.IsFolder;
    public string Icon { get; } = entry.Icon switch { "desktop" => Icons.Monitor, "documents" => Icons.FileText, "downloads" => Icons.Download, "pictures" => Icons.Image, "movies" => Icons.Video, "music" => Icons.Music, "camera" => Icons.Camera, "disk" => Icons.HardDrive, _ => Icons.Folder };
    [ObservableProperty] public partial Bitmap? Picture { get; set; }
    /// <summary>From what was seen last, until the new list is there.</summary>
    [ObservableProperty] public partial bool IsFaint { get; set; }
    internal bool Asked;
    public string Spoken => entry.IsFolder ? $"Folder {entry.Name}" : $"{entry.Name}, {Size}, {When}{(HasWhere ? ", " + where : "")}";
}

/// <summary>Something on its way here, and how it ended.</summary>
public sealed partial class ComingItem(string name) : ObservableObject
{
    public string Name { get; init; } = name;
    [ObservableProperty] public partial string Line { get; set; } = "";
    [ObservableProperty] public partial double Percent { get; set; }
    /// <summary>It moves, but nobody knows yet how far it is.</summary>
    [ObservableProperty] public partial bool IsOpen { get; set; } = true;
    [ObservableProperty] public partial bool IsOver { get; set; }
    [ObservableProperty] public partial bool HasTrouble { get; set; }
    /// <summary>It is here, whole.</summary>
    [ObservableProperty] public partial bool IsHere { get; set; }
    public bool CanStop => !IsOver && Stops is not null;
    public bool CanAgain => HasTrouble && Repeats is not null;
    partial void OnIsOverChanged(bool value) => OnPropertyChanged(nameof(CanStop));
    partial void OnHasTroubleChanged(bool value) => OnPropertyChanged(nameof(CanAgain));
    internal Action? Stops, Opens, Shows, Repeats, Leaves;
    [RelayCommand] void Stop() => Stops?.Invoke();
    [RelayCommand] void Open() { Opens?.Invoke(); Leaves?.Invoke(); }
    [RelayCommand] void Show() { Shows?.Invoke(); Leaves?.Invoke(); }
    [RelayCommand] void Again() { Leaves?.Invoke(); Repeats?.Invoke(); }
    [RelayCommand] void Leave() => Leaves?.Invoke();
}

/// <summary>A folder on the way to where one is.</summary>
public sealed partial class Crumb(string name, bool last, Action go) : ObservableObject
{
    public string Name => name;
    public bool IsLast => last;
    [RelayCommand] void Go() => go();
}

public sealed partial class FilesViewModel : ViewModelBase
{
    public const string All = "all";
    readonly AppController _app;
    readonly DeskViewModel _desk;
    FilesAsk Ask => _app.Core.FilesAsk;

    public FilesViewModel(AppController app, DeskViewModel desk)
    {
        (_app, _desk) = (app, desk);
        Sorts = [new("new", "Newest", Sorted) { IsSelected = true }, new("name", "Name", Sorted), new("size", "Size", Sorted), new("kind", "Kind", Sorted)];
        Kinds = [new("", "Everything", OfKind) { IsSelected = true }, new("photo", "Photos", OfKind), new("video", "Videos", OfKind), new("document", "Documents", OfKind), new("audio", "Music", OfKind)];
        app.Core.Space.Changed += () => Ui.Post(Refresh);
        app.Core.SpaceEngine.Abilities.Met += _ => Ui.Post(Refresh);
        app.Core.SharedFiles.Changed += () => Ui.Post(() => { if (Where == FilesHost.Self) Itself(true); });
        desk.ThingsChanged += () => Ui.Post(Refresh);
        app.Core.Files.Progress += p => Ui.Post(() => Arriving(p));
        ReceivedFiles.Removed += _ => Ui.Post(HereChanged);
        ReceivedFiles.Added += _ => Ui.Post(HereChanged);
        Ask.Fetching += f => Ui.Post(() => { if (_fetches.TryGetValue(f, out var item)) Tell(f, item); });
        Refresh();
    }

    // ---------------- the devices ----------------

    public ObservableCollection<FileDevice> Devices { get; } = new();
    /// <summary>Which one is looked through: its id, or <see cref="All"/>.</summary>
    public string Where { get; private set; } = All;
    bool _seen;

    /// <summary>Somebody can see this page: it's the one that is open, in a window that isn't put away. Out of sight it asks nobody anything by itself (§35.7).</summary>
    public Func<bool> InSight { get; init; } = () => true;
    /// <summary>Something changed out of sight: looked at again when the page is seen.</summary>
    bool _stale;
    /// <summary>How the device could be asked when its folders were asked for, and whether it went away meanwhile.</summary>
    FilesAsk.Way _way;
    bool _gone;

    /// <summary>Without anybody having pressed something.</summary>
    void Itself(bool quiet = false) { if (InSight()) Load(quiet); else _stale = true; }

    /// <summary>The window is seen again, with this page in it.</summary>
    public void Back() { if (_stale && InSight()) Load(true); }

    bool _hereSoon;
    /// <summary>Files came to this PC, or went. Many at once are one change, and the other devices aren't asked about it.</summary>
    void HereChanged()
    {
        if (_hereSoon || !IsNewest && Where != FilesHost.Self) return;
        if (!InSight()) { _stale = true; return; }
        _hereSoon = true;
        _ = Soon();
        async Task Soon()
        {
            do await Task.Delay(300); while (_newest is { IsCompleted: false });
            _hereSoon = false;
            if (!InSight()) _stale = true;
            else if (Where == FilesHost.Self) Load(true);
            else if (IsNewest) await NewestAsync(true, _now.Token, here: true);
        }
    }

    /// <summary>The page came into sight.</summary>
    public void Shown() { Refresh(); if (_stale || !_seen || Rows.Count == 0 && !IsRoots || IsNewest && Query.Length == 0) { _seen = true; Load(true); } }

    void Refresh()
    {
        var want = new List<(string Id, string Name, string Note, IReadOnlyList<DeskThing> Things, bool Here)>();
        IReadOnlyList<DeskThing> Of(string id) => _desk.All.Where(t => t.Device == id && t.Id is not "case").OrderByDescending(t => t.Hub).Take(1).ToList();
        want.Add((FilesHost.Self, "This PC", "", Of(DeskViewModel.Self), true));
        foreach (var d in _app.Core.Space.Devices.Where(d => DeskViewModel.Belongs(d, DateTimeOffset.Now)))
        {
            var way = Ask.Of(d.Id);
            want.Add((d.Id, d.Name, way == FilesAsk.Way.Away ? d.Online ? "Not linked directly" : "Away" : way == FilesAsk.Way.NeedsUpdate ? "Update H.I.B there" : "", Of(d.Id), way != FilesAsk.Way.Away));
        }
        want = [(All, "All", "", want.Where(w => w.Here).SelectMany(w => w.Things).Take(3).ToList(), true), .. want];
        for (var i = 0; i < want.Count; i++)
        {
            var w = want[i];
            if (i >= Devices.Count || Devices[i].Id != w.Id)
            {
                var old = Devices.FirstOrDefault(d => d.Id == w.Id);
                if (old is not null) Devices.Move(Devices.IndexOf(old), i); else Devices.Insert(i, new FileDevice(w.Id, Pick));
            }
            var x = Devices[i];
            (x.Name, x.Note, x.IsHere, x.IsSelected) = (w.Name, w.Note, w.Here, w.Id == Where);
            if (!x.Things.SequenceEqual(w.Things)) x.Things = w.Things;
        }
        while (Devices.Count > want.Count) Devices.RemoveAt(Devices.Count - 1);
        var can = _app.Core.Space.Devices.Where(d => d.CanReceive).ToList();
        if (!Targets.Select(t => (t.Id, t.Name)).SequenceEqual(can.Select(d => (d.Id, d.Name))))
        {
            Targets.Clear();
            Receivers.Clear();
            foreach (var d in can) { Targets.Add(new(d.Id, d.Name, id => _ = SendTo(id))); Receivers.Add(new(d.Id, d.Name, id => _ = PickAndSend(id))); }
        }
        foreach (var n in new[] { nameof(CanSend), nameof(CanSendThere), nameof(CanSendChosen) }) OnPropertyChanged(n);
        // It came, or went, while its folders were asked for.
        if (_seen && Where != All)
        {
            var way = Ask.Of(Where);
            var came = way is FilesAsk.Way.Full or FilesAsk.Way.Old && Trouble.Length > 0 && (way != _way || _gone);
            _way = way;
            if (came) Itself();
        }
        if (Where != All && Devices.All(d => d.Id != Where)) Pick(All, InSight());
    }

    string NameOf(string id) => id == FilesHost.Self ? "This PC" : _app.Core.Space.Find(id)?.Name ?? "It";

    /// <summary>To a device, from its first folders on.</summary>
    public void Pick(string id) => Pick(id, true);
    void Pick(string id, bool now)
    {
        if (id == Where && _path.Count == 0 && Query.Length == 0) { Load(); return; }
        Where = id;
        _path.Clear();
        if (id is not (All or FilesHost.Self)) _app.PreferredSendTarget = id;
        foreach (var d in Devices) d.IsSelected = d.Id == id;
        if (Query.Length > 0) _typed = Query = "";
        if (now) { Load(); return; }
        _now.Cancel();
        _stale = true;
    }

    // ---------------- where in it ----------------

    readonly List<FileEntry> _path = [];
    public ObservableCollection<Crumb> Crumbs { get; } = new();
    public ObservableCollection<FileRow> Rows { get; } = new();
    public IReadOnlyList<WordItem> Sorts { get; }
    string _sort = "new";
    CancellationTokenSource _now = new();
    string? _more;
    /// <summary>What was seen last of each folder, at most 200 lines. Never written down.</summary>
    readonly Dictionary<(string Device, string Dir, string Sort), IReadOnlyList<FileEntry>> _last = new();

    /// <summary>The folders of a device, as tiles.</summary>
    public bool IsRoots { get; private set; }
    public bool IsNewest => Where == All && Query.Length == 0;
    public bool IsSearch => Query.Trim().Length > 0;
    public bool ShowsSorts => Where != All && _path.Count > 0 && !IsSearch;
    public bool ShowsList => !IsRoots && !AsPictures;
    public bool ShowsPictures => !IsRoots && AsPictures;
    [ObservableProperty] public partial bool AsPictures { get; set; }
    bool? _asChosen;
    /// <summary>Shapes breathe where the lines will be.</summary>
    [ObservableProperty] public partial bool IsWaiting { get; set; }
    [ObservableProperty] public partial string Trouble { get; set; } = "";
    [ObservableProperty] public partial string? TroubleButton { get; set; }
    public bool HasTrouble => Trouble.Length > 0;
    public bool HasTroubleButton => TroubleButton is not null;
    partial void OnTroubleChanged(string value) => OnPropertyChanged(nameof(HasTrouble));
    partial void OnTroubleButtonChanged(string? value) => OnPropertyChanged(nameof(HasTroubleButton));
    partial void OnAsPicturesChanged(bool value) { OnPropertyChanged(nameof(ShowsList)); OnPropertyChanged(nameof(ShowsPictures)); Choose([]); }
    /// <summary>A folder of this PC, in Explorer.</summary>
    public bool CanExplore => Where == FilesHost.Self && _path.Count > 0 && !IsSearch;
    [RelayCommand] void Explore() { if (_path.Count > 0 && _app.Core.SharedFiles.OwnPath(_path[^1].Id) is { } p) PlatformShell.Open(p); }
    [RelayCommand] void TogglePictures() => _asChosen = AsPictures = !AsPictures;
    [RelayCommand] void Again() => Load();

    /// <summary>One folder up; false when it's already at the top.</summary>
    public bool Up()
    {
        if (IsSearch) { Query = ""; return true; }
        if (_path.Count == 0) return false;
        To(_path.Count - 1);
        return true;
    }

    void To(int depth) { _path.RemoveRange(depth, _path.Count - depth); Load(); }
    void Sorted(string by) { _sort = by; foreach (var s in Sorts) s.IsSelected = s.Id == by; Load(); }

    void Here()
    {
        Crumbs.Clear();
        if (Where != All)
        {
            Crumbs.Add(new(NameOf(Where), _path.Count == 0, () => To(0)));
            for (var i = 0; i < _path.Count; i++) { var depth = i + 1; Crumbs.Add(new(_path[i].Name, depth == _path.Count, () => To(depth))); }
        }
        foreach (var n in new[] { nameof(Where), nameof(IsRoots), nameof(IsNewest), nameof(IsSearch), nameof(ShowsSorts), nameof(CanExplore), nameof(ShowsList), nameof(ShowsPictures), nameof(Hint), nameof(Title), nameof(CanSend), nameof(CanSendThere) }) OnPropertyChanged(n);
    }

    public string Title => IsSearch ? "Found" : "Newest on your devices";
    public string Hint => Where == All ? "Search all your devices" : _path.Count > 0 ? "Search in " + _path[^1].Name : Where == FilesHost.Self ? "Search this PC" : "Search " + NameOf(Where);

    /// <param name="quiet">What's there stays until the new is; no shapes.</param>
    void Load(bool quiet = false)
    {
        _now.Cancel();
        _now = new();
        var ct = _now.Token;
        (Trouble, TroubleButton, _more, IsWaiting) = ("", null, null, false);
        (_stale, _gone, _newest) = (false, false, null);
        if (Where != All) _way = Ask.Of(Where);
        foreach (var d in Devices) d.IsLooking = false;
        Choose([]);
        _asChosen = quiet ? _asChosen : null;
        if (IsSearch) { _ = SearchAsync(ct); return; }
        IsRoots = Where != All && _path.Count == 0;
        Here();
        if (Where == All) _newest = NewestAsync(quiet, ct); else _ = FolderAsync(quiet, ct);
    }

    /// <summary>After 150 ms, not sooner: most lists are there by then.</summary>
    async Task Wait(CancellationToken ct) { try { await Task.Delay(150, ct); if (!ct.IsCancellationRequested) IsWaiting = true; } catch (OperationCanceledException) { } }

    /// <summary>It came: no shapes now, and none 150 ms after it began either.</summary>
    void Came(CancellationTokenSource waiting) { try { waiting.Cancel(); } catch (ObjectDisposedException) { /* a late part of a search that is over */ } IsWaiting = false; }

    async Task FolderAsync(bool quiet, CancellationToken ct, bool again = false)
    {
        var (device, dir) = (Where, _path.Count == 0 ? "" : _path[^1].Id);
        var key = (device, dir, _sort);
        var way = Ask.Of(device);
        if (way is FilesAsk.Way.Away or FilesAsk.Way.NeedsUpdate)
        {
            Rows.Clear();
            Trouble = way == FilesAsk.Way.NeedsUpdate ? $"Update H.I.B on {NameOf(device)} to see its files" : $"{NameOf(device)} is away";
            return;
        }
        if (_last.TryGetValue(key, out var had)) Show(had, faint: true); else if (!quiet) Rows.Clear();
        using var got = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (Rows.Count == 0) _ = Wait(got.Token);
        var a = dir.Length == 0 ? await Ask.RootsAsync(device, ct) : await Ask.ListAsync(device, dir, _sort, null, ct);
        if (ct.IsCancellationRequested) return;
        Came(got);
        if (a.Why == "forgotten" && !again)
        {
            // It was away for long: its folders have other names for us now. The same way again, by what they're called.
            var names = _path.Select(p => p.Name).ToList();
            _path.Clear();
            var at = (await Ask.RootsAsync(device, ct)).Items;
            foreach (var n in names)
            {
                if (at.FirstOrDefault(i => i.IsFolder && i.Name == n) is not { } next || ct.IsCancellationRequested) break;
                _path.Add(next);
                if (_path.Count < names.Count) at = (await Ask.ListAsync(device, next.Id, "name", null, ct)).Items;
            }
            if (ct.IsCancellationRequested) return;
            IsRoots = _path.Count == 0;
            Here();
            await FolderAsync(quiet, ct, true);
            return;
        }
        if (!a.Ok) { Rows.Clear(); Say(a, NameOf(device)); return; }
        _last[key] = a.Items.Take(200).ToList();
        _more = a.More;
        Show(a.Items, faint: false);
        if (Rows.Count == 0) Trouble = dir.Length == 0 ? device == FilesHost.Self ? "Choose which folders H.I.B shows in Settings" : $"{NameOf(device)} doesn't show any folders" : "Nothing in here";
        // A folder that is mostly pictures shows them.
        else if (dir.Length > 0) AsPictures = _asChosen ?? a.Items.Count(i => i.Kind is "photo" or "video") > a.Items.Count(i => !i.IsFolder) * 0.6 && a.Items.Count(i => i.Kind is "photo" or "video") >= 6;
        else AsPictures = false;
    }

    /// <summary>The list goes on where it stopped. The view asks when the end comes into sight.</summary>
    public async Task MoreAsync()
    {
        if (_more is not { } more || _path.Count == 0) return;
        _more = null;
        var ct = _now.Token;
        var a = await Ask.ListAsync(Where, _path[^1].Id, _sort, more, ct);
        if (ct.IsCancellationRequested) return;
        if (a.Why == "forgotten") { Load(true); return; }
        if (!a.Ok) return;
        _more = a.More;
        foreach (var i in a.Items) Rows.Add(new(i, ""));
    }
    public bool HasMore => _more is not null;

    void Show(IReadOnlyList<FileEntry> items, bool faint)
    {
        // Lines that are the same stay as they are, with their pictures.
        for (var i = 0; i < items.Count; i++)
        {
            if (i < Rows.Count && Rows[i].Entry == items[i]) { Rows[i].IsFaint = faint; continue; }
            var row = Rows.FirstOrDefault(r => r.Entry == items[i]) is { } moved && Rows.IndexOf(moved) > i ? moved : null;
            if (row is not null) Rows.Move(Rows.IndexOf(row), i); else Rows.Insert(i, row = new(items[i], items[i].Where));
            row.IsFaint = faint;
        }
        while (Rows.Count > items.Count) Rows.RemoveAt(Rows.Count - 1);
    }

    void Say(FileAnswer a, string name)
    {
        _gone = a.Why == "gone";
        (Trouble, TroubleButton) = a.Why switch
        {
            "off" => ($"{name} doesn't show its files to other devices", (string?)null),
            "gone" => ($"{name} is away", "Again"),
            "silent" => ($"{name} doesn't answer", "Again"),
            "locked" => ($"{name} has to allow this folder first", "Again"),
            "notFound" or "forgotten" => ("This folder isn't there any more", null),
            "denied" => ($"{name} keeps this to itself", null),
            "stopped" => ("", null),
            _ => ("That didn't work", "Again"),
        };
    }

    // ---------------- the newest of all ----------------

    /// <summary>The last time all of them were asked.</summary>
    Task? _newest;

    /// <param name="here">Only what is on this PC is looked at again; the others' stay as they are.</param>
    async Task NewestAsync(bool quiet, CancellationToken ct, bool here = false)
    {
        using var got = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!here)
        {
            AsPictures = false;
            if (!quiet || Rows.Any(r => r.Entry.Device.Length == 0)) Rows.Clear();
            if (Rows.Count == 0) _ = Wait(got.Token);
        }
        var all = here ? Rows.Select(r => r.Entry).Where(e => e.Device != FilesHost.Self).ToList() : [];
        void Put() => Show(all.OrderByDescending(i => i.Changed).DistinctBy(i => (i.Device, i.Id)).Take(60).ToList(), false);
        await Task.WhenAll(Devices.Where(d => d.Id != All && (!here || d.Id == FilesHost.Self) && Ask.Of(d.Id) is FilesAsk.Way.Full or FilesAsk.Way.Old).Select(async d =>
        {
            var roots = (await Ask.RootsAsync(d.Id, ct)).Items.Where(r => r is { Locked: false, Icon: "downloads" or "desktop" or "documents" or "camera" or "pictures" });
            foreach (var r in roots)
            {
                var found = await Ask.ListAsync(d.Id, r.Id, "new", null, ct);
                if (ct.IsCancellationRequested) return;
                all.AddRange(found.Items.Where(i => !i.IsFolder).Take(20).Select(i => i with { Where = $"{NameOf(d.Id)} · {r.Name}" }));
                if (here) continue;
                Came(got);
                Put();
            }
        }));
        if (ct.IsCancellationRequested) return;
        if (here) { Put(); if (Rows.Count > 0) Trouble = ""; }
        Came(got);
        if (Rows.Count == 0) Trouble = "What's new on your devices shows here";
    }

    // ---------------- searching ----------------

    /// <summary>What's typed.</summary>
    [ObservableProperty] public partial string Query { get; set; } = "";
    public IReadOnlyList<WordItem> Kinds { get; }
    string _kind = "", _typed = "";

    void OfKind(string kind) { _kind = kind; foreach (var k in Kinds) k.IsSelected = k.Id == kind; if (IsSearch) Load(); }

    partial void OnQueryChanged(string value)
    {
        if (value.Trim() == _typed) return;
        _typed = value.Trim();
        // While typing goes on, one question is enough.
        _ = Later();
        async Task Later()
        {
            var mine = _typed;
            await Task.Delay(mine.Length == 0 ? 0 : 220);
            if (mine == _typed) Load();
        }
    }

    async Task SearchAsync(CancellationToken ct)
    {
        (IsRoots, AsPictures) = (false, false);
        Here();
        Rows.Clear();
        using var got = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = Wait(got.Token);
        var text = _typed;
        var kind = _kind.Length > 0 ? _kind : null;
        var ranks = new Dictionary<FileRow, int>();
        var who = Devices.Where(d => d.Id != All && (Where == All || d.Id == Where) && Ask.Of(d.Id) is FilesAsk.Way.Full or FilesAsk.Way.Old).ToList();
        void Add(string device, IReadOnlyList<FileEntry> items)
        {
            if (ct.IsCancellationRequested) return;
            foreach (var i in items)
            {
                var place = (Where == All ? NameOf(device) + (i.Where.Length > 0 ? " · " : "") : "") + i.Where;
                var row = new FileRow(i, place);
                if (i.Picture is not null) row.Picture = ImageUtil.FromBytes(i.Picture);
                var rank = FileWords.Rank(i.Name, text);
                ranks[row] = rank;
                // Begins with it, then a word in it does, then the rest; among equals the newest.
                var at = 0;
                while (at < Rows.Count && (ranks[Rows[at]] < rank || ranks[Rows[at]] == rank && Rows[at].Entry.Changed >= i.Changed)) at++;
                Rows.Insert(at, row);
            }
            if (Rows.Count > 0) Came(got);
        }
        var wrong = await Task.WhenAll(who.Select(async d =>
        {
            d.IsLooking = true;
            var a = await Ask.SearchAsync(d.Id, text, kind, Where != All && _path.Count > 0 ? _path[^1].Id : null, p => Ui.Post(() => Add(d.Id, p.Items)), ct);
            if (!ct.IsCancellationRequested) d.IsLooking = false;
            return a;
        }));
        // The last parts were posted before their question ended.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        if (ct.IsCancellationRequested) return;
        Came(got);
        if (Rows.Count > 0) return;
        if (wrong.Length > 0 && wrong.All(a => !a.Ok)) Say(wrong[0], who.Count == 1 ? who[0].Name : "That");
        else Trouble = who.Count == 0 ? $"{NameOf(Where)} can't be searched now" : $"Nothing called “{text}”";
    }

    // ---------------- small pictures ----------------

    static readonly Dictionary<(string Device, string Id, DateTime Time, int Side), LinkedListNode<((string, string, DateTime, int) Key, Bitmap Picture)>> Pictures = new();
    static readonly LinkedList<((string, string, DateTime, int) Key, Bitmap Picture)> Used = new();
    static long _bytes;

    static void Keep((string, string, DateTime, int) key, Bitmap b)
    {
        if (Pictures.ContainsKey(key)) return;
        Pictures[key] = Used.AddLast((key, b));
        _bytes += Weight(b);
        while (_bytes > 60_000_000 && Used.First is { } old) { Used.RemoveFirst(); Pictures.Remove(old.Value.Key); _bytes -= Weight(old.Value.Picture); }
        static long Weight(Bitmap b) => (long)b.PixelSize.Width * b.PixelSize.Height * 4;
    }

    /// <summary>These lines are in sight, and scrolling has come to rest.</summary>
    public void Seen(IReadOnlyList<FileRow> rows)
    {
        var side = AsPictures ? 256 : 96;
        var ct = _now.Token;
        foreach (var g in rows.Where(r => r is { Picture: null, Asked: false, Entry: { IsFolder: false, Cloud: false, Kind: "photo" or "video" or "document" } }).GroupBy(r => r.Entry.Device))
        {
            var ask = new List<FileRow>();
            foreach (var r in g)
            {
                if (Pictures.TryGetValue((g.Key, r.Entry.Id, r.Entry.Changed, side), out var had)) { Used.Remove(had); Used.AddLast(had); r.Picture = had.Value.Picture; }
                else { r.Asked = true; ask.Add(r); }
            }
            foreach (var some in ask.Chunk(24))
                _ = Ask.ThumbsAsync(g.Key, some.Select(r => r.Entry.Id).ToList(), side, p =>
                {
                    // Unpacked beside; shown here.
                    if (ImageUtil.FromBytes(p.Image) is not { } b) return;
                    Ui.Post(() => { if (some.FirstOrDefault(r => r.Entry.Id == p.File) is { } r) { r.Picture = b; Keep((g.Key, r.Entry.Id, r.Entry.Changed, side), b); } });
                }, ct).ContinueWith(t => { if (!t.IsCompletedSuccessfully || !t.Result.Ok) Ui.Post(() => { foreach (var r in some) r.Asked = false; }); }, TaskScheduler.Default);
        }
    }

    // ---------------- what is chosen, and what can be done with it ----------------

    public IReadOnlyList<FileRow> Chosen { get; private set; } = [];
    public bool HasChosen => Chosen.Count > 0;
    FileRow? One => Chosen.Count == 1 ? Chosen[0] : null;
    bool Mine => Chosen.Count > 0 && Chosen.All(c => c.Entry.Device == FilesHost.Self);
    /// <summary>All on one device: a fetch or a send is one question.</summary>
    public string ChosenName => One?.Name ?? $"{Chosen.Count} chosen";
    public string ChosenLine => One is { } o ? string.Join(" · ", new[] { o.Size, o.When, NameOf(o.Entry.Device) }.Where(s => s.Length > 0)) : AppController.FormatSize(Chosen.Sum(c => c.Entry.Size));
    public bool CanOpen => One is { } o && (o.IsFolder || o.Entry.Device == FilesHost.Self || AgentFiles.MayOpen(o.Name));
    public bool CanKeep => HasChosen && !Mine;
    public bool CanShowHere => One is not null && Mine;
    /// <summary>"Open on Laptop".</summary>
    public string? ThereLabel => One is { } o && !Mine && Ask.Of(o.Entry.Device) == FilesAsk.Way.Full && !_noThere.Contains(o.Entry.Device) && (o.IsFolder || o.Entry.Kind is "photo" or "video" or "audio" or "document") ? "Open on " + NameOf(o.Entry.Device) : null;
    public bool HasThere => ThereLabel is not null;
    public bool CanSendChosen => HasChosen && Targets.Count > 0;
    readonly HashSet<string> _noThere = [];

    public void Choose(IReadOnlyList<FileRow> rows)
    {
        if (rows.SequenceEqual(Chosen)) return;
        Chosen = rows;
        foreach (var n in new[] { nameof(Chosen), nameof(HasChosen), nameof(ChosenName), nameof(ChosenLine), nameof(CanOpen), nameof(CanKeep), nameof(CanShowHere), nameof(ThereLabel), nameof(HasThere), nameof(CanSendChosen) }) OnPropertyChanged(n);
        if (rows.Count == 0) Unchosen?.Invoke();
    }
    /// <summary>The list lets go of what was chosen.</summary>
    public event Action? Unchosen;
    [RelayCommand] void LetGo() => Choose([]);

    /// <summary>A double press or Enter: into a folder, or the file opens on this PC.</summary>
    public void Open(FileRow r)
    {
        if (r.Entry.Locked) { Trouble = $"{NameOf(r.Entry.Device)} has to allow this folder first"; return; }
        if (r.IsFolder)
        {
            if (Where == All || IsSearch) { Where = r.Entry.Device; foreach (var d in Devices) d.IsSelected = d.Id == Where; _path.Clear(); }
            _path.Add(r.Entry);
            _typed = Query = "";
            Load();
        }
        else if (r.Entry.Device == FilesHost.Self) { if (_app.Core.SharedFiles.OwnPath(r.Entry.Id) is { } p) PlatformShell.Open(p); else Load(true); }
        else Fetch([r.Entry], open: true);
    }

    [RelayCommand] void OpenChosen() { if (One is { } o) Open(o); }
    [RelayCommand] void ShowChosen() { if (One is { } o && _app.Core.SharedFiles.OwnPath(o.Entry.Id) is { } p) PlatformShell.RevealInFolder(p); }
    [RelayCommand] void KeepChosen() { foreach (var g in Chosen.GroupBy(c => c.Entry.Device).ToList()) if (g.Key != FilesHost.Self) foreach (var some in g.Select(c => c.Entry).Chunk(FilesHost.MostFetched)) Fetch(some, open: false); Choose([]); }

    [RelayCommand]
    async Task OpenThere()
    {
        if (One is not { } o) return;
        var name = NameOf(o.Entry.Device);
        var item = Add(new(o.Name) { Line = $"Opening on {name}…" });
        var a = await Ask.ThereAsync(o.Entry, true);
        if (a.Unknown) { _noThere.Add(o.Entry.Device); OnPropertyChanged(nameof(HasThere)); }
        End(item, a.Ok ? $"Open on {name}" : a.Why switch { "locked" => $"{name} is locked", "notFound" => "It isn't there any more", "silent" => $"{name} doesn't answer", "gone" => $"{name} is away", _ => $"{name} couldn't open it" }, !a.Ok);
    }

    /// <summary>The files that are on this PC already, for dragging out of the window.</summary>
    public IReadOnlyList<string> Paths(FileRow row) => (Chosen.Contains(row) ? Chosen : [row]).Where(r => !r.IsFolder && r.Entry.Device == FilesHost.Self).Select(r => _app.Core.SharedFiles.OwnPath(r.Entry.Id)).OfType<string>().ToList();

    // ---------------- sending ----------------

    /// <summary>"Send to…": where what's chosen can go, and where files picked here can.</summary>
    public ObservableCollection<WordItem> Targets { get; } = new();
    public ObservableCollection<WordItem> Receivers { get; } = new();
    public bool CanSend => Where is All or FilesHost.Self && Targets.Count > 0;
    public bool CanSendThere => Where is not (All or FilesHost.Self) && Targets.Any(t => t.Id == Where);
    [RelayCommand] Task SendThere() => PickAndSend(Where);

    /// <summary>Files from this PC to the device whose page this is, or the one that's chosen.</summary>
    public async Task PickAndSend(string to)
    {
        if (_app.Core.Space.Find(to) is not { } d) return;
        var paths = await SpaceActions.PickFilesAsync(_app, "Send to " + d.Name);
        if (paths.Count > 0) await SpaceActions.SendFilesAsync(_app, d, paths);
    }

    /// <summary>What's chosen, to one of the devices: straight from where it is when that device can reach it.</summary>
    async Task SendTo(string to)
    {
        if (!HasChosen || _app.Core.Space.Find(to) is not { } target) return;
        var chosen = Chosen;
        Choose([]);
        foreach (var g in chosen.GroupBy(c => c.Entry.Device))
        {
            if (g.Key == FilesHost.Self)
            {
                var paths = g.Select(r => _app.Core.SharedFiles.OwnPath(r.Entry.Id)).OfType<string>().ToList();
                if (g.Count() - paths.Count is > 0 and var no) End(Add(new(no == 1 ? "1 file" : $"{no} files")), "Not on this PC any more", true);
                if (paths.Count > 0) _ = SpaceActions.SendFilesAsync(_app, target, paths);
                continue;
            }
            if (g.Key != to) await HandOn(target, g.Key, g.Select(c => c.Entry).ToList());
        }
    }

    /// <summary>From that device straight to another one, as many at once as one question may name. What didn't get there goes by way of this PC.</summary>
    async Task HandOn(SpaceDevice target, string from, IReadOnlyList<FileEntry> files)
    {
        var item = Add(new(files.Count == 1 ? files[0].Name : $"{files.Count} files") { Line = $"From {NameOf(from)} to {target.Name}…" });
        var left = new List<FileEntry>();
        var asked = 0;
        foreach (var some in files.Chunk(FilesHost.MostFetched))
        {
            var a = Ask.Of(from) == FilesAsk.Way.Full ? await Ask.HandOnAsync(from, some, target.Id) : new(false, "failed");
            left.AddRange(a.Ok ? some.Where(f => a.Missing.Contains(f.Id)) : some);
            asked += some.Length;
            if (asked < files.Count) item.Line = $"From {NameOf(from)} to {target.Name}, {asked - left.Count} of {files.Count}";
        }
        var there = files.Count - left.Count;
        if (left.Count == 0) { End(item, files.Count == 1 ? $"It's on {target.Name}" : $"They're on {target.Name}", false); return; }
        if (there > 0) End(item, $"{there} of {files.Count} are on {target.Name}", false); else item.Leaves?.Invoke();
        await ByWayOfHere(target, left);
    }

    async Task ByWayOfHere(SpaceDevice target, IReadOnlyList<FileEntry> files)
    {
        foreach (var some in files.Chunk(FilesHost.MostFetched))
        {
            var f = Fetch(some, open: false, again: rest => _ = ByWayOfHere(target, rest));
            await f.Finished;
            // What came goes on, also when not everything did: the line says which didn't, and has "Again".
            if (f.Why == "stopped") return;
            if (!f.Here.IsEmpty) await SpaceActions.SendFilesAsync(_app, target, f.Here.Values.ToList());
        }
    }

    // ---------------- on their way ----------------

    public ObservableCollection<ComingItem> Coming { get; } = new();
    public bool HasComing => Coming.Count > 0;
    readonly Dictionary<FileFetch, ComingItem> _fetches = new();
    readonly Dictionary<string, ComingItem> _others = new();

    ComingItem Add(ComingItem item)
    {
        item.Leaves = () => { Coming.Remove(item); OnPropertyChanged(nameof(HasComing)); };
        Coming.Insert(0, item);
        while (Coming.Count > 4 && Coming.LastOrDefault(c => c.IsOver) is { } old) Coming.Remove(old);
        OnPropertyChanged(nameof(HasComing));
        return item;
    }

    void End(ComingItem item, string line, bool trouble)
    {
        (item.Line, item.IsOpen, item.IsOver, item.HasTrouble) = (line, false, true, trouble);
        _ = Task.Delay(trouble ? 15000 : 9000).ContinueWith(_ => Ui.Post(() => item.Leaves?.Invoke()), TaskScheduler.Default);
    }

    FileFetch Fetch(IReadOnlyList<FileEntry> files, bool open, Action<IReadOnlyList<FileEntry>>? again = null)
    {
        var f = Ask.Fetch(files);
        var item = _fetches[f] = Add(new(f.Name) { Line = $"From {NameOf(f.Device)}…" });
        item.Stops = f.Stop;
        item.Repeats = () => { var rest = files.Where(x => !f.Here.ContainsKey(x.Id)).ToList(); if (again is null) Fetch(rest, open); else again(rest); };
        item.Opens = () => { if (f.Here.Values.FirstOrDefault() is { } p) PlatformShell.Open(f.Here.Count == 1 && AgentFiles.MayOpen(p) ? p : Path.GetDirectoryName(p)!); };
        item.Shows = () => { if (f.Here.Values.FirstOrDefault() is { } p) PlatformShell.RevealInFolder(p); };
        // Only what is known to be harmless opens by itself.
        if (open) _ = f.Finished.ContinueWith(t => { if (t.Result && f.Here.Values.FirstOrDefault() is { } p && AgentFiles.MayOpen(p)) Ui.Post(() => { PlatformShell.Open(p); item.Leaves?.Invoke(); }); }, TaskScheduler.Default);
        if (f.IsOver) Tell(f, item);
        return f;
    }

    static string Are(int n) => n == 1 ? "1 is here" : $"{n} are here";

    void Tell(FileFetch f, ComingItem item)
    {
        var from = NameOf(f.Device);
        if (!f.IsOver)
        {
            item.IsOpen = f.Done is null;
            item.Percent = f.Done is { } d ? d * 100 : f.Making ?? 0;
            item.Line = f.Making is { } m ? m == 0 ? $"{from} packs it…" : $"{from} packs it, {m}%" : f.Done is { } x ? $"From {from}, {Math.Floor(x * 100)}%" : $"From {from}…";
            if (f.Making is > 0) item.IsOpen = false;
            return;
        }
        if (item.IsOver) return;
        _fetches.Remove(f);
        item.IsHere = f.Here.Count > 0;
        End(item, f.Why switch
        {
            null => $"Here, from {from}",
            "stopped" => "Stopped",
            "notFound" or "forgotten" when f.Here.Count > 0 => $"{Are(f.Here.Count)}, the others are gone from {from}",
            "failed" or "silent" or "gone" or "off" when f.Here.Count > 0 => $"{Are(f.Here.Count)}, the others didn't come",
            "notFound" or "forgotten" => $"It isn't on {from} any more",
            "denied" => $"{from} keeps this to itself",
            "cloud" => $"It's only in {from}'s cloud",
            "tooBig" => "Too much for one go",
            "gone" => $"{from} went away",
            "silent" => $"{from} doesn't answer",
            "off" => $"{from} doesn't show its files any more",
            _ => "That didn't work",
        }, f.Why is not (null or "stopped"));
    }

    /// <summary>Something that wasn't asked for on this page: a flick, a picture from the phone.</summary>
    void Arriving(TransferProgress p)
    {
        if (p.FilesId is not null || p.Id.StartsWith("hibfetch-", StringComparison.Ordinal)) return;
        if (!_others.TryGetValue(p.Id, out var item))
        {
            if (p.Done) return;
            _others[p.Id] = item = Add(new(p.Name));
        }
        (item.IsOpen, item.Percent) = (p.Size <= 0, p.Size > 0 ? 100.0 * p.Received / p.Size : 0);
        item.Line = $"{AppController.FormatSize(p.Received)} of {AppController.FormatSize(p.Size)}";
        if (!p.Done) return;
        _others.Remove(p.Id);
        End(item, p.Failed ? "It didn't arrive" : "Here", p.Failed);
    }

    // ---------------- words ----------------

    /// <summary>"14:20" today, "Yesterday", "Monday" within a week, "3 Dec", "3 Dec 2025".</summary>
    public static string Day(DateTime t, DateTime now)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var days = (now.Date - t.Date).TotalDays;
        return days switch { < 0 => t.ToString("d MMM yyyy", c), 0 => t.ToString("HH:mm", c), 1 => "Yesterday", < 7 => t.ToString("dddd", c), _ => t.ToString(t.Year == now.Year ? "d MMM" : "d MMM yyyy", c) };
    }
}
