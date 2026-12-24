using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using HIB.Core;
using HIB.Core.Phone;
using HIB.Core.Platform;

namespace HIB.Services;

/// <summary>
/// The glue between the UI-free core and the desktop UI: toasts, call popups, flick landing,
/// window/tray handling. One instance, created in App.
/// </summary>
public sealed class AppController
{
    readonly IClassicDesktopStyleApplicationLifetime? _lifetime;
    DateTime _connectedAt = DateTime.MinValue;
    DateTime _lastCallSignal = DateTime.MinValue;
    DispatcherTimer? _callWatchdog;

    public AppController(HibCore core, IClassicDesktopStyleApplicationLifetime? lifetime)
    {
        Core = core;
        _lifetime = lifetime;
        Desk = new DeskStore(core.Options.DataDir);
        DeskStart = new DeskStart(core.Options.DataDir, HIB.Core.Install.InstallLayout.AppVersion);
        if (DeskStart.LastFailed) core.AddLog("[desk] the last start ended before its first 3D picture: still pictures this time");
        Anywhere = new Anywhere(this);
        Updates = new Updates(Desk, core.AddLog);
        if (lifetime is not null) Updates.Start();
        Current = this;
        Toasts = new ToastManager(() => MainWindow) { Quiet = () => Desk!.QuietGames && Playing() };
        Screens = new ScreenMap(() => MainWindow);
        Flick = new FlickPresenter(core.FlickPicker, Screens);
        // Every incoming Flick (phone, relay or direct peer link) flies in as the Mac's card.
        Cards = new HIB.Views.Flick.FlickCardManager(this);
        // Flick shelf, Explorer "Send to", --send-to pipe (the real desktop app only).
        if (lifetime is not null) SpaceUi = new SpaceUiHost(this);
        // Roam: shared mouse & keyboard — the edge glow, the drop catcher, the ghost card (SPACE.md §9).
        Roam = new RoamHost(this);
        // Phone Remote: "Controlled from <phone>" with Stop while the phone views this PC (SPACE.md §15.4).
        Remote = new RemoteHost(this);
        // The assistant (SPACE.md §20): "Your assistant is using this computer" with Stop, and the way it asks the others.
        Assistant = new AssistantDesk(this);
        // Point & Flick: screensInfo to the phone, the aim light and the point target (SPACE.md §7).
        Point = new PointFlickHost(this);
        // §23.3: another PC's guard wants to know this computer: six digits to compare.
        core.GuardsElsewhere.Compare += c => Ui.Post(() => { if (lifetime is not null) (Comparing = new GuardCompareWindow(c)).Show(); });
        // Room: "Your desk" from the Devices tab, and by itself when a new computer joins (SPACE.md §10.4).
        Room = new RoomPresenter(this, autoOpen: lifetime is not null);

        // §26 to §29: carrying on here, what you usually do next, and what H.I.B does by itself.
        if (OperatingSystem.IsWindows()) core.Handoff.Front = HIB.Core.Assistant.Windows.FrontPage.ReadAsync;
        Next = new Suggestions(this);
        if (lifetime is not null) Next.Start();

        core.Link.ConnectionChanged += (_, connected) =>
        {
            if (connected) _connectedAt = DateTime.UtcNow;
            else Ui.Post(() => Toasts.Close("call"));
        };
        core.Hub.NotificationPosted += n => Ui.Post(() => OnNotification(n));
        core.Hub.NotificationRemoved += id => Ui.Post(() => Toasts.Close("n:" + id));
        core.Hub.CallChanged += c => Ui.Post(() => OnCall(c));
        core.Hub.CallProgress += _ => _lastCallSignal = DateTime.UtcNow;
        core.Files.Received += f => Ui.Post(() => OnFileReceived(f));
        // "Take a picture" (SPACE.md §19): the phone needs a tap, or it couldn't.
        core.Camera.Notice += n => Ui.Post(() => Toasts.Show(new ToastViewModel
        {
            Key = "camera", Caption = "Take a picture", Title = n.Title, Body = n.Body, Icon = ImageUtil.AppIcon(), Seconds = 8,
        }));
        core.Camera.Changed += () => Ui.Post(CloseCameraTap);
        core.Files.Failed += (id, reason) => Ui.Post(() => OnFileFailed(id, reason));
    }

    public HibCore Core { get; }

    /// <summary>The running controller (for window-level drag-and-drop).</summary>
    public static AppController? Current { get; private set; }

    /// <summary>Last "Send to…" choice (target id: "phone" or a computer's name).</summary>
    public string? PreferredSendTarget { get; set; }

