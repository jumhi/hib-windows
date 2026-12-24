// H.I.B --check: can this H.I.B run on this PC? In a window nobody sees it builds every page and draws one 3D picture, compares that with
// the stored one, says "ok" or the reason, and ends. It uses made-up settings in its own folder, opens no port, talks to nobody and touches
// neither the settings nor a running H.I.B. Setup runs it before it replaces the H.I.B that works.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.Core;
using HIB.Core.Install;
using HIB.Core.Phone;
using HIB.Desk;
using HIB.ViewModels;
using HIB.Views;
using HIB.Views.Desk;
using SkiaSharp;

namespace HIB.Services;

public sealed record CheckResult(int Code, string Text)
{
    /// <summary>
    /// Everything works / it must not be installed / everything but 3D, for sure: the desk shows still pictures here / something couldn't be
    /// tried out. The last is a hint, not a verdict: a window nobody sees isn't always drawn, so the real one tries.
    /// </summary>
    public const int Ok = 0, Bad = 1, Still = 2, Unsure = 3;
}

public sealed class SelfCheck(string? file)
{
    public const string Flag = "--check", PagesDone = "The pages are fine.", ByDriver = "3D ended the check", TooLong = "It took too long";
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(45);
    public const int PictureW = 320, PictureH = 200;

    readonly object _gate = new();
    volatile string _at = "starting";
    volatile string? _wrong;
    volatile bool _pages;
    bool _said;

