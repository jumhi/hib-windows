// H.I.B: when something goes wrong that nobody expected. It's written to hib.log, and the user is told in plain words what to do; the app
// never just disappears. What can't be caught at all (the graphics driver taking the app with it) is what DeskStart is for.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HIB.Core.Platform;
using HIB.Features;

namespace HIB.Services;

/// <summary>When to show a window, when to write, and when to give up. No clock of its own.</summary>
public sealed class CrashRules
{
    public static readonly TimeSpan BetweenWindows = TimeSpan.FromMinutes(10), Burst = TimeSpan.FromSeconds(10), SameAgain = TimeSpan.FromMinutes(1);
    public const int TooMany = 12;

    readonly Queue<DateTime> _recent = new();
    readonly Dictionary<string, (DateTime At, int Kept)> _written = new();
    DateTime? _window;

    /// <summary>One more error the app could go on after. <paramref name="Write"/> is null when the same one was written a moment ago.</summary>
    public (string? Write, bool Window, bool GiveUp) Next(string what, DateTime now)
    {
        _recent.Enqueue(now);
        while (now - _recent.Peek() > Burst) _recent.Dequeue();
        string? write = null;
        if (_written.TryGetValue(what, out var had) && now - had.At < SameAgain) _written[what] = (had.At, had.Kept + 1);
        else
        {
            write = had.Kept > 0 ? $"{what}\n(and {had.Kept} more like it before)" : what;
            if (_written.Count > 200) _written.Clear();
            _written[what] = (now, 0);
        }
        // The same thing over and over (a page that can't be drawn): going on helps nobody.
        if (_recent.Count >= TooMany) return (write ?? what, false, true);
        var window = _window is not { } last || now - last >= BetweenWindows;
        if (window) _window = now;
        return (write, window, false);
    }
}

public static class Crash
{
    static readonly CrashRules Rules = new();
    static readonly object Gate = new();
    static bool _ending;
    public const string InTask = "in a task";

    /// <summary>The self-check hears about every error instead of the user.</summary>
    public static Action<string, Exception>? Instead { get; set; }
    /// <summary>One more thing to try, when there is one: how to start the H.I.B from before the last update.</summary>
    public static Func<string?> WayBack { get; set; } = () => null;

    /// <summary>Errors outside the UI thread: from the first line of Main on.</summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => End("in the background", e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            GoOn(InTask, e.Exception.InnerExceptions.Count == 1 ? e.Exception.InnerException! : e.Exception, false);
        };
    }

    /// <summary>Errors on the UI thread: a press, a timer, a page. The app goes on.</summary>
    public static void WatchUi() => Dispatcher.UIThread.UnhandledException += (_, e) =>
    {
        GoOn("in the window", e.Exception, true);
        e.Handled = true;
    };

    /// <summary>Written down, and shown when <paramref name="tell"/>; many in a row end the app with the plain box.</summary>
    public static void GoOn(string where, Exception e, bool tell)
    {
        if (Instead is { } instead) { instead(where, e); return; }
        (string? Write, bool Window, bool GiveUp) next;
        lock (Gate) next = Rules.Next($"{where}: {e}", DateTime.UtcNow);
        if (next.Write is { } text) Write(text);
        if (!tell) return;
        if (next.GiveUp) End(where, e, written: true);
        else if (next.Window) try { new ProblemWindow().Show(); } catch (Exception x) { Write("the problem window: " + x.Message); }
    }

    /// <summary>The app can't go on.</summary>
    public static void End(string where, Exception e, bool written = false)
    {
        if (Instead is { } instead) { instead(where, e); return; }
        lock (Gate) { if (_ending) return; _ending = true; }
        if (!written) Write($"{where}, and H.I.B had to stop: {e}");
        if (Box("H.I.B had to stop", EndText(HibLog.DefaultPath(), WayBack()))) StartAgain();
        Environment.Exit(1);
    }

    public static string EndText(string log, string? wayBack) =>
        "Something went wrong, and H.I.B wrote down what it was.\n\n" +
        "What you can do:\n" +
        "1. Press Yes to start H.I.B again.\n" +
        "2. If it stops again, restart this PC and open H.I.B once more.\n" +
        (wayBack is null ? "" : $"3. If that doesn't help: {wayBack}.\n") +
        $"\nWhat happened is written in:\n{log}\n\nStart H.I.B again now?";

    /// <summary>Into hib.log, also before the app has started it. Keys never get there (LogScrubber).</summary>
    public static void Write(string text)
    {
        try { (HibLog.Current ?? HibLog.Start()).Write("error", text); } catch { }
    }

    /// <summary>A new H.I.B that waits until this one is gone.</summary>
    public static void StartAgain()
    {
        try { Process.Start(new ProcessStartInfo(PlatformShell.ExecutablePath, "--after " + Environment.ProcessId) { UseShellExecute = false })?.Dispose(); }
        catch (Exception e) { Write("starting again: " + e.Message); }
    }

    /// <summary><c>--after &lt;pid&gt;</c>: waits for the H.I.B that is still closing, ten seconds at most.</summary>
    public static void WaitFor(string[] args)
    {
        var at = Array.IndexOf(args, "--after");
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var pid)) return;
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(10_000); } catch { /* it's gone already */ }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    /// <summary>Windows' own box: it needs nothing of the app, which may be what's broken. True: Yes.</summary>
    static bool Box(string title, string text)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine(title + "\n" + text); return false; }
        const uint yesNo = 4, error = 0x10, front = 0x10000, top = 0x40000;
        try { return MessageBoxW(0, text, title, yesNo | error | front | top) == 6; } catch { return false; }
    }
}

