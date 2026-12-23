using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HIB.Core.Install;
using HIB.Services;

namespace HIB.ViewModels;

public enum SetupPhase { Ready, Working, Done, Failed }

/// <summary>The small Setup / uninstall window (H.I.B-Setup.exe, HIB.exe --install, HIB.exe --uninstall).</summary>
public partial class SetupViewModel : ViewModelBase
{
    readonly Installer _installer;
    readonly InstallSource _source;
    readonly string _runningExe;
    readonly InstallState _state;
    readonly InstallKind _kind;
    string? _installedExe;

    public SetupViewModel(SetupAction action, Installer installer, InstallSource source, string runningExe)
    {
        IsUninstall = action == SetupAction.Uninstall;
        _installer = installer;
        _source = source;
        _runningExe = runningExe;
        _state = installer.ReadState();
        _kind = _state.KindFor(Version);
        DesktopShortcut = _kind == InstallKind.Fresh || _state.HasDesktopShortcut;
        // Installing from an unzipped copy (not the Setup build): the old folder can go afterwards.
        FromPortableCopy = !IsUninstall && !source.HasEmbeddedTools
                           && !InstallLayout.IsInstalledCopy(runningExe, installer.Paths.InstallDir);
    }

    public bool IsUninstall { get; }
    public bool IsInstall => !IsUninstall;
    public bool FromPortableCopy { get; }
    public string Version => InstallLayout.AppVersion;
    public Bitmap? AppIcon { get; } = ImageUtil.AppIcon();
    public string InstallDir => IsUninstall ? _state.InstallDir : _installer.Paths.InstallDir;
    public InstallKind Kind => _kind;

    /// <summary>Starts the installed app ("Open H.I.B"); replaceable in tests.</summary>
    public Action<string> LaunchApp { get; set; } = exe =>
    {
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" }); }
        catch { }
    };

