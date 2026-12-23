// H.I.B on Windows (docs/SPACE.md §9.5.1): what is under a Roam drop point, and placing a saved file on the desktop.
//  - At: WindowFromPoint → its top-level window's class. Progman / WorkerW (the desktop, its SysListView32 inside) = the
//    desktop; CabinetWClass (an Explorer window) = the folder it shows (Shell.Application's windows, matched by HWND);
//    anything else (or one of H.I.B's own windows) = "Other".
//  - Position: the desktop's folder view (IShellWindows.FindWindowSW(SWC_DESKTOP) → IShellBrowser → IFolderView, as in
//    Raymond Chen's "Manipulating the positions of desktop icons") takes SelectAndPositionItems at the drop point. Best
//    effort: "Auto arrange icons" or a view that hasn't picked the new file up yet keeps the shell's own place.
// The shell is COM: every call runs on its own short-lived STA thread with a time limit.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace HIB.Core.Roam.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsDropPlaces : IDropPlaces
{
    public WindowsDropPlaces()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    }

    public string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public DropSpot At(double px, double py)
    {
        var hwnd = WindowFromPoint(new POINT { X = (int)Math.Round(px), Y = (int)Math.Round(py) });
        if (hwnd == 0) return DropSpot.Other;
        var root = GetAncestor(hwnd, 2 /* GA_ROOT */);
        if (root == 0) root = hwnd;
        GetWindowThreadProcessId(root, out var pid);
        if (pid == (uint)Environment.ProcessId) return DropSpot.Other; // one of H.I.B's own windows (a card, a toast)
        var cls = ClassName(root);
        if (cls is "Progman" or "WorkerW") return new DropSpot(DropSpotKind.Desktop);
        if (cls is "CabinetWClass" or "ExploreWClass")
        {
            var folder = Sta(() => ExplorerFolder(root), TimeSpan.FromSeconds(1.5));
            return folder is { Length: > 0 } ? new DropSpot(DropSpotKind.Folder, folder) : DropSpot.Other;
        }
        return DropSpot.Other;
    }

    public void Position(string path, double px, double py)
    {
        try { SHChangeNotify(0x00000002 /* SHCNE_CREATE */, 0x0005 /* SHCNF_PATHW */, path, 0); } catch { }
        // The desktop's view picks a new file up a moment after it appears: try a few times.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            Thread.Sleep(attempt == 0 ? 250 : 400);
            if (Sta(() => PlaceOnDesktop(path, px, py), TimeSpan.FromSeconds(2))) return;
        }
    }

    // ---------------- Explorer windows ----------------

    static string? ExplorerFolder(nint root)
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type is null) return null;
        dynamic? shell = Activator.CreateInstance(type);
        if (shell is null) return null;
        try
        {
            dynamic windows = shell.Windows();
            int count = windows.Count;
            for (var i = 0; i < count; i++)
            {
                dynamic? w = windows.Item(i);
                if (w is null) continue;
                try
                {
                    long h = Convert.ToInt64(w.HWND);
                    if (h != root) continue;
                    string? p = w.Document?.Folder?.Self?.Path;
                    return p is { Length: > 0 } && Directory.Exists(p) ? p : null;
                }
                catch { }
            }
        }
        finally
        {
            try { Marshal.FinalReleaseComObject(shell); } catch { }
        }
        return null;
    }

    /// <summary>
    /// The files chosen in Explorer (SPACE.md §20.4): in its topmost window, in the tab that shows, else on the desktop. When the desktop
    /// itself is in front, that first. H.I.B's own window may be on top: the user is talking to the assistant there.
    /// </summary>
    public static IReadOnlyList<string> Chosen() => Sta(() =>
    {
        var desktopFirst = ClassName(GetForegroundWindow()) is "Progman" or "WorkerW";
        if (desktopFirst && ChosenOnDesktop() is { Count: > 0 } there) return there;
        nint w = 0;
        while ((w = FindWindowExW(0, w, "CabinetWClass", null)) != 0) // top to bottom
        {
            if (!IsWindowVisible(w) || IsIconic(w)) continue;
            if (ChosenIn(w) is { Count: > 0 } files) return files;
            break;
        }
        return desktopFirst ? [] : ChosenOnDesktop();
    }, TimeSpan.FromSeconds(4)) ?? [];

    static List<string> ChosenIn(nint window)
    {
        var tab = FindWindowExW(window, 0, "ShellTabWindowClass", null); // Windows 11: the tab that shows is the first; 0 without tabs
        if (Type.GetTypeFromProgID("Shell.Application") is not { } type || Activator.CreateInstance(type) is not { } shell) return [];
        try
        {
            dynamic windows = ((dynamic)shell).Windows();
            int count = windows.Count;
            for (var i = 0; i < count; i++)
            {
                try
                {
                    dynamic? w = windows.Item(i);
                    if (w is null || Convert.ToInt64(w.HWND) != window) continue;
                    if (tab != 0 && TabOf((object)w) is { } its && its != tab) continue;
                    return Names(w.Document.SelectedItems());
                }
                catch { }
            }
        }
        finally { try { Marshal.FinalReleaseComObject(shell); } catch { } }
        return [];
    }

    static nint? TabOf(object window)
    {
        var sid = SID_STopLevelBrowser;
        var iid = IID_IShellBrowser;
        if (window is not IServiceProvider sp || sp.QueryService(ref sid, ref iid, out var found) != 0 || found is not IShellBrowser browser) return null;
        browser.GetWindow(out var tab);
        return tab;
    }

    static List<string> ChosenOnDesktop()
    {
        if (Type.GetTypeFromCLSID(CLSID_ShellWindows) is not { } type || Activator.CreateInstance(type) is not IShellWindows windows) return [];
        object loc = 0, empty = null!;
        dynamic? desktop = windows.FindWindowSW(ref loc, ref empty, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */);
        return desktop is null ? [] : Names(desktop.Document.SelectedItems());
    }

    static List<string> Names(dynamic items)
    {
        var list = new List<string>();
        int n = Math.Min((int)items.Count, 50);
        for (var i = 0; i < n; i++) if ((string?)items.Item(i).Path is { Length: > 0 } path) list.Add(path);
        return list;
    }

    // ---------------- the desktop's folder view ----------------

    static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");

    static bool PlaceOnDesktop(string path, double px, double py)
    {
        var view = DesktopFolderView(out var listView);
        if (view is null) return false;
        nint pidl = 0;
        try
        {
            var iid = IID_IShellFolder;
            view.GetFolder(ref iid, out var folderObj);
            if (folderObj is not IShellFolder folder) return false;
            uint attrs = 0;
            if (folder.ParseDisplayName(0, 0, Path.GetFileName(path), out _, out pidl, ref attrs) != 0 || pidl == 0) return false;
            // The point is the item's top-left in the view: centre the icon on the drop point.
            var pt = new POINT { X = (int)Math.Round(px), Y = (int)Math.Round(py) };
            if (listView != 0) ScreenToClient(listView, ref pt);
            try
            {
                view.GetSpacing(out var spacing);
                pt.X -= spacing.X / 2;
                pt.Y -= spacing.Y / 3;
            }
            catch { }
            var pidls = new[] { pidl };
            var pts = new[] { pt };
            return view.SelectAndPositionItems(1, pidls, pts, 0x80 /* SVSI_POSITIONITEM */) == 0;
        }
        catch { return false; }
        finally
        {
            if (pidl != 0) Marshal.FreeCoTaskMem(pidl);
            try { Marshal.FinalReleaseComObject(view); } catch { }
        }
    }

    static IFolderView? DesktopFolderView(out nint listView)
    {
        listView = 0;
        var type = Type.GetTypeFromCLSID(CLSID_ShellWindows);
        if (type is null || Activator.CreateInstance(type) is not IShellWindows windows) return null;
        object loc = 0; // CSIDL_DESKTOP
        object empty = null!; // VT_EMPTY
        var disp = windows.FindWindowSW(ref loc, ref empty, 8 /* SWC_DESKTOP */, out var hwnd, 1 /* SWFO_NEEDDISPATCH */);
        if (disp is not IServiceProvider sp) return null;
        var sid = SID_STopLevelBrowser;
        var iid = IID_IShellBrowser;
        if (sp.QueryService(ref sid, ref iid, out var browserObj) != 0 || browserObj is not IShellBrowser browser) return null;
        if (browser.QueryActiveShellView(out var viewObj) != 0 || viewObj is not IFolderView view) return null;
        listView = FindDesktopListView(hwnd);
        return view;
    }

    static nint FindDesktopListView(int hwnd)
    {
        nint Find(nint top)
        {
            var defView = FindWindowExW(top, 0, "SHELLDLL_DefView", null);
            return defView == 0 ? 0 : FindWindowExW(defView, 0, "SysListView32", null);
        }
        var lv = Find(hwnd);
        if (lv != 0) return lv;
        lv = Find(FindWindowW("Progman", null));
        if (lv != 0) return lv;
        nint w = 0;
        while ((w = FindWindowExW(0, w, "WorkerW", null)) != 0)
            if ((lv = Find(w)) != 0) return lv;
        return 0;
    }

    // ---------------- helpers ----------------

    static T? Sta<T>(Func<T> work, TimeSpan limit)
    {
        T? result = default;
        var t = new Thread(() =>
        {
            try { result = work(); }
            catch { }
        }) { IsBackground = true, Name = "HIB drop place" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t.Join(limit) ? result : default;
    }

    static string ClassName(nint hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassNameW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")] static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, uint flags, string item1, nint item2);

    // Dual: called through the vtable (after IDispatch's four), in the IDL's order.
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass);
        int RegisterPending(int threadId, [MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object locRoot, int swClass);
        void Revoke(int cookie);
        void OnNavigate(int cookie, [MarshalAs(UnmanagedType.Struct)] ref object loc);
        void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object locRoot, int swClass,
            out int hwnd, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        // IOleWindow
        void GetWindow(out nint hwnd);
        void ContextSensitiveHelp(bool enter);
        // IShellBrowser (only QueryActiveShellView is called; the rest hold their vtable slots)
        void InsertMenusSB(nint a, nint b);
        void SetMenuSB(nint a, nint b, nint c);
        void RemoveMenusSB(nint a);
        void SetStatusTextSB(nint a);
        void EnableModelessSB(bool a);
        void TranslateAcceleratorSB(nint a, ushort b);
        void BrowseObject(nint a, uint b);
        void GetViewStateStream(uint a, out nint b);
        void GetControlWindow(uint a, out nint b);
        void SendControlMsg(uint a, uint b, nint c, nint d, out nint e);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        void GetCurrentViewMode(out uint mode);
        void SetCurrentViewMode(uint mode);
        void GetFolder(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        void Item(int index, out nint pidl);
        void ItemCount(uint flags, out int count);
        void Items(uint flags, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        void GetSelectionMarkedItem(out int item);
        void GetFocusedItem(out int item);
        void GetItemPosition(nint pidl, out POINT pt);
        void GetSpacing(out POINT pt);
        void GetDefaultSpacing(out POINT pt);
        [PreserveSig] int GetAutoArrange();
        void SelectItem(int item, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint cidl, [MarshalAs(UnmanagedType.LPArray)] nint[] apidl,
            [MarshalAs(UnmanagedType.LPArray)] POINT[] apt, uint flags);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(nint hwnd, nint pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out nint pidl, ref uint attributes);
    }
}
