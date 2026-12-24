// H.I.B: everything that can be set, once, in plain words. The nine pages of Settings are drawn from this list, a device's page takes
// its part from it, and the search looks through it. A setting that isn't here can't be found, so new ones are added here too.
using System;
using System.Collections.Generic;
using System.Linq;
using HIB.Core.Platform;
using HIB.Services;

namespace HIB.ViewModels;

public enum AreaId { General, Phone, Messages, Screen, Files, Computers, Sound, Lock, Assistant }

public sealed record Area(AreaId Id, string Title, string Hint, string Icon, string Tint)
{
    public string Key => "s." + Id.ToString().ToLowerInvariant();
    public static readonly IReadOnlyList<Area> All =
    [
        new(AreaId.General, "General", "Start-up, its name, keyboard shortcuts, the log", Icons.Settings, "#8E95B2"),
        new(AreaId.Phone, "Phone connection", "Add a phone, wireless debugging, from anywhere", Icons.Wifi, "#4287FF"),
        new(AreaId.Messages, "Messages and calls", "Notifications, login codes, calls", Icons.Bell, "#FF5C70"),
        new(AreaId.Screen, "Screen and camera", "Its screen, desktop mode, camera and webcam", Icons.Cast, "#4287FF"),
        new(AreaId.Files, "Files and clipboard", "Copy and paste, where files land, Flick", Icons.Folder, "#5CD4FF"),
        new(AreaId.Computers, "Mouse and monitor", "Moving between computers, the shared monitor", Icons.Mouse, "#FFA24D"),
        new(AreaId.Sound, "Sound", "Hear the phone on this PC", Icons.Speaker, "#FF6FB1"),
        new(AreaId.Lock, "Find and lock", "Ring it, find it, lock it", Icons.Lock, "#5CDB73"),
        new(AreaId.Assistant, "Assistant", "Its key, and what it may use", Icons.Bot, "#8A7BFF"),
    ];
    public static Area Of(AreaId id) => All[(int)id];
}

/// <summary>A page that is opened from a line.</summary>
public sealed record DetailPage(string Key, string Title, AreaId Area);

public sealed class SettingsCatalog
{
    readonly AppController _app;
    readonly SettingsViewModel _s;
    readonly NotificationsViewModel _notes;
    readonly Action<string> _go;
    readonly Action<string> _say;
    IReadOnlyList<string> _cables = [];

    public static readonly IReadOnlyList<DetailPage> Details =
    [
        new("keys", "Keyboard shortcuts", AreaId.General), new("log", "Log", AreaId.General), new("about", "About H.I.B", AreaId.General),
        new("pair", "Add a phone", AreaId.Phone), new("phone", "Connection details", AreaId.Phone), new("anywhere", "From anywhere", AreaId.Phone),
        new("calls", "Calls", AreaId.Messages), new("picture", "Picture quality and windows", AreaId.Screen), new("webcam", "Webcam and camera", AreaId.Screen),
        new("clipboard", "Clipboard", AreaId.Files), new("shown", "Folders my other devices can see", AreaId.Files), new("flick", "Flick", AreaId.Files), new("search", "Search phone", AreaId.General),
        new("remote", "Control this PC from the phone", AreaId.Computers), new("findmy", "Find the phone", AreaId.Lock),
    ];

    public SettingsCatalog(AppController app, SettingsViewModel settings, NotificationsViewModel notes, Action<string> go, Action<string> say)
    {
        (_app, _s, _notes, _go, _say) = (app, settings, notes, go, say);
    }

    FeatureHost? F => _app.Features;
    bool Linked => _app.Core.Link.IsConnected;
    string? NeedsPhone() => Linked ? null : "When your phone is connected";
    string? NeedsScreen() => F is { Adb.IsConnected: true } ? null : "When its screen is connected";

