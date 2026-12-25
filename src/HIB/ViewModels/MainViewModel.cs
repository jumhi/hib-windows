using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Space;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>A place in the bar at the top.</summary>
public sealed partial class NavItem(string key, string title, string iconPath) : ObservableObject
{
    public string Key => key;
    public string Title => title;
    /// <summary>Lucide path data (24×24) for <see cref="HIB.Views.Controls.Icon"/>.</summary>
    public string IconPath => iconPath;
    [ObservableProperty] public partial string? Badge { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public bool HasBadge => !string.IsNullOrEmpty(Badge);
    public string Spoken => HasBadge ? $"{Title}, {Badge} new" : Title;
    partial void OnBadgeChanged(string? value) { OnPropertyChanged(nameof(HasBadge)); OnPropertyChanged(nameof(Spoken)); }
}

/// <summary>One of the nine pages in Settings' list.</summary>
public sealed partial class AreaItem(Area area) : ObservableObject
{
    public Area Area => area;
    public string Title => area.Title;
    public string Hint => area.Hint;
    public string IconPath => area.Icon;
    public Avalonia.Media.IBrush Tint { get; } = Avalonia.Media.Brush.Parse(area.Tint);
    [ObservableProperty] public partial bool IsSelected { get; set; }
    /// <summary>The search found nothing on this page.</summary>
    [ObservableProperty] public partial bool HasNone { get; set; }
    public double Shine => HasNone ? 0.45 : 1;
    partial void OnHasNoneChanged(bool value) => OnPropertyChanged(nameof(Shine));
}

/// <summary>A page made of lines.</summary>
public sealed class RowsViewModel : ViewModelBase
{
    public RowsViewModel(IReadOnlyList<RowGroup> groups) { Groups = new(groups); Refresh(); }
    public ObservableCollection<RowGroup> Groups { get; }
    public void Refresh() { foreach (var g in Groups) g.Refresh(); }
}

/// <summary>What the search in Settings found.</summary>
public sealed class FoundViewModel(string text, IReadOnlyList<RowGroup> groups) : ViewModelBase
{
    public ObservableCollection<RowGroup> Groups { get; } = new(groups);
    public bool IsEmpty => Groups.Count == 0;
    public string EmptyText => $"Nothing here is called “{text}”. Try another word.";
}

public sealed class LogViewModel(SettingsViewModel settings) : ViewModelBase { public SettingsViewModel S => settings; }
public sealed class KeysViewModel(SettingsViewModel settings) : ViewModelBase { public SettingsViewModel S => settings; }

/// <summary>Where the window stands: at the whole desk, at one device with a page beside it, or at a wide page.</summary>
public enum Stand { Desk, Beside, Wide }

/// <summary>
/// The main window: the desk, and the pages that open from it. Back always goes one step out and ends at the desk: a page opened from a
/// device goes back to the device, one opened from Settings goes back to its page in Settings.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    readonly AppController _app;
    readonly Dictionary<string, object> _pages = new();
    readonly DispatcherTimer _tick;
    string _place = "desk";
    string? _from;
    (string Text, string? Button, Action? Run, DateTime Until)? _said;

