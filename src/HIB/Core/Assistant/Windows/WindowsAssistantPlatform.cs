// H.I.B assistant on Windows (docs/SPACE.md §20): thin calls only.
//  - lock: the WTS session state (as the phone remote reads it) and whether the input desktop is the user's own ("Default");
//    the lock screen and a UAC prompt live on another one.
//  - displays, windows and hit tests in physical pixels (per-monitor-v2 awareness on the calling thread).
//  - pictures: Desktop Duplication as the phone remote uses it; GDI when that can't start (another capture holds it).
//  - apps: the shell's AppsFolder (Start menu and Store apps with their app ids). Only an entry of that list is ever
//    started, as shell:AppsFolder\<id>, so no path or command line can come in from outside.
//  - real hands: low-level hooks while a run is on; injected events (flagged, or with H.I.B's marker) don't count.
// UI Automation (elements, password fields) is in AssistantUia.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Remote;
using HIB.Core.Remote.Windows;
using HIB.Core.Roam.Windows;

namespace HIB.Core.Assistant.Windows;

[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsAssistantPlatform : IAssistantPlatform
{
    readonly AssistantUia _uia = new();
    readonly int _ownPid = Environment.ProcessId;
    readonly int _ownIntegrity;

    public WindowsAssistantPlatform()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        _ownIntegrity = IntegrityOf(GetCurrentProcess()) ?? 0x2000;
    }

    public bool IsAvailable => true;

    /// <summary>Per-monitor-v2 awareness for the calling thread while in scope: every rectangle in physical pixels.</summary>
    internal readonly struct Physical : IDisposable
    {
        readonly nint _old;
        Physical(nint old) => _old = old;
        public static Physical Enter()
        {
            try { return new Physical(SetThreadDpiAwarenessContext(-4)); }
            catch { return default; }
        }
        public void Dispose()
        {
            if (_old != 0) try { SetThreadDpiAwarenessContext(_old); } catch { }
        }
    }

    // ---------------- lock ----------------

    public bool IsLocked()
    {
        try
        {
            var desk = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
            if (desk == 0) return true; // the secure desktop is up and isn't ours to open
            try
            {
                var name = stackalloc char[64];
                if (GetUserObjectInformationW(desk, 2 /* UOI_NAME */, name, 128, out _) && !new string(name).Equals("Default", StringComparison.OrdinalIgnoreCase)) return true;
            }
            finally { CloseDesktop(desk); }
            return SessionLocked();
        }
        catch { return false; }
    }

    static bool SessionLocked()
    {
        if (!WTSQuerySessionInformationW(0, 0xFFFFFFFF, 25 /* WTSSessionInfoEx */, out var buf, out var bytes)) return false;
        try { return bytes >= 20 && *(uint*)buf == 1 && *(int*)((byte*)buf + 16) == 0 /* WTS_SESSIONSTATE_LOCK */; }
        finally { WTSFreeMemory(buf); }
    }

    // ---------------- displays and pictures ----------------

    [ThreadStatic] static List<AssistantDisplay>? t_displays;

    public IReadOnlyList<AssistantDisplay> Displays()
    {
        using var physical = Physical.Enter();
        var list = t_displays = new List<AssistantDisplay>();
        try { EnumDisplayMonitors(0, null, &OnMonitor, 0); }
        finally { t_displays = null; }
        return list;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int OnMonitor(nint monitor, nint dc, RECT* rect, nint data)
    {
        try
        {
            MONITORINFOEXW info = default;
            info.cbSize = (uint)sizeof(MONITORINFOEXW);
            if (GetMonitorInfoW(monitor, &info))
                t_displays?.Add(new AssistantDisplay(new string(info.szDevice), Box(info.rcMonitor), (info.dwFlags & 1) != 0));
        }
        catch { }
        return 1;
    }

    static PixelBox Box(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    public byte[]? Capture(AssistantDisplay display, int w, int h)
    {
        using var physical = Physical.Enter();
        try
        {
            using var capture = DesktopDuplicationCapture.Open(display.Id, display.Bounds);
            var until = Environment.TickCount64 + 700; // the first frame is the whole desktop as it is now
            while (!capture.HasImage && Environment.TickCount64 < until)
                if (capture.Acquire(100) is AcquireResult.Lost or AcquireResult.Blocked) break;
            if (capture.HasImage && capture.Bounds == display.Bounds
                && capture.Render(new PixelBox(0, 0, display.Bounds.W, display.Bounds.H), w, h, nv12: false) is { } bgra)
                return JpegFrameEncoder.Encode(bgra, w, h, w * 4);
        }
        catch (UnauthorizedAccessException) { return null; } // the secure desktop
        catch { /* GDI below */ }
        try { return CaptureGdi(display.Bounds, w, h); }
        catch { return null; }
    }

    static byte[]? CaptureGdi(PixelBox from, int w, int h)
    {
        var screen = GetDC(0);
        if (screen == 0) return null;
        nint mem = 0, bitmap = 0, old = 0;
        try
        {
            mem = CreateCompatibleDC(screen);
            BITMAPINFOHEADER header = default;
            header.biSize = (uint)sizeof(BITMAPINFOHEADER);
            header.biWidth = w;
            header.biHeight = -h; // top row first
            header.biPlanes = 1;
            header.biBitCount = 32;
            void* bits;
            bitmap = CreateDIBSection(mem, &header, 0, &bits, 0, 0);
            if (bitmap == 0) return null;
            old = SelectObject(mem, bitmap);
            SetStretchBltMode(mem, 4 /* HALFTONE */);
            SetBrushOrgEx(mem, 0, 0, 0);
            if (!StretchBlt(mem, 0, 0, w, h, screen, from.X, from.Y, from.W, from.H, 0x00CC0020 | 0x40000000 /* SRCCOPY | CAPTUREBLT */)) return null;
            GdiFlush();
            return JpegFrameEncoder.Encode(new ReadOnlySpan<byte>(bits, w * h * 4), w, h, w * 4);
        }
        finally
        {
            if (old != 0) SelectObject(mem, old);
            if (bitmap != 0) DeleteObject(bitmap);
            if (mem != 0) DeleteDC(mem);
            ReleaseDC(0, screen);
        }
    }

    // ---------------- windows ----------------

    [ThreadStatic] static List<nint>? t_windows;

    public IReadOnlyList<AssistantWindow> Windows()
    {
        using var physical = Physical.Enter();
        var handles = t_windows = new List<nint>();
        try { EnumWindows(&OnWindow, 0); }
        finally { t_windows = null; }
        var front = GetAncestor(GetForegroundWindow(), 3 /* GA_ROOTOWNER */);
        var shown = GetForegroundWindow();
        var list = new List<AssistantWindow>();
        foreach (var hwnd in handles)
        {
            var isFront = hwnd == shown || (hwnd == front && !handles.Contains(shown));
            if (!isFront && !OnTaskbar(hwnd)) continue;
            if (Describe(hwnd, isFront) is { } w) list.Add(w);
        }
        return list;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int OnWindow(nint hwnd, nint data)
    {
        try { if (IsWindowVisible(hwnd)) t_windows?.Add(hwnd); } catch { }
        return 1;
    }

    /// <summary>What Alt+Tab would show: visible, not a tool window, not owned, not hidden away by Windows (cloaked).</summary>
    static bool OnTaskbar(nint hwnd)
    {
        var ex = (long)GetWindowLongPtrW(hwnd, -20);
        if ((ex & 0x80 /* TOOLWINDOW */) != 0 && (ex & 0x40000 /* APPWINDOW */) == 0) return false;
        if ((ex & 0x08000000 /* NOACTIVATE */) != 0) return false;
        if (GetWindow(hwnd, 4 /* GW_OWNER */) != 0 && (ex & 0x40000) == 0) return false;
        var cloaked = 0;
        return DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, &cloaked, 4) != 0 || cloaked == 0;
    }

    AssistantWindow? Describe(nint hwnd, bool front)
    {
        var cls = ClassOf(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return null; // the desktop itself
        var title = TextOf(hwnd);
        if (title.Length == 0 && !front) return null;
        RECT r = default;
        if (DwmGetWindowAttribute(hwnd, 9 /* EXTENDED_FRAME_BOUNDS */, &r, sizeof(RECT)) != 0) GetWindowRect(hwnd, &r);
        GetWindowThreadProcessId(hwnd, out var pid);
        if (cls == "ApplicationFrameWindow") pid = HostedProcess(hwnd) ?? pid; // a Store app draws inside this frame
        var exe = ExeOf(pid, out var appId);
        string? name = null;
        if (pid == _ownPid) name = "H.I.B";
        else if (exe is not null)
        {
            try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(exe);
        }
        return new AssistantWindow(hwnd, title, exe, appId, name, IsIconic(hwnd) ? default : Box(r), front);
    }

    static uint? HostedProcess(nint frame)
    {
        nint child = 0;
        GetWindowThreadProcessId(frame, out var own);
        while ((child = FindWindowExW(frame, child, "Windows.UI.Core.CoreWindow", null)) != 0)
        {
            GetWindowThreadProcessId(child, out var pid);
            if (pid != 0 && pid != own) return pid;
        }
        return null;
    }

    static string? ExeOf(uint pid, out string? appId)
    {
        appId = null;
        var p = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (p == 0) return null;
        try
        {
            var buf = stackalloc char[1024];
            var len = 1024u;
            if (GetApplicationUserModelId(p, ref len, buf) == 0 && len > 1) appId = new string(buf, 0, (int)len - 1);
            len = 1024;
            return QueryFullProcessImageNameW(p, 0, buf, ref len) ? new string(buf, 0, (int)len) : null;
        }
        finally { CloseHandle(p); }
    }

    static string ClassOf(nint hwnd)
    {
        var buf = stackalloc char[256];
        return new string(buf, 0, Math.Max(0, GetClassNameW(hwnd, buf, 256)));
    }

    static string TextOf(nint hwnd)
    {
        var buf = stackalloc char[512];
        return new string(buf, 0, Math.Max(0, InternalGetWindowText(hwnd, buf, 512))); // never waits for a hung app
    }

    public Func<(int Dx, int Dy, bool Seen)?>? Follow(AssistantWindow window, (int X, int Y) point)
    {
        var hwnd = (nint)window.Handle;
        RECT r = default;
        using (Physical.Enter()) if (!GetWindowRect(hwnd, &r)) return null;
        int x = r.Left, y = r.Top;
        return () =>
        {
            using var physical = Physical.Enter();
            RECT now = default;
            if (!GetWindowRect(hwnd, &now)) return null;
            if (IsIconic(hwnd) || !IsWindowVisible(hwnd)) return (0, 0, false);
            int dx = now.Left - x, dy = now.Top - y;
            return (dx, dy, GetAncestor(WindowFromPoint(new POINT { X = point.X + dx, Y = point.Y + dy }), 2) == hwnd);
        };
    }

    public AssistantWindow? WindowAt((int X, int Y)? point)
    {
        using var physical = Physical.Enter();
        var hwnd = point is { } p ? GetAncestor(WindowFromPoint(new POINT { X = p.X, Y = p.Y }), 2 /* GA_ROOT */) : GetForegroundWindow();
        return hwnd == 0 ? null : Describe(hwnd, true);
    }

    public bool IsOwn((int X, int Y)? point)
    {
        using var physical = Physical.Enter();
        var hwnd = point is { } p ? WindowFromPoint(new POINT { X = p.X, Y = p.Y }) : GetForegroundWindow();
        if (hwnd == 0) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == _ownPid;
    }

    public Task<(string Label, bool Search, string Role)> UnderAsync((int X, int Y)? point, TimeSpan limit) => _uia.UnderAsync(point, limit);

    public bool Activate(AssistantWindow window)
    {
        var hwnd = window.Handle;
        if (!IsWindow(hwnd)) return false;
        if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9 /* SW_RESTORE */);
        // Windows only lets the program that got the last input choose the front window: an empty mouse event makes that us.
        INPUT nothing = default;
        nothing.mi.dwExtraInfo = WindowsRoamPlatform.Marker;
        SendInput(1, &nothing, sizeof(INPUT));
        return SetForegroundWindow(hwnd) || GetForegroundWindow() == hwnd;
    }

    public bool CanReach((int X, int Y)? point)
    {
        using var physical = Physical.Enter();
        try
        {
            var hwnd = point is { } p ? WindowFromPoint(new POINT { X = p.X, Y = p.Y }) : GetForegroundWindow();
            if (hwnd == 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == _ownPid) return true;
            var h = OpenProcess(0x1000, false, pid);
            if (h == 0) return true;
            try { return IntegrityOf(h) is not { } level || level <= _ownIntegrity; }
            finally { CloseHandle(h); }
        }
        catch { return true; }
    }

    static int? IntegrityOf(nint process)
    {
        if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out var token)) return Marshal.GetLastPInvokeError() == 5 ? int.MaxValue : null;
        try
        {
            var buf = stackalloc byte[256];
            if (!GetTokenInformation(token, 25 /* TokenIntegrityLevel */, buf, 256, out _)) return null;
            var sid = *(nint*)buf;
            var count = *GetSidSubAuthorityCount(sid);
            return count == 0 ? null : (int)*GetSidSubAuthority(sid, (uint)(count - 1));
        }
        finally { CloseHandle(token); }
    }

    // ---------------- apps and pages ----------------

    static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    static readonly Guid IidShellItem2 = new("7E9FB0D3-919F-4307-AB2E-9B1860310C93");
    static readonly Guid IidEnumShellItems = new("70629033-E363-4A28-A567-0DB78006E6D7");
    static readonly Guid BhidEnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    static readonly Guid FmtidLink = new("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"); // PKEY_Link_TargetParsingPath, pid 2

    public IReadOnlyList<InstalledApp> Installed()
    {
        IReadOnlyList<InstalledApp> result = Array.Empty<InstalledApp>();
        var t = new Thread(() => { try { result = ReadAppsFolder(); } catch { } }) { IsBackground = true, Name = "H.I.B app list" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t.Join(TimeSpan.FromSeconds(8)) ? result : Array.Empty<InstalledApp>();
    }

    static List<InstalledApp> ReadAppsFolder()
    {
        var apps = new List<InstalledApp>();
        nint folder = 0, items = 0;
        try
        {
            if (SHCreateItemFromParsingName("shell:AppsFolder", 0, in IidShellItem, out folder) < 0) return apps;
            var bhid = BhidEnumItems;
            var iid = IidEnumShellItems;
            if (((delegate* unmanaged[Stdcall]<nint, nint, Guid*, Guid*, nint*, int>)(*(nint**)folder)[3])(folder, 0, &bhid, &iid, &items) < 0) return apps;
            while (true)
            {
                nint item = 0;
                uint got = 0;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)(*(nint**)items)[3])(items, 1, &item, &got) != 0 || got == 0) break;
                try
                {
                    var name = DisplayName(item, 0 /* SIGDN_NORMALDISPLAY */);
                    var id = DisplayName(item, unchecked((int)0x80018001) /* SIGDN_PARENTRELATIVEPARSING */);
                    var target = LinkTarget(item);
                    if (AssistantApps.IsOpenable(name, id, target)) apps.Add(new InstalledApp(name!, id!, target));
                }
                finally { Release(item); }
            }
        }
        finally
        {
            Release(items);
            Release(folder);
        }
        return apps;
    }

    static string? DisplayName(nint item, int form)
    {
        nint text = 0;
        if (((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)(*(nint**)item)[5])(item, form, &text) < 0 || text == 0) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    static string? LinkTarget(nint item)
    {
        nint item2 = 0, text = 0;
        var iid = IidShellItem2;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)item)[0])(item, &iid, &item2) < 0 || item2 == 0) return null;
        try
        {
            PROPERTYKEY key;
            key.fmtid = FmtidLink;
            key.pid = 2;
            if (((delegate* unmanaged[Stdcall]<nint, PROPERTYKEY*, nint*, int>)(*(nint**)item2)[17])(item2, &key, &text) < 0 || text == 0) return null;
            return Marshal.PtrToStringUni(text);
        }
        finally
        {
            if (text != 0) Marshal.FreeCoTaskMem(text);
            Release(item2);
        }
    }

    internal static void Release(nint com)
    {
        if (com != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)com)[2])(com);
    }

    /// <summary>Only ever an entry of <see cref="Installed"/>, by its id.</summary>
    public bool Launch(InstalledApp app) => Shell("shell:AppsFolder\\" + app.LaunchId);

    /// <summary>An address <see cref="AssistantPages.Parse"/> let through; checked again here, where it leaves H.I.B.</summary>
    public bool OpenPage(string url) => AssistantPages.Parse(url) is { } page && Shell(page);

    static bool Shell(string what)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(what) { UseShellExecute = true });
            return true; // null when a running program took it
        }
        catch { return false; }
    }

    // ---------------- UI Automation ----------------

    public Task<IReadOnlyList<ScreenElement>> ElementsAsync(AssistantWindow window, TimeSpan limit) => _uia.ElementsAsync(window.Handle, limit);
    public Task<bool?> PasswordFocusedAsync(TimeSpan limit) => _uia.PasswordFocusedAsync(limit);

    // ---------------- real hands ----------------

    public IDisposable WatchHands(Action moved) => new HandsHook(moved);

    /// <summary>Low-level mouse and keyboard hooks on their own thread, only while a run is on. They only look, never swallow.</summary>
    sealed class HandsHook : IDisposable
    {
        static Action? s_moved;
        readonly Thread _thread;
        readonly ManualResetEventSlim _ready = new();
        uint _threadId;

        public HandsHook(Action moved)
        {
            Volatile.Write(ref s_moved, moved);
            _thread = new Thread(Run) { IsBackground = true, Name = "H.I.B assistant hands", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            _ready.Wait(TimeSpan.FromSeconds(2));
        }

        void Run()
        {
            _threadId = GetCurrentThreadId();
            var module = GetModuleHandleW(null);
            var mouse = SetWindowsHookExW(14 /* WH_MOUSE_LL */, &OnMouse, module, 0);
            var keys = SetWindowsHookExW(13 /* WH_KEYBOARD_LL */, &OnKey, module, 0);
            PeekMessageW(out _, 0, 0, 0, 0);
            _ready.Set();
            while (GetMessageW(out _, 0, 0, 0) > 0) { }
            if (mouse != 0) UnhookWindowsHookEx(mouse);
            if (keys != 0) UnhookWindowsHookEx(keys);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static nint OnMouse(int code, nint wParam, nint lParam)
        {
            // MSLLHOOKSTRUCT: pt @0, mouseData @8, flags @12, time @16, dwExtraInfo @24 (x64/arm64)
            if (code >= 0 && (*(uint*)(lParam + 12) & 0x3) == 0 && (uint)*(nuint*)(lParam + 24) != WindowsRoamPlatform.Marker) Moved();
            return CallNextHookEx(0, code, wParam, lParam);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
        static nint OnKey(int code, nint wParam, nint lParam)
        {
            // KBDLLHOOKSTRUCT: vkCode @0, scanCode @4, flags @8, time @12, dwExtraInfo @16
            if (code >= 0 && (*(uint*)(lParam + 8) & 0x12) == 0 && (uint)*(nuint*)(lParam + 16) != WindowsRoamPlatform.Marker) Moved();
            return CallNextHookEx(0, code, wParam, lParam);
        }

        static void Moved()
        {
            try { Volatile.Read(ref s_moved)?.Invoke(); } catch { }
        }

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessageW(_threadId, 0x0012 /* WM_QUIT */, 0, 0);
        }
    }

    public void Dispose() => _uia.Dispose();

    // ---------------- native ----------------

    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; public uint priv; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; } // the mouse is the largest of the union

    [LibraryImport("user32.dll")] internal static partial nint SetThreadDpiAwarenessContext(nint context);
    [LibraryImport("user32.dll")] private static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseDesktop(nint desktop);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetUserObjectInformationW(nint obj, int index, void* info, uint length, out uint needed);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumDisplayMonitors(nint dc, RECT* clip, delegate* unmanaged[Stdcall]<nint, nint, RECT*, nint, int> proc, nint data);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, MONITORINFOEXW* info);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> proc, nint data);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindowAsync(nint hwnd, int cmd);
    [LibraryImport("user32.dll")] internal static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hwnd, uint cmd);
    [LibraryImport("user32.dll")] internal static partial nint GetWindowLongPtrW(nint hwnd, int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, RECT* rect);
    [LibraryImport("user32.dll")] internal static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32.dll")] internal static partial int GetClassNameW(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll")] private static partial int InternalGetWindowText(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(POINT p);
    [LibraryImport("user32.dll")] private static partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("user32.dll")] private static partial nint SetWindowsHookExW(int id, delegate* unmanaged[Stdcall]<int, nint, nint, nint> proc, nint module, uint thread);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32.dll")] private static partial nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial int GetMessageW(out MSG msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PeekMessageW(out MSG msg, nint hwnd, uint min, uint max, uint remove);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, BITMAPINFOHEADER* info, uint usage, void** bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] private static partial int SetStretchBltMode(nint dc, int mode);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetBrushOrgEx(nint dc, int x, int y, nint old);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool StretchBlt(nint to, int x, int y, int w, int h, nint from, int fx, int fy, int fw, int fh, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GdiFlush();
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, void* value, int size);
    [LibraryImport("wtsapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformationW(nint server, uint session, int info, out nint buffer, out uint bytes);
    [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] private static partial nint GetCurrentProcess();
    [LibraryImport("kernel32.dll")] private static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryFullProcessImageNameW(nint process, uint flags, char* name, ref uint size);
    [LibraryImport("kernel32.dll")] private static partial int GetApplicationUserModelId(nint process, ref uint length, char* id);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetTokenInformation(nint token, int cls, void* info, uint length, out uint needed);
    [LibraryImport("advapi32.dll")] private static partial byte* GetSidSubAuthorityCount(nint sid);
    [LibraryImport("advapi32.dll")] private static partial uint* GetSidSubAuthority(nint sid, uint index);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);
}
