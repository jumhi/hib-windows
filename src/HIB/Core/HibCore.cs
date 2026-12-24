using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Discovery;
using HIB.Core.Link;
using HIB.Core.Pairing;
using HIB.Core.Phone;

namespace HIB.Core;

public sealed class HibCoreOptions
{
    public string DataDir { get; set; } = AppPaths.DataDir;
    public int Port { get; set; } = LinkServerOptions.PortFromEnvironment();
    /// <summary>mDNS + UDP presence. Off when HIB_NO_DISCOVERY=1, HIB_TEST=1 or HIB_PORT is set (test mode); HIB_DISCOVERY=1 forces it on.</summary>
    public bool EnableDiscovery { get; set; } = DiscoveryDefault();
    /// <summary>The settings Setup kept before the last update; used when the ones here are broken.</summary>
    public string? SettingsBefore { get; set; }
    public Func<string> DownloadsDir { get; set; } = () => AppPaths.DownloadsDir;
    public TimeSpan? PingInterval { get; set; }
    public TimeSpan? ActivityTimeout { get; set; }
    /// <summary>Peer link, activity and Flick-to-phone settings (SPACE.md).</summary>
    public HIB.Core.Space.SpaceOptions Space { get; set; } = new();
    /// <summary>Shared mouse &amp; keyboard (SPACE.md §9): the input platform (Windows hooks by default).</summary>
    public HIB.Core.Roam.RoamOptions Roam { get; set; } = new();
    /// <summary>Point to act (SPACE.md §11.3): what Desk Deck / Remote / media do here (Windows by default, nothing elsewhere).</summary>
    public Func<HIB.Core.Act.IDesktopControl> Desktop { get; set; } = HIB.Core.Act.DesktopControls.CreateDefault;
    /// <summary>Desk Deck's live state (CPU, memory, battery, network).</summary>
    public Func<HIB.Core.Act.ISystemStats> Stats { get; set; } = HIB.Core.Act.DesktopControls.CreateStats;
    /// <summary>Phone Remote (SPACE.md §15): capture + encode and the system parts (Windows by default, nothing elsewhere).</summary>
    public HIB.Core.Remote.PhoneRemoteOptions Remote { get; set; } = new();
    /// <summary>The assistant using this computer (SPACE.md §20): Windows by default, nothing elsewhere.</summary>
    public HIB.Core.Assistant.AssistantOptions Assistant { get; set; } = new();
    /// <summary>The part that drives the lock screen (SPACE.md §23): Windows by default, nothing elsewhere.</summary>
    public Func<HIB.Core.Guard.IGuardSystem> Guard { get; set; } = () => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("HIB_PORT") is null ? new HIB.Core.Guard.Windows.WindowsGuardSystem() : new HIB.Core.Guard.NoGuardSystem();
    /// <summary>The files other devices of this person may look through (SPACE.md §35).</summary>
    public HIB.Core.Files.FilesOptions Shared { get; set; } = new();
    /// <summary>What plays here and its sound (SPACE.md §34): Windows by default, nothing elsewhere.</summary>
    public HIB.Core.Music.MusicOptions Music { get; set; } = new();
    /// <summary>Talking with the assistant: the microphone, what turns speech into words, and its voice (Windows by default, nothing elsewhere).</summary>
    public HIB.Core.Assistant.TalkOptions Talk { get; set; } = new();
    /// <summary>Waking computers (SPACE.md §23.7).</summary>
    public HIB.Core.Wake.WakeOptions Wake { get; set; } = new();
    /// <summary>How often an open Desk Deck gets deckState (2 s like the Mac).</summary>
    public TimeSpan? DeckInterval { get; set; }

    static bool DiscoveryDefault()
    {
        if (Environment.GetEnvironmentVariable("HIB_DISCOVERY") is "1" or "true") return true;
        var off = Environment.GetEnvironmentVariable("HIB_NO_DISCOVERY");
        if (off is "1" or "true") return false;
        if (Environment.GetEnvironmentVariable("HIB_TEST") is "1" or "true") return false;
        return Environment.GetEnvironmentVariable("HIB_PORT") is null;
    }
}

