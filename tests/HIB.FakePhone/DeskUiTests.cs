using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.Core.Platform;
using HIB.Core.Roam;
using HIB.Core.Space;
using HIB.Desk;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;
using HIB.Views.Desk;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>The real desk in a headless window: painted with this Mac's OpenGL, shown as a picture.</summary>
public sealed class PaintedSurface : Control, IDeskSurface
{
    static MacPainter? _painter;
    static readonly bool Paints = OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("HIB_NO_PAINT") is null;
    DeskFrame? _frame;
    public int Frames { get; private set; }
    public PixelSize Drawn { get; private set; }
    public DeskFrame? Frame => _frame;
    public event Action<string>? Failed;
    public event Action? Drew;
    public bool Moves => true;
    public DeskTrouble Trouble { get; private set; }
    public void Break(string why, DeskTrouble trouble = DeskTrouble.Broken) { Trouble = trouble; Failed?.Invoke(why); }
    public void Ask(LandPicture p) { if (Paints) { (_painter ??= new MacPainter()).Ask(p); InvalidateVisual(); } }
    public void Show(DeskFrame frame) { _frame = frame; Frames++; InvalidateVisual(); if (Frames == 1) Drew?.Invoke(); }

    public override void Render(DrawingContext c)
    {
        // Elsewhere it is a surface like any other, only without a picture.
        if (_frame is null || Bounds.Width < 2 || !Paints) return;
        var k = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var (w, h) = Sharpness.Size((int)(Bounds.Width * k), (int)(Bounds.Height * k), _frame.Still || _frame.Last);
        Drawn = new(w, h);
        using var b = (_painter ??= new MacPainter()).Draw(_frame, w, h);
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        using (var f = bmp.Lock())
        {
            var row = new byte[w * 4];
            for (var y = 0; y < h; y++) { Marshal.Copy(b.GetPixels() + y * w * 4, row, 0, row.Length); Marshal.Copy(row, 0, f.Address + y * f.RowBytes, row.Length); }
        }
        c.DrawImage(bmp, new Rect(0, 0, w, h), new Rect(Bounds.Size));
    }
}

/// <summary>A made-up desk like the real one: a PC with an ultrawide monitor, a MacBook, a phone, an office PC that's away.</summary>
sealed class DeskHarness : IAsyncDisposable
{
    public const string Pc = "PC-INTERN", Mac = "MacBook Pro", Office = "Office PC";
    public required TestHost Host;
    public required MainWindow Window;
    public required AppController Controller;
    public required MainViewModel Main;
    public FeatureHost? Features;
    public FakePhone? Phone;
    public RawMac? Link;
    public DeskView Desk => Window.GetVisualDescendants().OfType<DeskView>().First();

