// H.I.B assistant on Windows: what is chosen in Explorer, what was copied, and where the user's folders are (they can be moved, e.g. to
// OneDrive, so Windows is asked). Only looks, except Open.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using HIB.Core.Roam.Windows;

namespace HIB.Core.Assistant.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsFileSource : IAssistantFileSource
{
    public IReadOnlyList<string> Selected() => WindowsDropPlaces.Chosen();

    public IReadOnlyList<string> Copied()
    {
        const uint files = 15; // CF_HDROP
        var list = new List<string>();
        if (!IsClipboardFormatAvailable(files)) return list;
        for (var i = 0; i < 10; i++, Thread.Sleep(30)) // another program may have it open for a moment
        {
            if (!OpenClipboard(0)) continue;
            try
            {
                var drop = GetClipboardData(files);
                if (drop == 0) return list;
                var n = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
                for (uint k = 0; k < Math.Min(n, 50); k++)
                {
                    var name = new StringBuilder((int)DragQueryFileW(drop, k, null, 0) + 1);
                    if (DragQueryFileW(drop, k, name, (uint)name.Capacity) > 0) list.Add(name.ToString());
                }
                return list;
            }
            finally { CloseClipboard(); }
        }
        return list;
    }

    public string? Folder(string kind)
    {
        static string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        return kind switch
        {
            "desktop" => Of(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Of(Environment.SpecialFolder.MyDocuments),
            "downloads" => Known(new("374DE290-123F-4565-9164-39C4925E467B")) ?? Path.Combine(Of(Environment.SpecialFolder.UserProfile), "Downloads"),
            "screenshots" => Known(new("B7BEDE81-DF94-4682-A7D8-57A52620B86F")) ?? Path.Combine(Of(Environment.SpecialFolder.MyPictures), "Screenshots"),
            "pictures" => Of(Environment.SpecialFolder.MyPictures),
            "videos" => Of(Environment.SpecialFolder.MyVideos),
            "music" => Of(Environment.SpecialFolder.MyMusic),
            "onedrive" => Environment.GetEnvironmentVariable("OneDrive"),
            _ => null,
        };
    }

    static string? Known(Guid id)
    {
        nint text = 0;
        try { return SHGetKnownFolderPath(in id, 0x4000 /* KF_FLAG_DONT_VERIFY */, 0, out text) == 0 ? Marshal.PtrToStringUni(text) : null; }
        catch { return null; }
        finally { if (text != 0) Marshal.FreeCoTaskMem(text); }
    }

    public bool Show(string path)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("explorer.exe", Directory.Exists(path) ? $"\"{path}\"" : $"/select,\"{path}\"") { UseShellExecute = false });
            return p is not null;
        }
        catch { return false; }
    }

    public bool Open(string path)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true; // null when a running program took it
        }
        catch { return false; }
    }

    public string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public IReadOnlyList<string> Drives()
    {
        var own = Path.GetPathRoot(Environment.SystemDirectory);
        var list = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
            try { if (d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady && !d.Name.Equals(own, StringComparison.OrdinalIgnoreCase)) list.Add(d.Name); } catch { }
        return list;
    }

    public bool Recycle(string path)
    {
        // Only a disk inside the PC has a Recycle Bin; anywhere else Windows would delete it for good.
        if (Path.GetPathRoot(path) is not { Length: > 0 } root || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
        var op = new FileOperation { What = 3 /* FO_DELETE */, From = path + "\0\0", Flags = 0x0040 | 0x0010 | 0x0004 | 0x0400 | 0x4000 /* undo, no question, silent, no error box, but ask before deleting for good */ };
        return SHFileOperationW(ref op) == 0 && !op.Aborted && !File.Exists(path) && !Directory.Exists(path);
    }

    public byte[]? Wallpaper()
    {
        var name = new StringBuilder(1024);
        // Empty: a plain colour. Else Windows keeps the picture it shows, whatever became of the original.
        if (!SystemParametersInfoW(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)name.Capacity, name, 0) || name.Length == 0) return null;
        foreach (var p in new[] { name.ToString(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper") })
            try { if (new FileInfo(p) is { Exists: true, Length: > 0 and < 80_000_000 } && File.ReadAllBytes(p) is var b && b is [0x89, 0x50, 0x4E, 0x47, ..] or [0xFF, 0xD8, ..]) return b; } catch { }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOperation
    {
        public nint Window;
        public uint What;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint Names;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref FileOperation op);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfoW(uint action, uint size, StringBuilder text, uint flags);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFileW(nint drop, uint index, StringBuilder? name, uint size);
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
