using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using HIB.Core;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;

namespace HIB;

public partial class App : Application
{
    /// <summary>The running app (null in tests / designer).</summary>
    public static AppController? Controller { get; private set; }

    /// <summary>The main view model — feature modules register sidebar pages via <c>App.Main.RegisterPage(...)</c>.</summary>
    public static MainViewModel? Main { get; private set; }

    TrayIcon? _tray;
    NativeMenuItem? _ringItem;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>Set by Program for H.I.B-Setup.exe / --install / --uninstall: shows only the Setup window.</summary>
    public static HIB.Core.Install.SetupRequest Setup { get; set; } = HIB.Core.Install.SetupRequest.None;

    /// <summary>Set by Program for --guard-setup: only that window opens.</summary>
    public static string? GuardPipe { get; set; }

    /// <summary>Set by Program for --check: only the check runs.</summary>
    public static SelfCheck? Check { get; set; }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime) Crash.WatchUi();
        if (Check is { } check && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime checking)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                var r = await check.RunAsync();
                check.Say(r);
                checking.Shutdown(r.Code);
            });
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (GuardPipe is { } pipe && OperatingSystem.IsWindows() && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime guarding)
        {
            guarding.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (GuardSetupWindow.For(pipe) is { } guardWindow) (guarding.MainWindow = guardWindow).Show();
            else Avalonia.Threading.Dispatcher.UIThread.Post(() => guarding.Shutdown(1));
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime setupDesktop && Setup.Action != HIB.Core.Install.SetupAction.None)
        {
            setupDesktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var exe = HIB.Core.Platform.PlatformShell.ExecutablePath;
            var vm = new SetupViewModel(Setup.Action, HIB.Core.Install.Installer.ForThisPc(),
                HIB.Core.Install.InstallSource.FromRunningApp(exe), exe);
            var setupWindow = new SetupWindow(vm);
            setupDesktop.MainWindow = setupWindow;
            setupWindow.Show();
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            StartLogFile();
            var core = new HibCore(new HibCoreOptions
            {
                SettingsBefore = OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("HIB_DATA_DIR") is null
                    ? System.IO.Path.Combine(HIB.Core.Install.InstallLayout.BeforeDataDir(HIB.Core.Install.InstallPaths.ForThisUser().InstallDir), "hib-desktop.json") : null,
            });
            // Never let the pairing key reach hib.log (the scrubber also blanks anything key-shaped).
            HIB.Features.LogScrubber.AddSecret(core.Settings.EncryptionKey);
            var controller = new AppController(core, desktop);
            Controller = controller;

            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Fit(controller.Desk);
            window.HideOnClose = () => core.Settings.CloseToTray;
            window.Closed += (_, _) => controller.Quit();

            core.AttachClipboard(new AvaloniaClipboardBridge(() => desktop.MainWindow));
            core.Clipboard!.EntryAdded += ClipboardHistory.Add;
            core.Files.Received += ReceivedFiles.Add;
            core.Landing.Removed += ReceivedFiles.Remove;

            try
            {
                core.Start();
            }
            catch (Exception ex)
            {
                core.AddLog($"Could not start the server on port {core.Link.Port}: {ex.Message}");
                controller.Toasts.Show(new ToastViewModel
                {
                    Caption = "H.I.B",
                    Title = "H.I.B is already running, or another app is in its place",
                    Body = "Another app (or another copy of H.I.B) is using it. Close it and restart H.I.B.",
                    Icon = ImageUtil.AppIcon(),
                    Seconds = 20,
                });
            }

            try { controller.Features = new FeatureHost(core, controller); }
            catch (Exception ex) { core.AddLog("Features failed to start: " + ex.Message); }

            Main = new MainViewModel(controller);
            window.DataContext = Main;

            var args = desktop.Args ?? Array.Empty<string>();
            var minimized = args.Contains("--minimized") || core.Settings.StartMinimized;
            if (!minimized) window.Show();
            if (core.Settings.Lost) new LostSettingsWindow(core).Show();

            SetupTray(controller);
            desktop.Exit += (_, _) =>
            {
                _tray?.Dispose();
                core.Dispose();
                HIB.Features.HibLog.Stop();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>%LOCALAPPDATA%\H.I.B\logs\hib.log (≤ 2 MB, one rotation): ADB, scrcpy and app diagnostics.</summary>
    static void StartLogFile()
    {
        try
        {
            var log = HIB.Features.HibLog.Start();
            var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
            log.Write("app", $"H.I.B {version} started on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} "
                             + $"({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}), .NET {Environment.Version}");
        }
        catch { }
    }

    void SetupTray(AppController controller)
    {
        var menu = new NativeMenu();
        var open = new NativeMenuItem("Open H.I.B");
        open.Click += (_, _) => controller.ShowMainWindow();
        _ringItem = new NativeMenuItem("Ring my phone");
        _ringItem.Click += async (_, _) =>
        {
            if (controller.Features is { } f) f.Ring.Toggle();
            else await controller.Core.Hub.RingAsync(!controller.Core.Hub.IsRinging);
        };
        // SPACE.md §19: the phone's camera for this PC, and a file to any device.
        var picture = new NativeMenuItem(CameraActions.TakeText);
        picture.Click += async (_, _) => await CameraActions.ToggleAsync(controller);
        var sendItems = new System.Collections.Generic.List<NativeMenuItem>();
        var mirror = new NativeMenuItem("Open the phone's screen");
        mirror.Click += async (_, _) =>
        {
            // The launcher connects ADB if needed and shows progress / the real reason it failed.
            if (controller.Features is not { } f) return;
            await f.Launcher.MirrorAsync();
        };
        var camera = new NativeMenuItem("Open H.I.B Camera");
        camera.Click += (_, _) =>
        {
            if (controller.Features is not { } f) return;
            if (!f.Adb.IsConnected && !f.Camera.IsRunning) { controller.ShowMainWindow("webcam"); return; }
            f.Camera.Toggle();
        };
        var callAudio = new NativeMenuItem("Hear call on this PC");
        callAudio.Click += (_, _) =>
        {
            if (controller.Features is not { } f) return;
            if (!f.Adb.IsConnected) { controller.ShowMainWindow("calls"); return; }
            f.Calls.Audio.Toggle();
        };
        var dial = new NativeMenuItem("Calls…");
        dial.Click += (_, _) => controller.ShowMainWindow("calls");
        var agent = new NativeMenuItem("Assistant…");
        agent.Click += (_, _) => controller.ShowMainWindow("agent");
        var pair = new NativeMenuItem("Pair a phone…");
        pair.Click += (_, _) => controller.ShowMainWindow("pair");
        var quit = new NativeMenuItem("Quit H.I.B");
        quit.Click += (_, _) =>
        {
            if (controller.MainWindow is MainWindow mw) mw.AllowClose = true;
            controller.Quit();
        };
        menu.Items.Add(open);
        menu.Items.Add(picture);
        menu.Items.Add(_ringItem);

        void RefreshSend()
        {
            var entries = CameraActions.SendEntries(controller.Core.Space.Devices);
            if (sendItems.Select(i => i.Header).SequenceEqual(entries.Select(e => e.Header))
                && sendItems.Select(i => i.IsEnabled).SequenceEqual(entries.Select(e => e.Device is not null))) return;
            foreach (var old in sendItems) menu.Items.Remove(old);
            sendItems.Clear();
            var at = menu.Items.IndexOf(picture) + 1;
            foreach (var entry in entries)
            {
                var item = new NativeMenuItem(entry.Header) { IsEnabled = entry.Device is not null };
                var id = entry.Device?.Id;
                item.Click += async (_, _) => { if (id is not null) await CameraActions.SendFileAsync(controller, id); };
                sendItems.Add(item);
                menu.Items.Insert(at++, item);
            }
        }
        controller.Core.Space.Changed += () => Ui.Post(RefreshSend);
        RefreshSend();
        if (controller.Features is not null)
        {
            menu.Items.Add(mirror);
            menu.Items.Add(camera);
            menu.Items.Add(callAudio);
            menu.Items.Add(dial);
            menu.Items.Add(agent);
        }
        menu.Items.Add(pair);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);

        // SPACE.md §18.3: "Monitor: show <computer>" for each monitor this PC shares with another computer.
        var monitorItems = new System.Collections.Generic.List<NativeMenuItem>();
        var monitorKeys = new System.Collections.Generic.List<string>();
        void RefreshMonitors()
        {
            var shared = controller.Core.Roam.SharedMonitors.Where(m => m.Next is not null).ToList();
            var headers = shared.Select(m =>
            {
                var next = m.Copy(m.Next!)!;
                var who = next.IsSelf ? "this PC" : next.Name;
                return shared.Count > 1 ? $"{m.Name}: show {who}" : $"Monitor: show {who}";
            }).ToList();
            if (monitorItems.Select(i => i.Header).SequenceEqual(headers) && monitorKeys.SequenceEqual(shared.Select(m => m.Key))) return;
            foreach (var old in monitorItems) menu.Items.Remove(old);
            monitorItems.Clear();
            monitorKeys.Clear();
            var at = menu.Items.IndexOf(_ringItem) + 1;
            for (var i = 0; i < shared.Count; i++)
            {
                var key = shared[i].Key;
                var to = shared[i].Next!;
                var item = new NativeMenuItem(headers[i]);
                item.Click += (_, _) => controller.Core.Roam.SwitchMonitor(key, to);
                monitorItems.Add(item);
                monitorKeys.Add(key);
                menu.Items.Insert(at + i, item);
            }
        }
        controller.Core.Roam.Changed += () => Ui.Post(RefreshMonitors);
        RefreshMonitors();

        _tray = new TrayIcon
        {
            Icon = ImageUtil.WindowIcon(),
            ToolTipText = "H.I.B",
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => controller.ShowMainWindow();

        void Refresh()
        {
            var hub = controller.Core.Hub;
            var link = controller.Core.Link;
            var ringing = controller.Features?.Ring.IsRinging ?? hub.IsRinging;
            picture.Header = CameraActions.TrayText(controller.Core.Camera);
            picture.IsEnabled = controller.Core.Camera.CanTake;
            _ringItem.Header = ringing ? "Stop ringing" : "Ring my phone";
            _ringItem.IsEnabled = controller.Features?.Ring.CanRing ?? link.IsConnected;
            if (controller.Features is { } ff)
            {
                camera.Header = ff.Camera.IsRunning ? "Close H.I.B Camera" : "Open H.I.B Camera";
                callAudio.Header = ff.Calls.Audio.IsActive || ff.Calls.Audio.IsStarting ? "Stop call audio" : "Hear call on this PC";
            }
            _tray.ToolTipText = link.IsConnected && link.Device is { } d ? $"H.I.B — {d.Name}{(d.BatteryLevel >= 0 ? $" · {d.BatteryLevel}%" : "")}" : "H.I.B — waiting for phone";
        }
        controller.Core.Camera.Changed += () => Ui.Post(Refresh);
        controller.Core.Hub.RingStateChanged += _ => Ui.Post(Refresh);
        if (controller.Features is { } fh) fh.Ring.PropertyChanged += (_, _) => Ui.Post(Refresh);
        if (controller.Features is { } fc)
        {
            fc.Camera.PropertyChanged += (_, _) => Ui.Post(Refresh);
            fc.Calls.Audio.PropertyChanged += (_, _) => Ui.Post(Refresh);
        }
        controller.Core.Link.ConnectionChanged += (_, _) => Ui.Post(Refresh);
        controller.Core.Link.DeviceUpdated += (_, _) => Ui.Post(Refresh);
        Refresh();
    }
}