    /// <summary>Nothing pressed here may reach this Mac's own adb, scrcpy, browser or Finder.</summary>
    internal static void NoRealTools()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hib-tests", "no-tools");
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "adb", "scrcpy" })
        {
            var path = Path.Combine(dir, OperatingSystem.IsWindows() ? name + ".exe" : name);
            if (File.Exists(path)) continue;
            File.WriteAllText(path, "#!/bin/sh\necho nothing here\nexit 1\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        HIB.Features.Adb.AdbLocator.Shared.BundledToolsDirectory = dir;
        HIB.Features.Adb.AdbLocator.Shared.Refresh();
        PlatformShell.Instead = p => { lock (Opened) Opened.Add(p); };
    }
    public static readonly List<string> Opened = [];

    static byte[] Jpeg(params string[] colors)
    {
        var p = DeskSceneTests.Wall(colors);
        using var b = new SKBitmap(new SKImageInfo(p.W, p.H, SKColorType.Rgba8888, SKAlphaType.Premul));
        Marshal.Copy(p.Rgba, 0, b.GetPixels(), p.Rgba.Length);
        using var d = b.Encode(SKEncodedImageFormat.Jpeg, 80);
        return d.ToArray();
    }

    /// <param name="moving">The desk has to be the moving one: also where the tests can't draw it.</param>
    public static async Task<DeskHarness> StartAsync(Size? size = null, bool phone = true, bool others = true, bool features = true, double scale = 1, bool flat = false, Action<string>? before = null, bool moving = false, HIB.Core.Files.FilesOptions? shared = null, HIB.Core.Music.MusicOptions? music = null)
    {
        DeskSurfaces.Override = flat ? () => new StillDesk() : moving || OperatingSystem.IsMacOS() ? () => new PaintedSurface() : null;
        DeskSurfaces.TryAgain(); // a window of another test may have looked for real OpenGL here and given up
        NoRealTools();
        var root = Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "data"));
        before?.Invoke(Path.Combine(root, "data"));
        var looks = new Dictionary<string, object>
        {
            [Mac] = new { of = (string?)null, look = new { kind = "laptop", maker = "Apple", model = "Mac16,8", name = "MacBook Pro", monitors = new[] { new { name = "Built-in Display", w = 3024, h = 1964, mmW = 302, mmH = 196, builtIn = true, primary = true } }, wall = Convert.ToBase64String(Jpeg("#3B1D5E", "#C2557A", "#F3B27A")) } },
            [Office] = new { of = (string?)null, look = new { kind = "desktop", maker = "Dell", model = "OptiPlex", name = "OptiPlex", monitors = new[] { new { name = "DELL U2723", w = 3840, h = 2160, mmW = 597, mmH = 336, builtIn = false, primary = true } } } },
        };
        File.WriteAllText(Path.Combine(root, "data", "looks.json"), JsonSerializer.Serialize(looks));
        var own = new FakeLook { Look = new DeviceLook { Kind = "desktop", Maker = "Custom", Model = "PC", Wall = Jpeg("#0B2A6B", "#2E6BE6", "#6FD3FF") } };
        var input = new FakeRoamPlatform();
        var host = new TestHost(name: Pc, root: root, space: new SpaceOptions { Look = () => own }, roam: new RoamOptions { Platform = () => input }, shared: shared, music: music);
        host.Core.SpaceEngine.SetSpaceKey(RoamUiTests.SpaceKey);
        var s = size ?? new Size(1440, 900);
        var window = new MainWindow { Width = s.Width, Height = s.Height };
        if (scale != 1) window.SetRenderScaling(scale);
        host.Core.AttachClipboard(new FakeClipboard());
        var controller = new AppController(host.Core, null) { WindowOverride = window };
        var g9 = FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, 5120, 1440), 1, true, new PixelRect(0, 0, 5120, 1400));
        controller.Screens.Override = () => new[] { g9 };
        controller.Screens.DetailsOverride = () => new[] { new MonitorDetails(@"\\.\DISPLAY1", "Odyssey G95SC", 1196, 336, false) };
        controller.Point.PublishScreens();
        controller.Anywhere.OpenPage = p => { lock (Opened) Opened.Add(p); };
        controller.Anywhere.Read = () => """{"BackendState":"Running","Peer":{"a":{"OS":"macOS","HostName":"MacBook Pro","TailscaleIPs":["100.64.0.2"],"Online":true}}}""";
        FeatureHost? f = null;
        if (features)
        {
            controller.Features = f = new FeatureHost(host.Core, controller);
            f.AdbAutoConnect = false;
        }
        var main = new MainViewModel(controller);
        window.DataContext = main;
        window.Show();
        // What this computer itself is set to, and what is in front on it, isn't the test's (a server may have Windows' animation effects off).
        foreach (var d in window.GetVisualDescendants().OfType<DeskView>()) (d.WantsCalm, d.FullScreen) = (() => false, () => null);
        var h = new DeskHarness { Host = host, Window = window, Controller = controller, Main = main, Features = f };
        if (phone) await h.PhoneAsync(others);
        if (others)
        {
            h.Link = await RawMac.DialAsync(host.Core.Link.Port, RoamUiTests.SpaceKey, Mac);
            await h.Link.SendRawAsync("""{"type":"ctlHello","data":{"v":1,"enabled":true,"platform":"mac","screens":[{"id":"A","x":0,"y":0,"w":1512,"h":982,"name":"Built-in","mmW":302,"mmH":196,"builtIn":true,"pxW":3024,"pxH":1964,"scale":2}],"manualSide":null,"cmdAsCtrl":true}}""");
        }
        await RoamUiTests.PumpUntil(() => main.Desk.Things.Count >= (phone ? 1 : 0) + (others && phone ? 4 : 2) && host.Core.SpaceEngine.OwnLook is not null, 6000);
        await controller.Anywhere.LookAsync(true);
        h.Settle();
        return h;
    }

    bool _others;
    FakeClipboard Clip => (FakeClipboard)Host.Core.ClipboardBridge!;
    /// <summary>What H.I.B put on the clipboard so far.</summary>
    public int Copies => Clip.Sets;
    /// <summary>The phone went away and comes back.</summary>
    public async Task AgainAsync()
    {
        if (Phone is not null) await Phone.DisposeAsync();
        await PhoneAsync(_others);
        await RoamUiTests.PumpUntil(() => Main.IsConnected, 3000);
    }

    async Task PhoneAsync(bool others)
    {
        _others = others;
        Phone = new FakePhone(Host.Core.BuildQr()) { Name = "Galaxy S26 Ultra" };
        await Phone.ConnectAsync();
        await Phone.SendDeviceAsync(Convert.ToBase64String(Jpeg("#1D7F98", "#0A2240")));
        await Phone.WaitForAsync("macInfo");
        await Phone.SendAsync("status", new
        {
            battery = new { level = 76, isCharging = false }, isPaired = true,
            music = new { isPlaying = true, title = "Midnight City", artist = "M83", volume = 60, isMuted = false, albumArt = "", duration = 243000, position = 64000, positionTimestamp = 0, isBuffering = false, likeStatus = "none" },
        });
        await Phone.SendAsync("desktopsList", new
        {
            you = Pc, phone = new { id = "phone", name = "Galaxy S26 Ultra", model = "SM-S948B", battery = 76, charging = false },
            desktops = others ? new object[] { new { id = Mac, name = Mac, platform = "mac", type = "MacBook Pro", connected = true }, new { id = Office, name = Office, platform = "windows", type = "Windows PC", connected = false } } : [],
        });
        string Icon(string color, string letter)
        {
            using var b = new SKBitmap(96, 96);
            using (var c = new SKCanvas(b))
            {
                c.Clear(SKColors.Transparent);
                using var p = new SKPaint { Color = SKColor.Parse(color), IsAntialias = true };
                c.DrawRoundRect(0, 0, 96, 96, 24, 24, p);
                using var t = new SKPaint { Color = SKColors.White, IsAntialias = true };
                using var font = new SKFont(SKTypeface.Default, 48);
                c.DrawText(letter, 48, 65, SKTextAlign.Center, font, t);
            }
            using var d = b.Encode(SKEncodedImageFormat.Png, 90);
            return "data:image/png;base64," + Convert.ToBase64String(d.ToArray());
        }
        await Phone.SendAsync("appIcons", new Dictionary<string, object>
        {
            ["com.whatsapp"] = new { name = "WhatsApp", icon = Icon("#25D366", "W"), listening = true, systemApp = false },
            ["com.google.android.gm"] = new { name = "Gmail", icon = Icon("#EA4335", "M"), listening = true, systemApp = false },
            ["com.spotify.music"] = new { name = "Spotify", icon = Icon("#1DB954", "S"), listening = true, systemApp = false },
            ["com.google.android.apps.maps"] = new { name = "Maps", icon = Icon("#1A73E8", "M"), listening = true, systemApp = false },
            ["com.android.chrome"] = new { name = "Chrome", icon = Icon("#FBBC04", "C"), listening = false, systemApp = false },
        });
        await TellAsync();
    }

    int _told;
    /// <summary>The phone's notifications, once more.</summary>
    public async Task TellAsync()
    {
        _told++;
        await Phone!.SendAsync("notification", new { id = "n1." + _told, title = "Your boarding pass", body = "Gate B12, boarding 18:40", app = "Gmail", package = "com.google.android.gm", priority = "alerting", actions = new[] { new { name = "Archive", type = "button" } } });
        await Phone!.SendAsync("notification", new { id = "n2." + _told, title = "Ali", body = "Are we still on for 7?", app = "WhatsApp", package = "com.whatsapp", priority = "alerting", actions = new[] { new { name = "Reply", type = "reply" } } });
    }

    /// <summary>Lets everything arrive: layout, the camera, the devices.</summary>
    public void Settle(int frames = 220)
    {
        for (var round = 0; round < 3; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            for (var i = 0; i < frames / 3; i++) Desk.Step(1 / 60.0);
        }
        Dispatcher.UIThread.RunJobs();
        Desk.Step(0.0);
        Dispatcher.UIThread.RunJobs();
    }

    public void Go(string place) { Main.Navigate(place); Settle(); }

    public string Texts() => string.Join("\n", Window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? ""));

    public void Shot(string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.DoesNotContain("Not Found", Texts());
        if (Environment.GetEnvironmentVariable("HIB_DESIGN_DIR") is not { } dir) return;
        Directory.CreateDirectory(dir);
        frame!.Save(Path.Combine(dir, name + ".png"));
    }

    public async ValueTask DisposeAsync()
    {
        Controller.Room.Close();
        Controller.Roam.Dispose();
        Features?.Dispose();
        Window.AllowClose = true;
        Window.Close();
        if (Link is not null) await Link.DisposeAsync();
        if (Phone is not null) await Phone.DisposeAsync();
        await Host.DisposeAsync();
        DeskSurfaces.Override = null;
    }
}

