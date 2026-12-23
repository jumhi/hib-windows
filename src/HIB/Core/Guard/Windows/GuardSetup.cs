// H.I.B Guard: putting it on this PC and taking it off again (SPACE.md §23.1). Runs once with administrator rights, after a yes to
// "allow this app?". What it makes: a folder under Program Files (rights in GuardPlaces), a service, one firewall rule for exactly this
// program and port. Taking it off removes all of it, the keys too. Someone who can already act as the administrator at that moment, or
// who changes H.I.B's own files before it, isn't kept out: that is true for every program Windows asks about.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace HIB.Core.Guard.Windows;

public sealed class GuardSetupException(string message) : Exception(message);

[SupportedOSPlatform("windows")]
public static unsafe class GuardSetup
{
    const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + GuardPlaces.Service;
    const string NoReports = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\ExcludedApplications";

    public static bool IsAdmin
    {
        get { using var me = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    /// <summary>Is it on this PC, running or not?</summary>
    public static bool IsInstalled
    {
        get
        {
            try { using var key = Registry.LocalMachine.OpenSubKey(ServiceKey); return key is not null; }
            catch { return File.Exists(GuardPlaces.Exe); }
        }
    }

    public static bool IsRunning => GuardPipes.ServicePid() is not null;

    /// <summary>Puts the guard here, or a newer one over the old one; keys and allowed devices stay.</summary>
    public static void Install(string exe, Action<string>? step = null)
    {
        if (!IsAdmin) throw new GuardSetupException("Windows didn't give H.I.B the right to do this.");
        if (ManagedPc.Now()) throw new GuardSetupException("This PC is managed by an organisation, so this isn't available here.");
        if (!string.Equals(Path.GetExtension(exe), ".exe", StringComparison.OrdinalIgnoreCase)) throw new GuardSetupException("H.I.B can't find its own program.");

        step?.Invoke("Copying");
        Stop();
        GuardPlaces.MakeFolder(GuardPlaces.Folder, GuardPlaces.FolderRights);
        // Whatever an older one unpacked goes; the new one unpacks its own.
        if (Directory.Exists(GuardPlaces.Libraries)) Directory.Delete(GuardPlaces.Libraries, true);
        foreach (var folder in new[] { GuardPlaces.Libraries, Path.GetDirectoryName(GuardPlaces.Log)! }) Directory.CreateDirectory(folder);
        if (!Directory.Exists(GuardPlaces.Keys)) GuardPlaces.MakeFolder(GuardPlaces.Keys, GuardPlaces.KeyRights);
        CopyExe(exe);

        step?.Invoke("Starting");
        MakeService();
        Firewall(true);
        using (var none = Registry.LocalMachine.CreateSubKey(NoReports)) none.SetValue(GuardPlaces.ExeName, 1, RegistryValueKind.DWord);
        Start();
    }

    /// <summary>Takes everything away. Works from any copy of H.I.B; run from the guard's own, its folder goes once this process has ended.</summary>
    public static void Remove()
    {
        if (!IsAdmin) throw new GuardSetupException("Windows didn't give H.I.B the right to do this.");
        Stop();
        WithService(GuardNative.Delete, s => { if (!GuardNative.DeleteService(s) && Marshal.GetLastPInvokeError() != 1072 /* already on its way */) throw new Win32Exception(); });
        Firewall(false);
        using (var none = Registry.LocalMachine.OpenSubKey(NoReports, true)) none?.DeleteValue(GuardPlaces.ExeName, false);
        if (!Directory.Exists(GuardPlaces.Folder)) return;
        // The keys first, whatever happens to the rest. Administrators own the folder, so they may give themselves the right to delete.
        if (Directory.Exists(GuardPlaces.Keys))
        {
            GuardPlaces.MakeFolder(GuardPlaces.Keys, GuardPlaces.FolderRights);
            foreach (var file in Directory.GetFiles(GuardPlaces.Keys))
            {
                var open = new FileSecurity();
                open.SetSecurityDescriptorSddlForm("O:BAD:PAI(A;;FA;;;SY)(A;;FA;;;BA)", AccessControlSections.Access | AccessControlSections.Owner);
                new FileInfo(file).SetAccessControl(open);
            }
            Directory.Delete(GuardPlaces.Keys, true);
        }
        if (Core.Install.InstallLayout.IsInside(Environment.ProcessPath, GuardPlaces.Folder)) { LaterRemove(); return; }
        for (var i = 0; ; i++)
        {
            try { Directory.Delete(GuardPlaces.Folder, true); break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 40) throw new GuardSetupException("Some of its files are still in use. Restart this PC and try again."); Thread.Sleep(250); }
        }
        var above = Path.GetDirectoryName(GuardPlaces.Folder)!;
        try { if (Directory.GetFileSystemEntries(above).Length == 0) Directory.Delete(above); } catch (IOException) { }
    }

    static void LaterRemove() => Process.Start(new ProcessStartInfo(GuardPlaces.Tool("cmd.exe"), Core.Install.SelfDelete.CmdArguments(GuardPlaces.Folder)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory })?.Dispose();

    static void CopyExe(string from)
    {
        var fresh = GuardPlaces.Exe + ".new";
        File.Copy(from, fresh, true);
        for (var i = 0; ; i++)
        {
            try { File.Move(fresh, GuardPlaces.Exe, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 40) throw new GuardSetupException("The old one is still in use. Restart this PC and try again."); Thread.Sleep(250); }
        }
    }

    // ---------------- the service ----------------

    static void WithManager(uint access, Action<nint> use)
    {
        var manager = GuardNative.OpenSCManagerW(null, null, access);
        if (manager == 0) throw new Win32Exception();
        try { use(manager); } finally { GuardNative.CloseServiceHandle(manager); }
    }

    /// <summary>False: there is no such service.</summary>
    static bool WithService(uint access, Action<nint> use)
    {
        var found = false;
        WithManager(1, manager =>
        {
            var service = GuardNative.OpenServiceW(manager, GuardPlaces.Service, access);
            if (service == 0) { if (Marshal.GetLastPInvokeError() == 1060) return; throw new Win32Exception(); }
            found = true;
            try { use(service); } finally { GuardNative.CloseServiceHandle(service); }
        });
        return found;
    }

    static uint StateOf(nint service)
    {
        GuardNative.ServiceStatusProcess s;
        return GuardNative.QueryServiceStatusEx(service, 0, &s, (uint)sizeof(GuardNative.ServiceStatusProcess), out _) ? s.Status.State : throw new Win32Exception();
    }

    static bool Reaches(nint service, uint state, int seconds)
    {
        for (var i = 0; i < seconds * 10; i++) { if (StateOf(service) == state) return true; Thread.Sleep(100); }
        return false;
    }

    static void MakeService()
    {
        var command = $"\"{GuardPlaces.Exe}\" {GuardEntry.ServiceFlag}";
        const uint own = 0x10, automatic = 2, normal = 1;
        if (!WithService(GuardNative.ServiceAccessAll, s => { if (!GuardNative.ChangeServiceConfigW(s, own, automatic, normal, command, null, 0, null, "LocalSystem", null, GuardPlaces.ServiceName)) throw new Win32Exception(); }))
            WithManager(0x2 | 0x1, manager =>
            {
                var s = GuardNative.CreateServiceW(manager, GuardPlaces.Service, GuardPlaces.ServiceName, GuardNative.ServiceAccessAll, own, automatic, normal, command, null, 0, null, null, null);
                if (s == 0) throw new Win32Exception();
                GuardNative.CloseServiceHandle(s);
            });
        WithService(GuardNative.ServiceAccessAll, s =>
        {
            fixed (char* text = "Lets the phones and computers you allowed use this PC while it is locked, and in windows of administrator programs. Set up and turned off in H.I.B.")
            {
                var description = text;
                GuardNative.ChangeServiceConfig2W(s, 1, &description);
            }
            // It comes back by itself after a fault: 2 s, 10 s, then every minute.
            var again = stackalloc GuardNative.FailureAction[3] { new() { Type = 1, Delay = 2000 }, new() { Type = 1, Delay = 10000 }, new() { Type = 1, Delay = 60000 } };
            var failure = new GuardNative.FailureActions { ResetPeriod = 86400, Count = 3, Actions = again };
            GuardNative.ChangeServiceConfig2W(s, 2, &failure);
            // Of all the system's rights only those it uses: to be the system on another session, and to start its worker there.
            fixed (char* rights = "SeTcbPrivilege\0SeAssignPrimaryTokenPrivilege\0SeIncreaseQuotaPrivilege\0SeChangeNotifyPrivilege\0SeCreateGlobalPrivilege\0SeImpersonatePrivilege\0\0")
            {
                var needs = rights;
                GuardNative.ChangeServiceConfig2W(s, 6, &needs);
            }
        });
        using var key = Registry.LocalMachine.OpenSubKey(ServiceKey, true) ?? throw new GuardSetupException("Windows didn't keep the service.");
        key.SetValue("Environment", new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + GuardPlaces.Libraries, "DOTNET_EnableDiagnostics=0" }, RegistryValueKind.MultiString);
    }