    public MainViewModel(AppController app)
    {
        _app = app;
        var core = app.Core;
        Home = new HomeViewModel(app);
        Notifications = new NotificationsViewModel(app);
        Apps = new AppsViewModel(app);
        Devices = new DevicesViewModel(app);
        Settings = new SettingsViewModel(app);
        Pair = new PairViewModel(app);
        Home.RecentApps = Apps.Recent;
        // The phone's "mute" quick action and Settings › Messages are the same switch.
        Home.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HomeViewModel.IsSilenced)) Settings.NotificationToasts = !Home.IsSilenced; };
        Settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsViewModel.NotificationToasts)) Home.IsSilenced = !Settings.NotificationToasts; };
        Desk = new DeskViewModel(app, Navigate) { Plays = core.Music.Plays };
        Music = new MusicViewModel(app);
        app.Assistant.ShowsPermissions = () => ShowsPermissions;
        Catalog = new SettingsCatalog(app, Settings, Notifications, Navigate, t => Say(t));
        Abilities = new PcAbilities(this, app);
        core.Assistant.Host.Abilities = Abilities.Host;
        Anywhere = new AnywhereViewModel(app, this);

        Tabs.Add(new NavItem("desk", "Desk", Icons.MonitorSmartphone));
        Tabs.Add(new NavItem("notifications", "Notifications", Icons.Bell));
        Tabs.Add(new NavItem("apps", "Apps", Icons.LayoutGrid));
        Tabs.Add(new NavItem("files", "Files", Icons.Folder));
        if (app.Features is { } mine)
        {
            Tabs.Add(new NavItem("agent", "Assistant", Icons.Bot));
            mine.Talk.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(HIB.Features.PhoneAgent.TalkSession.Phase) or nameof(HIB.Features.PhoneAgent.TalkSession.IsMuted)) Ui.Post(RefreshNews); };
        }
        Tabs.Add(new NavItem("settings", "Settings", Icons.Settings));
        foreach (var a in ViewModels.Area.All.Where(a => a.Id is not (AreaId.Screen or AreaId.Sound or AreaId.Lock) || app.Features is not null)) Areas.Add(new AreaItem(a));

        Notifications.CountChanged += c => Tab("notifications").Badge = c > 0 ? (c > 99 ? "99+" : c.ToString()) : null;

        app.Navigate = Navigate;
        core.Link.ConnectionChanged += (_, _) => Ui.Post(RefreshStatus);
        core.Link.DeviceUpdated += (_, _) => Ui.Post(RefreshStatus);
        core.Space.Changed += () => Ui.Post(RefreshPage);
        core.Roam.Changed += () => Ui.Post(RefreshPage);
        core.Roam.MonitorStateChanged += () => Ui.Post(RefreshPage);
        core.Remote.StateChanged += () => Ui.Post(RefreshPage);
        core.Remote.SessionChanged += _ => Ui.Post(RefreshPage);
        core.Camera.Changed += () => Ui.Post(RefreshPage);
        core.Hub.NowPlayingChanged += _ => Ui.Post(RefreshPage);
        app.DeskSays += (_, _, _) => Ui.Post(RefreshPage);
        app.Desk.Changed += () => Ui.Post(RebuildLists);
        core.Style.Changed += (keys, _) => { if (keys.Any(k => k.StartsWith("hide."))) Ui.Post(RebuildLists); };
        app.Anywhere.Changed += () => Ui.Post(RefreshPage);
        core.SharedFiles.Changed += () => Ui.Post(() => { if (_place == "shown") CurrentContent = new RowsViewModel(Catalog.Shown()); else RefreshPage(); });
        app.Updates.Changed += () => Ui.Post(RefreshPage);
        app.Next.ActionsOf = id => new DevicePageViewModel(this, app, id).Everything();
        app.Next.Changed += () => Ui.Post(ShowNext);
        ShowNext();
        Notifications.CountChanged += _ => RefreshPage();
        if (app.Features is { } f)
        {
            foreach (var n in new System.ComponentModel.INotifyPropertyChanged[] { f.Adb, f.Launcher, f.Mirror, f.Audio, f.Camera, f.Ring, f.FindMy, f.Agent })
                n.PropertyChanged += (_, _) => Ui.Post(RefreshPage);
        }
        // Things that say nothing when they change (a file moved, a line that ran out) are read again now and then, only while seen.
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _tick.Tick += (_, _) => { if (app.MainWindow is { IsVisible: true, IsActive: true }) { RefreshPage(); _ = app.Anywhere.LookAsync(); } };
        _tick.Start();

        RefreshStatus();
        // Without a phone yet, how to add one stands beside the desk.
        Navigate(IsPaired ? "desk" : "pair");
    }

    public HomeViewModel Home { get; }
    public NotificationsViewModel Notifications { get; }
    public AppsViewModel Apps { get; }
    public DevicesViewModel Devices { get; }
    public SettingsViewModel Settings { get; }
    public PairViewModel Pair { get; }
    public DeskViewModel Desk { get; }
    /// <summary>What plays, in its bubble on the desk.</summary>
    public MusicViewModel Music { get; }
    /// <summary>The look all devices share.</summary>
    public HIB.Core.Look.StyleHost Style => _app.Core.Style;
    public SettingsCatalog Catalog { get; }
    /// <summary>All of H.I.B here, for the assistant.</summary>
    public PcAbilities Abilities { get; }
    public AnywhereViewModel Anywhere { get; }

    /// <summary>The bar at the top.</summary>
    public ObservableCollection<NavItem> Tabs { get; } = new();
    /// <summary>The nine pages of Settings.</summary>
    public ObservableCollection<AreaItem> Areas { get; } = new();

    [ObservableProperty] public partial Stand Stand { get; set; }
    /// <summary>The device the window is at; null at the whole desk.</summary>
    [ObservableProperty] public partial string? AtDevice { get; set; }
    [ObservableProperty] public partial object? CurrentContent { get; set; }
    /// <summary>The page's name, when the page doesn't say it itself.</summary>
    [ObservableProperty] public partial string? PageTitle { get; set; }
    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsPaired { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "Waiting for phone";
    [ObservableProperty] public partial string DesktopName { get; set; } = "";
    /// <summary>What's typed in Settings' search.</summary>
    [ObservableProperty] public partial string SettingsQuery { get; set; } = "";
    /// <summary>What can be carried on, and what you usually do now.</summary>
    public ObservableCollection<NextItem> Next { get; } = new();
    public bool HasNext => Next.Count > 0;
    void ShowNext()
    {
        for (var i = 0; i < _app.Next.Items.Count; i++)
            if (i >= Next.Count) Next.Add(_app.Next.Items[i]); else if (!Next[i].Equals(_app.Next.Items[i])) Next[i] = _app.Next.Items[i];
        while (Next.Count > _app.Next.Items.Count) Next.RemoveAt(Next.Count - 1);
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(ShowsHint));
    }

    /// <summary>What's typed in the desk's ask bar.</summary>
    [ObservableProperty] public partial string Ask { get; set; } = "";
    public Bitmap? AppIcon { get; } = ImageUtil.AppIcon();
    public string VersionText => "H.I.B v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?");

    public string Place => _place;
    /// <summary>
    /// What the assistant may do, or its question, is on screen: only a person's own hand counts then (SPACE.md §20.4). Read from any thread.
    /// </summary>
    public bool ShowsPermissions => _app.Features is { Agent.PendingConfirmation: not null } || _place is "s.assistant" or "agent.key" or "agent.memory" or "remote" || _app.Comparing is { IsVisible: true }
                                    || CurrentContent is FoundViewModel f && f.Groups.Any(g => g.Title == ViewModels.Area.Of(AreaId.Assistant).Title);
    public bool IsDesk => Stand == Stand.Desk && !IsArranging;
    /// <summary>The desk, with everything on it free to be put somewhere else.</summary>
    public bool IsArranging { get; private set; }
    [RelayCommand] void TidyUp() => Style.TidyUp();
    public bool IsBeside => Stand == Stand.Beside;
    public bool IsWide => Stand == Stand.Wide;
    public bool HasPage => Stand != Stand.Desk;
    public bool CanGoBack => Stand != Stand.Desk || IsArranging;
    public bool HasTitle => PageTitle is not null;
    public bool IsSettings { get; private set; }
    /// <summary>How the desk works, in one line, the first times and only while nothing else asks for attention.</summary>
    public bool ShowsHint => IsDesk && _app.Desk.HintUses < 12 && !Anywhere.Asks && !HasNews && !HasNext;
    public bool HasAssistant => _app.Features is not null;
    public bool ShowsPhoneGlass => IsBeside && AtDevice == SpaceIds.Phone;
    /// <summary>What a screen reader says on arriving at a page.</summary>
    public string PageSpoken => PageTitle ?? (Place == "files" ? "Files" : null) ?? (AtDevice is null or DeskViewModel.Self ? "This PC" : _app.Core.Space.Find(AtDevice)?.Name ?? "");
    partial void OnPageTitleChanged(string? value) => OnPropertyChanged(nameof(HasTitle));

    NavItem Tab(string key) => Tabs.First(t => t.Key == key);

    // ---------------- going somewhere ----------------

    /// <summary>
    /// Goes to a place: "desk", "device:&lt;id&gt;" (with "#settings" for its other half), "notifications", "apps", "files", "agent",
    /// "settings", one of its nine pages ("s.general" …), or a page that opens from a line ("keys", "pair", "calls" …).
    /// </summary>
    [RelayCommand]
    public void Navigate(string key)
    {
        key = key switch
        {
            "home" or "devices" => "desk",
            "scan" => "pair",
            "general" => "s.general",
            "alerts" => "s.messages",
            "settings" => Areas.FirstOrDefault(a => a.IsSelected)?.Area.Key ?? "s.general",
            _ => key,
        };
        if (key == _place) { RefreshPage(); return; }
        var detail = SettingsCatalog.Details.FirstOrDefault(d => d.Key == key);
        // A page that opens from a line remembers where the line was.
        if (detail is null) _from = null;
        else if (SettingsQuery.Trim().Length > 0) _from = null; // found by searching: back leads to the page the line is on
        else if (SettingsCatalog.Details.All(d => d.Key != _place)) _from = _place;
        Go(key, detail);
    }

    void Go(string key, DetailPage? detail)
    {
        if (Settings.IsRecordingShortcut) Settings.CancelRecording();
        var searched = EndSearch();
        object? content = null;
        string? title = detail?.Title, device = null;
        var stand = Stand.Wide;
        var area = ViewModels.Area.All.FirstOrDefault(a => a.Key == key)?.Id;
        if (key.StartsWith("device:"))
        {
            var id = key["device:".Length..].Split('#')[0];
            if (id != DeskViewModel.Self && _app.Core.Space.Find(id) is null) { Navigate("desk"); return; }
            var page = new DevicePageViewModel(this, _app, id) { ShowsSettings = key.EndsWith("#settings") };
            (content, device, stand) = (page, id, Stand.Beside);
        }
        else if (area is { } a) content = new RowsViewModel(Mark(Catalog.Rows(a), searched));
        else switch (key)
        {
            case "desk" or "arrange": stand = Stand.Desk; break;
            case "look": var look = Page(key, () => new LookViewModel(_app, this)); look.Refresh(); (content, title, stand) = (look, "Your desk", Stand.Beside); break;
            case "notifications": (content, title, device, stand) = (Notifications, "Notifications", Phone, Stand.Beside); break;
            case "apps": (content, title, device, stand) = (Apps, "Apps", Phone, Stand.Beside); break;
            case "files": var files = Page(key, () => new FilesViewModel(_app, Desk) { InSight = () => CurrentContent is FilesViewModel && _app.MainWindow is { IsVisible: true, WindowState: not Avalonia.Controls.WindowState.Minimized } }); content = files; files.Shown(); break;
            case "agent" or "agent.key" or "agent.memory" when _app.Features is { } f:
                var agent = Page("agent", () => new PhoneAgentViewModel(_app, f) { Go = Navigate });
                (agent.ShowSettings, agent.ShowMemory) = (key == "agent.key", key == "agent.memory");
                agent.Shown();
                (content, title) = (agent, "Assistant");
                break;
            case "pair": Pair.RefreshCommand.Execute(null); (content, stand, title) = (Pair, Stand.Beside, IsPaired ? "Add a phone" : "Add your phone"); break;
            case "keys": content = new KeysViewModel(Settings); break;
            case "log": content = new LogViewModel(Settings); break;
            case "about": content = new AboutViewModel(); break;
            case "anywhere": content = Anywhere; _ = _app.Anywhere.LookAsync(true); break;
            case "clipboard": content = Page(key, () => new ClipboardViewModel(_app)); break;
            case "flick": content = Page(key, () => new FlickSettingsViewModel(Settings)); break;
            case "remote": content = Page(key, () => new PhoneRemoteSettingsViewModel(_app)); break;
            case "shown": content = new RowsViewModel(Catalog.Shown()); break;
            case "picture" when _app.Features is not null: content = new RowsViewModel(Catalog.Picture()); break;
            case "phone" when _app.Features is { } f: content = Page(key, () => new PhoneViewModel(_app, f)); break;
            case "webcam" when _app.Features is { } f: content = Page(key, () => new WebcamViewModel(_app, f)); break;
            case "calls" when _app.Features is { } f: content = Page(key, () => new CallsViewModel(_app, f)); break;
            case "findmy" when _app.Features is { } f: content = Page(key, () => new FindMyViewModel(_app, f)); break;
            case "search" when _app.Features is { } f: content = Page(key, () => new SearchPhoneViewModel(_app, f)); break;
            default: return; // no such place: stay
        }
        // A page opened from a device stands beside it, so it's clear which device it's about.
        if (detail is not null && key != "pair" && _from is { } from && from.StartsWith("device:")) (stand, device) = (Stand.Beside, from["device:".Length..].Split('#')[0]);
        if (area == AreaId.Phone) _ = Catalog.ReadCablesAsync();
        _place = key;
        IsArranging = key == "arrange";
        IsSettings = area is not null || detail is not null && stand == Stand.Wide;
        var shown = area ?? (IsSettings ? detail!.Area : null);
        foreach (var x in Areas) x.IsSelected = shown is { } s ? x.Area.Id == s : x.IsSelected;
        if (area is { } titled) title = ViewModels.Area.Of(titled).Title;
        Notifications.MarkHidden();
        (AtDevice, PageTitle, CurrentContent) = (device, title, content);
        Stand = stand;
        if (content is NotificationsViewModel n) n.MarkSeen();
        var tab = IsSettings ? "settings" : key is "agent.key" or "agent.memory" ? "agent" : Tabs.Any(t => t.Key == key) ? key : "desk";
        foreach (var t in Tabs) t.IsSelected = t.Key == tab;
        foreach (var name in new[] { nameof(Place), nameof(IsArranging), nameof(IsDesk), nameof(IsBeside), nameof(IsWide), nameof(HasPage), nameof(CanGoBack), nameof(IsSettings), nameof(ShowsPhoneGlass), nameof(BackTitle), nameof(BackSpoken), nameof(PageSpoken) }) OnPropertyChanged(name);
        if (stand == Stand.Desk && _app.Desk.HintUses < 12) _app.Desk.HintUses++;
        RefreshPage();
        Moved?.Invoke();
    }

    /// <summary>The window went somewhere else.</summary>
    public event Action? Moved;

    T Page<T>(string key, Func<T> make) where T : class => (T)(_pages.TryGetValue(key, out var p) ? p : _pages[key] = make());

    string? Phone => _app.Core.Space.Devices.FirstOrDefault(d => d.IsPhone)?.Id;

    string Out()
    {
        var detail = SettingsCatalog.Details.FirstOrDefault(d => d.Key == _place);
        return _place == "arrange" ? "look" : _place is "agent.key" or "agent.memory" ? "s.assistant" : detail is null || _place == "pair" && _from is null or "desk" ? "desk" : _from ?? ViewModels.Area.Of(detail.Area).Key;
    }

    /// <summary>Where Back leads: "Desk", "Galaxy S26 Ultra", "General".</summary>
    public string BackTitle
    {
        get
        {
            var to = Out();
            if (SettingsQuery.Length > 0) return _searchedFrom?.Title ?? "Settings";
            if (to.StartsWith("device:")) return to["device:".Length..].Split('#')[0] is var id && id == DeskViewModel.Self ? "This PC" : _app.Core.Space.Find(id)?.Name ?? "Desk";
            if (to == "look") return "Your desk";
            return ViewModels.Area.All.FirstOrDefault(a => a.Key == to)?.Title ?? Tabs.FirstOrDefault(t => t.Key == to)?.Title ?? "Desk";
        }
    }
    public string BackSpoken => "Back to " + BackTitle;

    /// <summary>One step out, and in the end the desk.</summary>
    [RelayCommand]
    public void Back()
    {
        if (SettingsQuery.Length > 0) { SettingsQuery = ""; return; }
        var to = Out();
        _from = null;
        Navigate(to);
    }

    [RelayCommand] void Select(NavItem item) => Navigate(item.Key);
    [RelayCommand] void SelectArea(AreaItem item) { if (CurrentContent is FoundViewModel) ToFound(item.Area); else Navigate(item.Area.Key); }
    [RelayCommand] void AddDevice() => Navigate("pair");
    /// <summary>The Files page, at one device.</summary>
    public void OpenFiles(string device) { Navigate("files"); if (CurrentContent is FilesViewModel f) f.Pick(device); }
    [RelayCommand] void OpenLook() => Navigate("look");

    partial void OnSettingsQueryChanged(string value)
    {
        if (_ending || !IsSettings) return;
        _searchedFrom ??= Areas.FirstOrDefault(a => a.IsSelected) ?? Areas[0];
        OnPropertyChanged(nameof(BackTitle));
        if (value.Trim().Length == 0)
        {
            var to = _searchedFrom.Area.Key;
            EndSearch();
            if (CurrentContent is not FoundViewModel) return;
            _place = "";
            Navigate(to);
            return;
        }
        var found = Catalog.Find(value).GroupBy(x => x.Area)
            .Select(g => new RowGroup { Title = g.Key.Title, Rows = g.Select(x => x.Row).ToList(), Open = new RelayCommand(() => ToFound(g.Key)) }).ToList();
        foreach (var g in found) g.Refresh();
        // The list on the left shows where it is: the best page chosen, the pages without it pale.
        foreach (var a in Areas) (a.IsSelected, a.HasNone) = (found.Count > 0 && a.Title == found[0].Title, found.All(g => g.Title != a.Title));
        (PageTitle, CurrentContent) = ("Found", new FoundViewModel(value.Trim(), found));
    }

    AreaItem? _searchedFrom;
    bool _ending;

    /// <summary>The search is over; returns what was looked for.</summary>
    string EndSearch()
    {
        var was = SettingsQuery.Trim();
        _ending = true;
        SettingsQuery = "";
        _ending = false;
        foreach (var a in Areas) a.HasNone = false;
        _searchedFrom = null;
        return was;
    }

    /// <summary>Goes to the page, with the lines that were looked for marked.</summary>
    void ToFound(Area area) { _place = ""; Navigate(area.Key); }

    /// <summary>Enter in the search: to the best page.</summary>
    [RelayCommand]
    void OpenFound() { if (CurrentContent is FoundViewModel { Groups: [{ Open: { } open }, ..] }) open.Execute(null); }

    IReadOnlyList<RowGroup> Mark(IReadOnlyList<RowGroup> groups, string searched)
    {
        var words = searched.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return groups;
        bool Is(Row r) => r is not FoldRow && r.IsShown && r.Matches(words);
        // Something on a page that opens from a line: that line.
        var inPicture = groups.SelectMany(g => g.All).All(r => !Is(r)) && Catalog.Picture().SelectMany(g => g.All).Any(Is);
        foreach (var top in groups.SelectMany(g => g.Rows))
        {
            if (top is FoldRow fold) { foreach (var r in fold.Inside) r.IsMarked = Is(r); fold.IsOpen |= fold.Inside.Any(r => r.IsMarked); }
            else top.IsMarked = Is(top) || inPicture && top is PageRow { Page: "picture" };
        }
        return groups;
    }

    /// <summary>The desk's ask bar: the question goes to the assistant, and its page shows what it does.</summary>
    [RelayCommand]
    void SendAsk()
    {
        if (Ask.Trim().Length == 0 || _app.Features is not { } f) return;
        var text = Ask.Trim();
        Navigate("agent");
        if (f.Agent.IsRunning) { Say("It's still busy with the last one"); return; }
        f.Agent.Prompt = text;
        Ask = "";
        if (CurrentContent is PhoneAgentViewModel page) page.RunCommand.Execute(null);
    }

    // ---------------- doing things ----------------

    /// <summary>Files for a device: dropped on it, or picked on its page.</summary>
    public async Task SendTo(string device, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || device == DeskViewModel.Self) return;
        if (_app.Core.Space.Find(device) is not { } d) return;
        if (!d.CanReceive)
        {
            if (_app.Core.Wake.CanAsk(device)) Say($"{d.Name} is asleep or away", "Wake it", () => _ = Wake(device)); else Say($"{d.Name} isn't connected right now");
            return;
        }
        await SpaceActions.SendFilesAsync(_app, d, paths);
    }

    public async Task Wake(string id) => Say(await _app.WakeAsync(id));

    public void TakeOff(string id, string name)
    {
        Style.Set(HIB.Core.Look.StyleRules.Hide(id), true);
        Navigate("desk");
        Say($"{name} is off the desk", "Undo", () => Style.Set(HIB.Core.Look.StyleRules.Hide(id), (bool?)null));
    }

    public void LookAgain()
    {
        Say("Looking for your phone…");
        _ = Run();
        async Task Run()
        {
            await Home.ReconnectCommand.ExecuteAsync(null);
            Say(_app.Core.Link.IsConnected ? "Your phone is back" : Home.HintText);
        }
    }

    /// <summary>"Connect its screen": by itself when it can, else the card with the steps.</summary>
    public async Task ConnectScreenAsync()
    {
        if (_app.Features is not { } f || f.Adb.IsConnecting) return;
        Say("Connecting your phone's screen…");
        var r = await f.AutoConnectAdbAsync(silent: false, notify: false);
        if (r is { Success: true }) Say("Your phone's screen is connected");
        else { ClearSaid(); f.Setup.Show(r is null ? null : HIB.Features.Adb.AdbService.Explain(r)); }
    }

    public async Task SetUpAnywhere(string id) => Say(await _app.Anywhere.SetUpAsync(id));

    // ---------------- the one line at the bottom ----------------

    [ObservableProperty] public partial string News { get; set; } = "";
    [ObservableProperty] public partial string? NewsButton { get; set; }
    public bool HasNews => News.Length > 0;
    public bool HasNewsButton => NewsButton is not null;
    partial void OnNewsChanged(string value) => OnPropertyChanged(nameof(HasNews));
    partial void OnNewsButtonChanged(string? value) => OnPropertyChanged(nameof(HasNewsButton));
    Action? _newsRun;
    [RelayCommand] void RunNews() { var run = _newsRun; if (_said is not null) ClearSaid(); run?.Invoke(); RefreshNews(); }

    /// <summary>Says something for a few seconds, with one step the user can take.</summary>
    public void Say(string text, string? button = null, Action? run = null, double seconds = 0)
    {
        if (text.Length == 0) return;
        if (seconds == 0) seconds = button is null ? 6 : 10;
        _said = (text, button, run, DateTime.UtcNow + TimeSpan.FromSeconds(seconds));
        RefreshNews();
        DispatcherTimer.RunOnce(RefreshNews, TimeSpan.FromSeconds(seconds + 0.1));
    }

    public void StopTalking() => _app.Features?.Talk.Stop();

    void ClearSaid() { _said = null; RefreshNews(); }

    void RefreshNews()
    {
        if (_said is { } old && old.Until < DateTime.UtcNow) _said = null;
        (string Text, string? Button, Action? Run) now = ("", null, null);
        // What waits for the user comes first, then an open microphone, then what was just said, then what's going on.
        if (_app.Features is { } f && (f.Agent.PendingConfirmation ?? f.Agent.PendingQuestion) is not null && _place != "agent") now = ("Your assistant needs you", "Answer", () => Navigate("agent"));
        else if (_app.Core.Settings.Lost) now = ("Your settings can't be read, so nothing is connected", "What now?", () => new LostSettingsWindow(_app.Core).Show());
        // An open microphone is always said, whatever else just happened.
        else if (_app.Features is { Talk: { IsOn: true, IsMuted: false } open } && !_place.StartsWith("agent")) now = ("Your assistant is listening", "End", () => open.Stop());
        else if (_said is { } s) now = (s.Text, s.Button, s.Run);
        else if (_app.Core.Camera.IsWaiting) now = (_app.Core.Camera.Status ?? HIB.Core.Phone.PhoneCamera.AskingText, "Stop", () => _ = _app.Core.Camera.CancelAsync());
        else if (_app.Features is { Talk.IsOn: true } t && !_place.StartsWith("agent")) now = ("Your assistant is muted", "End", () => t.Talk.Stop());
        else if (_app.Features is { Agent.IsRunning: true } g && !_place.StartsWith("agent")) now = ("Your assistant is working", "Look", () => Navigate("agent"));
        else if (_app.Core.Remote.ViewingPhone is { } viewer) now = ($"{viewer} is looking at this PC", "Stop", () => _app.Core.Remote.Stop());
        else if (IsDesk && _app.Updates.News is { } update) now = (update, _app.Updates.Busy ? null : "Update", () => _ = _app.Updates.UpdateAsync());
        (News, NewsButton, _newsRun) = (now.Text, now.Button, now.Run);
    }

    // ---------------- staying right ----------------

    /// <summary>The window is seen again after it was put away.</summary>
    public void SeenAgain() { if (CurrentContent is FilesViewModel f) f.Back(); }

    /// <summary>The page that's open reads everything again.</summary>
    void RefreshPage()
    {
        switch (CurrentContent)
        {
            case DevicePageViewModel d: d.Refresh(); break;
            case RowsViewModel r: r.Refresh(); break;
            case FoundViewModel f: foreach (var g in f.Groups) g.Refresh(); break;
        }
        Anywhere.Refresh();
        RefreshNews();
        OnPropertyChanged(nameof(ShowsHint));
    }

    void RebuildLists()
    {
        if (CurrentContent is DevicePageViewModel d && d.ShowsSettings) d.BuildSettings(true);
        else if (ViewModels.Area.All.FirstOrDefault(a => a.Key == _place) is { } area && CurrentContent is RowsViewModel) CurrentContent = new RowsViewModel(Catalog.Rows(area.Id));
        RefreshPage();
    }

    void RefreshStatus()
    {
        var link = _app.Core.Link;
        IsConnected = link.IsConnected;
        DesktopName = link.DesktopName;
        StatusText = link.IsConnected && link.Device is { } d ? $"Connected · {d.Name}" : "Waiting for phone";
        var wasPaired = IsPaired;
        IsPaired = link.IsConnected || _app.Core.Settings.LastPhoneName is not null;
        // The phone just joined for the first time: there it stands.
        if (IsPaired && !wasPaired && _place == "pair") Navigate("desk");
        RefreshPage();
    }
}
