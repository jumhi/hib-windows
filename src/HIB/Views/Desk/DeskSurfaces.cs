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

    /// <summary>
    /// Why 3D can't be used until H.I.B starts again, or null. Kept here and not by the desk: it's made anew each time the window opens,
    /// and would wait for 3D and fail every time.
    /// </summary>
    public static string? Why { get; private set; }
    public static event Action? WhyChanged;
    public static void GiveUp(string why) { Why = why; WhyChanged?.Invoke(); }
    /// <summary>The user wants to try again.</summary>
    public static void TryAgain() { Why = null; WhyChanged?.Invoke(); }
    /// <summary>For the log: which card draws, resets, how it went.</summary>
    public static Action<string> Log { get; set; } = line => HIB.Services.AppController.Current?.Core.AddLog("[desk] " + line);

    /// <summary>Tests draw off the screen and set this.</summary>
    public static Func<Control>? Override { get; set; }
    public static Control Create(bool flat) => flat || Why is not null ? new StillDesk() : Override?.Invoke() ?? new GlDeskSurface();
}

/// <summary>The desk in OpenGL ES 3. Gives everything back to the graphics chip when it leaves the window.</summary>
public sealed class GlDeskSurface : OpenGlControlBase, IDeskSurface
{
    /// <summary>One for all desks of this run: a desk made again must not forget the last reset.</summary>
    static readonly Resets Resets = new();
    static string? _named;
    readonly SlowFrames _slow = new();
    readonly Sharpness _sharp = new();
    DeskFrame? _frame;
    DeskRenderer? _renderer;
    bool _failed;

    public event Action<string>? Failed;
    public event Action? Drew;
    public bool Moves => true;
    /// <summary>The self-check looks at one small picture instead of the desk.</summary>
    public Action<byte[], int, int>? Probe { get; set; }
    bool _drew;
    /// <summary>No graphics card draws here, but the processor: trying again won't change that.</summary>
    public bool BySoftware { get; private set; }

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
            var card = _renderer.Card;
            if (_named != card) DeskSurfaces.Log($"drawn by {_named = card} (OpenGL{(v.Type == GlProfileType.OpenGLES ? " ES" : "")} {v.Major}.{v.Minor})");
            if (BySoftware = DeskHealth.IsSoftware(card)) throw new NotSupportedException("no graphics card draws here, but " + DeskHealth.Card(card));
            _renderer.Start();
        }
        catch (Exception e) { Fail(e); }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_renderer is null || _frame is not { } frame || _failed) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = Math.Max(1, (int)(Bounds.Width * scale)), h = Math.Max(1, (int)(Bounds.Height * scale));
        try
        {
            if (Probe is { } probe)
            {
                _renderer.Draw(frame, fb, w, h, HIB.Services.SelfCheck.PictureW, HIB.Services.SelfCheck.PictureH);
                probe(_renderer.Read(), HIB.Services.SelfCheck.PictureW, HIB.Services.SelfCheck.PictureH);
                return;
            }
            var full = _sharp.Full(frame.Still, frame.Last);
            var (dw, dh) = Sharpness.Size(w, h, full);
            var asks = full && !frame.Last && _sharp.Asks;
            var measure = _slow.Measures || asks;
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            _renderer.Draw(frame, fb, w, h, dw, dh);
            if (measure) _renderer.Finish();
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            if (asks) _sharp.Took(ms);
            if (frame.Last) _renderer.Rest();
            if (_slow.Add(measure ? ms : null)) throw new NotSupportedException($"{SlowFrames.InARow} pictures in a row took over {SlowFrames.Limit} ms");
            if (!_drew) { _drew = true; Drew?.Invoke(); }
        }
        // Reset in the middle of a picture: Avalonia notices too, and says so (OnOpenGlLost).
        catch (DeskGlException e) when (e.Lost)
        {
            _renderer = null;
            RequestNextFrameRendering();
            Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (_renderer is null && TopLevel.GetTopLevel(this) is not null) Fail(e); }, TimeSpan.FromSeconds(2.5));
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
        if (Resets.Again(DateTime.UtcNow))
        {
            DeskSurfaces.Log("the graphics card was reset: making the desk again");
            Avalonia.Threading.Dispatcher.UIThread.Post(RequestNextFrameRendering); // Avalonia makes a new context, and OnOpenGlInit follows
        }
        else Fail(new NotSupportedException("the graphics card was reset twice"));
    }

    void Fail(Exception e)
    {
        if (_failed) return;
        _failed = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Failed?.Invoke(e.Message));
    }
}