    /// <summary><c>--check [file]</c>: the answer goes to the file, or beside the log.</summary>
    public static SelfCheck? From(string[] args)
    {
        var at = Array.FindIndex(args, a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? null : new(at + 1 < args.Length && !args[at + 1].StartsWith('-') ? args[at + 1] : null);
    }

    public string FilePath => file ?? Path.Combine(Path.GetDirectoryName(HIB.Features.HibLog.DefaultPath())!, "check.txt");

    /// <summary>Before anything of the app starts: from here on every error is the check's, and it can't hang.</summary>
    public void Begin()
    {
        Write("It ended while starting.");
        Listen();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Leave(_pages ? new(CheckResult.Unsure, "3D stopped with an error") : new(CheckResult.Bad, _wrong ?? _at));
        new Thread(() =>
        {
            Thread.Sleep(Longest);
            Leave(_pages ? new(CheckResult.Unsure, "3D took too long") : _wrong is { } wrong ? new(CheckResult.Bad, wrong) : new(CheckResult.Unsure, $"{TooLong} at: {_at}"));
        }) { IsBackground = true }.Start();
    }

    /// <summary>
    /// The app's errors are the check's from here on: those of a page, of the window, and those that end the app. A task in the background
    /// that failed (no network, a device that isn't there) is nothing against this version.
    /// </summary>
    public void Listen() => Crash.Instead = (where, e) => { if (where != Crash.InTask && !_pages) _wrong ??= $"{_at}: {e.GetType().Name}: {e.Message}"; };

    void Leave(CheckResult r) { Say(r); Environment.Exit(r.Code); }

    /// <summary>The answer, once.</summary>
    public void Say(CheckResult r)
    {
        lock (_gate) { if (_said) return; _said = true; }
        Write(r.Code == CheckResult.Ok ? "ok" : r.Text);
        Console.WriteLine(r.Code == CheckResult.Ok ? "ok" : r.Text);
    }

    void Write(string text)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, text); } catch { }
    }

    /// <summary>What a check that ended with this code, and left this text, means.</summary>
    public static CheckResult Read(int? code, string? text) => (code, text?.Trim()) switch
    {
        (CheckResult.Ok, "ok") => new(CheckResult.Ok, "ok"),
        (CheckResult.Still, { Length: > 0 } why) => new(CheckResult.Still, why),
        (CheckResult.Unsure, { Length: > 0 } why) => new(CheckResult.Unsure, why),
        // It had to be ended while it drew: everything before that was fine.
        (null, PagesDone) => new(CheckResult.Unsure, "3D took too long"),
        // The graphics driver ended it while it drew.
        (_, PagesDone) => new(CheckResult.Still, ByDriver),
        // Slow (a virus scanner reading the new file, a PC that just started) isn't broken.
        (null, _) => new(CheckResult.Unsure, TooLong),
        (_, { Length: > 0 } why) when why != "ok" => new(CheckResult.Bad, why),
        _ => new(CheckResult.Bad, $"It ended with {code}"),
    };

    // ---------------- the check ----------------

    public async Task<CheckResult> RunAsync()
    {
        try
        {
            await PagesAsync();
            if (_wrong is { } wrong) return new(CheckResult.Bad, wrong);
            _pages = true;
            Write(PagesDone);
            _at = "3D";
            return await PictureAsync();
        }
        catch (Exception e) { return new(CheckResult.Bad, $"{_at}: {e.GetType().Name}: {e.Message}"); }
    }

    public static readonly IReadOnlyList<string> Places = ["pair", "desk", "device:self", "device:self#settings", "notifications", "apps", "files", "agent",
        .. Area.All.Select(a => a.Key), .. SettingsCatalog.Details.Select(d => d.Key).Where(k => k != "pair")];

    static void Hide(Window w)
    {
        (w.ShowInTaskbar, w.ShowActivated, w.WindowStartupLocation, w.Position) = (false, false, WindowStartupLocation.Manual, new PixelPoint(-20000, -20000));
        w.Opacity = 0.01;
    }

    /// <summary>Every page, built and laid out, with the still desk behind them.</summary>
    public async Task PagesAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "hib-check-" + Guid.NewGuid().ToString("N")[..8]);
        HibCore? core = null;
        AppController? app = null;
        MainWindow? window = null;
        try
        {
            core = new HibCore(new HibCoreOptions
            {
                DataDir = Path.Combine(root, "data"), EnableDiscovery = false, DownloadsDir = () => Path.Combine(root, "files"),
                Space = new() { ActivitySampler = () => new(false, 0) },
                Roam = new() { Platform = () => new HIB.Core.Roam.NullRoamPlatform(), System = () => new HIB.Core.Roam.NullRoamSystem() },
                Desktop = () => new HIB.Core.Act.NullDesktopControl(),
                Remote = new() { Pipelines = () => new HIB.Core.Remote.NullScreenPipelineFactory(), System = () => new HIB.Core.Remote.NullRemoteSystem(), TailscaleAddrs = () => [] },
                Assistant = new() { Platform = () => new HIB.Core.Assistant.NullAssistantPlatform() },
            });
            core.AttachClipboard(new NoClipboard());
            window = new MainWindow { Width = 1440, Height = 900, AllowClose = true };
            Hide(window);
            app = new AppController(core, null) { WindowOverride = window };
            app.Desk.Flat = true;
            app.Anywhere.Read = () => null; // nobody else is asked anything
            app.Features = new FeatureHost(core, app);
            var main = new MainViewModel(app);
            window.DataContext = main;
            window.Show();
            foreach (var place in Places)
            {
                _at = place;
                main.Navigate(place);
                await Settle();
                if (_wrong is not null) return;
                if (main.Place != place) throw new InvalidOperationException("led to " + main.Place);
                if (place == "desk") continue;
                var page = window.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(c => c.Name == "PageContent")?.Presenter?.Child;
                // Without its view a page shows its own class name.
                if (page is null or TextBlock) throw new InvalidOperationException("the page is empty");
            }
            if (Environment.GetEnvironmentVariable("HIB_CHECK_CLIPBOARD") is { Length: > 0 } there)
            {
                _at = "clipboard";
                await ClipboardAsync(new AvaloniaClipboardBridge(() => window), there, root);
            }
        }
        finally
        {
            try { window?.Close(); } catch { }
            try { app?.Quit(); } catch { }
            try { core?.Dispose(); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    /// <summary>Only on the build machine, which says what it put there: this clears the clipboard. Formatting, secrets and files go in and come out.</summary>
    static async Task ClipboardAsync(IClipboardBridge c, string there, string root)
    {
        static void Must(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
        var (html, secret) = await c.AboutAsync();
        Must(!secret && html?.Contains(there) == true, "formatted text from another program wasn't read: " + (html ?? "none"));
        await c.SetRichAsync("Grüße", "<b>Grüße</b>", false);
        Must(await c.GetTextAsync() == "Grüße" && await c.AboutAsync() is { Html: "<b>Grüße</b>", Secret: false }, "formatted text didn't come back");
        await c.SetRichAsync("quiet", null, true);
        Must(await c.GetTextAsync() == "quiet" && (await c.AboutAsync()).Secret, "a secret isn't marked");
        await c.SetTextAsync("plain");
        Must(await c.AboutAsync() is { Html: null, Secret: false } && await c.GetFilesAsync() is null or { Count: 0 }, "plain text isn't plain");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "a file.txt");
        File.WriteAllText(file, "x");
        Must(await c.SetFilesAsync([file]) && await c.GetFilesAsync() is { Count: 1 } l && string.Equals(l[0], file, StringComparison.OrdinalIgnoreCase), "a file didn't come back");
        await c.ClearAsync();
    }

    static async Task Settle()
    {
        await Task.Delay(20);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    /// <summary>One picture in 3D. Only a computer without a graphics card is sure to be better off without it.</summary>
    static async Task<CheckResult> PictureAsync()
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var surface = new GlDeskSurface { Probe = (rgba, w, h) => done.TrySetResult(Compare(rgba, Stored())) };
        surface.Failed += why => done.TrySetResult(why);
        var window = new Window { Width = PictureW, Height = PictureH, Content = surface };
        Hide(window);
        window.Show();
        surface.Show(Frame());
        try
        {
            return await done.Task.WaitAsync(TimeSpan.FromSeconds(12)) is not { } why ? new(CheckResult.Ok, "ok") : new(surface.Trouble == DeskTrouble.Processor ? CheckResult.Still : CheckResult.Unsure, why);
        }
        catch (TimeoutException) { return new(CheckResult.Unsure, "3D never drew"); }
        finally { window.Close(); }
    }

    /// <summary>The same small desk every time: a wide monitor, a phone and a laptop.</summary>
    public static DeskFrame Frame()
    {
        static DeskPicture Wall(string a, string b) => DeskPicture.Make(256, 144, (c, r) =>
        {
            using var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(r.Width, r.Height), [SKColor.Parse(a), SKColor.Parse(b)], SKShaderTileMode.Clamp) };
            c.DrawRect(r, p);
        });
        var s = new DeskScene { Calm = true };
        s.Room(new Size(PictureW * 3, PictureH * 3), new Rect(40, 90, PictureW * 3 - 80, PictureH * 3 - 180));
        s.Set([
            new("pc", "self", DeskBody.Monitor(new("", 3440, 1440, 800, 335, false, true))) { On = true, Hub = true, Order = 0, Picture = Wall("#0B2A6B", "#6FD3FF") },
            new("phone", "phone", DeskBody.Phone(new() { Kind = "phone" }, "", "")) { On = true, Picture = Wall("#1D7F98", "#0A2240") },
            new("lap", "lap", DeskBody.Computer(new() { Kind = "laptop" }, false)) { On = true, Order = 1, Picture = Wall("#C2557A", "#F3B27A") },
        ]);
        for (var i = 0; i < 200; i++) s.Step(1 / 60.0);
        return s.Frame();
    }

    static byte[] Stored()
    {
        using var s = AssetLoader.Open(new Uri("avares://HIB/Assets/check.png"));
        using var b = SKBitmap.Decode(s);
        using var c = b.Copy(SKColorType.Rgba8888);
        return c.GetPixelSpan().ToArray();
    }

    /// <summary>Graphics cards round differently, so squares of 16×20 are compared, not dots. Null: the same picture.</summary>
    public static string? Compare(byte[] got, byte[] want)
    {
        if (got.Length != want.Length || got.Length != PictureW * PictureH * 4) return "The 3D picture has the wrong size";
        const int bw = 16, bh = 20;
        double all = 0, worst = 0;
        var n = 0;
        for (var y = 0; y < PictureH; y += bh)
            for (var x = 0; x < PictureW; x += bw)
                for (var c = 0; c < 3; c++)
                {
                    long a = 0, b = 0;
                    for (var j = 0; j < bh; j++) for (var i = 0; i < bw; i++) { var at = ((y + j) * PictureW + x + i) * 4 + c; a += got[at]; b += want[at]; }
                    var d = Math.Abs(a - b) / (double)(bw * bh);
                    all += d;
                    worst = Math.Max(worst, d);
                    n++;
                }
        return all / n <= 6 && worst <= 40 ? null : $"The 3D picture came out wrong ({all / n:0} on average, {worst:0} at worst)";
    }

    sealed class NoClipboard : IClipboardBridge
    {
        public Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
        public Task<byte[]?> GetImagePngAsync() => Task.FromResult<byte[]?>(null);
        public Task SetTextAsync(string text) => Task.CompletedTask;
        public Task SetImageAsync(byte[] imageBytes) => Task.CompletedTask;
        public uint? ChangeCount => 0;
    }
}
