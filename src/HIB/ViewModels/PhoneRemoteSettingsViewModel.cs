// Settings › Phone remote (docs/SPACE.md §15.4; same words on the Mac): Allow viewing and control, Unlock from phone
// (on Windows it explains managed / not yet), Stay reachable when locked, who is viewing now (with Stop), and how to
// reach this computer from anywhere with Tailscale.
using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Remote;
using HIB.Services;

namespace HIB.ViewModels;

public sealed partial class PhoneRemoteSettingsViewModel : ViewModelBase
{
    public const string ManagedText = "Your organisation manages this PC, so Unlock from phone isn't available here. Viewing and control still work while it's unlocked.";
    public const string GuardOffText = "Off. Your phone and your other computers can use this PC only while it's unlocked, and not where Windows asks “allow this app?”. Set it up once and they can type your password, see the lock screen and answer there.";
    public const string GuardManagedText = "Your organisation manages this PC, so this isn't available here.";
    public const string StayAwakeText = "Doesn't fall asleep while it's locked and plugged in, so your devices can always reach it. The screen still goes dark.";
    public const string WifiNote = "On Wi-Fi, power saving can still drop the connection.";
    public const string TailscaleText = "To use Remote away from home, install Tailscale on the phone and on this PC and sign in to the same account on both. On a work or university PC, check with IT first.";

    readonly PhoneRemote _remote;
    readonly HIB.Core.Guard.GuardHost? _guard;
    readonly HIB.Core.Wake.WakeHost? _wake;
    readonly Func<System.Collections.Generic.IReadOnlyList<string>> _tailscale;
    bool _loading = true;

    public PhoneRemoteSettingsViewModel(AppController app) : this(app.Core.Remote, app.Core.Options.Remote.TailscaleAddrs, app.Core.Guard, app.Core.Wake) { }

    public PhoneRemoteSettingsViewModel(PhoneRemote remote, Func<System.Collections.Generic.IReadOnlyList<string>> tailscale,
        HIB.Core.Guard.GuardHost? guard = null, HIB.Core.Wake.WakeHost? wake = null)
    {
        (_guard, _wake) = (guard, wake);
        if (guard is not null) guard.Changed += () => Ui.Post(Refresh);
        if (wake is not null) wake.Changed += () => Ui.Post(Refresh);
        _remote = remote;
        _tailscale = tailscale;
        remote.StateChanged += () => Ui.Post(Refresh);
        remote.SessionChanged += _ => Ui.Post(Refresh);
        Refresh();
        _loading = false;
    }

    [ObservableProperty] public partial bool Allowed { get; set; }
    [ObservableProperty] public partial bool StayReachable { get; set; }
    [ObservableProperty] public partial string UnlockText { get; set; } = "";
    [ObservableProperty] public partial string ViewingText { get; set; } = "";
    [ObservableProperty] public partial bool IsViewing { get; set; }
    [ObservableProperty] public partial string TailscaleStatus { get; set; } = "";

    public string StayAwakeCaption => StayAwakeText;
    public string WifiCaption => WifiNote;
    public string TailscaleCaption => TailscaleText;

    partial void OnAllowedChanged(bool value)
    {
        if (!_loading) _remote.Allowed = value;
    }

    partial void OnStayReachableChanged(bool value)
    {
        if (!_loading) _remote.StayReachable = value;
    }

    [RelayCommand]
    void Stop() => _remote.Stop();

    // ---------------- lock screen and admin windows (§23) ----------------

    [ObservableProperty] public partial string GuardText { get; set; } = "";
    [ObservableProperty] public partial string GuardButton { get; set; } = "";
    [ObservableProperty] public partial bool HasGuard { get; set; }
    [ObservableProperty] public partial bool CanGuard { get; set; }
    [ObservableProperty] public partial bool GuardDrives { get; set; }
    [ObservableProperty] public partial string WakeText { get; set; } = "";
    [ObservableProperty] public partial bool CanTestWake { get; set; }
    [ObservableProperty] public partial bool AsksToSleep { get; set; }
    string _wakeSaid = "", _guardSaid = "";

