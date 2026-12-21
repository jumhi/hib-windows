// H.I.B (docs/SPACE.md §9.5.1): the OS's own icon for a file type, by extension — what a Roam drag's ghost card shows
// ("pdf" → the PDF icon of the app that opens PDFs here). Windows: SHGetFileInfo with SHGFI_USEFILEATTRIBUTES (no file
// needed) for the system image-list index, then the 48-px (extra large) image list's icon, else the 32-px one; the HICON
// becomes a straight-alpha BGRA bitmap. Cached per kind. Elsewhere (and if the shell has nothing): null — the card draws
// its own page with the type's badge (DocGlyph).
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using HIB.Core.Roam;

namespace HIB.Services;

public static class FileIcons
{
    static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tests: what <see cref="ForKind"/> returns instead of asking the OS.</summary>
    public static Func<string, Bitmap?>? Override { get; set; }

    /// <summary>The OS icon for a kind ("pdf", "txt", "folder"), or null.</summary>
    public static Bitmap? ForKind(string? kind)
    {
        kind = (kind ?? "").Trim().TrimStart('.').ToLowerInvariant();
        if (Override is { } o) return o(kind);
        if (!OperatingSystem.IsWindows()) return null;
        return Cache.GetOrAdd(kind, k =>
        {
            try { return WindowsIcon(k); }
            catch { return null; }
        });
    }

    /// <summary>A control for the kind: the OS icon when there is one, else a page with the type's badge (or a folder).</summary>
    public static Control View(string? kind, double size)
    {
        if (ForKind(kind) is { } bmp)
            return new Image { Source = bmp, Width = size, Height = size, Stretch = Stretch.Uniform };
        return DocGlyph(kind, size);
    }

    /// <summary>A drawn page with a coloured badge ("PDF"), or a folder — used where the OS has no icon.</summary>
    public static Control DocGlyph(string? kind, double size)
    {
        kind = (kind ?? "").ToLowerInvariant();
        if (kind == "folder")
        {
            return new HIB.Views.Controls.Icon
            {
                Data = HIB.ViewModels.Icons.Folder,
                Size = size * 0.86,
                Foreground = new SolidColorBrush(Color.Parse("#20D9FF")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        var w = size * 0.78;
        var badge = RoamDropRules.Badge(kind);
        return new Panel
        {
            Width = size,
            Height = size,
            Children =
            {
                new Border
                {
                    Width = w,
                    Height = size,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    CornerRadius = new CornerRadius(size * 0.12, size * 0.28, size * 0.12, size * 0.12),
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(Color.Parse("#FAFBFF"), 0), new GradientStop(Color.Parse("#DCE1F0"), 1) },
                    },
                    BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 1, Blur = 3, Color = Color.FromArgb(0x55, 0, 0, 0) }),
                    Child = new StackPanel
                    {
                        Margin = new Thickness(w * 0.16, size * 0.2, w * 0.16, 0),
                        Spacing = size * 0.07,
                        Children =
                        {
                            Line(w * 0.68), Line(w * 0.68), Line(w * 0.45),
                        },
                    },
                },
                new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, size * 0.12),
                    MinWidth = w * 0.86,
                    CornerRadius = new CornerRadius(size * 0.08),
                    Background = new SolidColorBrush(BadgeColor(kind)),
                    Padding = new Thickness(size * 0.06, size * 0.02),
                    Child = new TextBlock
                    {
                        Text = badge,
                        FontSize = Math.Max(7, size * (badge.Length >= 4 ? 0.2 : 0.24)),
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            },
        };