/// <summary>Something went wrong, and the app goes on.</summary>
public sealed class ProblemWindow() : PlainWindow("Something went wrong", "H.I.B goes on, and wrote down what happened. If something doesn't work now, start it again.",
    ("Go on", null),
    ("Start again", Restart),
    ("Show the log", () => PlatformShell.RevealInFolder(HibLog.DefaultPath())));

/// <summary>
/// The settings are there but can't be read, and there's no copy. Starting over means adding the phone again, so H.I.B doesn't do that by
/// itself: until the user decides, nothing is saved and nothing connects. Closing it decides nothing.
/// </summary>
public sealed class LostSettingsWindow(HIB.Core.HibCore core) : PlainWindow("Your settings can't be read",
    "They're still on this PC, and H.I.B hasn't changed them. Another program may have them open, so try again first, or restart this PC.\n\n"
    + "If that doesn't help, start over: H.I.B then makes new settings, and you add your phone once more.",
    ("Try again", Restart),
    ("Start over", () => { core.Settings.ResetKey(); Restart(); }),
    ("Later", null));

/// <summary>Small and plain, made without any of the app's own pages.</summary>
public abstract class PlainWindow : Window
{
    protected static void Restart()
    {
        Crash.StartAgain();
        if (AppController.Current is { } app) app.Quit(); else Environment.Exit(0);
    }

    /// <param name="buttons">What each does; null only closes the window. The first is the one Enter presses.</param>
    protected PlainWindow(string title, string text, params (string Text, Action? Press)[] buttons)
    {
        Title = "H.I.B";
        (Width, SizeToContent, CanResize, Topmost) = (430, SizeToContent.Height, false, true);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush.Parse("#0F1536");
        try { Icon = ImageUtil.WindowIcon(); } catch { }
        Button B(string label, Action? press, bool main)
        {
            var b = new Button { Content = label, Padding = new Thickness(16, 9), CornerRadius = new CornerRadius(10), IsDefault = main, Foreground = Brushes.White, Background = Brush.Parse(main ? "#2F6BE6" : "#232B57") };
            b.Click += (_, _) => { if (press is null) Close(); else press(); };
            return b;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        for (var i = 0; i < buttons.Length; i++) row.Children.Add(B(buttons[i].Text, buttons[i].Press, i == 0));
        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 12,
            Children =
            {
                new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
                new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#C9D0EE") },
                row,
            },
        };
    }
}
