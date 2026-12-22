// H.I.B assistant on Windows: UI Automation, asked with a hard time limit (docs/SPACE.md §20). Plain COM through vtables, the
// same way as Remote/Windows/UiaFocusWatcher:
//  - IUIAutomation: slot 6 ElementFromHandle, 8 GetFocusedElement, 18 ControlViewCondition, 20 CreateCacheRequest.
//  - IUIAutomationCacheRequest: slot 3 AddProperty. IUIAutomationElement: 8 FindAllBuildCache, 10 GetCurrentPropertyValue,
//    12 GetCachedPropertyValue. IUIAutomationElementArray: 3 Length, 4 GetElement.
// Each question runs on a thread of its own. An app that doesn't answer in time costs nothing but its answer, and no second
// question is asked while one still hangs.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Remote;

namespace HIB.Core.Assistant.Windows;

[SupportedOSPlatform("windows")]
sealed unsafe partial class AssistantUia : IDisposable
{
    static readonly Guid ClsidCUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    static readonly Guid IidIUIAutomation = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");
    const int BoundingRectangle = 30001, ControlType = 30003, Name = 30005, IsEnabled = 30010, IsPassword = 30019, IsOffscreen = 30022;
    const int Descendants = 4;
    const int MostRead = 1500;

    int _elementsBusy, _passwordBusy;