    static Row On(string id, string title, Func<string?>? says, string words, Func<bool> get, Action<bool> set, Func<bool>? shown = null)
        => new SwitchRow { Id = id, Title = title, Says = says, Words = words, Get = get, Set = set, Shown = shown };
    static Row On(string id, string title, string says, string words, Func<bool> get, Action<bool> set, Func<bool>? shown = null) => On(id, title, () => says, words, get, set, shown);
    static Row Do(string id, string title, string says, string words, string button, Action run, Func<string?>? waits = null, Func<bool>? shown = null)
        => new PressRow { Id = id, Title = title, Says = () => says, Words = words, Button = () => button, Run = run, Waits = waits, Shown = shown };
    Row Open(string page, string says, string words, string? title = null)
        => new PageRow { Id = page, Title = title ?? Details.First(d => d.Key == page).Title, Says = () => says, Words = words, Page = page, Go = _go };
    static RowGroup Group(string? title, params Row?[] rows) => new() { Title = title, Rows = rows.OfType<Row>().ToList() };

    /// <summary>Which cables have a phone on them, for the choice of cable.</summary>
    public async System.Threading.Tasks.Task ReadCablesAsync()
    {
        if (F is not { Adb.HasAdb: true } f || !f.Adb.WiredAdbEnabled) return;
        try { _cables = (await f.Adb.GetWiredDevicesAsync()).Select(d => d.Serial).ToList(); } catch { }
    }

    public IReadOnlyList<RowGroup> Rows(AreaId area) => (area switch
    {
        AreaId.General => General(), AreaId.Phone => Phone(), AreaId.Messages => Messages(), AreaId.Screen => Screen(), AreaId.Files => Files(),
        AreaId.Computers => Computers(), AreaId.Sound => Sound(), AreaId.Lock => Lock(), _ => Assistant(),
    }).Where(g => g is not null).ToList();

