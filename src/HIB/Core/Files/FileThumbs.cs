// H.I.B (docs/SPACE.md §35.5): small pictures of files. Photos are made here; a video's or a document's comes from Windows when it has one.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace HIB.Core.Files;

public static class FileThumbs
{
    public const int MostBytes = 24 * 1024;
    static readonly SemaphoreSlim Two = new(2);

    /// <summary>A JPEG with its longer side <paramref name="side"/>, or null when there is none within two seconds.</summary>
    public static async Task<byte[]?> MakeAsync(string path, string kind, int side, CancellationToken ct)
    {
        await Two.WaitAsync(ct).ConfigureAwait(false);
        var work = Task.Run(() => { try { return Make(path, kind, side); } catch { return null; } finally { Two.Release(); } }, CancellationToken.None);
        return await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(2), ct)).ConfigureAwait(false) == work ? await work.ConfigureAwait(false) : null;
    }

    static byte[]? Make(string path, string kind, int side)
    {
        SKBitmap? b = null;
        if (kind == "photo" && new FileInfo(path).Length < 80_000_000) b = Photo(path, side);
        if (b is null && OperatingSystem.IsWindows()) b = Shell(path, side);
        if (b is null) return null;
        using (b) return Jpeg(b, side);
    }

    /// <summary>Read no larger than needed: a photo of 200 million points isn't unpacked for a stamp. The right way up.</summary>
    static SKBitmap? Photo(string path, int side)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null) return null;
        var whole = codec.Info;
        var size = codec.GetScaledDimensions(Math.Min(1, side / (float)Math.Max(whole.Width, whole.Height)));
        if ((long)size.Width * size.Height > 60_000_000) return null;
        var b = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(b.Info, b.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { b.Dispose(); return null; }
        var turn = codec.EncodedOrigin switch { SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftTop => 90, SKEncodedOrigin.BottomRight => 180, SKEncodedOrigin.LeftBottom or SKEncodedOrigin.RightBottom => 270, _ => 0 };
        if (turn == 0) return b;
        var r = turn == 180 ? new SKBitmap(b.Width, b.Height) : new SKBitmap(b.Height, b.Width);
        using (var c = new SKCanvas(r))
        {
            c.Translate(r.Width / 2f, r.Height / 2f);
            c.RotateDegrees(turn);
            c.DrawBitmap(b, -b.Width / 2f, -b.Height / 2f);
        }
        b.Dispose();
        return r;
    }

    public static byte[] Jpeg(SKBitmap b, int side)
    {
        var k = Math.Min(1f, side / (float)Math.Max(b.Width, b.Height));
        using var small = new SKBitmap(new SKImageInfo(Math.Max(1, (int)MathF.Round(b.Width * k)), Math.Max(1, (int)MathF.Round(b.Height * k)), SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(small))
        {
            c.Clear(new SKColor(0xFF10163A));
            using var i = SKImage.FromBitmap(b);
            c.DrawImage(i, new SKRect(0, 0, small.Width, small.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        for (var quality = 82; ; quality -= 14)
        {
            using var d = small.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (d.Size <= MostBytes || quality < 24) return d.Size <= MostBytes ? d.ToArray() : Jpeg(small, side * 3 / 4);
        }
    }

    // ---------------- Windows' own small pictures ----------------

    /// <summary>Only a real picture of what's in it, never the symbol of its kind.</summary>
    [SupportedOSPlatform("windows")]
    static SKBitmap? Shell(string path, int side)
    {
        SKBitmap? got = null;
        // Its handlers want a thread of the old kind.
        var t = new Thread(() =>
        {
            try
            {
                var id = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"); // IShellItemImageFactory
                SHCreateItemFromParsingName(path, 0, in id, out var factory);
                try
                {
                    if (factory.GetImage(new SIZE { Cx = side, Cy = side }, 0x8 /* SIIGBF_THUMBNAILONLY */, out var bitmap) != 0) return;
                    try { got = FromHandle(bitmap); } finally { DeleteObject(bitmap); }
                }
                finally { Marshal.ReleaseComObject(factory); }
            }
            catch { /* it has none */ }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(1900);
        return got;
    }

    static SKBitmap? FromHandle(nint bitmap)
    {
        if (GetObjectW(bitmap, Marshal.SizeOf<BITMAP>(), out var b) == 0 || b.Width <= 0 || b.Height <= 0) return null;
        var info = new BITMAPINFO { Size = 40, Width = b.Width, Height = -b.Height, Planes = 1, Bits = 32 };
        var to = new SKBitmap(new SKImageInfo(b.Width, b.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var dc = GetDC(0);
        try { return GetDIBits(dc, bitmap, 0, (uint)b.Height, to.GetPixels(), ref info, 0) != 0 ? to : null; }
        finally { ReleaseDC(0, dc); }
    }

    struct SIZE { public int Cx, Cy; }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out nint bitmap); }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public nint Bits; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFO { public uint Size; public int Width, Height; public ushort Planes, Bits; public uint Compression, SizeImage; public int X, Y; public uint Used, Important; public uint Color; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string path, nint context, in Guid id, out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] static extern int GetObjectW(nint h, int size, out BITMAP b);
    [DllImport("gdi32.dll")] static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, nint bits, ref BITMAPINFO info, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint h);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
}
