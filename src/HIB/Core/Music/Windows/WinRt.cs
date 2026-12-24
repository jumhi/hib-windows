// H.I.B on Windows: just enough of Windows Runtime to ask for the list of players: strings, waiting for an answer, and being called back.
// Through the vtables, as the rest of H.I.B does with COM; no projection library.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace HIB.Core.Music.Windows;

/// <summary>The id Windows gives to "a list of X" and the like: a name made from the names of its parts (UUID version 5).</summary>
public static class WinRtIds
{
    static readonly Guid Space = new("11f47ad5-7b73-42c0-abae-878b1e16adee"), Handler = new("9de1c534-6ae1-11e0-84e1-18a905bcc53f");
    public static Guid Of(string signature)
    {
        var all = new byte[16 + Encoding.UTF8.GetByteCount(signature)];
        Space.TryWriteBytes(all, bigEndian: true, out _);
        Encoding.UTF8.GetBytes(signature, all.AsSpan(16));
        var h = SHA1.HashData(all)[..16];
        h[6] = (byte)(h[6] & 0x0f | 0x50);
        h[8] = (byte)(h[8] & 0x3f | 0x80);
        return new Guid(h, bigEndian: true);
    }
    static string Class(string name, string iid) => $"rc({name};{{{iid.ToLowerInvariant()}}})";
    public static Guid EventOf(string sender, string senderId, string args, string argsId) => Of($"pinterface({{{Handler}}};{Class(sender, senderId)};{Class(args, argsId)})");
}

[SupportedOSPlatform("windows")]
static unsafe partial class WinRt
{
    [LibraryImport("combase.dll")] private static partial int WindowsCreateString(char* s, uint length, nint* made);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint s);
    [LibraryImport("combase.dll")] private static partial char* WindowsGetStringRawBuffer(nint s, uint* length);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint name, Guid* iid, nint* factory);
    [LibraryImport("shcore.dll")] private static partial int CreateStreamOverRandomAccessStream(nint stream, Guid* iid, nint* made);

    static readonly Guid IidAsyncInfo = new("00000036-0000-0000-C000-000000000046"), IidStream = new("0000000c-0000-0000-C000-000000000046");

    public static void* Slot(nint p, int slot) => (*(void***)p)[slot];
    public static void Release(nint p) { if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(p, 2))(p); }
    public static nint As(nint p, Guid iid) { nint o = 0; return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(p, 0))(p, &iid, &o) >= 0 ? o : 0; }

    public static nint Factory(string name, Guid iid)
    {
        nint s = 0, f = 0;
        fixed (char* c = name) if (WindowsCreateString(c, (uint)name.Length, &s) < 0) return 0;
        try { return RoGetActivationFactory(s, &iid, &f) >= 0 ? f : 0; } finally { WindowsDeleteString(s); }
    }

    /// <summary>A getter that gives an object, or 0.</summary>
    public static nint Get(nint p, int slot) { nint o = 0; return p != 0 && ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(p, slot))(p, &o) >= 0 ? o : 0; }
    public static long Long(nint p, int slot) { long v = 0; return p != 0 && ((delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(p, slot))(p, &v) >= 0 ? v : 0; }
    public static int Int(nint p, int slot) { var v = 0; return p != 0 && ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(p, slot))(p, &v) >= 0 ? v : 0; }
    public static bool Yes(nint p, int slot) { byte v = 0; return p != 0 && ((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(p, slot))(p, &v) >= 0 && v != 0; }
    public static string Text(nint p, int slot)
    {
        var s = Get(p, slot);
        if (s == 0) return "";
        try { uint n; var c = WindowsGetStringRawBuffer(s, &n); return c == null ? "" : new string(c, 0, (int)n); } finally { WindowsDeleteString(s); }
    }

    /// <summary>Waits for an answer Windows gives later; false: it didn't come. Takes the operation over only to look at it.</summary>
    public static bool Wait(nint operation, int ms)
    {
        if (operation == 0) return false;
        var info = As(operation, IidAsyncInfo);
        if (info == 0) return false;
        try
        {
            for (var until = Environment.TickCount64 + ms; ; Thread.Sleep(4))
            {
                var status = Int(info, 7);
                if (status != 0) return status == 1;
                if (Environment.TickCount64 >= until) { ((delegate* unmanaged[Stdcall]<nint, int>)Slot(info, 9))(info); return false; }
            }
        }
        finally { Release(info); }
    }
    /// <summary>The object an operation ends with. The operation is let go.</summary>
    public static nint Result(nint operation, int ms) { try { return Wait(operation, ms) ? Get(operation, 8) : 0; } finally { Release(operation); } }
    public static bool YesResult(nint operation, int ms) { try { return Wait(operation, ms) && Yes(operation, 8); } finally { Release(operation); } }

    public static byte[]? Bytes(nint stream, int most)
    {
        var iid = IidStream;
        nint s = 0;
        if (stream == 0 || CreateStreamOverRandomAccessStream(stream, &iid, &s) < 0 || s == 0) return null;
        try
        {
            using var all = new System.IO.MemoryStream();
            var part = new byte[64 * 1024];
            while (all.Length < most)
            {
                uint n = 0;
                int hr;
                fixed (byte* b = part) hr = ((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)Slot(s, 3))(s, b, (uint)part.Length, &n);
                if (hr < 0) return null;
                if (n == 0) return all.ToArray();
                all.Write(part, 0, (int)n);
            }
            return null;
        }
        finally { Release(s); }
    }
}

/// <summary>Something Windows calls when anything changed. It never says what: whoever listens looks again.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class WinCallback
{
    [StructLayout(LayoutKind.Sequential)] struct Body { public nint Table; public nint Handle; public int Refs; }
    static readonly nint s_table = Table();
    static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046"), Agile = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    readonly Guid[] _ids;
    readonly Action _called;

    public nint Pointer { get; }

    /// <summary>It lives as long as the app: there are three of them.</summary>
    public WinCallback(Action called, params Guid[] ids)
    {
        (_called, _ids) = (called, ids);
        var b = (Body*)NativeMemory.AllocZeroed((nuint)sizeof(Body));
        *b = new Body { Table = s_table, Handle = GCHandle.ToIntPtr(GCHandle.Alloc(this)), Refs = 1 };
        Pointer = (nint)b;
    }

    static nint Table()
    {
        var t = (void**)NativeMemory.Alloc((nuint)(4 * sizeof(void*)));
        t[0] = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query;
        t[1] = (delegate* unmanaged[Stdcall]<nint, uint>)&AddRef;
        t[2] = (delegate* unmanaged[Stdcall]<nint, uint>)&LetGo;
        t[3] = (delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&Invoke;
        return (nint)t;
    }
    static WinCallback Me(nint p) => (WinCallback)GCHandle.FromIntPtr(((Body*)p)->Handle).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Query(nint p, Guid* iid, nint* o)
    {
        if (*iid == IUnknown || *iid == Agile || Array.IndexOf(Me(p)._ids, *iid) >= 0) { *o = p; Interlocked.Increment(ref ((Body*)p)->Refs); return 0; }
        *o = 0;
        return unchecked((int)0x80004002);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static uint AddRef(nint p) => (uint)Interlocked.Increment(ref ((Body*)p)->Refs);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static uint LetGo(nint p) => (uint)Math.Max(1, Interlocked.Decrement(ref ((Body*)p)->Refs));
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Invoke(nint p, nint sender, nint args) { try { Me(p)._called(); } catch { } return 0; }
}