    IReadOnlyList<RowGroup> General() =>
    [
        Group(null,
            Do("install", "Install H.I.B on this PC", "Adds it to Start. Your settings and phones stay", "setup installer", "Install", () => { _s.InstallOnThisPcCommand.Execute(null); if (_s.InstallStatus.Length > 0) _say(_s.InstallStatus); }, shown: () => _s.OfferInstall),
            On("login", "Start with Windows", "", "autostart login boot launch", () => _s.StartWithWindows, v => _s.StartWithWindows = v, () => _s.AutoStartSupported),
            On("hidden", "Start without opening the window", "It waits beside the clock", "minimised tray hidden", () => _s.StartMinimized, v => _s.StartMinimized = v),
            On("keep", "Keep running when I close the window", "Your devices stay connected", "background tray close quit", () => _s.CloseToTray, v => _s.CloseToTray = v)),
        Group(null,
            new TextRow
            {
                Id = "name", Title = "This PC's name", Words = "rename computer", Label = "Rename", Get = () => _s.DesktopName,
                Says = () => _s.NameStatus.Length > 0 ? _s.NameStatus : "Your other devices see it. After a new name, add your phone once more",
                Set = v => { _s.NewName = v; _s.RenameCommand.Execute(null); },
            }.Filled(),
            new PageRow { Id = "look", Title = "How the desk looks", Says = () => "Landscape, where devices stand, how they act", Words = "background wallpaper theme scenery wind night arrange hide reactions animation", Page = "look", Go = _go },
            On("flat", "Move the desk in 3D", () => _app.DeskStart.StaysStill ? _app.DeskStart.Says
                    : !_app.Desk.Flat && HIB.Views.Desk.DeskSurfaces.Why is not null ? HIB.Views.Desk.DeskSurfaces.Says + (HIB.Views.Desk.DeskSurfaces.TriesLater ? ". It's tried again later; switch it on to try now" : ". Switch it on to try again") : "Off shows still pictures and saves power", "graphics gpu performance animation 3d flat",
                () => !_app.Desk.Flat && !_app.DeskStart.StaysStill && HIB.Views.Desk.DeskSurfaces.Why is null,
                v => { if (v) { _app.DeskStart.TryAgain(); HIB.Views.Desk.DeskSurfaces.TryAgain(); } _app.Desk.Flat = !v; })),
        Group("By itself",
            On("handoff", "Offer to carry on where I was", "The page you had in front on the other device, when you come here", "continue handoff resume browser tab page", () => _app.Core.Handoff.On, v => _app.Core.Handoff.On = v),
            On("followme", "Follow me", "When you walk to another device, that page is offered there at once. This PC notices you by its mouse and keyboard; it has no camera part",
                "near walk presence come along", () => _app.Core.Follow.On, v => _app.Core.Follow.On = v, () => _app.Core.Handoff.On),
            On("followmusic", "Take music along", "What plays here goes on there", "near walk follow song", () => _app.Core.Follow.WithMusic, v => _app.Core.Follow.WithMusic = v, () => _app.Core.Handoff.On && _app.Core.Follow.On),
            On("suggest", "Suggest what I usually do", () => _app.Next.ByThemselves is var n and > 0 ? $"{n} {(n == 1 ? "thing happens" : "things happen")} by itself" : "Learned on this PC, and it stays here", "predict suggestions habits routine learn", () => _app.Next.On, v => _app.Next.On = v),
            new PressRow { Id = "forget", Title = "What it learned about my habits", Words = "forget delete history suggestions", Button = () => "Forget it all", Run = () => { _app.Next.Forget(); _say("Forgotten"); }, Shown = () => _app.Next.On },
            On("care", "Looks after itself", () => _app.Core.Care.Last, "maintenance clean cache memory repair tidy", () => _app.Core.Care.On, v => _app.Core.Care.On = v)),
        Group(null,
            Open("keys", "Lock the mouse, jump to a computer, switch the monitor", "hotkey keybinds shortcuts change"),
            F is null ? null : Open("search", "Photos, files, apps and contacts on your phone", "find photo file contact")),
        Group(null,
            new PressRow
            {
                Id = "update", Title = "New version", Words = "update upgrade version check newest release download",
                Says = () => _app.Updates.Says ?? (_app.Updates.Ready is { } v ? $"H.I.B {v} is ready" : $"You have {_version.Replace("Version ", "")}"),
                Button = () => _app.Updates.Busy ? "" : _app.Updates.Ready is null ? "Check now" : "Update",
                Run = () => _ = _app.Updates.Ready is null ? _app.Updates.LookAsync(asked: true) : _app.Updates.UpdateAsync(),
            },
            On("updates", "Tell me about new versions", "Looks at H.I.B's page on GitHub once a day", "update automatic daily internet", () => _app.Updates.Daily, v => _app.Updates.Daily = v)),
        Group(null,
            Do("data", "H.I.B's own folder", "Settings and logs", "data storage appdata", "Open", () => _s.OpenDataFolderCommand.Execute(null)),
            Open("log", "For when something goes wrong", "diagnostics report bug problem"),
            Open("about", _version, "version maker credits"),
            new PressRow { Id = "uninstall", Title = "Remove H.I.B from this PC", Says = () => "Received files stay", Words = "uninstall delete", Button = () => "Uninstall", Danger = true, Run = () => _s.UninstallFromThisPcCommand.Execute(null), Shown = () => _s.IsInstalled }),
    ];

    readonly string _version = new AboutViewModel().Version;

