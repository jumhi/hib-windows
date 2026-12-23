// H.I.B Guard as the normal app sees it on Windows.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using HIB.Core.Platform;

namespace HIB.Core.Guard.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsGuardSystem : IGuardSystem
{
    public bool IsAvailable => true;
    public bool IsManaged() => ManagedPc.Now();
    public bool IsInstalled() => GuardSetup.IsInstalled;
    public Stream? Call() => GuardPipes.Call(GuardPipes.Open);
    public bool OpenSetup(string pipe) => Elevated(PlatformShell.ExecutablePath, $"{GuardEntry.SetupFlag} {pipe}", wait: false) == 0;

    /// <summary>Starts it after "allow this app?". Null: the person said no.</summary>
    public static int? Elevated(string exe, string arguments, bool wait)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            if (!wait) return 0;
            if (p is null || !p.WaitForExit(120_000)) return 1;
            return p.ExitCode;
        }
        catch (Win32Exception) { return null; }
    }

    /// <summary>For the uninstaller: takes the guard off with its own, protected copy. True when it's gone or never was here.</summary>
    public static bool RemoveForGood() => !GuardSetup.IsInstalled || Elevated(File.Exists(GuardPlaces.Exe) ? GuardPlaces.Exe : PlatformShell.ExecutablePath, GuardEntry.RemoveFlag, wait: true) == 0;
}
