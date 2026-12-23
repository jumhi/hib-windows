// H.I.B Guard: the Windows calls it makes. All from System32 only: no other folder is ever searched for these names.
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace HIB.Core.Guard.Windows;

[SupportedOSPlatform("windows")]
static unsafe partial class GuardNative
{
    // ---------------- services ----------------

    public const uint ServiceAccessAll = 0xF01FF, ServiceQueryStatus = 0x4, ServiceQueryConfig = 0x1, ServiceStart = 0x10, ServiceStop = 0x20, Delete = 0x10000;
    public const uint Stopped = 1, StartPending = 2, StopPending = 3, Running = 4;

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatus { public uint Type, State, Accepts, Win32Exit, ServiceExit, CheckPoint, WaitHint; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatusProcess { public ServiceStatus Status; public uint ProcessId, Flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceTableEntry { public char* Name; public delegate* unmanaged<uint, char**, void> Main; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SessionNotification { public uint Size, SessionId; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FailureAction { public uint Type, Delay; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FailureActions { public uint ResetPeriod; public char* RebootMessage; public char* Command; public uint Count; public FailureAction* Actions; }

    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool StartServiceCtrlDispatcherW(ServiceTableEntry* table);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] public static partial nint RegisterServiceCtrlHandlerExW(string name, delegate* unmanaged<uint, uint, void*, void*, uint> handler, void* context);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetServiceStatus(nint handle, ServiceStatus* status);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] public static partial nint OpenSCManagerW(string? machine, string? database, uint access);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] public static partial nint OpenServiceW(nint manager, string name, uint access);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateServiceW(nint manager, string name, string display, uint access, uint type, uint start, uint error, string path, string? group, nint tag, string? depends, string? account, string? password);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ChangeServiceConfigW(nint service, uint type, uint start, uint error, string? path, string? group, nint tag, string? depends, string? account, string? password, string? display);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ChangeServiceConfig2W(nint service, uint level, void* info);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool QueryServiceStatusEx(nint service, int level, void* buffer, uint size, out uint needed);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool StartServiceW(nint service, uint count, char** args);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ControlService(nint service, uint control, ServiceStatus* status);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteService(nint service);
    [LibraryImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseServiceHandle(nint handle);

    // ---------------- processes and tokens ----------------

    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityAttributes { public uint Length; public nint Descriptor; public int Inherit; }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public uint Size; public char* Reserved; public char* Desktop; public char* Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags; public ushort Show, Reserved2; public nint Reserved2Ptr;
        public nint In, Out, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfoEx { public StartupInfo Info; public nint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation { public nint Process, Thread; public uint ProcessId, ThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    public struct JobLimits
    {
        public long ProcessTime, JobTime; public uint Flags; public nuint MinSet, MaxSet; public uint Active; public nuint Affinity; public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [LibraryImport("kernel32.dll")] public static partial nint GetCurrentProcess();
    [LibraryImport("kernel32.dll", SetLastError = true)] public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CreatePipe(out nint read, out nint write, SecurityAttributes* attributes, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetHandleInformation(nint handle, uint mask, uint flags);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool InitializeProcThreadAttributeList(nint list, uint count, uint flags, ref nuint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, void* value, nuint size, nint previous, nint returned);
    [LibraryImport("kernel32.dll")] public static partial void DeleteProcThreadAttributeList(nint list);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DuplicateTokenEx(nint token, uint access, SecurityAttributes* attributes, int level, int type, out nint copy);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetTokenInformation(nint token, int kind, void* value, uint size);
    [LibraryImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetTokenInformation(nint token, int kind, void* value, uint size, out uint needed);
    [LibraryImport("advapi32.dll")] public static partial byte* GetSidSubAuthorityCount(nint sid);
    [LibraryImport("advapi32.dll")] public static partial uint* GetSidSubAuthority(nint sid, uint index);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CreateProcessAsUserW(nint token, char* application, char* command, SecurityAttributes* process, SecurityAttributes* thread, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, void* environment, char* directory, StartupInfoEx* startup, ProcessInformation* info);
    [LibraryImport("kernel32.dll", SetLastError = true)] public static partial uint ResumeThread(nint thread);
    [LibraryImport("kernel32.dll", SetLastError = true)] public static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool TerminateProcess(nint process, uint code);
    [LibraryImport("kernel32.dll", SetLastError = true)] public static partial nint CreateJobObjectW(SecurityAttributes* attributes, char* name);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetInformationJobObject(nint job, int kind, void* info, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("wer.dll")] public static partial int WerSetFlags(uint flags);
    [LibraryImport("kernel32.dll")] public static partial uint SetErrorMode(uint mode);

    /// <summary>The integrity level of a process (0x2000 a normal program, 0x3000 an admin's, 0x4000 the system's), or null.</summary>
    public static int? Integrity(uint pid)
    {
        var p = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (p == 0) return null;
        try
        {
            if (!OpenProcessToken(p, 0x8 /* QUERY */, out var token)) return null;
            try
            {
                var buffer = stackalloc byte[256];
                if (!GetTokenInformation(token, 25 /* TokenIntegrityLevel */, buffer, 256, out _)) return null;
                var sid = *(nint*)buffer;
                var count = *GetSidSubAuthorityCount(sid);
                return count == 0 ? null : (int)*GetSidSubAuthority(sid, (uint)(count - 1));
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(p); }
    }

    // ---------------- sessions ----------------

    [LibraryImport("kernel32.dll")] public static partial uint WTSGetActiveConsoleSessionId();
    [LibraryImport("wtsapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool WTSQuerySessionInformationW(nint server, uint session, int kind, out nint buffer, out uint bytes);
    [LibraryImport("wtsapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool WTSQueryUserToken(uint session, out nint token);
    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LogonUserW(string user, string domain, char* password, int kind, int provider, out nint token);
    [LibraryImport("wtsapi32.dll")] public static partial void WTSFreeMemory(nint memory);
    [LibraryImport("kernel32.dll")] public static partial uint GetCurrentProcessId();
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ProcessIdToSessionId(uint pid, out uint session);

    // ---------------- pipes and rights ----------------

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out nint descriptor, nint size);
    [LibraryImport("kernel32.dll")] public static partial nint LocalFree(nint memory);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateNamedPipeW(string name, uint open, uint mode, uint instances, uint outSize, uint inSize, uint timeout, SecurityAttributes* attributes);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFileW(string name, uint access, uint share, SecurityAttributes* attributes, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetNamedPipeServerProcessId(nint pipe, out uint pid);
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool WaitNamedPipeW(string name, uint timeout);

    // ---------------- the desktop with the keyboard ----------------

    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }

    [LibraryImport("user32.dll", SetLastError = true)] public static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] public static partial nint OpenDesktopW(string name, uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetThreadDesktop(nint desktop);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseDesktop(nint desktop);
    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetUserObjectInformationW(nint handle, int index, void* info, uint size, out uint needed);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetProcessDpiAwarenessContext(nint context);
    [LibraryImport("user32.dll")] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out Point p);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged<nint, nint, Rect*, nint, int> each, nint data);
    [LibraryImport("shcore.dll")] public static partial int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [LibraryImport("kernel32.dll")] public static partial uint SetThreadExecutionState(uint flags);
    [LibraryImport("sas.dll")] public static partial void SendSAS([MarshalAs(UnmanagedType.Bool)] bool asUser);

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; public fixed char Device[32]; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetMonitorInfoW(nint monitor, MonitorInfo* info);

    // ---------------- input ----------------

    [StructLayout(LayoutKind.Sequential)] public struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] public struct EitherInput { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Type; public EitherInput U; }
    [LibraryImport("user32.dll", SetLastError = true)] public static partial uint SendInput(uint count, Input* inputs, int size);

    // ---------------- pictures ----------------

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapHead { public uint Size; public int W, H; public ushort Planes, Bits; public uint Compression, ImageSize; public int XPer, YPer; public uint Used, Important; public uint Color; }

    [LibraryImport("user32.dll")] public static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] public static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] public static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] public static partial nint CreateDIBSection(nint dc, BitmapHead* info, uint usage, void** bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] public static partial nint SelectObject(nint dc, nint thing);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteObject(nint thing);
    [LibraryImport("gdi32.dll")] public static partial int SetStretchBltMode(nint dc, int mode);
    [LibraryImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool StretchBlt(nint to, int x, int y, int w, int h, nint from, int sx, int sy, int sw, int sh, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GdiFlush();

    // ---------------- the pill ----------------

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowClass
    {
        public uint Size, Style; public delegate* unmanaged<nint, uint, nint, nint, nint> Proc; public int ClsExtra, WndExtra;
        public nint Instance, Icon, Cursor, Background; public char* Menu; public char* Name; public nint IconSmall;
    }
    [StructLayout(LayoutKind.Sequential)] public struct Message { public nint Window; public uint Kind; public nint W, L; public uint Time; public Point At; public uint Private; }
    [StructLayout(LayoutKind.Sequential)] public struct Paint { public nint Dc; public int Erase; public Rect Area; public int Restore, Update; public fixed byte Reserved[32]; }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll", SetLastError = true)] public static partial ushort RegisterClassExW(WindowClass* c);
    [LibraryImport("user32.dll", SetLastError = true)] public static partial nint CreateWindowExW(uint ex, char* cls, char* title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyWindow(nint window);
    [LibraryImport("user32.dll")] public static partial nint DefWindowProcW(nint window, uint message, nint w, nint l);
    [LibraryImport("user32.dll")] public static partial int GetMessageW(out Message m, nint window, uint min, uint max);
    [LibraryImport("user32.dll")] public static partial nint DispatchMessageW(in Message m);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostMessageW(nint window, uint message, nint w, nint l);
    [LibraryImport("user32.dll")] public static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] public static partial nint BeginPaint(nint window, Paint* paint);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EndPaint(nint window, Paint* paint);
    [LibraryImport("user32.dll")] public static partial int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ShowWindow(nint window, int how);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial int DrawTextW(nint dc, string text, int length, Rect* area, uint format);
    [LibraryImport("user32.dll")] public static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("user32.dll")] public static partial int FillRect(nint dc, Rect* area, nint brush);
    [LibraryImport("gdi32.dll")] public static partial nint CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [LibraryImport("gdi32.dll")] public static partial nint CreateSolidBrush(uint color);
    [LibraryImport("gdi32.dll")] public static partial nint CreatePen(int style, int width, uint color);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool RoundRect(nint dc, int l, int t, int r, int b, int w, int h);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool Ellipse(nint dc, int l, int t, int r, int b);
    [LibraryImport("gdi32.dll")] public static partial uint SetTextColor(nint dc, uint color);
    [LibraryImport("gdi32.dll")] public static partial int SetBkMode(nint dc, int mode);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrecision, uint clip, uint quality, uint pitch, string face);

    // ---------------- managed? ----------------

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial int NetGetJoinInformation(string? server, out nint name, out int status);
    [LibraryImport("netapi32.dll")] public static partial int NetApiBufferFree(nint buffer);
    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)] public static partial int NetGetAadJoinInformation(string? tenant, out nint info);
    [LibraryImport("netapi32.dll")] public static partial void NetFreeAadJoinInformation(nint info);
    [LibraryImport("mdmregistration.dll")] public static partial int IsDeviceRegisteredWithManagement(out int registered, uint length, char* upn);
}