public class DeskUiTests
{
    [AvaloniaFact]
    public async Task The_desk_and_every_page_at_1440()
    {
        await using var h = await DeskHarness.StartAsync();
        h.Shot("desk");
        foreach (var (place, name) in new[]
                 {
                     ("device:phone", "phone"), ("device:phone#settings", "phone-settings"), ("device:" + DeskHarness.Mac, "mac"), ("device:" + DeskHarness.Mac + "#settings", "mac-settings"),
                     ("device:self", "pc"), ("device:" + DeskHarness.Office, "office"), ("notifications", "notifications"), ("apps", "apps"), ("files", "files"), ("agent", "assistant"),
                     ("s.general", "general"), ("pair", "pair"),
                 })
        {
            h.Main.Navigate("desk");
            h.Go(place);
            h.Shot(name);
        }
        foreach (var place in Area.All.Select(a => a.Key).Concat(SettingsCatalog.Details.Select(d => d.Key)))
        {
            h.Main.Navigate("desk");
            h.Go(place);
            h.Shot("page-" + place.Replace(".", "-"));
        }
        h.Go("s.general");
        h.Main.SettingsQuery = "clip";
        h.Settle(6);
        Assert.IsType<FoundViewModel>(h.Main.CurrentContent);
        h.Shot("page-found");
        h.Main.OpenFoundCommand.Execute(null);
        h.Settle();
        h.Shot("page-marked");
        h.Go("pair");
        h.Window.GetVisualDescendants().OfType<Expander>().First().IsExpanded = true;
        h.Settle();
        h.Shot("pair-help");
        h.Go("agent");
        h.Shot("assistant-before");
        ((PhoneAgentViewModel)h.Main.CurrentContent!).Agent.Prompt = "Check my messages";
        ((PhoneAgentViewModel)h.Main.CurrentContent!).RunCommand.Execute(null);
        h.Settle();
        h.Shot("assistant-tried");
    }

