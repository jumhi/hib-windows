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
