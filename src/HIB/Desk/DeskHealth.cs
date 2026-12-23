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

/// <summary>
/// What's wrong with 3D. Slow and Silent can be a false alarm (a busy PC, a driver just waking up), so it's tried again later. The others
/// can't: the driver reported an error, or there is no graphics card.
/// </summary>
public enum DeskTrouble { Broken, Processor, Slow, Silent }

/// <summary>3D looks like a bad idea right now, which may be a false alarm.</summary>
public sealed class DeskDoubt(DeskTrouble trouble, string why) : Exception(why)
{
    public DeskTrouble Trouble => trouble;
}

/// <summary>When 3D gets another chance after an alarm that may have been false: ten minutes later, and not after the third.</summary>
public sealed class SecondChances
{
    public static readonly TimeSpan After = TimeSpan.FromMinutes(10);
    public const int Most = 3;
    int _alarms;
    DateTime _last;
    public void Alarm(DateTime now) { _alarms++; _last = now; }
    public bool Now(DateTime now) => _alarms < Most && now - _last >= After;
    public bool Over => _alarms >= Most;
    /// <summary>The user wants to try again: everything counts from the start.</summary>
    public void Forget() => _alarms = 0;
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

/// <summary>
/// How many dots the desk is drawn with. Moving: a few, stretched. Standing still: every dot of the window, in one picture. Its own quiet
/// life in between gets every dot too, if this card does that easily.
/// </summary>
public sealed class Sharpness
{
    /// <summary>While it moves more dots than this aren't drawn: 5120×1440 would cost three times as much for nothing you can see.</summary>
    public const double Moving = 2_500_000;
    /// <summary>And standing still not more than this (two 4K screens).</summary>
    public const double Still = 16_600_000;
    public const double Easy = 12;
    int _tries;
    bool? _easy;

    public static (int W, int H) Size(int w, int h, bool full)
    {
        var k = Math.Min(1, Math.Sqrt((full ? Still : Moving) / ((double)w * h)));
        return (Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k)));
    }

    /// <param name="still">Nothing moves but the desk's own life.</param>
    /// <param name="last">The picture that stays.</param>
    public bool Full(bool still, bool last) => last || still && _easy != false;
    /// <summary>It isn't known yet how long a full picture takes here.</summary>
    public bool Asks => _easy is null;
    /// <summary>A full picture took this long. The first one also makes room for itself, so the second counts.</summary>
    public void Took(double ms) { if (_easy is null && ++_tries > 1) _easy = ms <= Easy; }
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
