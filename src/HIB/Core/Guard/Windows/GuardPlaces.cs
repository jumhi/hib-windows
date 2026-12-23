// H.I.B Guard: where it lives on this PC and who may touch it. The folder is under Program Files, so only administrators can change what
// runs as the system; the keys are in a folder of their own that only the system can open; the log can be read by everybody and holds
// neither keys nor text. An administrator of this PC isn't kept out by any of this: they can do everything on it anyway.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;

namespace HIB.Core.Guard.Windows;

[SupportedOSPlatform("windows")]
public static class GuardPlaces
{
    public const string Service = "HIBGuard", ServiceName = "H.I.B Guard", ExeName = "HIB-Guard.exe", RuleName = "H.I.B Guard";
    /// <summary>SYSTEM and administrators everything, everybody else reads; nothing comes down from the folder above.</summary>
    public const string FolderRights = "O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";
    /// <summary>Only SYSTEM. An administrator can take it over, which is what turning the guard off does before it deletes it.</summary>
    public const string KeyRights = "O:BAD:PAI(A;OICI;FA;;;SY)";

    // From Windows itself, never from the environment: a user can change that.
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "H.I.B", "Guard");
    public static string Exe => Path.Combine(Folder, ExeName);
    public static string Keys => Path.Combine(Folder, "keys");
    public static string Log => Path.Combine(Folder, "log", "guard.log");
    /// <summary>Where the single-file exe unpacks its libraries. Its usual place is a temp folder, where anyone could put one of the same name first.</summary>
    public static string Libraries => Path.Combine(Folder, "lib");
    public static string Tool(string name) => Path.Combine(Environment.SystemDirectory, name);

    public static void MakeFolder(string path, string rights)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(rights, AccessControlSections.Access | AccessControlSections.Owner);
        var folder = new DirectoryInfo(path);
        if (!folder.Exists) { folder.Create(security); return; }
        // Whoever owns a folder may say who gets in, but not name an owner: that takes the rights this gives first.
        var first = new DirectorySecurity();
        first.SetSecurityDescriptorSddlForm(rights, AccessControlSections.Access);
        folder.SetAccessControl(first);
        folder.SetAccessControl(security);
    }
}

/// <summary>
/// The secrets as files in <see cref="GuardPlaces.Keys"/>, sealed with DPAPI under the system account (not "for this machine": then every
/// user who got hold of a copy could open it).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class FileVault(string folder) : IGuardVault
{
    static byte[] Salt(string name) => Encoding.UTF8.GetBytes("H.I.B Guard v1 " + name);
    string PathOf(string name) => Path.Combine(folder, name + ".dpapi");

    public byte[]? Read(string name)
    {
        var path = PathOf(name);
        return File.Exists(path) ? ProtectedData.Unprotect(File.ReadAllBytes(path), Salt(name), DataProtectionScope.CurrentUser) : null;
    }

    public void Write(string name, byte[] data)
    {
        var path = PathOf(name);
        File.WriteAllBytes(path + ".new", ProtectedData.Protect(data, Salt(name), DataProtectionScope.CurrentUser));
        File.Move(path + ".new", path, true);
    }

    public void Delete(string name) { if (File.Exists(PathOf(name))) File.Delete(PathOf(name)); }
}

/// <summary>
/// A PC that belongs to a school or a company: joined to a domain or to Entra, enrolled with a device manager, or run by Configuration
/// Manager. The guard is never offered or run there. When Windows won't say, it counts as managed.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe class ManagedPc
{
    public static bool Now()
    {
        try
        {
            if (GuardNative.NetGetJoinInformation(null, out var name, out var status) != 0) return true;
            if (name != 0) GuardNative.NetApiBufferFree(name);
            if (HIB.Core.Remote.RemoteUnlockAvailability.IsDomainJoined(status)) return true;
            if (GuardNative.NetGetAadJoinInformation(null, out var info) == 0 && info != 0)
            {
                var entra = HIB.Core.Remote.RemoteUnlockAvailability.IsEntraJoined(*(int*)info);
                GuardNative.NetFreeAadJoinInformation(info);
                if (entra) return true;
            }
            if (Enrolled()) return true;
            using var sms = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\CcmExec");
            return sms is not null;
        }
        catch { return true; }
    }

    static bool Enrolled()
    {
        var upn = stackalloc char[512];
        // Windows without this library has no device management.
        try { return GuardNative.IsDeviceRegisteredWithManagement(out var registered, 512, upn) == 0 ? registered != 0 : EnrolledByRegistry(); }
        catch (DllNotFoundException) { return EnrolledByRegistry(); }
        catch (EntryPointNotFoundException) { return EnrolledByRegistry(); }
    }

    /// <summary>The enrolments Windows keeps: one with a provider and a state of 1 is a device manager's.</summary>
    static bool EnrolledByRegistry()
    {
        using var all = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments");
        foreach (var id in all?.GetSubKeyNames() ?? [])
        {
            using var one = all!.OpenSubKey(id);
            if (one?.GetValue("ProviderID") is string { Length: > 0 } && one.GetValue("EnrollmentState") is 1) return true;
        }
        return false;
    }
}