    /// <summary>Files dropped on the main window: send them to the preferred target (default: the phone).</summary>
    public void SendDroppedFiles(System.Collections.Generic.IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        // SPACE.md §5: an explicit pick, else the target rule (in use → last used → phone).
        var device = (PreferredSendTarget is { } pick ? Core.Space.Find(pick) : null) is { CanReceive: true } picked ? picked : Core.Space.DefaultTarget;
        var target = device is null ? null : new SendTarget(device.Id, device.Name,
            device.IsPhone ? "android" : device.Kind == HIB.Core.Space.SpaceDeviceKind.Windows ? "windows" : "mac", device.Online);
        if (target is null)
        {
            Toasts.Show(new ToastViewModel { Caption = "Send to phone", Title = "Phone not connected", Body = "Connect your phone, then drop the files again.", Icon = ImageUtil.AppIcon() });
            return;
        }
        _ = SendFilesAsync(paths, target);
    }

    /// <summary>ADB / mirroring / Find My / assistant services (null in core-only tests).</summary>
    public FeatureHost? Features { get; set; }
    public ToastManager Toasts { get; }
    /// <summary>A game or a film fills a screen (tests replace it).</summary>
    public Func<bool> Playing { get; set; } = HIB.Views.Shelf.FullScreenDetector.IsFullScreenAppInFront;
    /// <summary>What the user chose about the desk.</summary>
    public DeskStore Desk { get; }
    /// <summary>Whether the desk may try 3D this time.</summary>
    public DeskStart DeskStart { get; }
    /// <summary>Which devices can be reached away from home.</summary>
    public Anywhere Anywhere { get; }
    /// <summary>Whether there's a newer H.I.B.</summary>
    public Updates Updates { get; set; }
    /// <summary>Something leaves one device for another (ids; "self" is this PC).</summary>
    public event Action<string, string>? DeskSends;
    /// <summary>A line above a device; true while it's still going on.</summary>
    public event Action<string, string, bool>? DeskSays;
    /// <summary>The desk shows something on its way to a device; what comes back is called with how many got there.</summary>
    public Action<int> SendsOnDesk(string device, string what)
    {
        DeskSends?.Invoke("self", device);
        SayOnDesk(device, "Sending " + what, true);
        return ok => SayOnDesk(device, ok == 0 ? $"Couldn't send {what}" : $"Got {what}");
    }
    public void SayOnDesk(string device, string text, bool busy = false) => DeskSays?.Invoke(device, text, busy);
    /// <summary>This computer's monitors with their Point &amp; Flick ids.</summary>
    public ScreenMap Screens { get; }
    public FlickPresenter Flick { get; }
    public PointFlickHost Point { get; }
    public RoamHost Roam { get; }
    public RemoteHost Remote { get; }
    public AssistantDesk Assistant { get; }
    /// <summary>What can be carried on here, and what you usually do now.</summary>
    public Suggestions Next { get; }
    public RoomPresenter Room { get; }
    public HIB.Views.Flick.FlickCardManager Cards { get; }
    public SpaceUiHost? SpaceUi { get; }
    public Window? MainWindow => WindowOverride ?? _lifetime?.MainWindow;

    /// <summary>Used when there is no desktop lifetime (headless UI tests).</summary>
    public Window? WindowOverride { get; set; }

    /// <summary>Set by the main view model so toasts can jump to a page.</summary>
    public Action<string>? Navigate { get; set; }

    /// <summary>The six digits on screen, or null: only a person's own hand counts there.</summary>
    public GuardCompareWindow? Comparing { get; private set; }

    /// <summary>§23.7: wakes a computer and says how it went, above it on the desk and in one line.</summary>
    public async Task<string> WakeAsync(string id)
    {
        var name = Core.Space.Find(id)?.Name ?? id;
        Ui.Post(() => SayOnDesk(id, $"Waking {name}…", true));
        var said = Core.Wake.Says(id, name, await Core.Wake.WakeAsync(id).ConfigureAwait(false));
        Ui.Post(() => SayOnDesk(id, said.Length > 60 ? $"Couldn't wake {name}" : said));
        return said;
    }

    // ---------------- window / app ----------------

    public void ShowMainWindow(string? page = null)
    {
        var w = MainWindow;
        if (w is null) return;
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        if (page is not null) Navigate?.Invoke(page);
    }

    bool _quitting;

