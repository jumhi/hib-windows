using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HIB.Core.Roam;
using HIB.ViewModels;
using static HIB.FakePhone.RoamUiTests;

namespace HIB.FakePhone;

/// <summary>
/// SPACE.md §12.8 in the real window: Settings › This PC › Mouse &amp; keyboard › Shortcuts. Change records the keys the
/// window receives (the hotkey reader is paused meanwhile), Esc cancels, duplicates say which action has it, Reset and
/// Reset all go back to the defaults, and the pills, Settings and Devices texts say the new shortcut.
/// Set HIB_DESIGN_DIR to save docs/design/windows-settings-shortcuts*.png.
/// </summary>
public class ShortcutUiTests
{
    static readonly string? ShotDir = Environment.GetEnvironmentVariable("HIB_DESIGN_DIR");

    static void Save(TopLevel w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotDir is null) return;
        Directory.CreateDirectory(ShotDir);
        frame!.Save(Path.Combine(ShotDir, name + ".png"));
    }

    static string Text(Window w) => string.Join("\n", w.GetVisualDescendantsText());

    static void Press(Window w, PhysicalKey key, RawInputModifiers mods)
    {
        w.KeyPressQwerty(key, mods);
        w.KeyReleaseQwerty(key, mods);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Settings_change_a_shortcut_by_pressing_it_and_every_text_follows()
    {
        await using var s = await Setup.StartAsync(renderScale: 2);
        s.Window.Height = 1040;
        s.Main.Navigate("keys");
        await PumpUntil(() => Text(s.Window).Contains("Jump left"), 2000);
        var settings = s.Main.Settings;
        var rows = settings.Shortcuts;
        Assert.Equal(new[] { "Lock to this computer", "Jump left", "Jump right", "Jump up", "Jump down", "Switch the monitor" }, rows.Select(r => r.Title));
        Assert.Equal("Ctrl+Alt+Shift+L", rows[0].Text);
        Assert.Equal("Ctrl+Alt+Shift+M", rows[5].Text);
        Assert.False(settings.ResetAllShortcutsCommand.CanExecute(null));
        // Bring the card into view for the shots.
        var list = s.Window.GetVisualDescendants().OfType<ItemsControl>().First(i => ReferenceEquals(i.ItemsSource, rows));
        list.BringIntoView();
        await PumpUntil(() => Text(s.Window).Contains("Switch the monitor"), 2000);
        var text = Text(s.Window);
        Assert.Contains("Jump left", text);
        Assert.Contains("Ctrl+Alt+Shift+arrows jump to the computer on that side", text);

        // Change: the row asks for the keys and the hotkey reader stops firing.
        var lockRow = rows[0];
        lockRow.ChangeCommand.Execute(null);
        Assert.True(lockRow.IsRecording);
        Assert.True(s.Input.HotkeysPaused);
        await PumpUntil(() => Text(s.Window).Contains(SettingsViewModel.RecordPrompt), 2000);
        Assert.Equal("Cancel", lockRow.ChangeText);
        // While recording, the old shortcut on this keyboard does nothing (it reaches the window instead).
        Assert.False(s.Input.Tap(RoamHotkeyDetector.L, RoamKeys.LeftCtrl, RoamKeys.LeftAlt, RoamKeys.LeftShift));
        Assert.False(s.Host.Core.Roam.UserLock);

        // Esc cancels: the old one stays.
        Press(s.Window, PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(lockRow.IsRecording);
        Assert.False(s.Input.HotkeysPaused);
        Assert.Equal("Ctrl+Alt+Shift+L", lockRow.Text);

        // A plain letter, then Switch the monitor's shortcut: refused with why, still recording.
        lockRow.ChangeCommand.Execute(null);
        Press(s.Window, PhysicalKey.Q, RawInputModifiers.None);
        Assert.True(lockRow.IsRecording);
        Assert.StartsWith("Add Ctrl, Alt, Shift or Win", lockRow.Error);
        s.Window.KeyPressQwerty(PhysicalKey.ControlLeft, RawInputModifiers.Control);
        s.Window.KeyPressQwerty(PhysicalKey.AltLeft, RawInputModifiers.Control | RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "Ctrl", "Alt", "…" }, lockRow.Caps); // the modifiers held so far
        s.Window.KeyPressQwerty(PhysicalKey.ShiftLeft, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
        Press(s.Window, PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
        Assert.Equal("Already used for Switch the monitor", lockRow.Error);
        Assert.True(lockRow.IsRecording);
        await PumpUntil(() => Text(s.Window).Contains("Already used for Switch the monitor"), 2000);
        Save(s.Window, "windows-settings-shortcuts-recording");
        s.Window.KeyReleaseQwerty(PhysicalKey.ShiftLeft, RawInputModifiers.Control | RawInputModifiers.Alt);

        // Ctrl+Alt+K: taken.
        Press(s.Window, PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Alt);
        s.Window.KeyReleaseQwerty(PhysicalKey.AltLeft, RawInputModifiers.Control);
        s.Window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(lockRow.IsRecording);
        Assert.Null(lockRow.Error);
        Assert.False(s.Input.HotkeysPaused);
        Assert.Equal(new[] { "Ctrl", "Alt", "K" }, lockRow.Caps);
        Assert.True(lockRow.CanReset);
        Assert.True(settings.ResetAllShortcutsCommand.CanExecute(null));
        Assert.Equal("Ctrl+Alt+K", s.Host.Core.Roam.Shortcuts.Get(RoamHotkey.Lock).Text);
        Assert.Contains("\"lock\": \"Ctrl+Alt+K\"", File.ReadAllText(Path.Combine(s.Host.Core.Options.DataDir, "roam.json")));

        // Switch the monitor on F13 (a lone key).
        rows[5].ChangeCommand.Execute(null);
        Press(s.Window, PhysicalKey.F13, RawInputModifiers.None);
        Assert.Equal("F13", rows[5].Text);
        await PumpUntil(() => Text(s.Window).Contains("Ctrl+Alt+K keeps the mouse on the computer it's on"), 2000);
        Assert.Contains("F13 switches a shared monitor", Text(s.Window));
        Save(s.Window, "windows-settings-shortcuts");

        // The new Lock works on this keyboard; the old ones type.
        Assert.False(s.Input.Tap(RoamHotkeyDetector.ScrollLock));
        Assert.False(s.Host.Core.Roam.UserLock);
        Assert.True(s.Input.Tap(0x0E /* K */, RoamKeys.LeftCtrl, RoamKeys.LeftAlt));
        await PumpUntil(() => s.Controller.Roam.Pill is { Pill.Kind: RoamPillKind.Locked });
        Assert.True(s.Host.Core.Roam.UserLock);
        s.Input.Tap(0x0E, RoamKeys.LeftCtrl, RoamKeys.LeftAlt);
        Assert.False(s.Host.Core.Roam.UserLock);

        // The game-mode pill says the new Lock.
        await s.Mac.SendRawAsync("""{"type":"ctlTargetState","data":{"mode":"locked","app":"Cyberpunk2077"}}""");
        await PumpUntil(() => s.Host.Core.Roam.StatusFor(MacName) is { RemoteGame: RoamGameMode.Locked });
        s.Input.Raise(RoamInput.Pointer(1925, 540, false));
        await PumpUntil(() => s.Controller.Roam.Pill is { Pill.Kind: RoamPillKind.GameMode });
        Assert.Equal($"Game mode · the mouse stays on {MacName} · Ctrl+Alt+K to leave", s.Controller.Roam.Pill!.Text);
        Assert.Equal($"Game mode on {MacName} · the mouse stays there · Ctrl+Alt+K to leave", s.Host.Core.Roam.StatusFor(MacName)!.Status);
        s.Input.Tap(0x0E, RoamKeys.LeftCtrl, RoamKeys.LeftAlt);
        await PumpUntil(() => s.Host.Core.Roam.Mode == RoamMode.Home);

        // Reset (one row) and Reset all.
        lockRow.ResetCommand.Execute(null);
        Assert.Equal("Ctrl+Alt+Shift+L", lockRow.Text);
        Assert.False(lockRow.CanReset);
        Assert.Equal("F13", rows[5].Text);
        settings.ResetAllShortcutsCommand.Execute(null);
        Assert.Equal("Ctrl+Alt+Shift+M", rows[5].Text);
        Assert.True(s.Host.Core.Roam.Shortcuts.AllDefault);
        Assert.False(settings.ResetAllShortcutsCommand.CanExecute(null));
        Assert.True(s.Input.Tap(RoamHotkeyDetector.ScrollLock)); // Scroll Lock locks again
        Assert.True(s.Host.Core.Roam.UserLock);

        // Leaving the page while recording keeps the old shortcut and the keyboard working.
        rows[1].ChangeCommand.Execute(null);
        Assert.True(s.Input.HotkeysPaused);
        s.Main.Navigate("device:self");
        await PumpUntil(() => !s.Input.HotkeysPaused, 2000);
        Assert.False(rows[1].IsRecording);
        Assert.Equal("Ctrl+Alt+Shift+←", rows[1].Text);
    }
}