        static Border Line(double width) => new()
        {
            Width = width,
            Height = 1.6,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Color.Parse("#AAB2CC")),
        };
    }

    static Color BadgeColor(string kind) => kind switch
    {
        "pdf" => Color.Parse("#E5484D"),
        "doc" or "docx" or "rtf" or "odt" or "pages" => Color.Parse("#2F6FED"),
        "xls" or "xlsx" or "csv" or "ods" or "numbers" => Color.Parse("#1F9D55"),
        "ppt" or "pptx" or "key" or "odp" => Color.Parse("#E8702A"),
        "zip" or "rar" or "7z" or "tar" or "gz" => Color.Parse("#C7922B"),
        "txt" or "md" or "log" or "json" or "xml" => Color.Parse("#6B7391"),
        "mp3" or "wav" or "m4a" or "flac" or "aac" => Color.Parse("#D6409F"),
        "mp4" or "mov" or "mkv" or "avi" or "webm" => Color.Parse("#8E4EC6"),
        _ when RoamDropRules.IsImageKind(kind) => Color.Parse("#12A594"),
        _ => Color.Parse("#4C5A86"),
    };

    // ---------------- Windows ----------------

    static Bitmap? WindowsIcon(string kind)
    {
        var folder = kind == "folder";
        var name = folder ? "folder" : "file." + (kind.Length > 0 ? kind : "bin");
        var attrs = folder ? 0x10u /* FILE_ATTRIBUTE_DIRECTORY */ : 0x80u /* FILE_ATTRIBUTE_NORMAL */;
        var info = new SHFILEINFOW();
        nint icon = 0;
        // The 48-px image list first (crisp on high-DPI screens), then the 32-px icon.
        if (SHGetFileInfoW(name, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFOW>(), 0x4000 /* SYSICONINDEX */ | 0x10 /* USEFILEATTRIBUTES */) != 0)
        {
            var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
            if (SHGetImageList(0x2 /* SHIL_EXTRALARGE */, ref iid, out var list) == 0 && list is IImageList il)
            {
                try { il.GetIcon(info.iIcon, 0x1 /* ILD_TRANSPARENT */, out icon); }
                catch { icon = 0; }
            }
        }
        if (icon == 0)
        {
            info = new SHFILEINFOW();
            if (SHGetFileInfoW(name, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFOW>(), 0x100 /* ICON */ | 0x0 /* LARGEICON */ | 0x10) == 0) return null;
            icon = info.hIcon;
        }
        if (icon == 0) return null;
        try { return FromHIcon(icon); }
        finally { DestroyIcon(icon); }
    }

    static unsafe Bitmap? FromHIcon(nint icon)
    {
        if (!GetIconInfo(icon, out var ii)) return null;
        try
        {
            if (ii.hbmColor == 0) return null;
            if (GetObjectW(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0 || w > 512 || h > 512) return null;
            var px = new byte[w * h * 4];
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var dc = GetDC(0);
            try
            {
                fixed (byte* p = px)
                    if (GetDIBits(dc, ii.hbmColor, 0, (uint)h, p, ref bi, 0) == 0) return null;
                var hasAlpha = false;
                for (var i = 3; i < px.Length; i += 4)
                    if (px[i] != 0) { hasAlpha = true; break; }
                if (!hasAlpha && ii.hbmMask != 0)
                {
                    // An old-style icon: the mask says which pixels show.
                    var mask = new byte[w * h * 4];
                    var mbi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                    fixed (byte* m = mask)
                        GetDIBits(dc, ii.hbmMask, 0, (uint)h, m, ref mbi, 0);
                    for (var i = 0; i < px.Length; i += 4) px[i + 3] = mask[i] == 0 ? (byte)255 : (byte)0;
                }
            }
            finally { ReleaseDC(0, dc); }
            var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            using (var fb = wb.Lock())
            {
                for (var y = 0; y < h; y++)
                    Marshal.Copy(px, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
            }
            return wb;
        }
        finally
        {
            if (ii.hbmColor != 0) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != 0) DeleteObject(ii.hbmMask);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFOW
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot, yHotspot;
        public nint hbmMask, hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public nint bmBits;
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
        // One spare RGBQUAD-sized tail (GetDIBits may write a colour table for some formats).
        public uint pad0, pad1, pad2, pad3;
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        // Slots before GetIcon (never called).
        void Add(nint a, nint b, out int c);
        void ReplaceIcon(int a, nint b, out int c);
        void SetOverlayImage(int a, int b);
        void Replace(int a, nint b, nint c);
        void AddMasked(nint a, int b, out int c);
        void Draw(nint a);
        void Remove(int a);
        [PreserveSig] int GetIcon(int i, int flags, out nint icon);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern nint SHGetFileInfoW(string path, uint attrs, ref SHFILEINFOW info, uint size, uint flags);
    [DllImport("shell32.dll")] static extern int SHGetImageList(int list, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] static extern bool GetIconInfo(nint icon, out ICONINFO info);
    [DllImport("gdi32.dll")] static extern int GetObjectW(nint h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] static extern unsafe int GetDIBits(nint dc, nint bmp, uint start, uint lines, byte* bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint h);
    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
}
