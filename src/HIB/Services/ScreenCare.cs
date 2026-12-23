// H.I.B on an OLED screen: what stands still for hours can stay visible in the panel. So the window dims when nobody is at the PC, and
// the names and the bar move by a pixel or two now and then. Only the rules; MainWindow does it.
using System;
using System.Linq;

namespace HIB.Services;

public static class ScreenCare
{
    /// <summary>OLED monitors whose names don't say so: Samsung's G9 and G8 (S95SC, G95SD …), Alienware, LG, ASUS, MSI and others.</summary>
    static readonly string[] Panels =
        ["g95sc", "g95sd", "g93sc", "g93sd", "g91sd", "g91f", "g85sb", "g85sd", "g80sd", "g60sd", "g61sd", "g81sf", "s95", "aw3423dw", "aw3425dw", "aw2725df", "aw3225qf", "aw2725q", "27gr95", "27gs95", "32gs95",
         "34gs95", "39gs95", "45gr95", "45gs95", "45gx95", "pg27aqd", "pg32ucd", "pg34wcd", "pg39wcd", "pg42uq", "pg48uq", "pg49wcd", "xg27aqd", "xg27acd", "mpg 271qr", "mpg 321ur", "mpg 341cq", "mpg 491cq", "mag 271qp", "mag 341cq", "fo27q", "fo32u", "fo48u"];

    public static bool IsOled(string monitor)
    {
        var n = monitor.ToLowerInvariant();
        return n.Contains("oled") || Panels.Any(n.Contains);
    }

    public static readonly TimeSpan Dims = TimeSpan.FromMinutes(4), Dark = TimeSpan.FromMinutes(15), Moves = TimeSpan.FromMinutes(3);

    /// <summary>How much black lies over the window after this long without mouse or keyboard: a third of the light is left, then almost none.</summary>
    public static double Shade(TimeSpan idle) => idle < Dims ? 0 : idle < Dark ? 0.67 : 0.95;

    static readonly (int X, int Y)[] Round = [(0, 0), (1, 0), (2, 0), (2, 1), (2, 2), (1, 2), (0, 2), (0, 1)];
    /// <summary>Where the names and the bar stand, in pixels from their place: every three minutes one pixel on, around a small square.</summary>
    public static (int X, int Y) Nudge(TimeSpan open) => Round[(int)(Math.Max(0, open.Ticks) / Moves.Ticks % Round.Length)];
}