    [AvaloniaFact]
    public async Task Without_3d_the_same_devices_are_still_pictures()
    {
        await using var h = await DeskHarness.StartAsync(flat: true);
        Assert.IsType<StillDesk>(h.Desk.Surface);
        h.Shot("flat-desk");
        foreach (var at in new[] { "phone", "self", DeskHarness.Mac })
        {
            h.Go("device:" + at);
            Assert.Equal(1, h.Desk.Scene.Seen(at));
            h.Shot("flat-" + at.Split(' ')[0].ToLowerInvariant());
        }
    }

    [AvaloniaTheory]
    [InlineData(820, 540, 1), InlineData(900, 600, 1), InlineData(1100, 720, 1), InlineData(2560, 1080, 1), InlineData(5120, 1440, 1), InlineData(960, 640, 2)]
    public async Task Every_size_of_window(int w, int height, double scale)
    {
        await using var h = await DeskHarness.StartAsync(new Size(w, height), scale: scale);
        Assert.True(w >= h.Window.MinWidth && height >= h.Window.MinHeight);
        if (w == 820) Assert.Equal((820, 540), (h.Window.MinWidth, h.Window.MinHeight)); // the smallest one, as WINDOWS-DESIGN.md says
        // Words and panels grow with a very large window, and only there.
        var z = DeskLayout.Zoom(new Size(w, height));
        Assert.Equal(w == 5120 ? 1.35 : 1.0, z);
        double Real(Control c) => c.TransformToVisual(h.Window)!.Value.M11;
        var name0 = h.Window.GetVisualDescendants().OfType<DeskLabelView>().First();
        Assert.Equal(z, Real(name0), 3);
        Assert.Equal(z, Real(h.Window.Bar), 3);
        h.Go("device:phone");
        Assert.Equal(z, Real(h.Window.Page), 3);
        if (w == 5120)
        {
            var page = h.Window.Page.Bounds.TransformToAABB(((Visual)h.Window.Page.Parent!).TransformToVisual(h.Window)!.Value);
            Assert.InRange(page.Width, 1000, 1200);
            var phone = h.Desk.Scene.Bounds("phone");
            Assert.True(phone.Right < page.X && page.Right < w && page.Bottom < height, $"{phone} {page}");
        }
        foreach (var (place, name) in new[] { ("desk", "desk"), ("device:phone", "phone"), ("device:" + DeskHarness.Mac, "mac"), ("device:self", "pc"), ("s.phone", "settings"), ("notifications", "notifications"), ("files", "files"), ("pair", "pair") })
        {
            h.Main.Navigate("desk");
            h.Go(place);
            h.Shot($"{w}-{name}");
        }
    }
}
