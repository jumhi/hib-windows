using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using HIB.Core.Platform;
using HIB.Core.Roam;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.FakePhone;

/// <summary>
/// One monitor, two computers (docs/SPACE.md §18) in the app: "PC-INTERN" whose only screen is a Dell on VGA, and a MacBook Pro on the
/// peer link with its panel and the same Dell. The Devices row shows which computer the monitor shows and switches it; the Room draws
/// the monitor once with its "Shows: …" chip, and ⇄ switches it. Set HIB_DESIGN_DIR to save docs/design/windows-room-shared*.png.
/// </summary>
public class MonitorUiTests
{
    static readonly string? ShotDir = Environment.GetEnvironmentVariable("HIB_DESIGN_DIR");
    const string PcName = RoomUiTests.PcName;
    const string MacName = RoomUiTests.MacName;
    const string Key = "DEL-A0B1-0000C0DE";

    const string MacHello = """{"type":"ctlHello","data":{"v":1,"enabled":true,"platform":"mac","screens":[{"id":"37D8832A","x":0,"y":0,"w":1512,"h":982,"name":"Built-in Retina Display","mmW":302,"mmH":196,"builtIn":true,"pxW":3024,"pxH":1964,"scale":2},{"id":"5A1F-DELL","x":1512,"y":0,"w":1920,"h":1080,"name":"DELL P2419H","mmW":527,"mmH":296,"builtIn":false,"pxW":1920,"pxH":1080,"scale":1,"monitor":"DEL-A0B1-0000C0DE","input":17,"shown":null}],"manualSide":null,"cmdAsCtrl":true}}""";
    /// <summary>The Mac's own auto layout (rev 0), not glued yet: H.I.B on the PC glues it (the PC has the higher id).</summary>
    const string MacRoom = """{"type":"roomLayout","data":{"v":1,"rev":0,"by":"Haitham’s MacBook Pro","groups":[{"computer":"Haitham’s MacBook Pro","x":0,"y":-296},{"computer":"PC-INTERN","x":829,"y":-296}]}}""";

    sealed class Desk : IAsyncDisposable
    {
        public required TestHost Host;
        public required MainWindow Window;
        public required AppController Controller;
        public required MainViewModel Main;
        public required RawMac Mac;
        public required FakeMonitorWire Wire;
        public required FakePhone Phone;

        public async ValueTask DisposeAsync()
        {
            Controller.Room.Close();
            Controller.Roam.Dispose();
            Window.AllowClose = true;
            Window.Close();
            await Mac.DisposeAsync();
            await Phone.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    static async Task<Desk> StartAsync()
    {
        var input = new FakeRoamPlatform();
        var wire = new FakeMonitorWire(MonitorInputs.Vga1);
        var ddc = new FakeMonitorControl(wire, "pc", Key);
        var host = new TestHost(name: PcName, roam: new RoamOptions { Platform = () => input, Monitors = () => ddc });
        host.Core.SpaceEngine.SetSpaceKey(RoamUiTests.SpaceKey);
        var window = new MainWindow { Width = 1100, Height = 760 };
        var controller = new AppController(host.Core, null) { WindowOverride = window };
        var dell = FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), 1, true, new PixelRect(0, 0, 1920, 1040));
        controller.Screens.Override = () => new[] { dell };
        controller.Screens.DetailsOverride = () => new[]
        {
            new MonitorDetails(@"\\.\DISPLAY1", "DELL P2419H", 527, 296, false) { Monitor = Key, InputGuess = MonitorInputs.Vga1 },
        };
        controller.Point.PublishScreens();
        var main = new MainViewModel(controller);
        window.DataContext = main;
        window.Show();
        var phone = new FakePhone(host.Core.BuildQr()) { Name = "Galaxy S26 Ultra" };
        await phone.ConnectAsync();
        await phone.SendDeviceAsync();
        await phone.WaitForAsync("macInfo");
        await phone.SendAsync("desktopsList", new
        {
            you = PcName,
            phone = new { id = "phone", name = "Galaxy S26 Ultra", model = "SM-S948B", battery = 82, charging = false },
            desktops = new object[] { new { id = MacName, name = MacName, platform = "mac", type = "MacBook Pro", connected = true } },
        });
        var mac = await RawMac.DialAsync(host.Core.Link.Port, RoamUiTests.SpaceKey, MacName);
        await mac.SendRawAsync(MacHello);
        await mac.SendRawAsync(MacRoom);
        await RoamUiTests.PumpUntil(() => host.Core.Roam.InRoom(MacName) && main.IsPaired && host.Core.Roam.SharedMonitors.FirstOrDefault()?.Shows == PcName, 6000);
        return new Desk { Host = host, Window = window, Controller = controller, Main = main, Mac = mac, Wire = wire, Phone = phone };
    }

