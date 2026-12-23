// H.I.B: what Windows knows about waking this PC over the network (SPACE.md §23.7). Reading needs no rights; switching it on does and is
// only called by the elevated window. Whether the BIOS allows it can't be read by any program; "Test it" finds out.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace HIB.Core.Wake.Windows;

[SupportedOSPlatform("windows")]
public static class WakeAdapters
{
    const string Cards = "{4D36E972-E325-11CE-BFC1-08002BE10318}";

    /// <summary>The cards that are really in this PC or plugged into it: no VPN, no virtual ones, no Bluetooth.</summary>
    public static IReadOnlyList<NetworkInterface> Real()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Where(n =>
        {
            if (n.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.Wireless80211) || n.GetPhysicalAddress().GetAddressBytes().Length != 6) return false;
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Network\{Cards}\{n.Id}\Connection");
            return key?.GetValue("PnPInstanceID") is string at && (at.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) || at.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase));
        }).ToList();
    }

    /// <summary>The devices powercfg lists ("wake_armed", "wake_programmable").</summary>
    static HashSet<string> Query(string what) => Run("/devicequery", what).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    static string Run(params string[] words)
    {
        var s = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (var w in words) s.ArgumentList.Add(w);
        using var p = Process.Start(s)!;
        var text = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(10_000)) p.Kill();
        return text;
    }

    public static bool AnyArmed(IReadOnlyList<NetworkInterface> cards) { var armed = Query("wake_armed"); return cards.Any(c => armed.Contains(c.Description)); }

    /// <summary>Cards that could wake this PC but may not.</summary>
    public static string[] NotAllowed()
    {
        HashSet<string> able = Query("wake_programmable"), armed = Query("wake_armed");
        return Real().Select(c => c.Description).Where(d => able.Contains(d) && !armed.Contains(d)).ToArray();
    }

    /// <summary>"Allow this device to wake the computer" and the driver's "Wake on Magic Packet". Needs administrator rights.</summary>
    public static void Allow()
    {
        foreach (var name in NotAllowed()) Run("/deviceenablewake", name);
        var ids = Real().Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var all = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{Cards}");
        foreach (var sub in (all?.GetSubKeyNames() ?? []).Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)))
        {
            using var card = all!.OpenSubKey(sub, true);
            if (card?.GetValue("NetCfgInstanceId") is string id && ids.Contains(id) && card.GetValue("*WakeOnMagicPacket") is "0") card.SetValue("*WakeOnMagicPacket", "1");
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed partial class WindowsWakeSystem : PlainWakeSystem
{
    (string Key, bool Armed, DateTime At) _armed = ("", false, DateTime.MinValue);

    public override (IReadOnlyList<WakeNet>, string, string) Read()
    {
        var cards = WakeAdapters.Real();
        var nets = cards.Select(c =>
        {
            var at = c.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            return new WakeNet(WakePacket.Text(c.GetPhysicalAddress().GetAddressBytes()), c.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "wifi" : "cable",
                at?.Address.ToString() ?? "", at?.IPv4Mask.ToString() ?? "", c.OperationalStatus == OperationalStatus.Up);
        }).Where(n => WakePacket.Mac(n.Mac) is not null).OrderByDescending(n => n.Up).ThenBy(n => n.Kind).Take(8).ToList();
        // powercfg is a program of its own: asked when the cards change, else now and then.
        var key = string.Join("|", cards.Select(c => c.Id));
        if (key != _armed.Key || DateTime.UtcNow - _armed.At > TimeSpan.FromMinutes(15)) _armed = (key, WakeAdapters.AnyArmed(cards), DateTime.UtcNow);
        if (nets.Count == 0 || !_armed.Armed) return (nets, "no", "adapter");
        if (IsModernStandby()) return (nets, "unknown", "modernStandby");
        return OnBattery() ? (nets, "unknown", "battery") : (nets, "yes", "");
    }

    static unsafe bool IsModernStandby()
    {
        var b = stackalloc byte[128];
        // SYSTEM_POWER_CAPABILITIES.AoAc
        return CallNtPowerInformation(4, null, 0, b, 128) == 0 && b[20] != 0;
    }

    static unsafe bool OnBattery() { var s = stackalloc byte[12]; return GetSystemPowerStatus(s) && s[0] == 0; }

    public override async Task<TimeSpan?> SleepAsync(TimeSpan longest)
    {
        if (IsModernStandby()) return null;
        var timer = CreateWaitableTimerW(0, true, null);
        if (timer == 0) return null;
        try
        {
            // Whatever happens, this PC comes back by itself.
            if (!WakesAfter(timer, longest)) return null;
            if (!MayShutDown()) return null;
            var begun = DateTime.UtcNow;
            if (!await Task.Run(() => SetSuspendState(false, false, false)).ConfigureAwait(false)) return null;
            // It returns when the PC is awake again; the clock on the wall kept going, so it knows how long that was.
            for (var i = 0; i < 100 && DateTime.UtcNow - begun < TimeSpan.FromSeconds(5); i++) await Task.Delay(100).ConfigureAwait(false);
            return DateTime.UtcNow - begun;
        }
        finally { CancelWaitableTimer(timer); CloseHandle(timer); }
    }

    static unsafe bool WakesAfter(nint timer, TimeSpan longest)
    {
        var due = -longest.Ticks;
        return SetWaitableTimer(timer, &due, 0, 0, 0, true) && Marshal.GetLastPInvokeError() != 50 /* no wake timers here */;
    }

    static unsafe bool MayShutDown()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out var token)) return false;
        try
        {
            Privilege p = new() { Count = 1, Attributes = 2 };
            return LookupPrivilegeValueW(null, "SeShutdownPrivilege", &p.Luid) && AdjustTokenPrivileges(token, false, &p, 0, null, null) && Marshal.GetLastPInvokeError() == 0;
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Privilege { public uint Count; public long Luid; public uint Attributes; }

    [LibraryImport("powrprof.dll")] private static unsafe partial uint CallNtPowerInformation(int level, void* input, uint inputSize, void* output, uint outputSize);
    [LibraryImport("powrprof.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool noWakeEvents);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetSystemPowerStatus(void* status);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateWaitableTimerW(nint attributes, [MarshalAs(UnmanagedType.Bool)] bool manual, string? name);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetWaitableTimer(nint timer, long* due, int period, nint routine, nint arg, [MarshalAs(UnmanagedType.Bool)] bool resume);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CancelWaitableTimer(nint timer);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32.dll")] private static partial nint GetCurrentProcess();
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool LookupPrivilegeValueW(string? system, string name, long* luid);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool none, Privilege* now, uint size, void* before, uint* needed);
}