/// <summary>
/// Everything that is not UI: settings, link server, discovery, phone state, file receiver.
/// The Avalonia app and the fake-phone tests both build on this.
/// </summary>
public sealed class HibCore : IDisposable
{
    readonly List<string> _log = new();
    readonly object _logGate = new();

    public FlickLanding Landing { get; }

    public HibCore(HibCoreOptions? options = null)
    {
        Options = options ?? new HibCoreOptions();
        Directory.CreateDirectory(Options.DataDir);
        Settings = AppSettings.Load(Options.DataDir, Options.SettingsBefore);
        Link = new LinkServer(Settings, new LinkServerOptions
        {
            Port = Options.Port,
            PingInterval = Options.PingInterval ?? TimeSpan.FromSeconds(4.5),
            ActivityTimeout = Options.ActivityTimeout ?? TimeSpan.FromSeconds(20),
        });
        Link.Log += AddLog;
        Hub = new PhoneHub(Link, Settings, Options.DataDir);
        Hub.Log += AddLog;
        Link.SavedAppPackagesProvider = () => Hub.Apps.Keys.OrderBy(k => k).ToList();
        Files = new FileReceiver(Link, Options.DownloadsDir, Path.Combine(Options.DataDir, "incoming"));
        Files.Log += AddLog;
        Sender = new FileSender(Link);
        Sender.Log += AddLog;
        Ecosystem = new PhoneEcosystem(Link);
        var space = new HIB.Core.Space.SpaceEngine(Link, Ecosystem, Sender, Files, Hub, Options.DataDir, Options.Space)
        {
            RememberedPhoneName = () => Settings.LastPhoneName,
        };
        space.Log += AddLog;
        Space = space;
        // §19: "Take a picture" with the phone's camera; the pictures land here and on the clipboard.
        Camera = new PhoneCamera(Link, Files, Hub, () => space.ThisDeviceName, () => Clipboard);
        Camera.Log += AddLog;
        Roam = new HIB.Core.Roam.RoamEngine(space, Link, Options.DataDir, Options.Roam) { Clipboard = () => this.Clipboard };
        Roam.Log += AddLog;
        Roam.AttachFiles(Files); // SPACE.md §9.5.1: a dropped file is saved where it was let go
        // §22.2, §22.3: a throw can land on the desktop or the clipboard, and be taken back.
        Landing = new FlickLanding(Link, Hub, Files, () => Clipboard, () => ClipboardBridge);
        Landing.Log += AddLog;
        var dropped = Files.DestinationFor;
        Files.DestinationFor = (id, name) => Landing.DestinationFor(id, name) ?? dropped?.Invoke(id, name);
        FlickPicker = new FlickScreenPicker(Path.Combine(Options.DataDir, "flick-screens.json"));
        Aim = new PointAim(Link);
        Aim.Log += AddLog;
        space.Screens = () => Aim.Screens; // §21: this computer's look names its monitors
        // §18.1: screensInfo carries this computer's input and shown on each shared-capable monitor, and goes again when they change.
        Aim.MonitorState = Roam.MonitorState;
        Roam.MonitorStateChanged += Aim.MonitorStateChanged;
        Deck = new HIB.Core.Act.DeskDeck(Link, Options.Desktop(), Options.Stats(), Options.DeckInterval) { Audio = () => space.Audio };
        Deck.Log += AddLog;
        // Phone Remote (SPACE.md §15): /screen, remoteHello, lock state, focus; input stays remoteControl → Deck.
        Remote = new HIB.Core.Remote.PhoneRemote(Link, Settings, () => Deck.Control.IsAvailable, () => Aim.Screens, Options.Remote);
        Remote.Log += AddLog;
        Deck.RemoteInputAllowed = () => Remote.Allowed;
        // §15.5: mouse_move_abs aims at the displays the phone sees; held keys are let go when its /screen session ends.
        Deck.Displays = Remote.Displays;
        Remote.SessionChanged += phone =>
        {
            if (phone is null) Deck.ReleaseHeld("remote session ended");
        };
        Roam.System.SessionLockChanged += Remote.ReportLock;
        // §20: the assistant here and on the user's other computer use this PC through one door. The user's other mouse
        // (Roam) and phone (Remote) are the user's own hands: the assistant waits for them too.
        var host = new HIB.Core.Assistant.AssistantHost(Options.Assistant, () => Deck.Control, () => Settings.AssistantAllowed);
        host.Log += AddLog;
        Assistant = new HIB.Core.Assistant.AssistantComputers(space, host, Options.Assistant);
        if (host.Files is { } files) files.Copy = async path =>
        {
            try { return ClipboardBridge is { } clipboard && await clipboard.SetFilesAsync([path]).ConfigureAwait(false); }
            catch { return false; } // another program holds the clipboard
        };
        if (host.Work is { } work) work.CopiedPicture = async () =>
        {
            try { return ClipboardBridge is { } clipboard ? await clipboard.GetImagePngAsync().ConfigureAwait(false) : null; }
            catch { return null; }
        };
        Roam.HandsUsed += host.NoteHands;
        Deck.InputUsed += host.NoteHands;
        // §23: the guard for the lock screen, and waking over the network.
        Bus = new HIB.Core.Space.LinkBus(Link, space);
        // §32: one look on all devices.
        Style = new HIB.Core.Look.StyleHost(Bus, space, Options.DataDir);
        Style.Log += AddLog;
        Guard = new HIB.Core.Guard.GuardHost(Bus, Options.Guard(), Link.DesktopName);
        Guard.Log += AddLog;
        Remote.Guard = Guard;
        Remote.AttachComputers(Bus, space.Network.Key);
        Remote.InputFromComputer += Deck.RemoteInput;
        Roam.GuardDrives = space.GuardDrives = () => Guard.Drives;
        Guard.Changed += Remote.GuardChanged;
        Guard.Changed += () => Roam.OnlyGuard(Guard.Status is { Desk: not HIB.Core.Guard.GuardState.AtUser });
        Roam.System.SessionLockChanged += Guard.ReportLock;
        Guard.ReportLock(Remote.IsLocked);
        GuardsElsewhere = new HIB.Core.Guard.GuardDevices(Bus, new HIB.Core.Guard.UserVault(Options.DataDir), () => space.ThisDeviceName, id => space.Network.Get(id)?.RemoteIp);
        GuardsElsewhere.Log += AddLog;
        Roam.GuardLines = GuardsElsewhere;
        Wake = new HIB.Core.Wake.WakeHost(Bus, () => space.ThisDeviceName, Options.DataDir, Options.Wake);
        Wake.Log += AddLog;
        // §35: the files of every device.
        SharedFiles = new HIB.Core.Files.FilesHost(Bus, space, Options.DataDir, Options.Shared, () => Guard.Stands == HIB.Core.Guard.GuardStands.Managed, () => Remote.IsLocked);
        SharedFiles.Log += AddLog;
        FilesAsk = new HIB.Core.Files.FilesAsk(Bus, space, SharedFiles, Files, Options.Shared.Silence);
        // §34: the music of every device, and this computer's sound on another one.
        Music = new HIB.Core.Music.MusicHost(Bus, Link, space, Hub, Options.DataDir, Options.Music, from => from is null ? Settings.LinkKeyBytes() : Bus.Has(from) && from != HIB.Core.Space.SpaceIds.Phone ? space.Network.Key() : null, () => Remote.IsLocked);
        Music.Log += AddLog;
        Link.SoundHandler = (ws, _, _, ct) => Music.Server.HandleAsync(ws, ct);
        // §26 to §29: one clipboard also without the phone, carrying on, and looking after itself.
        Everyday = new HIB.Core.Everyday.EverydayStore(Options.DataDir);
        ClipPeers = new HIB.Core.Phone.ClipPeers(Bus, space, () => Clipboard, () => ClipboardBridge, () => Roam.Mode == HIB.Core.Roam.RoamMode.Away, space.PhoneHas, Path.Combine(Options.DataDir, "clipboard"));
        ClipPeers.Log += AddLog;
        Handoff = new HIB.Core.Everyday.Handoff(Bus, space, Everyday);
        Handoff.Log += AddLog;
        Handoff.Locked = () => Remote.IsLocked;
        // §36: follow me, and what this PC says when it is asked who sits here or looks here.
        Follow = new HIB.Core.Everyday.FollowMe(Bus, space.Abilities, Everyday, Handoff, Music)
        {
            Locked = () => Remote.IsLocked,
            Steers = () => Roam.Mode == HIB.Core.Roam.RoamMode.Away,
            Steered = () => Roam.ControlledById is not null,
        };
        Follow.Log += AddLog;
        Care = new HIB.Core.Everyday.Care(Everyday)
        {
            Folders = () => [ClipPeers.Folder, Path.Combine(Options.DataDir, "incoming"), Path.Combine(Options.DataDir, "outgoing")],
            LookAgain = space.FindLost,
        };
        Care.Log += AddLog;
        Link.ConnectionChanged += (_, connected) =>
        {
            if (!connected && Udp is not null) _ = Udp.BurstAsync();
        };
    }