    public static void Start()
    {
        WithService(GuardNative.ServiceStart | GuardNative.ServiceQueryStatus, s =>
        {
            if (!GuardNative.StartServiceW(s, 0, null) && Marshal.GetLastPInvokeError() != 1056 /* it runs already */) throw new Win32Exception();
            if (!Reaches(s, GuardNative.Running, 40)) throw new GuardSetupException("It didn't start. What happened is written in " + GuardPlaces.Log);
        });
    }

    static void Stop()
    {
        WithService(GuardNative.ServiceStop | GuardNative.ServiceQueryStatus, s =>
        {
            if (StateOf(s) == GuardNative.Stopped) return;
            GuardNative.ServiceStatus status;
            GuardNative.ControlService(s, 1, &status);
            if (!Reaches(s, GuardNative.Stopped, 30)) throw new GuardSetupException("The old one doesn't stop. Restart this PC and try again.");
        });
    }

    // ---------------- the firewall ----------------

    /// <summary>One way in: this program, this port; on networks the person called private, and from the person's own Tailscale devices.</summary>
    static void Firewall(bool on)
    {
        // Gone already is fine; without its rule in place the guard would be there and nobody could reach it.
        Netsh("delete", "rule", "name=" + GuardPlaces.RuleName);
        if (!on) return;
        string[] rule = ["add", "rule", "name=" + GuardPlaces.RuleName, "dir=in", "action=allow", "program=" + GuardPlaces.Exe, "protocol=TCP", "localport=" + GuardServerOptions.DefaultPort, "enable=yes"];
        if (!Netsh([.. rule, "profile=private,domain"]) || !Netsh([.. rule, "profile=any", "localip=100.64.0.0/10,fd7a:115c:a1e0::/48", "remoteip=100.64.0.0/10,fd7a:115c:a1e0::/48"]))
            throw new GuardSetupException("The Windows firewall didn't take the rule for it.");
    }

    static bool Netsh(params string[] words)
    {
        var start = new ProcessStartInfo(GuardPlaces.Tool("netsh.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (var w in new[] { "advfirewall", "firewall" }) start.ArgumentList.Add(w);
        foreach (var w in words) start.ArgumentList.Add(w);
        using var p = Process.Start(start)!;
        p.StandardOutput.ReadToEnd();
        return p.WaitForExit(20_000) && p.ExitCode == 0;
    }
}