    IReadOnlyList<RowGroup> Phone() =>
    [
        F is { } f ? Group("Its screen",
            new PressRow
            {
                Id = "screen", Title = "Its screen on this PC", Words = "adb wireless debugging connect usb mirror control", Waits = () => f.Adb.IsConnected ? null : NeedsPhone(),
                Says = () => f.Adb.IsConnected ? "Connected" + (f.Adb.Mode == HIB.Features.Adb.AdbConnectionMode.Wired ? " with the cable" : "") : f.Adb.IsConnecting ? "Connecting…" : "Needs Wireless debugging on the phone",
                Button = () => f.Adb.IsConnected ? "Disconnect" : "Connect",
                Run = () => { if (f.Adb.IsConnected) _ = f.Adb.DisconnectAsync(true); else f.Setup.Show(); },
            },
            On("autoadb", "Connect it by itself", "", "adb automatic keep connected", () => f.AdbAutoConnect, v => { f.AdbAutoConnect = v; if (v) _ = f.AutoConnectAdbAsync(true); }),
            On("cable", "Use the cable when it's plugged in", "", "usb wired adb", () => f.Adb.WiredAdbEnabled, v => { f.Adb.WiredAdbEnabled = v; if (v) _ = ReadCablesAsync(); }),
            new ChoiceRow
            {
                Id = "whichcable", Title = "Which phone on the cable", Words = "usb wired serial device", Shown = () => f.Adb.WiredAdbEnabled && _cables.Count > 1,
                Options = ["The first one", .. _cables], Get = () => f.Adb.SelectedWiredSerial is { } s && _cables.ToList().IndexOf(s) is >= 0 and var i ? i + 1 : 0, Set = i => f.Adb.SelectedWiredSerial = i == 0 ? null : _cables[i - 1],
            },
            Open("phone", "What it's doing, step by step", "adb console log terminal port")) : null!,
        Group("Your phone",
            Open("pair", "Point its camera at a code", "qr scan new connect device pairing key"),
            Do("disconnect", "Disconnect the phone", "It comes back when you open H.I.B on it", "unlink", "Disconnect", () => _ = _app.Core.Hub.DisconnectPhoneAsync(), shown: () => Linked),
            On("find", "Let the phone find this PC", "So it comes back by itself", "discovery mdns broadcast reconnect", () => _s.Discovery, v => _s.Discovery = v)),
        Group(null, Open("anywhere", "At home or away, with Tailscale", "tailscale vpn outside away internet travel remote", "Reach your devices from anywhere")),
        F is { } g ? Group(null, new FoldRow { Id = "stuck", Title = "If its screen won't connect", Words = "problem help stuck", Inside =
        [
            On("mdns", "Look for it on the network", "When the phone's own answer doesn't work", "port adb mdns discover", () => g.Adb.FallbackToMdns, v => g.Adb.FallbackToMdns = v),
            On("fresh", "Start fresh each time", "Slower, but gets past a stuck connection", "restart kill server adb", () => g.Adb.AlwaysKillAdbBeforeConnect, v => g.Adb.AlwaysKillAdbBeforeConnect = v),
        ] }) : null!,
    ];

    IReadOnlyList<RowGroup> Messages() =>
    [
        Group("Notifications",
            On("toasts", "Show the phone's notifications on this PC", "Off keeps this PC quiet", "toast popup mute silence quiet do not disturb dnd", () => _s.NotificationToasts, v => _s.NotificationToasts = v),
            On("silent", "Silent ones too", "", "toast quiet", () => _s.SilentToasts, v => _s.SilentToasts = v, () => _s.NotificationToasts),
            On("quietgames", "Quiet while I play", "No pop-ups while a game or a film fills a screen. Calls still show", "game gaming full screen fullscreen disturb dnd movie", () => _app.Desk.QuietGames, v => _app.Desk.QuietGames = v),
            new SliderRow { Id = "seconds", Title = "How long they stay", Words = "toast duration time seconds", Low = 3, High = 30, Get = () => _s.ToastSeconds, Set = v => _s.ToastSeconds = (int)Math.Round(v), Text = v => $"{Math.Round(v)} s", Shown = () => _s.NotificationToasts },
            On("stacks", "Group by app", "", "stack bundle list", () => _notes.IsStacked, v => _notes.IsStacked = v)),
        F is { } f ? Group("Login codes",
            On("codes", "Copy login codes for me", "A code that arrives on the phone is ready to paste", "otp verification sms 2fa password", () => f.Codes.IsAutoCopyEnabled, v => f.Codes.IsAutoCopyEnabled = v),
            On("codesback", "Then put back what I had copied", "After a minute and a half", "clipboard restore", () => f.Codes.IsRestoreEnabled, v => f.Codes.IsRestoreEnabled = v, () => f.Codes.IsAutoCopyEnabled)) : null!,
        Group("Calls",
            On("callpop", "Show calls on this PC", "", "incoming ringing popup", () => _s.CallPopups, v => _s.CallPopups = v),
            F is null ? null : On("hear", "Hear calls on this PC", "You talk into the phone", "call audio speaker automatic", () => F.Calls.Audio.AutoHearCalls, v => F.Calls.Audio.AutoHearCalls = v),
            F is null ? null : Open("calls", "Dial, answer, hang up", "dial number contact phone")),
    ];

