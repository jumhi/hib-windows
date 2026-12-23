// Where a window opens: always inside the part of a monitor that programs may use (without the taskbar), at any scaling, and also when the
// monitor it was last on is gone or smaller now. All in the pixels of the desktop; only a window's size is in the app's own measure.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace HIB.Services;

/// <summary>Where a window was: the corner of its content in pixels, its size in the app's measure, and whether it filled the screen.</summary>
public sealed record WindowSpot(int X, int Y, double W, double H, bool Max = false);

/// <summary>A monitor as far as a window cares.</summary>
public readonly record struct FitScreen(PixelRect Work, double Scale, bool Primary)
{
    /// <summary>The room there in the app's own measure.</summary>
    public Size Room => new(Work.Width / Scale, Work.Height / Scale);
}

public static class WindowFit
{
    /// <summary>Kept free around a window that has to be made smaller, so it still looks like a window.</summary>
    const double Air = 8;

    /// <summary>
    /// The place and size for a window that wants to be <paramref name="wanted"/> large, or was at <paramref name="was"/>. In the middle of the
    /// monitor it opens on, unless it was somewhere that still exists.
    /// </summary>
    public static (PixelPoint At, Size Size, FitScreen On)? Place(IReadOnlyList<FitScreen> screens, Size wanted, Size least, WindowSpot? was = null)
    {
        screens = screens.Where(s => s.Work is { Width: > 100, Height: > 100 } && s.Scale > 0).ToList();
        if (screens.Count == 0) return null;
        // A broken file must not make a window nobody can find.
        if (was is not null && !(was.W is >= 100 and < 30000 && was.H is >= 100 and < 30000)) was = null;
        FitScreen? on = null;
        if (was is not null)
        {
            static double Shared(PixelRect a, PixelRect b) => a.Intersect(b) is { Width: > 0, Height: > 0 } i ? (double)i.Width * i.Height : 0;
            var best = screens.Select(s => (Screen: s, Area: Shared(s.Work, new PixelRect(new PixelPoint(was.X, was.Y), PixelSize.FromSize(new Size(was.W, was.H), s.Scale))))).MaxBy(x => x.Area);
            if (best.Area > 0) on = best.Screen;
        }
        var stays = on is not null;
        var screen = on ?? (screens.Any(s => s.Primary) ? screens.First(s => s.Primary) : screens[0]);
        if (was is not null) wanted = new(was.W, was.H);
        double Side(double want, double min, double room) => want <= room ? want : Math.Min(room, Math.Max(min, room - 2 * Air));
        var size = new Size(Side(wanted.Width, least.Width, screen.Room.Width), Side(wanted.Height, least.Height, screen.Room.Height));
        var px = Pixels(size, screen);
        var w = screen.Work;
        var at = stays
            ? new PixelPoint(Math.Clamp(was!.X, w.X, w.Right - px.Width), Math.Clamp(was.Y, w.Y, w.Bottom - px.Height))
            : new PixelPoint(w.X + (w.Width - px.Width) / 2, w.Y + (w.Height - px.Height) / 2);
        return (at, size, screen);
    }

    static PixelSize Pixels(Size s, FitScreen on) => new(Math.Min(on.Work.Width, (int)Math.Ceiling(s.Width * on.Scale)), Math.Min(on.Work.Height, (int)Math.Ceiling(s.Height * on.Scale)));

    static IReadOnlyList<FitScreen> Read(Window w)
    {
        try
        {
            var all = AppController.Current?.Screens is { Override: { } o } ? o() : w.Screens.All;
            return all.Select(s => new FitScreen(s.WorkingArea, s.Scaling > 0 ? s.Scaling : 1, s.IsPrimary)).ToList();
        }
        catch { return []; }
    }

    /// <summary>
    /// Opens the window inside a monitor and keeps it there: before it is seen, once its real edges are known, and when the monitors change.
    /// Windows that size themselves (<see cref="SizeToContent"/>) are only moved.
    /// </summary>
    /// <param name="spot">Where it was the last time.</param>
    public static void Keep(Window w, Func<WindowSpot?>? spot = null)
    {
        Size wanted = new(w.Width, w.Height), least = new(w.MinWidth, w.MinHeight);
        var itself = w.SizeToContent != SizeToContent.Manual;
        var opened = false;
        void Fit(WindowSpot? was)
        {
            if (w.WindowState is not WindowState.Normal || Place(Read(w), itself ? w.ClientSize : wanted, least, was) is not var (at, size, on)) return;
            if (!itself)
            {
                // Smaller than its least size only where the monitor itself is.
                (w.MinWidth, w.MinHeight) = (Math.Min(least.Width, on.Room.Width), Math.Min(least.Height, on.Room.Height));
                (w.Width, w.Height) = (size.Width, size.Height);
            }
            var off = at - Corner(w);
            if (off != default) w.Position += off;
        }
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        var first = spot?.Invoke();
        if (!itself) Fit(first);
        w.Opened += (_, _) =>
        {
            // Its frame is only known now, and on another monitor another scaling.
            Fit(opened ? Where(w) : first);
            if (opened) return;
            opened = true;
            if (first is { Max: true } && w.CanMaximize) w.WindowState = WindowState.Maximized;
            w.Screens.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (w.IsVisible) Fit(Where(w)); });
        };
    }

    /// <summary>Where the window's content begins on the desktop: its frame reaches past what is seen of it.</summary>
    static PixelPoint Corner(Window w) { try { return w.PointToScreen(default); } catch { return w.Position; } }

    /// <summary>Where the window is now.</summary>
    public static WindowSpot Where(Window w) => new(Corner(w).X, Corner(w).Y, w.ClientSize.Width, w.ClientSize.Height);
}
