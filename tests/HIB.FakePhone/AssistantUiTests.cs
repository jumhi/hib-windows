using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using HIB.Core.Assistant;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.FakePhone;

/// <summary>The assistant in the app (SPACE.md §20.2): the pill with Stop, the switch, and H.I.B's window out of the way.</summary>
public class AssistantUiTests
{
    static Task PumpUntil(Func<bool> cond, int ms = 4000) => RoamUiTests.PumpUntil(cond, ms);

    /// <summary>Pictures for a person to look at, only when HIB_SCREENSHOT_DIR is set (like UiSnapshotTests).</summary>
    static void Shot(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("HIB_SCREENSHOT_DIR") is not { Length: > 0 } dir) return;
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
    }

    sealed class Setup : IAsyncDisposable
    {
        public required TestHost Host;
        public required MainWindow Window;
        public required AppController Controller;
        public required MainViewModel Main;
        public required FakeAssistantPlatform Screen;
        public AssistantHost Assistant => Host.Core.Assistant.Host;
        public string Text => string.Join("\n", Window.GetVisualDescendantsText());

        public static Setup Start()
        {
            var platform = new FakeAssistantPlatform();
            var host = new TestHost(name: "Office PC", desktop: () => new FakeDesktopControl(), assistant: AssistantHostTests.Fast(platform));
            var window = new MainWindow { Width = 1100, Height = 760 };
            var controller = new AppController(host.Core, null) { WindowOverride = window };
            controller.Screens.Override = () => [FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), 1, true)];
            var main = new MainViewModel(controller);
            window.DataContext = main;
            window.Show();
            return new Setup { Host = host, Window = window, Controller = controller, Main = main, Screen = platform };
        }

        public Task<JsonObject> Do(string op, string run = "r1") => Assistant.DoAsync("", run, op, JsonSerializer.SerializeToElement(new { keys = "enter" }));

        public async ValueTask DisposeAsync()
        {
            Controller.Assistant.Dispose();
            Window.AllowClose = true;
            Window.Close();
            await Host.DisposeAsync();
        }
    }

    /// <summary>§25.1 "Go to JARVIS": the Mac's assistant says its light is here; it flies in, waits, points, and leaves when told or when the link ends.</summary>
    [AvaloniaFact]
    public async Task Another_computers_assistant_comes_to_this_screen_and_leaves_again()
    {
        await using var s = Setup.Start();
        s.Host.Core.SpaceEngine.SetSpaceKey(RoamUiTests.SpaceKey);
        s.Controller.Assistant.Visit.Calm = () => false;
        await using var mac = await RawMac.DialAsync(s.Host.Core.Link.Port, RoamUiTests.SpaceKey, "MacBook");
        Assert.Null(s.Controller.Assistant.Visit.Light);
        await mac.SendAsync("assistantHere", new { on = true, side = "right", mood = "listening" });
        await PumpUntil(() => s.Controller.Assistant.Visit.Light is { IsVisible: true });
        var light = s.Controller.Assistant.Visit.Light!;
        Assert.False(light.FromLeft);
        Assert.True(light.At.X > 1920 / 2.0); // from the right
        await PumpUntil(() => light.At == light.Home);
        Assert.Equal(light.Home, light.At);
        Shot(light, "assistant-light");

        // The same light, now working, goes to what it clicks and back.
        await mac.SendAsync("assistantHere", new { on = true, side = "right", mood = "working", x = 0.25, y = 0.5 });
        await PumpUntil(() => light.At.X < 600);
        Assert.InRange(light.At.X, 480, 600);
        Assert.Same(light, s.Controller.Assistant.Visit.Light);
        Assert.Equal("working", light.Mood);
        Shot(light, "assistant-light-working");
        await PumpUntil(() => light.At == light.Home);
        Assert.Equal(light.Home, light.At);
        // Nonsense changes nothing.
        await mac.SendAsync("assistantHere", new { on = true, side = 3, mood = 4, x = 7, y = "no" });
        await Task.Delay(150);
        Assert.Same(light, s.Controller.Assistant.Visit.Light);

        await mac.SendAsync("assistantHere", new { on = false });
        await PumpUntil(() => s.Controller.Assistant.Visit.Light is null);
        Assert.Null(s.Controller.Assistant.Visit.Light);

        await mac.SendAsync("assistantHere", new { on = true, side = "left", mood = "thinking" });
        await PumpUntil(() => s.Controller.Assistant.Visit.Light is { IsVisible: true });
        Assert.True(s.Controller.Assistant.Visit.Light!.FromLeft);
        await mac.DisposeAsync(); // the Mac is gone: so is its light
        await PumpUntil(() => s.Controller.Assistant.Visit.Light is null);
        Assert.Null(s.Controller.Assistant.Visit.Light);
    }

    [AvaloniaFact]
    public async Task The_pill_shows_while_the_assistant_uses_this_computer_and_Stop_ends_it()
    {
        await using var s = Setup.Start();
        await s.Do("begin");
        await PumpUntil(() => s.Controller.Assistant.Pill is { IsVisible: true });
        var pill = s.Controller.Assistant.Pill!;
        Assert.Equal("Your assistant is using this computer", pill.Text);
        Assert.Equal("Stop", pill.StopButton.Content);
        Assert.True(pill.HiddenFromCapture);
        Shot(pill, "assistant-pill");

        s.Assistant.NoteHands();
        var press = s.Do("press");
        await PumpUntil(() => pill.Text == AssistantDesk.WaitingText);
        Assert.Equal(AssistantDesk.WaitingText, pill.Text);
        await PumpUntil(() => press.IsCompleted && pill.Text == AssistantDesk.UsingText);
        Assert.Equal(AssistantDesk.UsingText, pill.Text);

        string? stopped = null;
        s.Controller.Assistant.Stopped += r => stopped = r;
        pill.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PumpUntil(() => s.Controller.Assistant.Pill is null);
        Assert.Null(s.Controller.Assistant.Pill);
        Assert.Equal("r1", stopped);
        Assert.Equal("stopped", (await s.Do("look"))["error"]!.GetValue<string>());
    }

    [AvaloniaFact]
    public async Task This_PC_has_the_switch_and_turning_it_off_ends_what_goes_on()
    {
        await using var s = Setup.Start();
        await s.Do("begin");
        await PumpUntil(() => s.Controller.Assistant.Pill is not null);
        s.Main.Navigate("s.assistant");
        await PumpUntil(() => s.Text.Contains("Let my assistant use this computer"));
        Assert.Contains("Let my assistant use this computer", s.Text);
        Shot(s.Window, "assistant-switch");
        Assert.True(s.Main.Settings.AssistantAllowed); // on by default
        s.Main.Settings.AssistantAllowed = false;
        await PumpUntil(() => s.Controller.Assistant.Pill is null);
        Assert.Null(s.Controller.Assistant.Pill);
        Assert.False(s.Host.Core.Settings.AssistantAllowed);
        Assert.Equal("off", (await s.Do("begin", "r2"))["error"]!.GetValue<string>());
    }

    [AvaloniaFact]
    public async Task The_window_steps_aside_and_comes_back()
    {
        await using var s = Setup.Start();
        s.Controller.Assistant.StepAside();
        await PumpUntil(() => s.Window.WindowState == WindowState.Minimized);
        Assert.Equal(WindowState.Minimized, s.Window.WindowState);
        s.Controller.Assistant.ComeBack();
        await PumpUntil(() => s.Window.WindowState == WindowState.Normal);
        Assert.Equal(WindowState.Normal, s.Window.WindowState);
        var here = Assert.Single(s.Controller.Assistant.All());
        Assert.Equal(("Office PC", true, null), (here.Name, here.IsThis, here.Problem));
    }

    [AvaloniaFact]
    public async Task Home_offers_the_camera_and_says_why_when_it_cant()
    {
        await using var s = Setup.Start();
        await using var phone = await s.Host.ConnectPhoneAsync();
        await PumpUntil(() => s.Main.IsPaired && s.Main.Home.CanTakePicture);
        Assert.True(s.Main.Home.CanTakePicture);
        s.Main.Home.TakePictureCommand.Execute(null);
        var id = (await phone.WaitForAsync("cameraRequest")).Data.GetProperty("id").GetString();
        await phone.SendAsync("cameraState", new { id, state = "opened" });
        await PumpUntil(() => s.Main.Home.CameraTip == "Your phone's camera is open");
        Assert.Equal("Your phone's camera is open", s.Main.Home.CameraTip);
        Assert.True(s.Main.Home.CameraOn);
        Shot(s.Window, "camera-home");
    }
}