    IReadOnlyList<RowGroup> Screen() => F is not { } f ? [] :
    [
        Group(null,
            new PressRow { Id = "tools", Title = "Something is missing", Says = () => "The tools that show the phone's screen aren't beside H.I.B. Install it again to get them", Words = "scrcpy adb tools", Button = () => "Check again", Run = () => f.Adb.Locator.Refresh(), Shown = () => !f.ToolsAvailable },
            Do("mirror", "Its screen in a window", "See it and use it from here", "mirror scrcpy cast", "Open", () => _ = f.Launcher.MirrorAsync()),
            Do("desktop", "Phone as a desktop", "Its own desktop in a window", "dex desktop mode", "Open", () => _ = f.Launcher.DesktopAsync()),
            Do("closewindows", "Close its windows", "", "stop mirror", "Close", () => f.Mirror.StopAll(), shown: () => f.Mirror.IsMirroring),
            new PressRow { Id = "snap", Title = "Take a picture with the phone", Says = () => "It lands here, ready to paste", Words = "photo camera scan document", Waits = NeedsPhone, Button = () => _app.Core.Camera.IsWaiting ? "Close the camera" : "Open the camera", Run = () => _ = CameraActions.ToggleAsync(_app) },
            new PressRow { Id = "camera", Title = "Live camera", Says = () => "What it sees, in a window here", Words = "webcam video", Waits = () => f.Camera.IsRunning ? null : NeedsScreen(), Button = () => f.Camera.IsRunning ? "Stop" : "Start", Run = () => f.Camera.Toggle() }),
        Group(null,
            Open("picture", "Sharpness, always on top, keep it awake", "scrcpy bitrate resolution mirror quality"),
            Open("webcam", "For Teams, Zoom and others", "usb webcam zoom teams obs", "Use the phone as a webcam")),
    ];

    /// <summary>The page "Folders my other devices can see".</summary>
    public IReadOnlyList<RowGroup> Shown()
    {
        var f = _app.Core.SharedFiles;
        return new[]
        {
            Group(null, f.Folders.Select(x => (Row)new PressRow { Id = "take:" + x.Path, Title = x.Name, Says = () => x.Path, Button = () => "Take out", Run = () => f.Remove(x.Path) }).ToArray()),
            f.TakenOut.Count == 0 ? null! : Group("Not shown", f.TakenOut.Select(x => (Row)new PressRow { Id = "put:" + x.Path, Title = x.Name, Says = () => x.Path, Button = () => "Show", Run = () => f.PutBack(x.Path) }).ToArray()),
            Group(null, new PressRow { Id = "addfolder", Title = "Another folder or disk", Button = () => "Add…", Run = () => _ = AddFolderAsync() }),
        }.Where(g => g is not null && g.Rows.Count > 0).ToList();
    }

    async System.Threading.Tasks.Task AddFolderAsync()
    {
        if (await SpaceActions.PickFolderAsync(_app, "Show this folder on my other devices") is { } path && !_app.Core.SharedFiles.Add(path)) _say("That folder can't be shown. Choose one of your own");
    }