    void ReadGuard()
    {
        var stands = _guard?.Stands ?? HIB.Core.Guard.GuardStands.NotHere;
        HasGuard = stands != HIB.Core.Guard.GuardStands.NotHere;
        CanGuard = HasGuard && stands != HIB.Core.Guard.GuardStands.Managed;
        var s = _guard?.Status;
        GuardDrives = s?.Driver is not null;
        var names = string.Join(", ", s?.Devices.Select(d => d.Name) ?? []);
        var old = s is not null && s.Version != HIB.Core.Install.InstallLayout.AppVersion;
        GuardText = _guardSaid.Length > 0 ? _guardSaid : stands switch
        {
            HIB.Core.Guard.GuardStands.Managed => GuardManagedText,
            HIB.Core.Guard.GuardStands.Ready when old => "On, but from an older H.I.B. Open it once to bring it up to date.",
            HIB.Core.Guard.GuardStands.Ready when s!.Driver is { } who => $"{who} is controlling this PC",
            HIB.Core.Guard.GuardStands.Ready => names.Length == 0 ? "On, but no device is allowed yet." : $"On. {names} may use this PC while it's locked and answer for administrators' programs.",
            HIB.Core.Guard.GuardStands.Starting => "Set up, but it doesn't answer. Open it to repair it.",
            _ => GuardOffText,
        };
        GuardButton = _guard?.IsWindowOpen == true ? "It's open" : stands == HIB.Core.Guard.GuardStands.Off ? "Set up" : old ? "Update" : "Open";
        UnlockText = stands == HIB.Core.Guard.GuardStands.Managed || _remote.UnlockState == RemoteUnlockAvailability.Managed ? ManagedText : !HasGuard ? "On Windows only."
            : s?.Unlock is not null ? "On. Your finger on the phone opens this PC." : "Your finger on the phone types your Windows password. Switch it on in “Lock screen and admin windows”, beside your phone.";
        CanTestWake = _wake?.Mine is { Nets.Count: > 0 };
        WakeText = _wakeSaid.Length > 0 ? _wakeSaid : _wake?.Mine switch
        {
            null => "Reading this PC's network cards…",
            { Nets.Count: 0 } => "This PC has no network card that could be woken.",
            { Can: "yes" } => "Windows lets the network wake this PC. Only a test shows whether its start-up settings (BIOS) do too.",
            { Why: "adapter" } => "Windows doesn't let the network wake this PC yet. “Lock screen and admin windows” can switch it on.",
            { Why: "battery" } => "It's running on battery. Most computers only wake when they're plugged in.",
            { Why: "modernStandby" } => "This kind of computer often can't be woken over the network. “Stay reachable when plugged in” keeps it awake instead.",
            _ => "It isn't known whether this PC can be woken. A test shows it.",
        };
    }

    [RelayCommand]
    async System.Threading.Tasks.Task OpenGuard()
    {
        if (_guard is null || _guard.IsWindowOpen) return;
        if (_guard.Stands != HIB.Core.Guard.GuardStands.Ready && !AsksIfHere) { AsksIfHere = true; return; }
        AsksIfHere = false;
        _guardSaid = "Windows asks you to allow it…";
        Refresh();
        var opened = await _guard.SetUpAsync();
        _guardSaid = "";
        Refresh();
        if (!opened && !_guard.IsWindowOpen) GuardText = "Nothing was changed: Windows didn't get a yes.";
    }

    /// <summary>
    /// Windows' question and the window after it can't be clicked from afar until this is set up: whoever starts it from another place is
    /// stuck in front of it. So H.I.B asks first.
    /// </summary>
    [ObservableProperty] public partial bool AsksIfHere { get; set; }
    public string IfHereText => "Do this sitting at this PC. Windows opens windows now that can't be clicked from another device, and somebody has to compare six digits here. If you're connected from somewhere else, do it later.";
    [RelayCommand] void NotHere() => AsksIfHere = false;

    [RelayCommand] void StopGuard() => _guard?.Stop();

    [RelayCommand] void TestWake() => AsksToSleep = true;
    [RelayCommand] void DontSleep() => AsksToSleep = false;

    [RelayCommand]
    async System.Threading.Tasks.Task SleepNow()
    {
        AsksToSleep = false;
        if (_wake is null) return;
        _wakeSaid = "Asking your other devices…";
        Refresh();
        _wakeSaid = await _wake.TestAsync() + ".";
        Refresh();
    }

    public void Refresh()
    {
        var was = _loading;
        _loading = true;
        Allowed = _remote.Allowed;
        StayReachable = _remote.StayReachable;
        ReadGuard();
        var phone = _remote.ViewingPhone;
        IsViewing = phone is not null;
        ViewingText = phone is not null ? $"Controlled from {phone}" : _remote.CanView ? "Nobody is viewing this PC" : "Viewing isn't available on this system";
        System.Collections.Generic.IReadOnlyList<string> addrs;
        try { addrs = _tailscale(); }
        catch { addrs = Array.Empty<string>(); }
        TailscaleStatus = addrs.Count > 0 ? "Tailscale on this PC: " + string.Join(", ", addrs.Take(2)) : "Tailscale isn't running on this PC.";
        _loading = was;
    }
}