    public HibCoreOptions Options { get; }
    public AppSettings Settings { get; }
    public LinkServer Link { get; }
    public PhoneHub Hub { get; }
    public FileReceiver Files { get; }
    /// <summary>Desktop → phone / → other computer (through the phone) file sending.</summary>
    public FileSender Sender { get; }
    /// <summary>The other computers connected to the phone (multi-desktop).</summary>
    public PhoneEcosystem Ecosystem { get; }
    /// <summary>"Take a picture": the phone's camera, for this computer (SPACE.md §19).</summary>
    public PhoneCamera Camera { get; }
    public FlickScreenPicker FlickPicker { get; }
    /// <summary>Point &amp; Flick (SPACE.md §7): screensInfo, the aim light and the point target.</summary>
    public PointAim Aim { get; }
    /// <summary>Every other device (phone + computers): SPACE.md.</summary>
    public HIB.Core.Space.SpaceDirectory Space { get; }
    public ClipboardSync? Clipboard { get; private set; }
    /// <summary>The desktop clipboard (Roam carries it across on crossings, SPACE.md §9.4).</summary>
    public IClipboardBridge? ClipboardBridge { get; private set; }
    /// <summary>Shared mouse &amp; keyboard with another computer (SPACE.md §9).</summary>
    public HIB.Core.Roam.RoamEngine Roam { get; }
    /// <summary>Desk Deck, the Remote and media controls from the phone (SPACE.md §11.3).</summary>
    public HIB.Core.Act.DeskDeck Deck { get; }
    /// <summary>Phone Remote: the phone sees and drives this PC (SPACE.md §15).</summary>
    public HIB.Core.Remote.PhoneRemote Remote { get; }
    /// <summary>Every linked device, phone and computers alike.</summary>
    public HIB.Core.Space.LinkBus Bus { get; }
    /// <summary>The look all devices share: landscape, places, how each one acts (SPACE.md §32).</summary>
    public HIB.Core.Look.StyleHost Style { get; }
    /// <summary>This computer's files, for the person's other devices, and theirs for this one (SPACE.md §35).</summary>
    public HIB.Core.Files.FilesHost SharedFiles { get; }
    public HIB.Core.Files.FilesAsk FilesAsk { get; }
    /// <summary>What plays on every device (SPACE.md §34).</summary>
    public HIB.Core.Music.MusicHost Music { get; }
    /// <summary>"Lock screen and admin windows" (SPACE.md §23).</summary>
    public HIB.Core.Guard.GuardHost Guard { get; }
    /// <summary>Other PCs whose lock screen this computer may use.</summary>
    public HIB.Core.Guard.GuardDevices GuardsElsewhere { get; }
    /// <summary>Waking computers over the network (SPACE.md §23.7).</summary>
    public HIB.Core.Wake.WakeHost Wake { get; }
    /// <summary>What §26 to §29 keep on this computer.</summary>
    public HIB.Core.Everyday.EverydayStore Everyday { get; }
    /// <summary>One clipboard for all computers (SPACE.md §26).</summary>
    public HIB.Core.Phone.ClipPeers ClipPeers { get; }
    /// <summary>Carry on where you were (SPACE.md §27).</summary>
    public HIB.Core.Everyday.Handoff Handoff { get; }
    public HIB.Core.Everyday.FollowMe Follow { get; }
    /// <summary>H.I.B looks after itself (SPACE.md §29).</summary>
    public HIB.Core.Everyday.Care Care { get; }
    /// <summary>The computers the assistant can use, this one included (SPACE.md §20).</summary>
    public HIB.Core.Assistant.AssistantComputers Assistant { get; }