    public void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        try { Updates.Dispose(); } catch { }
        try { SpaceUi?.Dispose(); } catch { }
        try { Roam.Dispose(); } catch { }
        try { Remote.Dispose(); } catch { }
        try { Next.Dispose(); } catch { }
        try { Assistant.Dispose(); } catch { }
        try { Features?.Dispose(); } catch { }
        try { Core.Dispose(); } catch { }
        _lifetime?.Shutdown();
    }

    // ---------------- notifications ----------------

    void OnNotification(PhoneNotification n)
    {
        var s = Core.Settings;
        if (!s.NotificationToasts || n.Ongoing) return;
        if (n.IsSilent && !s.SilentToasts) return;
        if (DateTime.UtcNow - _connectedAt < TimeSpan.FromSeconds(4)) return; // backlog burst on connect

        var vm = new ToastViewModel
        {
            Key = "n:" + n.Id,
            Caption = string.IsNullOrWhiteSpace(n.App) ? "Phone" : n.App,
            Title = string.IsNullOrWhiteSpace(n.Title) ? n.App : n.Title,
            Body = n.Body,
            Icon = ImageUtil.FromFile(Core.Hub.IconFor(n.Package)),
            Seconds = s.ToastSeconds,
            OnClick = () => ShowMainWindow("notifications"),
            OnDismiss = () => _ = Core.Hub.DismissNotificationAsync(n.Id),
            OnReply = text => _ = Core.Hub.SendNotificationActionAsync(n.Id, n.Actions.FirstOrDefault(a => a.IsReply)?.Name ?? "Reply", text),
        };
        var reply = n.Actions.FirstOrDefault(a => a.IsReply);
        if (reply is not null)
        {
            vm.HasReply = true;
            vm.ReplyPlaceholder = reply.Name + "…";
        }
        foreach (var a in n.Actions.Where(a => !a.IsReply).Take(3))
            vm.Buttons.Add(new ToastButton(a.Name, () => { _ = Core.Hub.SendNotificationActionAsync(n.Id, a.Name); vm.Close(); }));
        Toasts.Show(vm);
    }

    // ---------------- calls ----------------

    void OnCall(CallInfo c)
    {
        _lastCallSignal = DateTime.UtcNow;
        if (c.IsOver)
        {
            Toasts.Close("call");
            _callWatchdog?.Stop();
            if (c.State == "missed")
                Toasts.Show(new ToastViewModel
                {
                    Caption = "Missed call",
                    Title = c.DisplayName,
                    Body = c.DisplayName != c.DisplayNumber ? c.DisplayNumber : "",
                    Icon = ImageUtil.FromBytes(c.ContactPhoto) ?? ImageUtil.AppIcon(),
                    Seconds = 15,
                    Urgent = true,
                });
            return;
        }
        if (!Core.Settings.CallPopups) return;

        var vm = new ToastViewModel
        {
            Key = "call",
            Persistent = true,
            IsCall = true,
            Caption = c.IsRinging ? (c.IsIncoming ? "Incoming call" : "Calling…") : "On a call",
            Title = c.DisplayName,
            Body = c.DisplayName != c.DisplayNumber ? c.DisplayNumber : "",
            Icon = ImageUtil.AppIcon(),
            Image = ImageUtil.FromBytes(c.ContactPhoto),
        };
        if (c.IsRinging && c.IsIncoming)
        {
            if (Features is { } f && f.Adb.CurrentSerial is not null)
                vm.Buttons.Add(new ToastButton("Answer here", () => { _ = f.Calls.AnswerHereAsync(); }, "primary"));
            vm.Buttons.Add(new ToastButton("Answer", () => { _ = Core.Hub.CallControlAsync("accept"); }, "primary"));
            vm.Buttons.Add(new ToastButton("Decline", () => { _ = Core.Hub.CallControlAsync("decline"); vm.Close(); }, "danger"));
        }
        else
        {
            if (Features is { } f && f.Adb.CurrentSerial is not null && !f.Calls.Audio.IsActive)
                vm.Buttons.Add(new ToastButton("Hear on PC", () => f.Calls.Audio.Toggle()));
            vm.Buttons.Add(new ToastButton("End call", () => { _ = Core.Hub.CallControlAsync("end"); vm.Close(); }, "danger"));
        }
        Toasts.Show(vm);
        StartCallWatchdog();
    }

    void StartCallWatchdog()
    {
        _callWatchdog?.Stop();
        _callWatchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _callWatchdog.Tick += (_, _) =>
        {
            // call_progress arrives every 5 s while ringing/off-hook; give up after 20 s of silence.
            if (DateTime.UtcNow - _lastCallSignal > TimeSpan.FromSeconds(20))
            {
                Toasts.Close("call");
                _callWatchdog?.Stop();
            }
        };
        _callWatchdog.Start();
    }

    // ---------------- flick + files ----------------

    void OnFileReceived(ReceivedFile f)
    {
        if (f.FlickId is not null || Core.FilesAsk.Mine(f)) return; // the Flick card or the Files page shows it
        var isImage = f.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                      || f.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                      || f.Name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase);
        var vm = new ToastViewModel
        {
            Caption = f.From is { Length: > 0 } from ? "From " + from : f.FlickId is not null ? "Flick" : "File received",
            Title = f.Name,
            Body = $"{FormatSize(f.Size)} · saved to {Path.GetFileName(Path.GetDirectoryName(f.Path))} · drag me anywhere",
            DragFilePath = f.Path,
            Icon = ImageUtil.AppIcon(),
            Image = isImage && f.Size < 30_000_000 ? ImageUtil.FromFile(f.Path) : null,
            Seconds = 10,
            OnClick = () => PlatformShell.Open(f.Path),
        };
        vm.Buttons.Add(new ToastButton("Open", () => { PlatformShell.Open(f.Path); vm.Close(); }, "primary"));
        vm.Buttons.Add(new ToastButton("Show in folder", () => { PlatformShell.RevealInFolder(f.Path); vm.Close(); }));
        Toasts.Show(vm, Flick.LandingScreen(f.FlickId));
    }

    void OnFileFailed(string id, string reason)
    {
        if (Cards.OwnsTransfer(id)) return; // shown on the Flick card
        if (reason == "Disconnected") return;
        Toasts.Show(new ToastViewModel { Caption = "File transfer", Title = "Transfer failed", Body = reason, Icon = ImageUtil.AppIcon() });
    }

    /// <summary>The "tap your phone" toast goes once the camera is open.</summary>
    void CloseCameraTap()
    {
        if (Core.Camera.State == PhoneCameraState.Open) Toasts.Close("camera");
    }

    // ---------------- send to phone / other computers ----------------

    /// <summary>
    /// Sends files to the phone (target "phone") or another computer, all at once: several files go as one bundle
    /// (SPACE.md §14 — one stack on a computer, one notification on the phone). One progress toast, then one result
    /// toast. Returns how many arrived.
    /// </summary>
    public async Task<int> SendFilesAsync(System.Collections.Generic.IEnumerable<string> paths, SendTarget target)
    {
        var all = paths.ToList();
        foreach (var folder in all.Where(Directory.Exists))
            Ui.Post(() => Toasts.Show(new ToastViewModel { Caption = "Send to " + target.Name, Title = "Folders can't be sent", Body = Path.GetFileName(folder), Icon = ImageUtil.AppIcon() }));
        var files = all.Where(p => !Directory.Exists(p)).ToList();
        if (files.Count == 0) return 0;
        var what = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} files";
        var key = "send:" + Guid.NewGuid().ToString("N");
        var total = files.Where(File.Exists).Sum(f => new FileInfo(f).Length);
        Ui.Post(() => Toasts.Show(new ToastViewModel
        {
            Key = key, Caption = "Send to " + target.Name, Title = "Sending " + what, Persistent = true,
            Body = total > 0 ? FormatSize(total) : "", Icon = ImageUtil.AppIcon(),
        }));
        var arrived = SendsOnDesk(target.Id, what);
        // Direct link, through the phone, or the phone itself (with Flick previews): SpaceDirectory routes it.
        System.Collections.Generic.IReadOnlyList<SendResult> results;
        try { results = await Core.Space.SendFilesAsync(target.Id, files).ConfigureAwait(false); }
        catch (Exception ex) { results = files.Select(f => new SendResult("", Path.GetFileName(f), false, ex.Message)).ToList(); }
        var ok = results.Count(r => r.Ok);
        var failed = results.FirstOrDefault(r => !r.Ok);
        arrived(ok);
        Ui.Post(() =>
        {
            Toasts.Close(key);
            Toasts.Show(new ToastViewModel
            {
                Caption = "Send to " + target.Name,
                Title = ok == files.Count ? "Sent " + what : ok == 0 ? "Couldn't send " + what : $"Sent {ok} of {files.Count} files",
                Body = failed is not null ? failed.Error ?? "" : target.IsPhone ? "Saved in Downloads/H.I.B on the phone" : $"It landed on {target.Name}",
                Icon = ImageUtil.AppIcon(),
                Seconds = failed is null ? 5 : 8,
            });
        });
        return ok;
    }

    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : $"{v:0.#} {units[i]}";
    }
}
