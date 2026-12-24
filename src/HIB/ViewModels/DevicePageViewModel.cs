// H.I.B Desk: one device's page. Its name and how it is, everything you do with it (Controls), and everything that's set about it
// (Settings). Every device has the same page. A button is only there when it does something now.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Phone;
using HIB.Core.Platform;
using HIB.Core.Roam;
using HIB.Core.Space;
using HIB.Desk;
using HIB.Features.Mirror;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>A button of a device's page. <see cref="IsGoing"/>: it's on right now, pressing ends it.</summary>
public sealed record DeskAction(string Id, string Label, string Icon, Action Run, bool IsGoing = false)
{
    public IRelayCommand Press => field ??= new RelayCommand(Run);
    // Compared by what is seen, so a refresh that changes nothing leaves the buttons alone.
    public bool Equals(DeskAction? o) => o is not null && (Id, Label, Icon, IsGoing) == (o.Id, o.Label, o.Icon, o.IsGoing);
    public override int GetHashCode() => HashCode.Combine(Id, Label, IsGoing);
}

/// <summary>Something that came from a device, or arrived here.</summary>
public sealed record LateItem(string Id, string Title, string Text, string Side, Action Run)
{
    public IRelayCommand Open { get; } = new RelayCommand(Run);
    public bool HasText => Text.Length > 0;
    public bool Equals(LateItem? o) => o is not null && (Id, Title, Text, Side) == (o.Id, o.Title, o.Text, o.Side);
    public override int GetHashCode() => HashCode.Combine(Id, Title, Text);
}

public sealed partial class DevicePageViewModel : ViewModelBase
{
    readonly MainViewModel _main;
    readonly AppController _app;
    readonly DeviceCardViewModel? _card;
    bool _built;

    public DevicePageViewModel(MainViewModel main, AppController app, string id)
    {
        (_main, _app, Id) = (main, app, id);
        IsSelf = id == DeskViewModel.Self;
        IsPhone = !IsSelf && (app.Core.Space.Find(id)?.IsPhone ?? id == SpaceIds.Phone);
        _card = IsSelf ? main.Devices.ThisPc : main.Devices.Devices.FirstOrDefault(d => d.Id == id);
        Rows = MakeRows();
        Refresh();
    }

    public string Id { get; }
    public bool IsSelf { get; }
    public bool IsPhone { get; }
    public bool IsComputer => !IsSelf && !IsPhone;
    /// <summary>The page's own model of this computer (its mouse, monitor and log).</summary>
    public DeviceCardViewModel? Card => _card;

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Line { get; set; } = "";
    [ObservableProperty] public partial bool IsOn { get; set; }
    /// <summary>What's happening with it right now ("Sending 2 files…").</summary>
    [ObservableProperty] public partial string News { get; set; } = "";
    public bool HasNews => News.Length > 0;
    partial void OnNewsChanged(string value) => OnPropertyChanged(nameof(HasNews));