    /// <summary>The page "Picture quality and windows".</summary>
    public IReadOnlyList<RowGroup> Picture()
    {
        if (F is not { } f) return [];
        var m = f.Mirror.Settings;
        int[] sizes = [720, 1024, 1200, 1600, 2400, 0], rates = [2, 4, 8, 16, 32], scales = [120, 160, 192, 240, 320];
        static int Near(int[] all, int v) => v == 0 && all.Contains(0) ? Array.IndexOf(all, 0) : Array.IndexOf(all, all.Where(x => x != 0).MinBy(x => Math.Abs(x - v)));
        return
        [
            Group("Picture",
                new ChoiceRow { Id = "sharp", Title = "Sharpness", Words = "resolution size", Options = ["Light", "Good", "Sharp", "Sharper", "Very sharp", "As sharp as the phone"], Get = () => Near(sizes, m.Resolution), Set = i => m.Resolution = sizes[i] },
                new ChoiceRow { Id = "rate", Title = "How much it may send", Says = () => "More looks better and needs better Wi-Fi", Words = "bitrate mbit data", Options = ["Very little", "Normal", "More", "Much", "Very much"], Get = () => Near(rates, m.BitrateMbps), Set = i => m.BitrateMbps = rates[i] },
                new ChoiceRow { Id = "scale", Title = "Size of things in desktop mode", Words = "dpi scale desktop", Options = ["Smallest", "Small", "Normal", "Big", "Biggest"], Get = () => Near(scales, int.TryParse(m.DesktopDpi, out var d) ? d : 192), Set = i => m.DesktopDpi = scales[i].ToString() }),
            Group("Its window",
                On("ontop", "Always on top", "", "window front pin", () => m.AlwaysOnTop, v => m.AlwaysOnTop = v),
                On("place", "Always open in the same place", "At the top left of your main monitor", "position window manual", () => m.ManualPosition, v => m.ManualPosition = v),
                On("continue", "Carry on with the app that's open", "Opening an app here doesn't start it over", "continue app keep", () => m.ContinueApp, v => m.ContinueApp = v),
                On("direct", "Type with this PC's keyboard as it is", "For games and other languages", "uhid keyboard direct keys input layout", () => m.DirectKeyInput, v => m.DirectKeyInput = v)),
            Group("The phone meanwhile",
                On("awake", "Keep it awake", "While it's charging", "stay awake sleep", () => m.StayAwake, v => m.StayAwake = v),
                On("dark", "Turn its own screen off", "You still see it here", "black screen off battery", () => m.TurnScreenOff, v => m.TurnScreenOff = v),
                On("nosound", "Leave its sound on the phone", "", "audio mute mirror", () => m.NoAudio, v => m.NoAudio = v)),
        ];
    }

    IReadOnlyList<RowGroup> Files() =>
    [
        Group("Copy and paste",
            On("clip", "Copy here, paste there", "Between this PC and your phone", "clipboard sync share", () => _s.ClipboardSync, v => _s.ClipboardSync = v),
            On("clipimg", "Pictures too", "", "clipboard images", () => _s.ClipboardImages, v => _s.ClipboardImages = v, () => _s.ClipboardSync),
            Open("clipboard", "Copy again, or put something on the phone's", "history paste text", "Clipboard history")),
        Group("Files",
            Do("downloads", "Where files land", _s.DownloadsPath, "downloads folder save received", "Open", () => PlatformShell.Open(_s.DownloadsPath)),
            new PageRow { Id = "files", Title = "Files of all devices", Says = () => "Look through them, search, send", Words = "transfer history send received browse", Page = "files", Go = _go },
            On("shared", "Show my files on my other devices", () => _app.Core.Guard.Stands == HIB.Core.Guard.GuardStands.Managed && !_app.Core.SharedFiles.On ? "Off, because an organisation manages this PC" : "Only on your own, and only to look and fetch", "share browse other devices privacy",
                () => _app.Core.SharedFiles.On, v => _app.Core.SharedFiles.On = v),
            new PageRow { Id = "shown", Title = "Folders my other devices can see", Says = () => string.Join(", ", _app.Core.SharedFiles.Folders.Select(f => f.Name)), Words = "folder disk share allow", Page = "shown", Go = _go, Shown = () => _app.Core.SharedFiles.On },
            On("cloudfiles", "Download files from the cloud when I ask from another device", "", "onedrive cloud online", () => _app.Core.SharedFiles.Cloud, v => _app.Core.SharedFiles.Cloud = v, () => _app.Core.SharedFiles.On),
            On("shelf", "Show my devices when I drag a file", "At the top of the screen, to drop it on one", "flick shelf drag drop", () => _s.ShowFlickShelf, v => _s.ShowFlickShelf = v)),
        Group("Flick",
            On("links", "Open links I flick here", "", "url browser automatic", () => _s.AutoOpenLinks, v => _s.AutoOpenLinks = v),
            Open("flick", "Teach the phone where your monitors are", "throw point screens teach aim")),
    ];