    static void Save(Avalonia.Controls.TopLevel w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotDir is null) return;
        Directory.CreateDirectory(ShotDir);
        frame!.Save(Path.Combine(ShotDir, name + ".png"));
    }

    [AvaloniaFact]
    public async Task The_devices_row_and_the_room_show_the_shared_monitor_and_switch_it()
    {
        await using var d = await StartAsync();
        var shared = Assert.Single(d.Host.Core.Roam.SharedMonitors);
        Assert.Equal(PcName, shared.Shows);
        // screensInfo / ctlHello: this PC says it's on VGA 1 and shown.
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Of("ctlHello").Any(h => h.GetProperty("screens")[0].TryGetProperty("shown", out var s)
            && s.ValueKind == System.Text.Json.JsonValueKind.True && h.GetProperty("screens")[0].GetProperty("input").GetInt32() == 1)));

        // Devices: "DELL P2419H · shared with Haitham’s MacBook Pro", Show this PC | Show Haitham’s MacBook Pro.
        d.Main.Navigate("device:" + MacName);
        var card = d.Main.Devices.Devices.First(c => c.Id == MacName);
        await RoamUiTests.PumpUntil(() => card.HasSharedMonitor);
        Assert.Equal($"DELL P2419H · shared with {MacName}", card.MonitorTitle);
        Assert.Equal("Showing this PC · VGA 1", card.MonitorStatus);
        Assert.True(card.MonitorShowsHere);
        Assert.False(card.MonitorShowsThere);
        Assert.False(card.HasMonitorHint);
        string Text() => string.Join("\n", d.Window.GetVisualDescendantsText());
        await RoamUiTests.PumpUntil(() => Text().Contains($"Show {MacName}"), 2000);
        var text = Text();
        Assert.Contains("DELL P2419H", text);
        Assert.Contains("Shows this PC", text); // one button: the computer it doesn't show
        Assert.Contains($"Show {MacName}", text);
        Save(d.Window, "windows-devices-shared-monitor");

        // The Room: the Dell is drawn once (this PC's copy, it shows this PC), glued where the Mac has it, with its chip.
        d.Main.Devices.ArrangeCommand.Execute(null);
        await RoamUiTests.PumpUntil(() => d.Controller.Room.Window is { IsVisible: true });
        var w = d.Controller.Room.Window!;
        w.SetRenderScaling(2);
        await RoamUiTests.PumpUntil(() => w.DeskCanvas.ScreenRects.Count >= 2 && w.DeskCanvas.Chips.Count > 0, 1500);
        var canvas = w.DeskCanvas;
        Assert.Equal(2, canvas.ScreenRects.Count);
        Assert.Contains(canvas.ScreenRects, r => r.Computer == PcName);
        Assert.Single(canvas.ScreenRects, r => r.Computer == MacName); // the MacBook only: the Mac's copy isn't drawn
        Assert.Equal(new RoomGroup(PcName, 302, -296), d.Host.Core.Roam.Room.Groups.First(g => g.Computer == PcName)); // glued
        var editor = d.Controller.Room.Editor!;
        Assert.Single(editor.LiveWorld.Segments()); // the MacBook's right edge onto the Dell
        Assert.DoesNotContain(canvas.Labels, l => l.Warning);
        var swap = canvas.Chips.Single(c => c.To is not null);
        Assert.Equal(MacName, swap.To);
        Assert.Contains(canvas.Chips, c => c.Menu);
        await RoamUiTests.PumpUntil(() => false, 200);
        Save(w, "windows-room-shared");

        // ⇄: the monitor shows the Mac — this PC writes the Mac's HDMI 1 and tells the Mac; the Room now draws the Mac's copy.
        Assert.True(canvas.PressChip(swap.Rect.Center));
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 1));
        Assert.Equal(MonitorInputs.Hdmi1, d.Wire.Writes[0].Value);
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Of("monitorSwitch").Count == 1));
        var sw = d.Mac.Of("monitorSwitch")[0];
        Assert.Equal((Key, MacName), (sw.GetProperty("monitor").GetString(), sw.GetProperty("to").GetString()));
        Assert.True(sw.GetProperty("at").GetInt64() > 0);
        await RoamUiTests.PumpUntil(() => canvas.ScreenRects.Count(r => r.Computer == MacName) == 2, 1500);
        Assert.DoesNotContain(canvas.ScreenRects, r => r.Computer == PcName);
        Assert.Equal($"Showing {MacName} · HDMI 1", d.Host.Core.Roam.SharedMonitors[0].Status);
        await RoamUiTests.PumpUntil(() => card.MonitorShowsThere);
        Assert.True(card.MonitorShowsThere);
        // "Show this PC" in the Devices row switches it back (VGA 1).
        card.MonitorShowHereCommand.Execute(null);
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 2));
        Assert.Equal(MonitorInputs.Vga1, d.Wire.Input);
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Of("monitorSwitch").Count == 2));
        Assert.Equal(PcName, d.Mac.Of("monitorSwitch")[1].GetProperty("to").GetString());

        // Settings: the follow switch (default on).
        Assert.True(new SettingsViewModel(d.Controller).RoamMonitorFollows);
    }
}