    [ObservableProperty] public partial bool ShowsSettings { get; set; }
    public bool ShowsControls { get => !ShowsSettings; set => ShowsSettings = !value; }
    partial void OnShowsSettingsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsControls));
        if (value) BuildSettings();
    }

    [ObservableProperty] public partial DeskAction? Main { get; set; }
    [ObservableProperty] public partial DeskAction? Second { get; set; }
    public bool HasMain => Main is not null;
    public bool HasSecond => Second is not null;
    partial void OnMainChanged(DeskAction? value) => OnPropertyChanged(nameof(HasMain));
    partial void OnSecondChanged(DeskAction? value) => OnPropertyChanged(nameof(HasSecond));
    public ObservableCollection<DeskAction> Tiles { get; } = new();
    public RowGroup Rows { get; }
    public IReadOnlyList<RowGroup> RowGroups => [Rows];
    public ObservableCollection<LateItem> Lately { get; } = new();
    public bool HasLately => Lately.Count > 0;
    public string LatelyTitle => IsSelf ? "Arrived here lately" : IsPhone ? "New on your phone" : "Came from it lately";
    public bool LatelyHasMore => IsPhone;
    [RelayCommand] void AllLately() => _main.Navigate("notifications");
    public ObservableCollection<RowGroup> Settings { get; } = new();

    bool IsWindowsPc => Device?.Kind == SpaceDeviceKind.Windows && _app.Core.GuardsElsewhere.StateOf(Id) is not "managed";
    SpaceDevice? Device => IsSelf ? null : _app.Core.Space.Find(Id);
    FeatureHost? F => _app.Features;
    RoamEngine Roam => _app.Core.Roam;

    /// <summary>The settings of this device, or everything it can do, changed.</summary>
    public void Refresh()
    {
        var d = Device;
        IsOn = IsSelf || d is { Online: true };
        Name = IsSelf ? "This PC" : d?.Name ?? Name;
        Line = Sentence(d);
        News = _main.Desk.Said(Id) ?? "";
        var (main, second, tiles) = Actions(d);
        if (!Equals(Main, main)) Main = main;
        if (!Equals(Second, second)) Second = second;
        Fill(Tiles, tiles);
        Fill(Lately, Late(d));
        OnPropertyChanged(nameof(HasLately));
        Rows.Refresh();
        if (ShowsSettings) foreach (var g in Settings) g.Refresh();
    }

    static void Fill<T>(ObservableCollection<T> to, IReadOnlyList<T> from)
    {
        for (var i = 0; i < from.Count; i++)
        {
            if (i >= to.Count) to.Add(from[i]);
            else if (!Equals(to[i], from[i])) to[i] = from[i];
        }
        while (to.Count > from.Count) to.RemoveAt(to.Count - 1);
    }

    string Sentence(SpaceDevice? d)
    {
        if (IsSelf)
        {
            if (Roam.ControllingId is { } to) return $"Your mouse is on {_app.Core.Space.Find(to)?.Name ?? to}";
            if (Roam.ControlledById is { } by) return $"{_app.Core.Space.Find(by)?.Name ?? by} is moving its mouse";
            if (_app.Core.Remote.ViewingPhone is { } phone) return $"{phone} is looking at it";
            return $"You're using it now. Your other devices call it {_app.Core.Space.ThisDeviceName}";
        }
        if (d is null) return "It isn't on your desk any more";
        if (!d.Online)
        {
            var since = d.LastSeen is { } seen ? "Away " + DeskViewModel.Since(seen, DateTimeOffset.Now) + ". " : "";
            return since + (IsPhone ? "Open H.I.B on it and it comes back." : "It comes back by itself when H.I.B runs on it." + (d.Look is null ? " Its real screen shows here after that." : ""));
        }
        var s = d.Route == SpaceRoute.ViaPhone ? "Connected through your phone" : d.InUse && !IsPhone ? "Connected, someone is using it" : "Connected";
        if (d.Battery is { } b) s += IsPhone && _app.Core.Link.Device is { IsCharging: true } ? $", charging at {b}%" : $", battery {b}%";
        if (d.IsPlayingAudio) s += ", playing the phone's sound";
        if (_card is { RoamHasGame: true }) s += ". " + _card.RoamGameText;
        return s;
    }

    // ---------------- what you can do ----------------

    /// <summary>Everything it can do now, for the suggestions.</summary>
    public IReadOnlyList<DeskAction> Everything()
    {
        var (main, second, tiles) = Actions(Device);
        return new[] { main, second }.OfType<DeskAction>().Concat(tiles).ToList();
    }

    /// <summary>What a person presses here is counted (§28), only here.</summary>
    (DeskAction?, DeskAction?, IReadOnlyList<DeskAction>) Actions(SpaceDevice? d)
    {
        var (main, second, tiles) = AllActions(d);
        DeskAction? Counted(DeskAction? a) => a is null ? null : a with { Run = () => { _app.Next.Used(a.Id, Id, a.Id is "play" or "here" or "sound" ? !a.IsGoing : null); a.Run(); } };
        return (Counted(main), Counted(second), tiles.Select(t => Counted(t)!).ToList());
    }

    (DeskAction?, DeskAction?, IReadOnlyList<DeskAction>) AllActions(SpaceDevice? d)
    {
        var tiles = new List<DeskAction>();
        void Tile(string id, string label, string icon, Action run, bool going = false) => tiles.Add(new(id, label, icon, run, going));
        if (IsSelf)
        {
            Tile("arrange", "Arrange screens", Icons.Monitor, () => _app.Room.Show());
            Tile("received", "Files", Icons.Folder, () => _main.OpenFiles(HIB.Core.Files.FilesHost.Self));
            Tile("keys", "Keyboard shortcuts", Icons.Keyboard, () => _main.Navigate("keys"));
            var sound = _main.Devices.IsPlayingHere;
            if (sound || F is { Adb.IsConnected: true }) Tile("play", sound ? "Stop the phone's sound" : "Play phone sound here", Icons.Speaker, () => _ = _main.Devices.TogglePlayHereAsync(), sound);
            return (null, null, tiles);
        }
        if (d is null) return (null, null, tiles);
        if (IsPhone)
        {
            var home = _main.Home;
            var paired = Id == SpaceIds.Phone;
            if (!paired) return (d.CanReceive ? new("file", "Send a file", Icons.Send, () => _ = SendFiles()) : null, null, tiles);
            var ringing = F?.Ring.IsRinging ?? _app.Core.Hub.IsRinging;
            if (!d.Online)
            {
                if (F is { Ring.CanRing: true }) Tile("ring", ringing ? "Stop ringing" : "Ring phone", Icons.BellRing, () => home.RingCommand.Execute(null), ringing);
                if (F is not null) Tile("map", "Find on map", Icons.MapPin, () => _main.Navigate("findmy"));
                return (new("again", "Look for it again", Icons.RefreshCw, () => _main.LookAgain()), null, tiles);
            }
            DeskAction? main = null, second = null;
            if (F is { } f)
            {
                var adb = f.Adb.IsConnected;
                var starting = f.Launcher.StartingKind;
                main = !adb ? new("connect", f.Adb.IsConnecting ? "Connecting…" : "Connect its screen", Icons.Cast, () => _ = _main.ConnectScreenAsync())
                    : new("mirror", starting is MirrorKind.Mirror ? "Opening…" : "Open its screen", Icons.Cast, () => _ = f.Launcher.MirrorAsync());
                if (adb) second = new("desktop", starting is MirrorKind.Desktop ? "Opening…" : "Desktop mode", Icons.Monitor, () => _ = f.Launcher.DesktopAsync());
            }
            else main = new("file", "Send a file", Icons.Send, () => _ = SendFiles());
            var cam = _app.Core.Camera.IsWaiting;
            Tile("snap", cam ? "Close the camera" : "Take a picture", Icons.Camera, () => _ = CameraActions.ToggleAsync(_app), cam);
            if (F is not null) Tile("file", "Send a file", Icons.Send, () => _ = SendFiles());
            Tile("clip", "Send clipboard", Icons.ClipboardCopy, () => _ = SendClipboard());
            Tile("ring", ringing ? "Stop ringing" : "Ring phone", Icons.BellRing, () => home.RingCommand.Execute(null), ringing);
            if (F is { } g)
            {
                Tile("browse", "Its files", Icons.Folder, () => _main.OpenFiles(Id));
                Tile("apps", "Open an app", Icons.LayoutGrid, () => _main.Navigate("apps"));
                Tile("map", "Find on map", Icons.MapPin, () => _main.Navigate("findmy"));
                Tile("call", "Call someone", Icons.Phone, () => _main.Navigate("calls"));
                if (g.Adb.IsConnected || g.Camera.IsRunning) Tile("camera", g.Camera.IsRunning ? "Stop live camera" : "Live camera", Icons.Video, () => g.Camera.Toggle(), g.Camera.IsRunning);
                if (g.Adb.IsConnected || g.Audio.IsActive) Tile("sound", g.Audio.IsActive ? "Stop its sound here" : "Play its sound here", Icons.Speaker, () => _ = _main.Devices.TogglePlayHereAsync(), g.Audio.IsActive);
                if (g.Mirror.IsMirroring) Tile("closewindows", "Close its windows", Icons.CircleX, () => g.Mirror.StopAll());
            }
            Tile("disconnect", "Disconnect", Icons.Unplug, () => _ = _app.Core.Hub.DisconnectPhoneAsync());
            return (main, second, tiles);
        }
        if (!d.Online) return (!_app.Core.Wake.CanAsk(Id) ? null : _app.Core.Wake.IsWaking(Id) ? new("wake", $"Waking {Name}…", Icons.Power, () => { }) : new("wake", $"Wake {Name}", Icons.Power, () => _ = _main.Wake(Id)), null, tiles);
        var roam = Roam.StatusFor(Id);
        var over = Roam.ControllingId is { } on && SpaceIds.Same(on, Id);
        DeskAction? mouse = roam is { Enabled: true, Ready: true } ? over ? new("back", "Bring the mouse back", Icons.Mouse, () => Roam.GoTo(null), true)
            : new("mouse", "Move mouse there", Icons.Mouse, () => { if (!Roam.GoTo(Id)) _main.Say($"The mouse can't go to {Name} right now"); }) : null;
        Tile("clip", "Send clipboard", Icons.ClipboardCopy, () => _ = SendClipboard());
        if (_app.Core.FilesAsk.Of(Id) == HIB.Core.Files.FilesAsk.Way.Full) Tile("browse", "Its files", Icons.Folder, () => _main.OpenFiles(Id));
        Tile("arrange", "Arrange screens", Icons.Monitor, () => _app.Room.Show());
        if (d.IsPlayingAudio) Tile("here", "Play the phone's sound here", Icons.Speaker, () => _ = _main.Devices.TogglePlayHereAsync());
        return (new("file", "Send a file", Icons.Send, () => _ = SendFiles()), mouse, tiles);
    }

    async Task SendFiles()
    {
        if (Device is not { } d) return;
        var paths = await SpaceActions.PickFilesAsync(_app, "Send to " + d.Name);
        if (paths.Count > 0) await DropAsync(paths);
    }

    /// <summary>Files dropped on the page or on the device.</summary>
    public Task DropAsync(IReadOnlyList<string> paths) => _main.SendTo(Id, paths);

    async Task SendClipboard()
    {
        if (Device is not { } d) return;
        _app.SayOnDesk(Id, "Sending the clipboard…", true);
        _app.SayOnDesk(Id, await SpaceActions.SendClipboardAsync(_app, d));
    }

    RowGroup MakeRows()
    {
        var rows = new List<Row>();
        if (IsPhone && Id == SpaceIds.Phone)
        {
            rows.Add(new SliderRow { Id = "volume", Title = "Phone volume", Icon = Icons.Volume2, Shown = () => _app.Core.Link.IsConnected && _app.Core.Hub.NowPlaying is not null, Get = () => _main.Home.VolumeValue, Set = v => _main.Home.VolumeValue = v });
            rows.Add(new SwitchRow { Id = "toasts", Title = "Show its notifications on this PC", Icon = Icons.Bell, Get = () => _main.Settings.NotificationToasts, Set = v => _main.Settings.NotificationToasts = v });
        }
        else if (IsComputer && _card is { } c)
        {
            rows.Add(MonitorRow(() => Roam.SharedMonitors.FirstOrDefault(m => m.Copy(Id) is not null)));
            rows.Add(new SwitchRow { Id = "share", Title = "Share mouse and keyboard", Icon = Icons.Mouse, Says = () => c.RoamEnabled ? c.RoamStatus : "One mouse for both", Get = () => c.RoamEnabled, Set = v => c.RoamEnabled = v, Shown = () => c.HasRoam });
            rows.Add(new SliderRow { Id = "speed", Title = "Mouse speed there", Icon = Icons.MousePointerClick, Low = 0.5, High = 2, Step = 0.05, Get = () => c.RoamPointerSpeed, Set = v => c.RoamPointerSpeed = v, Text = RoamSpeed.Label, Shown = () => c.HasRoam && c.RoamEnabled });
        }
        else if (IsSelf)
        {
            foreach (var m in Roam.SharedMonitors) { var key = m.Key; rows.Add(MonitorRow(() => Roam.SharedMonitors.FirstOrDefault(x => x.Key == key))); }
            rows.Add(new SwitchRow { Id = "stay", Title = "Keep my mouse on this PC", Icon = Icons.Lock, Says = () => Roam.Shortcuts.LockText + " does the same", Get = () => Roam.UserLock && Roam.ControllingId is null, Set = Roam.SetUserLock, Shown = () => Roam.Statuses.Any(s => s.Enabled) });
            rows.Add(new SwitchRow { Id = "clip", Title = "Copy here, paste on the phone", Icon = Icons.Clipboard, Get = () => _main.Settings.ClipboardSync, Set = v => _main.Settings.ClipboardSync = v });
            rows.Add(new SwitchRow { Id = "remoteon", Title = "The phone may see and use this PC", Icon = Icons.Smartphone, Get = () => _app.Core.Remote.Allowed, Set = v => _app.Core.Remote.Allowed = v });
            rows.Add(new SwitchRow { Id = "follow", Title = "The shared monitor follows the mouse", Icon = Icons.Monitor, Get = () => _main.Settings.RoamMonitorFollows, Set = v => _main.Settings.RoamMonitorFollows = v, Shown = () => Roam.SharedMonitors.Count > 0 });
        }
        rows.Add(new PressRow
        {
            Id = "anywhere", Title = "Reach it from anywhere", Icon = Icons.Globe, Shown = () => _app.Anywhere.Of(Id) is not null and not Reach.Yes,
            Says = () => !_app.Anywhere.IsThere(Id) ? "It's off. You can set this up when it's on" : _app.Anywhere.Of(Id) is Reach.Off ? "Tailscale is on it, but switched off" : _app.Anywhere.Waiting == Id ? "Sign in there with the same account as on your other devices" : "Needs Tailscale, a free app",
            Button = () => !_app.Anywhere.IsThere(Id) ? "" : _app.Anywhere.Waiting == Id ? "Open again" : "Set up", Run = () => _ = _main.SetUpAnywhere(Id),
        });
        return new RowGroup { Rows = rows };
    }

    /// <summary>A monitor two computers share: which one it shows, with one button for the other.</summary>
    PressRow MonitorRow(Func<SharedMonitorState?> monitor)
    {
        SharedCopy? Next(SharedMonitorState m) => m.Shows is { } s && m.Copy(s) is { IsSelf: false } ? m.Self : m.Copy(Id) ?? m.Others.FirstOrDefault();
        return new PressRow
        {
            Id = "monitor", Title = monitor()?.Name is { Length: > 0 } n ? n : "The monitor you share", Icon = Icons.Monitor, Shown = () => monitor() is not null && (IsSelf || Device is { Online: true }),
            Says = () => monitor() is not { } m ? "" : m.Hint is { Length: > 0 } h ? h : $"{(m.Shows is null ? "It's shared" : "Shows " + (m.Copy(m.Shows) is { IsSelf: true } ? "this PC" : m.ShowsName))}. {Roam.Shortcuts.MonitorText} switches it",
            Button = () => monitor() is { NeedsInput: not null } ? "Choose its input" : monitor() is { } m && Next(m) is { } to ? to.IsSelf ? "Show this PC" : $"Show {to.Name}" : "",
            Run = () => { if (monitor() is not { } m) return; if (m.NeedsInput is not null) _app.Room.Show(); else if (Next(m) is { } to) { _app.Next.Used("monitor", to.Computer); Roam.SwitchMonitor(m.Key, to.Computer); } },
        };
    }

    IReadOnlyList<LateItem> Late(SpaceDevice? d)
    {
        if (IsPhone) return d is not { Online: true } || Id != SpaceIds.Phone ? [] : _main.Notifications.Items.Where(n => !n.Model.Ongoing).Take(3).Select(n => new LateItem(n.Id, n.Title.Length > 0 ? n.Title : n.App, n.Body, n.App, () => _main.Navigate("notifications"))).ToList();
        return ReceivedFiles.All.Reverse().Where(f => IsSelf || f.From is { } from && (from == Id || from == Name)).Take(4)
            .Select(f => new LateItem(f.Path, f.Name, "", IsSelf ? "from " + (f.From is { Length: > 0 } x ? x : "your phone") : f.Received.ToString("t"), () => PlatformShell.Open(f.Path))).ToList();
    }

    // ---------------- what can be set ----------------

    /// <summary>Called again when a list inside changed (a computer brought back).</summary>
    public void BuildSettings(bool again = false)
    {
        if (_built && !again) return;
        _built = true;
        Settings.Clear();
        var groups = new List<RowGroup>();
        var cat = _main.Catalog;
        if (IsPhone)
        {
            var d = Device;
            var paints = DeskBody.Paints(d?.Look, d?.Model ?? "", d?.Name ?? "");
            groups.Add(new RowGroup
            {
                Title = d?.Look?.Name ?? "On the desk",
                Rows = [new PaintRow
                {
                    Id = "paint", Title = "Its colour", Words = "color", Says = () => paints[Math.Clamp(_app.Desk.Paint(Id), 0, paints.Count - 1)].Name,
                    Dots = paints.Select((p, i) => new PaintRow.Dot(p.Name, new SolidColorBrush(p.Back), () => _app.Desk.Paint(Id) == i, () => { _app.Desk.SetPaint(Id, i); foreach (var g in Settings) g.Refresh(); })).ToList(),
                }],
            });
            foreach (var a in new[] { AreaId.Phone, AreaId.Messages, AreaId.Screen, AreaId.Files, AreaId.Sound, AreaId.Lock }) groups.AddRange(Named(a));
        }
        else if (IsSelf) foreach (var a in new[] { AreaId.General, AreaId.Computers, AreaId.Files }) groups.AddRange(Named(a));
        else if (_card is { } c)
        {
            var side = new RowGroup
            {
                Title = $"Only {Name}",
                Rows =
                [
                    new SwitchRow { Id = "share2", Title = "Share mouse and keyboard with it", Says = () => _app.Core.GuardsElsewhere.IsAllowedAt(Id) ? "Also on its lock screen and in administrators' windows" : IsWindowsPc ? $"For its lock screen and administrators' windows, set up “Lock screen and admin windows” on {Name}" : "It can't click in a few protected windows or on the lock screen", Get = () => c.RoamEnabled, Set = v => c.RoamEnabled = v, Shown = () => c.HasRoam },
                    new ChoiceRow { Id = "side", Title = "Which side it's on", Says = () => c.RoamSideLabel, Options = ["Left", "Right"], Get = () => c.RoamLeftSelected ? 0 : c.RoamRightSelected ? 1 : -1, Set = i => { if (i == 0) c.RoamLeftCommand.Execute(null); else c.RoamRightCommand.Execute(null); }, Shown = () => c.HasRoam && c.RoamShowsPicker },
                    new PressRow { Id = "arrange", Title = "Where it stands", Says = () => c.RoamInRoom ? c.RoamSideLabel : "Place its screens beside yours", Button = () => "Arrange", Run = () => _app.Room.Show() },
                    new SliderRow { Id = "wheel", Title = "Scroll speed there", Low = 0.5, High = 2, Step = 0.05, Get = () => c.RoamScrollSpeed, Set = v => c.RoamScrollSpeed = v, Text = RoamSpeed.Label, Shown = () => c.HasRoam },
                    new SwitchRow { Id = "natural", Title = "Turn the wheel around there", Says = () => "The page follows your finger", Get = () => c.RoamNaturalScroll, Set = v => c.RoamNaturalScroll = v, Shown = () => c.HasRoam },
                    new SwitchRow { Id = "cmd", Title = "⌘ works as Ctrl", Says = () => "Copy and paste feel the same on both", Get = () => c.RoamCmdAsCtrl, Set = v => c.RoamCmdAsCtrl = v, Shown = () => c.HasRoam && c.RoamIsMac },
                    new PressRow { Id = "log", Title = "Connection", Says = () => string.Join(". ", new[] { c.RouteText.Length > 0 && c.IsOnline ? c.RouteText : c.StatusText, c.RoamLatencyText, c.RoamSlowLink ? c.RoamLatencyTip : "", c.Status }.Where(x => x.Length > 0)), Button = () => c.IsGettingLog ? "Getting it…" : "Get its log", Run = () => c.GetLogCommand.Execute(null), Waits = () => c.IsOnline ? null : "When it's connected" },
                    new PressRow { Id = "off", Title = $"Take {Name} off the desk", Says = () => "It stays connected. Bring it back in Settings, Mouse and monitor", Button = () => "Take it off", Run = () => _main.TakeOff(Id, Name) },
                ],
            };
            groups.Add(side);
            groups.AddRange(Named(AreaId.Computers, "All your computers"));
        }
        foreach (var g in groups) { g.Refresh(); Settings.Add(g); }

        IEnumerable<RowGroup> Named(AreaId a, string? title = null)
        {
            var all = cat.Rows(a);
            return all.Select((g, i) => i == 0 ? new RowGroup { Title = title ?? Area.Of(a).Title, Rows = g.Rows } : g);
        }
    }
}
