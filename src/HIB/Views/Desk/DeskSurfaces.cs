// H.I.B Desk: what the desk is painted on. OpenGL when the computer has it (Windows: ANGLE), else still pictures of the same devices.
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Platform;
using HIB.Desk;

namespace HIB.Views.Desk;

public interface IDeskSurface
{
    /// <summary>Shows this frame; draws only when it's called.</summary>
    void Show(DeskFrame frame);
    /// <summary>True when it can keep up with motion.</summary>
    bool Moves { get; }
    /// <summary>It can't draw here (the reason, for the log). Another one takes over.</summary>
    event Action<string>? Failed;
    /// <summary>Its first picture is there.</summary>
    event Action? Drew { add { } remove { } }
}

public static class DeskSurfaces
{
    public static readonly Uri Bodies = new("avares://HIB/Assets/bodies/");
    public static System.IO.Stream Open(string name) => AssetLoader.Open(new Uri(Bodies, name));

    /// <summary>Tests draw off the screen and set this.</summary>
    public static Func<Control>? Override { get; set; }
    public static Control Create(bool flat) => flat ? new StillDesk() : Override?.Invoke() ?? new GlDeskSurface();
}

/// <summary>The desk in OpenGL ES 3. Gives everything back to the graphics chip when it leaves the window.</summary>
public sealed class GlDeskSurface : OpenGlControlBase, IDeskSurface
{
    /// <summary>More dots than this aren't drawn, they're stretched: a 5120×1440 window would cost three times as much for nothing you can see.</summary>
    public const double MostPixels = 2_500_000;

    DeskFrame? _frame;
    DeskRenderer? _renderer;
    bool _failed;

    public event Action<string>? Failed;
    public event Action? Drew;
    public bool Moves => true;
    /// <summary>The self-check looks at one small picture instead of the desk.</summary>
    public Action<byte[], int, int>? Probe { get; set; }
    bool _drew;

    public void Show(DeskFrame frame)
    {
        _frame = frame;
        if (!_failed) RequestNextFrameRendering();
    }

    bool _began;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // A computer that draws its windows without the graphics chip never calls back at all.
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (!_began && TopLevel.GetTopLevel(this) is not null) Fail(new NotSupportedException("no OpenGL here")); }, TimeSpan.FromSeconds(2.5));
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        _began = true;
        try
        {
            var v = GlVersion;
            if (v.Major < 3) throw new NotSupportedException($"OpenGL {v.Major}.{v.Minor}");
            _renderer = new DeskRenderer(new Gl(gl.GetProcAddress), DeskSurfaces.Open, v.Type == GlProfileType.OpenGLES ? null : "#version 330 core");
            _renderer.Start();
        }
        catch (Exception e) { Fail(e); }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_renderer is null || _frame is not { } frame || _failed) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = Math.Max(1, (int)(Bounds.Width * scale)), h = Math.Max(1, (int)(Bounds.Height * scale));
        var k = Math.Min(1, Math.Sqrt(MostPixels / ((double)w * h)));
        try
        {
            if (Probe is { } probe)
            {
                _renderer.Draw(frame, fb, w, h, HIB.Services.SelfCheck.PictureW, HIB.Services.SelfCheck.PictureH);
                probe(_renderer.Read(), HIB.Services.SelfCheck.PictureW, HIB.Services.SelfCheck.PictureH);
                return;
            }
            _renderer.Draw(frame, fb, w, h, Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k)));
            if (!_drew) { _drew = true; Drew?.Invoke(); }
        }
        catch (Exception e) { Fail(e); }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        try { _renderer?.Dispose(); } catch { }
        _renderer = null;
    }

    protected override void OnOpenGlLost()
    {
        _renderer = null; // the chip was reset: nothing of it is left to give back
        base.OnOpenGlLost();
    }

    void Fail(Exception e)
    {
        if (_failed) return;
        _failed = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Failed?.Invoke(e.Message));
    }
}