    static Task<T> Ask<T>(Func<nint, T> question, T otherwise, Action done)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var init = -1;
            nint uia = 0;
            var answer = otherwise;
            try
            {
                init = CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);
                var clsid = ClsidCUIAutomation;
                var iid = IidIUIAutomation;
                if (CoCreateInstance(&clsid, 0, 1, &iid, &uia) >= 0 && uia != 0) answer = question(uia);
            }
            catch { }
            finally
            {
                try { WindowsAssistantPlatform.Release(uia); } catch { }
                if (init >= 0) CoUninitialize();
                done();
                result.TrySetResult(answer);
            }
        }) { IsBackground = true, Name = "H.I.B assistant UIA" };
        thread.Start();
        return result.Task;
    }

    // ---------------- elements ----------------

    public Task<IReadOnlyList<ScreenElement>> ElementsAsync(nint hwnd, TimeSpan limit)
    {
        IReadOnlyList<ScreenElement> none = Array.Empty<ScreenElement>();
        if (Interlocked.CompareExchange(ref _elementsBusy, 1, 0) != 0) return Task.FromResult(none);
        var until = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        var asked = Ask(uia => Read(uia, hwnd, until), none, () => Volatile.Write(ref _elementsBusy, 0));
        return InTime.OrAsync(asked, limit, none);
    }

    static IReadOnlyList<ScreenElement> Read(nint uia, nint hwnd, long until)
    {
        using var physical = WindowsAssistantPlatform.Physical.Enter();
        var list = new List<ScreenElement>();
        nint window = 0, cache = 0, condition = 0, found = 0;
        var vt = *(nint**)uia;
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)vt[6])(uia, hwnd, &window) < 0 || window == 0) return list;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)vt[20])(uia, &cache) < 0 || cache == 0) return list;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)vt[18])(uia, &condition) < 0 || condition == 0) return list;
            var add = (delegate* unmanaged[Stdcall]<nint, int, int>)(*(nint**)cache)[3];
            foreach (var p in new[] { BoundingRectangle, ControlType, Name, IsEnabled, IsOffscreen }) add(cache, p);
            if (((delegate* unmanaged[Stdcall]<nint, int, nint, nint, nint*, int>)(*(nint**)window)[8])(window, Descendants, condition, cache, &found) < 0 || found == 0) return list;
            var count = 0;
            ((delegate* unmanaged[Stdcall]<nint, int*, int>)(*(nint**)found)[3])(found, &count);
            var get = (delegate* unmanaged[Stdcall]<nint, int, nint*, int>)(*(nint**)found)[4];
            for (var i = 0; i < Math.Min(count, MostRead) && Environment.TickCount64 < until; i++)
            {
                nint e = 0;
                if (get(found, i, &e) < 0 || e == 0) continue;
                try
                {
                    if (Bool(e, IsOffscreen, cached: true) == true || Rect(e) is not { } box) continue;
                    list.Add(new ScreenElement(Int(e, ControlType) ?? 0, Text(e, Name) ?? "", box, Bool(e, IsEnabled, cached: true) ?? true));
                }
                finally { WindowsAssistantPlatform.Release(e); }
            }
            return list;
        }
        finally
        {
            WindowsAssistantPlatform.Release(found);
            WindowsAssistantPlatform.Release(condition);
            WindowsAssistantPlatform.Release(cache);
            WindowsAssistantPlatform.Release(window);
        }
    }

    // ---------------- password fields ----------------

    /// <summary>True when either the classic edit style or UI Automation says so; null when neither could tell in time.</summary>
    public Task<bool?> PasswordFocusedAsync(TimeSpan limit)
    {
        if (ClassicPassword()) return Task.FromResult<bool?>(true);
        if (Interlocked.CompareExchange(ref _passwordBusy, 1, 0) != 0) return Task.FromResult<bool?>(null);
        var asked = Ask<bool?>(uia =>
        {
            nint e = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)uia)[8])(uia, &e) < 0 || e == 0) return null;
            try { return Bool(e, IsPassword, cached: false); }
            finally { WindowsAssistantPlatform.Release(e); }
        }, null, () => Volatile.Write(ref _passwordBusy, 0));
        return InTime.OrAsync(asked, limit, null);
    }

    static bool ClassicPassword()
    {
        try
        {
            var thread = WindowsAssistantPlatform.GetWindowThreadProcessId(WindowsAssistantPlatform.GetForegroundWindow(), out _);
            GUITHREADINFO info = default;
            info.cbSize = (uint)sizeof(GUITHREADINFO);
            if (thread == 0 || !GetGUIThreadInfo(thread, &info) || info.hwndFocus == 0) return false;
            var cls = stackalloc char[128];
            var len = WindowsAssistantPlatform.GetClassNameW(info.hwndFocus, cls, 128);
            return new string(cls, 0, Math.Max(0, len)).Contains("edit", StringComparison.OrdinalIgnoreCase)
                   && ((long)WindowsAssistantPlatform.GetWindowLongPtrW(info.hwndFocus, -16) & 0x20 /* ES_PASSWORD */) != 0;
        }
        catch { return false; }
    }

    // ---------------- properties ----------------

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct VARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public int intVal;
        [FieldOffset(8)] public short boolVal;
        [FieldOffset(8)] public nint pointer;
    }

    static bool Get(nint element, int id, bool cached, VARIANT* v)
        => ((delegate* unmanaged[Stdcall]<nint, int, VARIANT*, int>)(*(nint**)element)[cached ? 12 : 10])(element, id, v) >= 0;

    static int? Int(nint element, int id)
    {
        VARIANT v = default;
        if (!Get(element, id, true, &v)) return null;
        try { return v.vt == 3 ? v.intVal : null; }
        finally { VariantClear(&v); }
    }

    static bool? Bool(nint element, int id, bool cached)
    {
        VARIANT v = default;
        if (!Get(element, id, cached, &v)) return null;
        try { return v.vt == 11 ? v.boolVal != 0 : null; }
        finally { VariantClear(&v); }
    }

    static string? Text(nint element, int id)
    {
        VARIANT v = default;
        if (!Get(element, id, true, &v)) return null;
        try { return v.vt == 8 && v.pointer != 0 ? Marshal.PtrToStringBSTR(v.pointer) : null; }
        finally { VariantClear(&v); }
    }

    /// <summary>BoundingRectangle: four doubles (left, top, width, height) in physical pixels.</summary>
    static PixelBox? Rect(nint element)
    {
        VARIANT v = default;
        if (!Get(element, BoundingRectangle, true, &v)) return null;
        try
        {
            if (v.vt != 0x2005 /* VT_ARRAY | VT_R8 */ || v.pointer == 0) return null;
            var r = stackalloc double[4];
            for (var i = 0; i < 4; i++)
                if (SafeArrayGetElement(v.pointer, &i, &r[i]) < 0 || !double.IsFinite(r[i])) return null;
            return new PixelBox((int)r[0], (int)r[1], (int)r[2], (int)r[3]);
        }
        finally { VariantClear(&v); }
    }

    public void Dispose() { }

    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public uint cbSize, flags;
        public nint hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public WindowsAssistantPlatform.RECT rcCaret;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetGUIThreadInfo(uint thread, GUITHREADINFO* info);
    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint coInit);
    [LibraryImport("ole32.dll")] private static partial void CoUninitialize();
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* ppv);
    [LibraryImport("oleaut32.dll")] private static partial int VariantClear(VARIANT* v);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayGetElement(nint array, int* index, void* value);
}

static class InTime
{
    /// <summary>The answer, or <paramref name="otherwise"/> when it takes longer than <paramref name="limit"/>.</summary>
    public static async Task<T> OrAsync<T>(Task<T> asked, TimeSpan limit, T otherwise)
    {
        try { return await asked.WaitAsync(limit).ConfigureAwait(false); }
        catch (TimeoutException) { return otherwise; }
    }
}