    /// <summary>Closes the window (set by SetupWindow).</summary>
    public Action? Close { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady), nameof(IsWorking), nameof(IsDone), nameof(IsFailed), nameof(ShowInstallOptions),
        nameof(ShowUninstallOptions), nameof(Title), nameof(Subtitle), nameof(PrimaryText), nameof(ShowPrimary), nameof(ShowDanger),
        nameof(SecondaryText), nameof(ShowSecondary))]
    public partial SetupPhase Phase { get; set; } = SetupPhase.Ready;

    [ObservableProperty] public partial bool DesktopShortcut { get; set; }
    [ObservableProperty] public partial bool DeleteData { get; set; }
    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";
    [ObservableProperty] public partial string DoneTitle { get; set; } = "";
    [ObservableProperty] public partial string DoneBody { get; set; } = "";
    /// <summary>What else the user should know: 3D that couldn't be tried out, a way back that couldn't be kept.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasDoneNote))] public partial string DoneNote { get; set; } = "";
    public bool HasDoneNote => DoneNote.Length > 0;

    static string DeskNote(CheckResult? tried) => tried?.Code switch
    {
        CheckResult.Still => (tried.Text == SelfCheck.ByDriver ? "This PC's graphics stopped when Setup tried out the 3D desk" : "This PC has no graphics card that can draw the desk in 3D")
                             + ", so it shows still pictures of your devices. To try 3D anyway: Settings, General, “Move the desk in 3D”.",
        CheckResult.Unsure when tried.Text.StartsWith(SelfCheck.TooLong) => "This PC was too busy for Setup to try everything out first. That's usually nothing to worry about.",
        CheckResult.Unsure => "Setup couldn't try out the 3D desk here. H.I.B tries it when it opens, and shows still pictures if it doesn't work.",
        _ => "",
    };

    public bool IsReady => Phase == SetupPhase.Ready;
    public bool IsWorking => Phase == SetupPhase.Working;
    public bool IsDone => Phase == SetupPhase.Done;
    public bool IsFailed => Phase == SetupPhase.Failed;
    public bool ShowInstallOptions => IsReady && IsInstall;
    public bool ShowUninstallOptions => IsReady && IsUninstall;

    public string Title => (IsUninstall, Phase) switch
    {
        (true, SetupPhase.Done) => "H.I.B was removed",
        (true, SetupPhase.Working) => "Uninstalling H.I.B…",
        (true, _) => "Uninstall H.I.B?",
        (false, SetupPhase.Done) => "H.I.B is installed",
        (false, SetupPhase.Working) => _kind == InstallKind.Upgrade ? "Updating H.I.B…" : "Installing H.I.B…",
        _ => UpgradeDecision.Title(_kind, _state.Version, Version),
    };

    public string Subtitle => IsUninstall
        ? (_state.Version is { } v ? $"Version {v} · Made by Haitham Hamid" : "Made by Haitham Hamid")
        : _kind switch
        {
            InstallKind.Upgrade => $"You have {_state.Version}. Your settings and pairings stay.",
            InstallKind.Reinstall or InstallKind.Downgrade => $"Version {Version} · your settings and pairings stay",
            _ => $"Version {Version} · Made by Haitham Hamid",
        };

    public string PrimaryText => Phase switch
    {
        SetupPhase.Done => IsUninstall ? "Done" : "Open H.I.B",
        SetupPhase.Failed => "Try again",
        _ => UpgradeDecision.Button(_kind),
    };

    /// <summary>The cyan button (everything but "Uninstall", which is the red one).</summary>
    public bool ShowPrimary => Phase is SetupPhase.Done or SetupPhase.Failed || (Phase == SetupPhase.Ready && IsInstall);
    public bool ShowDanger => Phase == SetupPhase.Ready && IsUninstall;
    public string SecondaryText => Phase == SetupPhase.Ready ? "Cancel" : "Close";
    public bool ShowSecondary => Phase != SetupPhase.Working && !(Phase == SetupPhase.Done && IsUninstall);

    [RelayCommand]
    async Task Primary()
    {
        switch (Phase)
        {
            case SetupPhase.Done when IsInstall:
                if (_installedExe is { } exe) LaunchApp(exe);
                Close?.Invoke();
                break;
            case SetupPhase.Done:
                Close?.Invoke();
                break;
            default:
                await RunAsync();
                break;
        }
    }

    [RelayCommand] void Uninstall() => _ = RunAsync();

    /// <summary>Trying it out said no, which can be wrong; the H.I.B from before is kept, so the user may insist.</summary>
    [ObservableProperty] public partial bool CanInsist { get; set; }
    [RelayCommand] Task InstallAnyway() => RunAsync(anyway: true);

    [RelayCommand] void Secondary() => Close?.Invoke();

    /// <summary>§23.1: the part for the lock screen goes first; Windows asks for it. Without a yes nothing is removed: it would stay behind alone.</summary>
    public static Func<bool>? GuardGone { get; set; }
    static void RemoveGuard()
    {
        var gone = GuardGone is { } test ? test() : !OperatingSystem.IsWindows() || HIB.Core.Guard.Windows.WindowsGuardSystem.RemoveForGood();
        if (!gone) throw new InstallException("“Lock screen and admin windows” is set up on this PC and has to go first. Windows asks you to allow that. Nothing was removed; try again and press Yes.");
    }

    /// <summary>Installs or uninstalls on a worker thread, reporting progress here.</summary>
    public async Task RunAsync(bool anyway = false)
    {
        if (Phase == SetupPhase.Working) return;
        CanInsist = false;
        Phase = SetupPhase.Working;
        Error = "";
        Progress = 0;
        Status = IsUninstall || anyway ? "Closing H.I.B…" : "Trying it out on this PC…";
        var progress = new Progress<InstallProgress>(p =>
        {
            Progress = p.Fraction * 100;
            Status = p.Status;
        });
        var desktop = DesktopShortcut;
        var deleteData = DeleteData;
        try
        {
            if (IsUninstall)
            {
                await Task.Run(() => { RemoveGuard(); _installer.Uninstall(deleteData, _runningExe); });
                Progress = 100;
                DoneTitle = "H.I.B is no longer on this PC";
                DoneBody = deleteData
                    ? "Its shortcuts, Send to entries and Start with Windows are gone, and so are your settings and pairings."
                    : "Its shortcuts, Send to entries and Start with Windows are gone. Your settings and pairings are kept in case you install it again.";
            }
            else
            {
                _installedExe = await Task.Run(() => _installer.Install(_source, desktop, progress, anyway: anyway));
                DoneNote = string.Join("\n", new[]
                {
                    _installer.NoWayBack ? "There was no room to keep the H.I.B you had, so you can't go back to it from the Start menu." : "",
                    DeskNote(_installer.Tried),
                }.Where(s => s.Length > 0));
                Progress = 100;
                DoneTitle = _kind == InstallKind.Upgrade ? $"Updated to {Version}" : "Ready in the Start menu";
                DoneBody = "Search for H.I.B in Start. To remove it later, use Settings › Apps › H.I.B."
                           + (_kind == InstallKind.Upgrade && !_installer.NoWayBack && File.Exists(InstallLayout.BeforeExe(InstallDir)) ? $" If this one doesn't suit you: Start, “{InstallLayout.GoBackName}”." : "")
                           + (FromPortableCopy && Path.GetDirectoryName(_runningExe) is { } old
                               ? $" You can delete the copy you unzipped ({old})."
                               : "");
            }
            Phase = SetupPhase.Done;
        }
        catch (Exception ex)
        {
            Error = ex is InstallException ? ex.Message : (IsUninstall ? "Couldn't uninstall: " : "Couldn't install: ") + ex.Message;
            CanInsist = ex is InstallException { CanInsist: true };
            if (CanInsist && _state.ExeExists) Error += "\n\nIf you install it anyway, the one you have is kept: you can go back to it from the Start menu.";
            Phase = SetupPhase.Failed;
        }
    }
}
