using System;
using System.Threading;
using Avalonia;

namespace HIB;

sealed class Program
{
    static Mutex? _singleInstance;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called.
    [STAThread]
    public static int Main(string[] args)
    {
        // H.I.B Guard (SPACE.md §23) is this same exe, run by Windows as the system: nothing of the app may start there.
        if (HIB.Core.Guard.GuardEntry.Run(args) is { } guard) return guard;
        HIB.Services.Crash.Install();
        HIB.Services.Crash.WayBack = HIB.Core.Install.SetupLauncher.WayBack;
        try { return Run(args); }
        catch (Exception e)
        {
            if (App.Check is { } check) { check.Say(new(HIB.Services.CheckResult.Bad, e.GetType().Name + ": " + e.Message)); return HIB.Services.CheckResult.Bad; }
            HIB.Services.Crash.End("while starting or closing", e);
            return 1;
        }
    }

    static int Run(string[] args)
    {
        // "Would this H.I.B work here?" Setup asks before it replaces the one that does. Its own settings, no port, no lock.
        if (HIB.Services.SelfCheck.From(args) is { } check)
        {
            App.Check = check;
            check.Begin();
            return BuildAvaloniaApp().With(new MacOSPlatformOptions { ShowInDock = false }).StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }
        HIB.Services.Crash.WaitFor(args);

        // H.I.B Guard's elevated window (SPACE.md §23.3): only that window; nothing of the app runs with these rights.
        if (args is [HIB.Core.Guard.GuardEntry.SetupFlag, var pipe])
        {
            if (!OperatingSystem.IsWindows()) return 1;
            HIB.Core.Guard.Windows.GuardService.Harden(); // a password is typed there
            App.GuardPipe = pipe;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        // Setup (H.I.B-Setup.exe or --install) and --uninstall: their own small window, no server, no single-instance lock.
        var setup = HIB.Core.Install.SetupRequest.Detect(Environment.ProcessPath, args);
        if (setup.Action != HIB.Core.Install.SetupAction.None)
        {
            if (setup.Quiet) return HIB.Core.Install.SetupLauncher.RunQuiet(setup);
            App.Setup = setup;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        // Explorer "Send to": hand the files to the running H.I.B over its pipe (SPACE.md §5).
        var sendTo = HIB.Services.SendToRequest.Parse(args);
        if (sendTo is not null && HIB.Services.SendToPipe.TryForward(sendTo)) return 0;

        // One copy per user (a second copy could not bind port 6996 anyway). Test instances (HIB_PORT) are exempt.
        if (Environment.GetEnvironmentVariable("HIB_PORT") is null)
        {
            _singleInstance = new Mutex(true, "HIB-Desktop-SingleInstance", out var first);
            if (!first)
            {
                // Still starting up: give its pipe a moment.
                for (var i = 0; sendTo is not null && i < 10; i++)
                {
                    if (HIB.Services.SendToPipe.TryForward(sendTo, 800)) break;
                    Thread.Sleep(400);
                }
                return 0;
            }
        }
        // Not running: start normally and send once the device is linked.
        HIB.Services.SendToRequest.Pending = sendTo;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