    IReadOnlyList<RowGroup> Computers()
    {
        var roam = _app.Core.Roam;
        var off = _app.Core.Space.Devices.Where(d => _app.Core.Style.Hidden(d.Id)).Select(d => (d.Id, d.Name)).ToList();
        return
        [
            Group(null,
                Do("arrange", "Arrange screens", "So the mouse goes over the right edge", "layout position monitors desk room", "Open", () => _app.Room.Show()),
                On("stay", "Keep my mouse on this PC", () => roam.Shortcuts.LockText + " does the same", "lock pointer cursor", () => roam.UserLock && roam.ControllingId is null, v => roam.SetUserLock(v)),
                On("game", "Games keep the mouse", "Push twice at the edge to leave", "game mode full screen", () => _s.RoamGameMode, v => _s.RoamGameMode = v),
                On("together", "Lock them together", "Locking this PC locks your other computers", "win l lock", () => _s.RoamLockTogether, v => _s.RoamLockTogether = v),
                On("follow", "The shared monitor follows the mouse", "It shows the computer you move to", "monitor switch input ddc hdmi vga", () => _s.RoamMonitorFollows, v => _s.RoamMonitorFollows = v)),
            Group(null,
                On("remoteon", "The phone may see and use this PC", "", "remote control view screen allow", () => _app.Core.Remote.Allowed, v => _app.Core.Remote.Allowed = v),
                new PageRow { Id = "guard", Title = "Lock screen and admin windows", Says = () => _app.Core.Guard.Stands switch { HIB.Core.Guard.GuardStands.Ready => "On", HIB.Core.Guard.GuardStands.Managed => "Not on a PC an organisation manages", _ => "Type your password here from your phone or another computer" }, Words = "guard password uac administrator sign in login unlock fingerprint lock screen", Page = "remote", Go = _go, Shown = () => _app.Core.Guard.Stands != HIB.Core.Guard.GuardStands.NotHere },
                Open("remote", "Who is looking, staying reachable, waking it", "remote unlock locked awake wake on lan sleep magic packet"),
                Open("keys", "Lock, jump, switch the monitor", "hotkey", "Shortcuts for these")),
            off.Count == 0 ? null! : Group("Off the desk", off.Select(c => (Row)new PressRow
            {
                Id = "back:" + c.Id, Title = c.Name, Says = () => "It stays connected, it just isn't shown", Words = "hidden removed computer bring back", Button = () => "Bring back", Run = () => _app.Core.Style.Set(HIB.Core.Look.StyleRules.Hide(c.Id), (bool?)null),
            }).ToArray()),
        ];
    }

    IReadOnlyList<RowGroup> Sound() => F is not { } f ? [] :
    [
        Group(null,
            new PressRow
            {
                Id = "playhere", Title = "Play the phone's sound on this PC", Words = "audio speaker music", Waits = () => f.Audio.IsActive ? null : NeedsScreen(), Says = () => f.Audio.IsActive ? "Playing here" : f.Audio.LastError ?? "",
                Button = () => f.Audio.IsActive || f.Audio.IsStarting ? "Stop" : "Start", Run = () => f.Audio.Toggle(),
            },
            On("both", "Keep playing on the phone too", "", "audio both duplicate", () => f.Audio.KeepPlayingOnPhone, v => f.Audio.KeepPlayingOnPhone = v),
            new SliderRow { Id = "volume", Title = "Phone volume", Words = "loud quiet", Waits = NeedsPhone, Get = () => _app.Core.Hub.NowPlaying?.Volume ?? 0, Set = v => _ = _app.Core.Hub.SetVolumeAsync((int)Math.Round(v)) }),
        Group(null,
            On("soundout", "Play this PC's sound on my other devices", "Pull what plays onto a device on your desk", "music send speaker stream hear elsewhere", () => _app.Core.Music.SoundOut, v => _app.Core.Music.SoundOut = v, () => _app.Core.Music.SoundIsPossible),
            On("bubble", "Show what plays on the desk", "", "music song player bubble", () => _app.Core.Style.Bubble, v => _app.Core.Style.Set("bubble", v)))
    ];