    /// <summary>"Let my assistant use this computer": off also ends what it is doing now.</summary>
    public bool AssistantAllowed
    {
        get => Settings.AssistantAllowed;
        set
        {
            if (Settings.AssistantAllowed == value) return;
            Settings.AssistantAllowed = value;
            Settings.Save();
            if (!value) Assistant.Host.Stop();
        }
    }

    public UdpPresence? Udp { get; private set; }
    public MdnsAdvertiser? Mdns { get; private set; }

    public event Action<string>? LogAdded;

    public IReadOnlyList<string> LogLines { get { lock (_logGate) return _log.ToList(); } }

    public void AddLog(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss} {line}";
        lock (_logGate)
        {
            _log.Add(stamped);
            if (_log.Count > 500) _log.RemoveRange(0, _log.Count - 500);
        }
        System.Diagnostics.Debug.WriteLine(stamped);
        HIB.Features.HibLog.Write("app", line); // hib.log (only once the app started it; scrubbed of keys)
        LogAdded?.Invoke(stamped);
    }

    public void AttachClipboard(IClipboardBridge bridge, TimeSpan? interval = null)
    {
        Clipboard?.Detach();
        ClipboardBridge = bridge;
        // SPACE.md §16: every clipboard write (phone link, Roam crossings, Flick text, login codes) goes through this one.
        Clipboard = new ClipboardSync(Link, Hub, Settings, bridge, interval, () => Space.ThisDeviceName);
        Clipboard.Log += AddLog;
        ClipPeers.Use(Clipboard);
        Clipboard.Start();
    }

    /// <summary>The Space engine behind <see cref="Space"/> (peer links, activity, Flick routing).</summary>
    public HIB.Core.Space.SpaceEngine SpaceEngine => (HIB.Core.Space.SpaceEngine)Space;

    public void Start()
    {
        if (Settings.Lost)
        {
            AddLog("The settings can't be read: nothing is connected and nothing is saved until the user decides");
            return;
        }
        if (Settings.FromCopy) AddLog("The settings couldn't be read: using their last good copy");
        Link.Start();
        ApplyTestSpaceEnvironment();
        SpaceEngine.Start();
        Guard.Start();
        Wake.Start();
        Music.Start();
        Follow.Start();
        if (Environment.GetEnvironmentVariable("HIB_PORT") is null) Care.Start();
        if (Options.EnableDiscovery && Settings.Discovery) StartDiscovery();
    }

    /// <summary>
    /// Test instances only (HIB_PORT set): HIB_NAME renames this computer, HIB_SPACE_KEY (base64, 32 bytes) sets the
    /// space key and HIB_SPACE_PEERS="Name=ip:port;Other=ip:port" remembers computers, so two apps can link
    /// directly on one machine without a phone.
    /// </summary>
    void ApplyTestSpaceEnvironment()
    {
        if (Environment.GetEnvironmentVariable("HIB_PORT") is null) return;
        if (Environment.GetEnvironmentVariable("HIB_NAME") is { Length: > 0 } name && name != Settings.DesktopName)
        {
            Settings.DesktopName = name;
            Settings.Save();
        }
        if (LenientJson.Base64(Environment.GetEnvironmentVariable("HIB_SPACE_KEY")) is { Length: LinkCrypto.KeySize } key)
            SpaceEngine.SetSpaceKey(key);
        foreach (var entry in (Environment.GetEnvironmentVariable("HIB_SPACE_PEERS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = entry.LastIndexOf('=');
            var colon = entry.LastIndexOf(':');
            if (eq <= 0 || colon <= eq || !int.TryParse(entry[(colon + 1)..], out var port)) continue;
            var id = entry[..eq].Trim();
            SpaceEngine.RememberPeer(id, id, "mac", new[] { entry[(eq + 1)..colon].Trim() }, port);
        }
    }

    void StartDiscovery()
    {
        Udp = new UdpPresence(() => Link.DesktopName, () => Settings.StableId!, () => Link.Port,
            () => Link.IsConnected, () => Settings.LastPhoneIps);
        Udp.Log += AddLog;
        Udp.PhoneIdle = () => Link.PhoneIdle;
        // SPACE.md §3.3.1: the peer beacon shares UDP 8889 (computers refresh each other's address without the phone).
        if (Options.Space.PeerLinks) Udp.Beacon = SpaceEngine;
        Udp.Start();
        Mdns = new MdnsAdvertiser(Link.DesktopName, Settings.StableId!, Link.Port);
        Mdns.Log += AddLog;
        Mdns.PhoneIdle = () => Link.PhoneIdle;
        Mdns.Start();
    }

    DateTime _lookedAgain;
    /// <summary>Someone opened H.I.B's window: whoever isn't linked is looked for quickly again (SPACE.md §17), at most once a minute.</summary>
    public void SomeoneIsHere()
    {
        if (DateTime.UtcNow - _lookedAgain < TimeSpan.FromMinutes(1)) return;
        _lookedAgain = DateTime.UtcNow;
        if (Udp is { } udp) udp.LookAgain(); else SpaceEngine.LookAgain();
    }

    /// <summary>Restart discovery (after a rename or network change).</summary>
    public void RestartDiscovery()
    {
        Udp?.Stop();
        Mdns?.Stop();
        Udp = null;
        Mdns = null;
        if (Options.EnableDiscovery && Settings.Discovery) StartDiscovery();
    }

    /// <summary>The QR text for the Pair page.</summary>
    public string BuildQr()
        => QrPayload.Build(NetworkInfo.GetLocalIPv4().Select(a => a.Address), Link.Port, Link.DesktopName, Settings.EncryptionKey!);

    /// <summary>New key → every phone must re-scan. Open sessions are dropped.</summary>
    public void ResetPairing()
    {
        var lost = Settings.Lost;
        Settings.ResetKey();
        Link.DropAllSessions();
        if (lost) Start();
        AddLog("Pairing key reset — scan the new QR on the phone");
    }

    /// <summary>Renaming breaks the phone's auto-reconnect until it re-scans.</summary>
    public void Rename(string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName == Settings.DesktopName) return;
        var before = Link.DesktopName;
        Settings.DesktopName = newName;
        Settings.Save();
        Style.Renamed(before, newName);
        Guard.Computer = newName;
        RestartDiscovery();
    }

    /// <summary>Asks known/discovered phones to connect to us (HTTP :8888/wakeup, UDP fallback).</summary>
    public async Task<bool> WakePhoneAsync(CancellationToken ct = default)
    {
        var ips = new List<string>(Settings.LastPhoneIps);
        if (Udp is not null)
            ips.AddRange(Udp.Phones.Where(p => Settings.LastPhoneName is null || p.Name == Settings.LastPhoneName).SelectMany(p => p.Ips));
        if (ips.Count == 0) return false;
        var ok = await WakeUpClient.WakeAsync(ips, Link.Port, Link.DesktopName, ct).ConfigureAwait(false);
        AddLog(ok ? "Wake-up sent" : "Wake-up: phone did not answer over HTTP (UDP sent)");
        return ok;
    }

    public void Dispose()
    {
        ClipPeers.Dispose();
        Follow.Dispose();
        Handoff.Dispose();
        Style.Dispose();
        FilesAsk.Dispose();
        Music.Dispose();
        SharedFiles.Dispose();
        Care.Dispose();
        Clipboard?.Dispose();
        Udp?.Dispose();
        Mdns?.Dispose();
        Assistant.Dispose();
        Guard.Dispose();
        GuardsElsewhere.Dispose();
        Wake.Dispose();
        Remote.Dispose();
        Roam.Dispose();
        Deck.Dispose();
        SpaceEngine.Dispose();
        Bus.Dispose();
        Aim.Dispose();
        Link.Dispose();
    }
}
