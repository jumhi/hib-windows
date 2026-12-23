// H.I.B for Windows: the adb server that runs on this PC. There's one for everybody (Android Studio, scrcpy, a terminal, H.I.B), so before
// H.I.B ends it, it looks at who is using it. Only looks: nothing here changes anything.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HIB.Features.Adb;

/// <param name="Running">A server is there.</param>
/// <param name="KeepAlive">It was started with <see cref="ProcessRunner.AdbKeepAliveVariable"/>; null: can't be known.</param>
/// <param name="UsedBy">Who is connected to it or works through it right now, or null.</param>
public sealed record AdbServerState(bool Running, bool? KeepAlive = null, string? UsedBy = null)
{
    public static readonly AdbServerState None = new(false);
}

/// <summary>One TCP connection of this PC. <paramref name="Local"/>: both ends are this PC.</summary>
public readonly record struct TcpRow(int Pid, int Port, int RemotePort, bool Local, bool Listens);

public static class AdbServer
{
    public const int Port = 5037;
    /// <summary>They may be between two connections: their being open counts.</summary>
    static readonly string[] Users = ["studio64", "scrcpy"];

    /// <summary>
    /// The server's process and who uses it: anybody connected to its port (Android Studio always is, a running "adb shell" or "adb logcat"
    /// too), and anybody it's connected to on this PC (scrcpy's picture, an emulator). Its connections to itself don't count.
    /// </summary>
    public static (int? Pid, int? User) Read(IReadOnlyList<TcpRow> rows)
    {
        if (rows.Where(r => r is { Listens: true, Port: Port }).Select(r => (int?)r.Pid).FirstOrDefault() is not { } server) return (null, null);
        var open = rows.Where(r => r is { Listens: false, Local: true }).ToList();
        foreach (var r in open)
        {
            if (r.Pid == server || r.Pid == 0) continue; // 0: a connection that is closing belongs to nobody
            if (r.RemotePort == Port || open.Any(o => o.Pid == server && o.Port == r.RemotePort && o.RemotePort == r.Port)) return (server, r.Pid);
        }
        return (server, null);
    }

    /// <summary>A process' environment, "A=1\0B=2\0\0".</summary>
    public static bool Has(string environment, string name)
        => environment.Split('\0').Any(v => v.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase));

    /// <summary>Right now, on this PC. Elsewhere than on Windows: none, so nothing is ever ended there.</summary>
    public static AdbServerState Look()
    {
        if (!OperatingSystem.IsWindows()) return AdbServerState.None;
        try
        {
            var (pid, user) = Read(Windows.Connections());
            if (pid is not { } server) return AdbServerState.None;
            var by = user is { } u ? Name(u) : Users.FirstOrDefault(IsOpen);
            string? env = null;
            try { env = Windows.Environment(server); } catch { }
            return new(true, env is null ? null : Has(env, ProcessRunner.AdbKeepAliveVariable), by);
        }
        // Nothing known: as if somebody used it, so it stays.
        catch (Exception e) { return new(true, null, "unknown (" + e.GetType().Name + ")"); }
    }

    static string Name(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; } catch { return "a program"; }
    }

    static bool IsOpen(string name)
    {
        var all = Process.GetProcessesByName(name);
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    static class Windows
    {
        public static List<TcpRow> Connections()
        {
            const int inet = 2, everything = 5, listen = 2, established = 5;
            var size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, inet, everything, 0);
            for (var i = 0; i < 5; i++)
            {
                size += 4096; // it may grow in between
                var table = Marshal.AllocHGlobal(size);
                try
                {
                    var error = GetExtendedTcpTable(table, ref size, false, inet, everything, 0);
                    if (error == 122) continue; // too small after all
                    if (error != 0) throw new InvalidOperationException("GetExtendedTcpTable " + error);
                    var rows = new List<TcpRow>();
                    var n = Marshal.ReadInt32(table);
                    for (var r = 0; r < n; r++)
                    {
                        int At(int field) => Marshal.ReadInt32(table, 4 + r * 24 + field * 4);
                        static int Port(int v) => (v & 0xFF) << 8 | (v >> 8) & 0xFF;
                        var state = At(0);
                        if (state is listen or established) rows.Add(new(At(5), Port(At(2)), state == listen ? 0 : Port(At(4)), (At(1) & 0xFF) == 127 && (state == listen || (At(3) & 0xFF) == 127), state == listen));
                    }
                    return rows;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
            throw new InvalidOperationException("the list of connections keeps growing");
        }

        /// <summary>
        /// What the process was started with, from its own memory (Windows has no call for it). Google's adb.exe is a 32-bit program, so its
        /// 32-bit block is read when it has one. Null: not allowed (it runs as administrator), or not found.
        /// </summary>
        public static string? Environment(int pid)
        {
            const int query = 0x400, read = 0x10, basic = 0, wow64 = 26;
            var process = OpenProcess(query | read, false, pid);
            if (process == IntPtr.Zero) return null;
            try
            {
                long Pointer(long at, int bytes)
                {
                    var b = new byte[8];
                    return ReadProcessMemory(process, (IntPtr)at, b, bytes, out var got) && got == bytes ? BitConverter.ToInt64(b) : 0;
                }
                long block;
                var peb32 = new IntPtr[1];
                if (NtQueryInformationProcess(process, wow64, peb32, IntPtr.Size, out _) == 0 && peb32[0] != IntPtr.Zero)
                    block = Pointer(peb32[0] + 0x10, 4) is not 0 and var p ? Pointer(p + 0x48, 4) : 0;
                else
                {
                    var info = new IntPtr[6];
                    if (NtQueryInformationProcess(process, basic, info, IntPtr.Size * 6, out _) != 0) return null;
                    block = Pointer(info[1] + 0x20, 8) is not 0 and var p ? Pointer(p + 0x80, 8) : 0;
                }
                if (block == 0) return null;
                var text = new StringBuilder();
                var page = new byte[4096];
                // To the end of each page: the next one may not be there.
                for (var i = 0; i < 64; i++)
                {
                    var bytes = (int)(4096 - (block & 4095));
                    if (!ReadProcessMemory(process, (IntPtr)block, page, bytes, out var got) || got != bytes) break;
                    text.Append(Encoding.Unicode.GetString(page, 0, bytes));
                    block += bytes;
                    var end = text.ToString().IndexOf("\0\0", StringComparison.Ordinal);
                    if (end >= 0) return text.ToString(0, end);
                }
                return null;
            }
            finally { CloseHandle(process); }
        }

        [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sorted, int family, int kind, int reserved);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr process, IntPtr at, byte[] into, nint size, out nint got);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int kind, [Out] IntPtr[] into, int size, out int got);
    }
}