    IReadOnlyList<RowGroup> Lock() => F is not { } f ? [] :
    [
        Group(null,
            new PressRow { Id = "ring", Title = "Ring the phone", Says = () => "Even when it's silent", Words = "find lost sound", Waits = () => f.Ring.CanRing ? null : NeedsPhone(), Button = () => f.Ring.IsRinging ? "Stop" : "Ring", Run = () => f.Ring.Toggle() },
            Open("findmy", "On the map, with a message on its screen", "location map where lost message", "Find the phone"),
            Do("lock", "Lock the phone", "", "secure", "Lock", () => { f.FindMy.Lock(); _say("The phone is being locked"); }, () => f.Ring.CanRing ? null : NeedsPhone())),
        Group("When it isn't near",
            new PressRow { Id = "relay", Title = "Over the internet", Says = () => f.FindMy.RelayTestResult ?? (f.FindMy.Relay.IsAvailable ? "Ready" : "Ready once your phone has been connected"), Words = "relay away internet test", Button = () => f.FindMy.IsTestingRelay ? "Testing…" : "Test", Run = () => f.FindMy.TestRelay() }),
    ];

    IReadOnlyList<RowGroup> Assistant() =>
    [
        Group(null,
            On("mayuse", "Let my assistant use this computer", "It can look, click and type for you. A notice with Stop shows while it does", "allow control permission", () => _s.AssistantAllowed, v => _s.AssistantAllowed = v),
            F is null ? null : new PageRow { Id = "key", Title = "Its key and model", Says = () => F.Agent.HasApiKey ? "Ready" : "Gemini has a free one", Words = "api key gemini claude model provider", Page = "agent.key", Go = _go },
            F is null ? null : new PageRow { Id = "memory", Title = "What it remembers", Says = () => F.Agent.Habits.Notes.Count switch { 0 => "Nothing yet", 1 => "One thing", var n => $"{n} things" }, Words = "memory forget rules routine habits", Page = "agent.memory", Go = _go },
            F is null ? null : new PageRow { Id = "ask", Title = "Ask it something", Says = () => "", Words = "agent chat jarvis", Page = "agent", Go = _go }),
        F is not { } f ? null! : Group(null,
            On("trusted", "Do everything without asking me", "On: it sends, deletes, calls, runs commands, uploads files and changes settings on its own. It still asks before it pays for anything. A web page or a message could try to trick it, so switch this on only if you're fine with that.",
                "permission allow always confirm ask trust", () => f.Agent.Settings.Trusted, v => f.Agent.Settings.Trusted = v)),
        F is not { Agent.Settings: { } may } ? null! : Group("Always require my approval for",
            On("asksend", "Sending messages, emails and posts", "", "confirm permission approve", () => may.ConfirmSending, v => may.ConfirmSending = v, () => !may.Trusted),
            On("askdelete", "Deleting things", "", "confirm permission approve remove", () => may.ConfirmDeletes, v => may.ConfirmDeletes = v, () => !may.Trusted),
            On("askcall", "Placing calls", "", "confirm permission approve", () => may.ConfirmCalls, v => may.ConfirmCalls = v, () => !may.Trusted),
            On("askreach", "Running commands and uploading files", "Installing too, and everything it hands to a web page", "confirm permission approve terminal install upload", () => may.ConfirmReach, v => may.ConfirmReach = v, () => !may.Trusted),
            On("askother", "Settings and anything else that's hard to undo", "Paying is always asked for", "confirm permission approve accounts security", () => may.ConfirmOther, v => may.ConfirmOther = v, () => !may.Trusted)),
    ];

    /// <summary>Everything that has all the words, with the page it's on.</summary>
    public IReadOnlyList<(Area Area, Row Row)> Find(string text)
    {
        var words = text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var all = Area.All.SelectMany(a => Rows(a.Id).SelectMany(g => g.All).Where(r => r is not FoldRow && r.IsShown).Select(r => (Area: a, Row: r))).ToList();
        all.AddRange(Picture().SelectMany(g => g.All).Select(r => (Area.Of(AreaId.Screen), r)));
        return all.Where(x => x.Row.Matches(words) || words.All(w => x.Area.Title.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(x => x.Row.Id).OrderByDescending(x => words.All(w => x.Row.Title.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}
