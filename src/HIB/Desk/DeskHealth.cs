// H.I.B Desk: when 3D is a bad idea on this computer. Only the rules; the desk's surface asks them.
using System;
using System.Linq;

namespace HIB.Desk;

/// <summary>The graphics driver reported an error.</summary>
public sealed class DeskGlException(int code) : Exception($"OpenGL error 0x{code:X}")
{
    public int Code => code;
    /// <summary>The graphics card was reset (sleep, a new driver): everything on it is gone.</summary>
    public bool Lost => code == 0x507;
}

public static class DeskHealth
{
    static readonly string[] Software = ["swiftshader", "llvmpipe", "softpipe", "basic render", "warp", "software", "gdi generic", "swrast", "lavapipe"];

    /// <summary>True when no graphics card draws, but the processor: the desk would eat it.</summary>
    public static bool IsSoftware(string renderer) => Software.Any(s => renderer.Contains(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>"ANGLE (NVIDIA, NVIDIA GeForce RTX 4080 Direct3D11 vs_5_0 ps_5_0, D3D11)" → "NVIDIA GeForce RTX 4080 Direct3D11 vs_5_0 ps_5_0".</summary>
    public static string Card(string renderer)
    {
        if (!renderer.StartsWith("ANGLE (") || !renderer.EndsWith(')')) return renderer;
        var parts = renderer[7..^1].Split(", ");
        return parts.Length > 1 ? parts[1] : parts[0];
    }
}

/// <summary>Five pictures in a row that each took over 40 ms: this card can't keep up.</summary>
public sealed class SlowFrames
{
    public const double Limit = 40;
    public const int InARow = 5, WarmUp = 3, Often = 60, Then = 30;
    int _seen, _slow;

    /// <summary>
    /// Waiting for the card costs time itself, so it's only asked to finish for the first pictures, now and then after that, and as
    /// long as the last answer was slow.
    /// </summary>
    public bool Measures => _slow > 0 || _seen < Often || _seen % Then == 0;

    /// <summary>One picture, and how long it took (null: not measured). True: enough.</summary>
    public bool Add(double? ms)
    {
        _seen++;
        // The first ones also load the shaders and every device.
        if (_seen <= WarmUp || ms is not { } t) return false;
        _slow = t > Limit ? _slow + 1 : 0;
        return _slow >= InARow;
    }
}

/// <summary>After a reset the desk is made again, once. A second reset within ten minutes: still pictures.</summary>
public sealed class Resets
{
    public static readonly TimeSpan Soon = TimeSpan.FromMinutes(10);
    DateTime? _last;
    /// <summary>True: try again.</summary>
    public bool Again(DateTime now)
    {
        var again = _last is not { } last || now - last > Soon;
        _last = now;
        return again;
    }
}
