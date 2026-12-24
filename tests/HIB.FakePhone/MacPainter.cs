using System.Runtime.InteropServices;
using Avalonia.Platform;
using HIB.Desk;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>Draws the desk without a window, with this Mac's own OpenGL, so tests can look at it. Windows draws the same with ANGLE.</summary>
public sealed class MacPainter : IDisposable
{
    const string Cgl = "/System/Library/Frameworks/OpenGL.framework/OpenGL";
    [DllImport(Cgl)] static extern int CGLChoosePixelFormat(int[] attributes, out nint format, out int count);
    [DllImport(Cgl)] static extern int CGLCreateContext(nint format, nint share, out nint context);
    [DllImport(Cgl)] static extern int CGLSetCurrentContext(nint context);
    [DllImport(Cgl)] static extern int CGLDestroyContext(nint context);
    [DllImport(Cgl)] static extern int CGLDestroyPixelFormat(nint format);

    static readonly object Gate = new();
    readonly nint _context;
    readonly Gl _gl;
    readonly DeskRenderer _renderer;
    int _fb, _tex, _w, _h;

    public static Stream Open(string name) => AssetLoader.Open(new Uri("avares://HIB/Assets/bodies/" + name));

    /// <param name="swap">Tests put their own function in the place of one of the driver's.</param>
    public MacPainter(Func<string, nint>? swap = null)
    {
        // Accelerated or not, OpenGL 4.1 core, 24 bits of colour.
        if (CGLChoosePixelFormat([99, 0x4100, 8, 24, 0], out var format, out _) != 0 && CGLChoosePixelFormat([99, 0x3200, 8, 24, 0], out format, out _) != 0) throw new PlatformNotSupportedException("No OpenGL here");
        if (CGLCreateContext(format, 0, out _context) != 0) throw new PlatformNotSupportedException("No OpenGL here");
        CGLDestroyPixelFormat(format);
        lock (Gate)
        {
            CGLSetCurrentContext(_context);
            var lib = NativeLibrary.Load(Cgl);
            _gl = new Gl(n => swap?.Invoke(n) is { } own && own != 0 ? own : NativeLibrary.TryGetExport(lib, n, out var p) ? p : 0);
            _renderer = new DeskRenderer(_gl, Open, "#version 410 core");
            _renderer.Start();
            CGLSetCurrentContext(0);
        }
    }

    public string Card { get { lock (Gate) { CGLSetCurrentContext(_context); var s = _renderer.Card; CGLSetCurrentContext(0); return s; } } }

    /// <summary>A small picture of a landscape, with the next one drawn.</summary>
    public void Ask(LandPicture p) => _renderer.Ask(p);

    public SKBitmap Draw(DeskFrame frame, int w, int h)
    {
        lock (Gate)
        {
            CGLSetCurrentContext(_context);
            if (w != _w || h != _h)
            {
                _gl.DeleteTexture(_tex);
                _gl.DeleteFramebuffer(_fb);
                _tex = _gl.NewTexture();
                _gl.BindTexture(_tex);
                _gl.TexImage(w, h, null);
                _gl.TexParameter(Gl.MinFilter, Gl.Linear);
                _fb = _gl.NewFramebuffer();
                _gl.BindFramebuffer(Gl.Framebuffer, _fb);
                _gl.FramebufferTexture(_tex);
                (_w, _h) = (w, h);
            }
            _renderer.Draw(frame, _fb, w, h, w, h);
            _gl.BindFramebuffer(Gl.Framebuffer, _fb);
            var bytes = _gl.ReadPixels(w, h);
            var error = _gl.Error();
            CGLSetCurrentContext(0);
            if (error != 0) throw new InvalidOperationException($"OpenGL error 0x{error:X}");
            // OpenGL starts at the bottom.
            var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
            var row = w * 4;
            for (var y = 0; y < h; y++) Marshal.Copy(bytes, (h - 1 - y) * row, bmp.GetPixels() + y * row, row);
            return bmp;
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            CGLSetCurrentContext(_context);
            _renderer.Dispose();
            _gl.DeleteTexture(_tex);
            _gl.DeleteFramebuffer(_fb);
            CGLSetCurrentContext(0);
            CGLDestroyContext(_context);
        }
    }

    public static void Save(SKBitmap b, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var data = b.Encode(SKEncodedImageFormat.Png, 90);
        using var f = File.Create(path);
        data.SaveTo(f);
    }
}
