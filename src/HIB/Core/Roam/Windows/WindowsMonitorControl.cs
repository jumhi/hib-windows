// H.I.B on Windows: DDC/CI to a shared monitor (docs/SPACE.md §18.3). The monitor is found by its §18.1 EDID key: every
// HMONITOR (EnumDisplayMonitors) has a GDI name (\\.\DISPLAY1, GetMonitorInfo) that QueryDisplayConfig ties to the
// monitor's EDID (MonitorDetailsProvider). Its physical monitors (Dxva2 GetPhysicalMonitorsFromHMONITOR) take
// GetVCPFeatureAndVCPFeatureReply / SetVCPFeature for VCP 0x60 (input source); the handles are destroyed after each use.
// Calls can take 50–200 ms: the engine runs them on its own chain, never on the UI thread or under the Roam lock.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using HIB.Core.Platform;

namespace HIB.Core.Roam.Windows;

[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsMonitorControl : IMonitorControl
{
    const byte VcpInputSource = 0x60;

    public WindowsMonitorControl()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    }

    public bool IsAvailable => true;

    public int? ReadInput(string monitor)
    {
        int? result = null;
        WithPhysical(monitor, h =>
        {
            if (!GetVCPFeatureAndVCPFeatureReply(h, VcpInputSource, out _, out var current, out _)) return false;
            var v = MonitorInputs.Low((int)current);
            if (v == 0) return false;
            result = v;
            return true;
        });
        return result;
    }

    public bool WriteInput(string monitor, int value)
    {
        var ok = false;
        WithPhysical(monitor, h =>
        {
            if (!SetVCPFeature(h, VcpInputSource, (uint)(value & 0xFF))) return false;
            ok = true;
            return true;
        });
        return ok;
    }

    public void Dispose() { }

    /// <summary>Runs <paramref name="use"/> on each physical monitor behind the monitor with this key until one succeeds.</summary>
    static void WithPhysical(string monitor, Func<nint, bool> use)
    {
        var gdi = MonitorDetailsProvider.Query().Where(d => string.Equals(d.Monitor, monitor, StringComparison.Ordinal)).Select(d => d.GdiName).ToList();
        if (gdi.Count == 0) return;
        foreach (var hmon in Monitors())
        {
            var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
            if (!GetMonitorInfoW(hmon, &info)) continue;
            var name = new string(info.szDevice);
            var nul = name.IndexOf('\0');
            if (nul >= 0) name = name[..nul];
            if (!gdi.Any(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase))) continue;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out var count) || count == 0 || count > 16) continue;
            var physical = new PHYSICAL_MONITOR[count];
            fixed (PHYSICAL_MONITOR* p = physical)
            {
                if (!GetPhysicalMonitorsFromHMONITOR(hmon, count, p)) continue;
                try
                {
                    for (var i = 0; i < count; i++)
                        if (use(p[i].hPhysicalMonitor)) return;
                }
                finally { DestroyPhysicalMonitors(count, p); }
            }
        }
    }

    static List<nint> Monitors()
    {
        var list = new List<nint>();
        var handle = GCHandle.Alloc(list);
        try { EnumDisplayMonitors(0, null, &Collect, GCHandle.ToIntPtr(handle)); }
        finally { handle.Free(); }
        return list;
    }

    [UnmanagedCallersOnly]
    static int Collect(nint monitor, nint dc, RECT* rect, nint data)
    {
        if (GCHandle.FromIntPtr(data).Target is List<nint> list) list.Add(monitor);
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        public fixed char szPhysicalMonitorDescription[128];
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint hdc, RECT* clip, delegate* unmanaged<nint, nint, RECT*, nint, int> callback, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, MONITORINFOEXW* info);

    [LibraryImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);

    [LibraryImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, PHYSICAL_MONITOR* monitors);

    [LibraryImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR* monitors);

    [LibraryImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVCPFeatureAndVCPFeatureReply(nint monitor, byte code, out uint type, out uint current, out uint maximum);

    [LibraryImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetVCPFeature(nint monitor, byte code, uint value);
}
