using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using HIB.Core.Guard;
using HIB.Core.Space;
using HIB.Services;
using HIB.ViewModels;
using HIB.Views;

namespace HIB.FakePhone;

/// <summary>SPACE.md §23 on screen. With HIB_SHOTS=folder the pictures are kept.</summary>
public class GuardUiTests
{
    static Task PumpUntil(Func<bool> cond, int ms = 8000) => RoamUiTests.PumpUntil(cond, ms);

    static void Shot(Window w, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = w.CaptureRenderedFrame();
        if (Environment.GetEnvironmentVariable("HIB_SHOTS") is { Length: > 0 } dir) { Directory.CreateDirectory(dir); frame?.Save(Path.Combine(dir, name + ".png")); }
    }

    [AvaloniaFact]
    public async Task The_setup_window_goes_from_devices_to_digits_to_the_password()
    {
        using var guard = new FakeGuard();
        var (mine, hib) = MemoryPipe.Pair();
        using var vm = new GuardSetupViewModel(guard, hib) { Patience = TimeSpan.FromSeconds(20) };
        var window = new GuardSetupWindow { DataContext = vm };
        window.Show();
        _ = vm.StartAsync();
        await GuardTalk.SayAsync(mine, new() { ["t"] = "hello", ["computer"] = "Desk-PC" });
        await GuardTalk.SayAsync(mine, new() { ["t"] = "links", ["links"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["id"] = SpaceIds.Phone, ["name"] = "My phone" }, new System.Text.Json.Nodes.JsonObject { ["id"] = "Laptop", ["name"] = "Laptop" }) });
        await PumpUntil(() => vm.IsList && vm.Devices.Count == 2);
        // The rows are laid out a moment after the list is there.
        await PumpUntil(() => { var t = string.Join("\n", window.GetVisualDescendantsText()); return t.Contains("Lock screen and admin windows") && t.Contains("Allow"); });
        Assert.Contains("Allow", string.Join("\n", window.GetVisualDescendantsText()));

        Shot(window, "guard-devices");
        _ = vm.Devices.First(d => d.Name == "My phone").AllowCommand.ExecuteAsync(null);
        var offer = await HearAsync(mine, "offer");
        Assert.NotNull(offer["commit"]);
        using var d = GuardCrypto.NewKey();
        await GuardTalk.SayAsync(mine, new() { ["t"] = "key", ["device"] = SpaceIds.Phone, ["id"] = "phone-1", ["name"] = "My phone", ["key"] = Convert.ToBase64String(GuardCrypto.Point(d)) });
        await PumpUntil(() => vm.IsCompare);
        Shot(window, "guard-digits");
        await vm.MatchCommand.ExecuteAsync(null);
        await PumpUntil(() => vm.IsList && vm.Devices.Any(x => x.CanFinger));
        Shot(window, "guard-allowed");
        vm.Devices.First(x => x.CanFinger).FingerCommand.Execute(null);
        vm.Password = "wrong";
        await vm.SavePasswordCommand.ExecuteAsync(null);
        await PumpUntil(() => vm.IsPassword && vm.HasNote);
        Shot(window, "guard-password");
        // Nothing a password could be read from stays on screen.
        Assert.DoesNotContain("wrong", string.Join("\n", window.GetVisualDescendantsText().Where(t => t == "wrong")));
        window.Close();
    }

    static async Task<System.Text.Json.Nodes.JsonObject> HearAsync(Stream s, string type)
    {
        while (true) if (await GuardTalk.HearAsync(s).WaitAsync(TimeSpan.FromSeconds(8)) is { } m) { if (GuardLocal.Str(m, "t") == type) return m; } else Assert.Fail("the pipe ended");
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task Settings_say_how_it_stands_and_find_it(bool managed)
    {
        using var guard = new FakeGuard { Installed = !managed, Managed = managed };
        guard.Setup.Book.Allow(new("Laptop", "Laptop", GuardCrypto.Point(GuardCrypto.NewKey())));
        await using var host = new TestHost(name: "Desk-PC", guard: () => guard, wake: new() { System = () => new FakeWakeSystem() });
        var window = new MainWindow { Width = 1100, Height = 900 };
        var controller = new AppController(host.Core, null) { WindowOverride = window };
        controller.Screens.Override = () => new[] { FakeScreen.Make(@"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), 1, true) };
        var main = new MainViewModel(controller);
        window.DataContext = main;
        window.Show();
        try
        {
            main.Navigate("remote");
            string Text() => string.Join("\n", window.GetVisualDescendantsText());
            await PumpUntil(() => Text().Contains(managed ? PhoneRemoteSettingsViewModel.GuardManagedText : "Laptop may use this PC"));
            Shot(window, "guard-settings-" + (managed ? "managed" : "on"));
            Assert.Contains("Lock screen and admin windows", Text());
            var vm = (PhoneRemoteSettingsViewModel)main.CurrentContent!;
            Assert.Equal(!managed, vm.CanGuard);
            Assert.True(vm.CanTestWake);
            vm.TestWakeCommand.Execute(null);
            await PumpUntil(() => Text().Contains("Sleep and test"));
            Shot(window, "wake-test-" + (managed ? "managed" : "on"));
            vm.DontSleepCommand.Execute(null);
            Assert.False(vm.AsksToSleep);
        }
        finally { controller.Remote.Dispose(); window.AllowClose = true; window.Close(); }
    }

    [AvaloniaFact]
    public void The_digits_are_answered_once()
    {
        var said = new List<bool>();
        var w = new GuardCompareWindow(new("Desk-PC", "Desk-PC", "012345", said.Add));
        w.Show();
        Shot(w, "guard-compare");
        Assert.Contains("012 345", string.Join("\n", w.GetVisualDescendantsText()));
        w.Close(); // closing isn't "They match"
        Assert.Equal([false], said);
    }
}

/// <summary>Two ends in memory.</summary>
static class MemoryPipe
{
    public static (Stream A, Stream B) Pair()
    {
        var name = "hib-test-" + Guid.NewGuid().ToString("N")[..12];
        var a = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        var b = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        var waits = a.WaitForConnectionAsync();
        b.Connect(5000);
        waits.Wait(5000);
        return (a, b);
    }
}
