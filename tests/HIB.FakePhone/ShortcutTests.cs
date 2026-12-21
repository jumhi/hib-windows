using HIB.Core.Roam;

namespace HIB.FakePhone;

/// <summary>SPACE.md §12.8 "Your own shortcuts": the model, the rules, roam.json, the hotkey reader and the engine.</summary>
public class ShortcutTests
{
    const int K = 0x0E, L = 0x0F, M = 0x10, J = 0x0D, A = 0x04, F13 = 0x68, F24 = 0x73, Pause = 0x48, ScrollLock = 0x47;
    const RoamMods Chord = RoamMods.Ctrl | RoamMods.Alt | RoamMods.Shift;

    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hib-shortcuts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Defaults_are_as_before_and_read_as_key_caps()
    {
        var s = RoamShortcuts.Defaults;
        Assert.Equal("Ctrl+Alt+Shift+L", s.Get(RoamHotkey.Lock).Text);
        Assert.Equal(new[] { "Ctrl", "Alt", "Shift", "M" }, s.Get(RoamHotkey.MonitorSwitch).Caps);
        Assert.Equal("Ctrl+Alt+Shift+←", s.Get(RoamHotkey.JumpLeft).Text);
        Assert.Equal("Ctrl+Alt+Shift+↓", s.Get(RoamHotkey.JumpDown).Text);
        Assert.Equal("Scroll Lock or Ctrl+Alt+Shift+L", s.LockText);
        Assert.Equal(RoamPill.LeaveKeys, s.LockText);
        Assert.Equal("Ctrl+Alt+Shift+arrows", s.JumpText);
        Assert.Equal("Scroll Lock or Ctrl+Alt+Shift+L keeps the mouse on the computer it's on. Ctrl+Alt+Shift+arrows jump to the computer on that side. Ctrl+Alt+Shift+M switches a shared monitor.", s.Summary);
        Assert.True(s.AllDefault);
        Assert.True(s.ScrollLockLocks);
        Assert.Equal(new[] { "Ctrl", "Alt", "Shift", "Win", "F13" }, new RoamShortcut(Chord | RoamMods.Win, F13).Caps);
        Assert.Equal(new[] { "Scroll Lock" }, new RoamShortcut(RoamMods.None, ScrollLock).Caps);
        Assert.Equal(6, RoamShortcuts.Actions.Count);
        Assert.Equal("Lock to this computer", RoamShortcuts.Title(RoamHotkey.Lock));
        Assert.Equal("Switch the monitor", RoamShortcuts.Title(RoamHotkey.MonitorSwitch));
    }

    [Fact]
    public void Every_key_name_reads_back()
    {
        for (var usage = 0x04; usage <= 0x73; usage++)
        {
            if (usage == 0x32) continue; // non-US # has no key cap of its own here
            foreach (var mods in new[] { RoamMods.Ctrl, Chord | RoamMods.Win, RoamMods.Alt | RoamMods.Shift })
            {
                var s = new RoamShortcut(mods, usage);
                Assert.Equal(s, RoamShortcut.Parse(s.Text));
            }
        }
        Assert.Equal(new RoamShortcut(RoamMods.Ctrl, 0x2E), RoamShortcut.Parse("Ctrl++"));
        Assert.Equal(new RoamShortcut(RoamMods.Ctrl | RoamMods.Alt, RoamKeyNames.Left), RoamShortcut.Parse("control+alt+left"));
        Assert.Equal(new RoamShortcut(RoamMods.None, Pause), RoamShortcut.Parse("Pause"));
        Assert.Null(RoamShortcut.Parse("Hyper+K"));
        Assert.Null(RoamShortcut.Parse("Ctrl+Nope"));
        Assert.Null(RoamShortcut.Parse(""));
    }

    [Fact]
    public void A_shortcut_needs_a_modifier_or_a_lone_key_and_two_actions_cant_share_one()
    {
        var s = RoamShortcuts.Defaults;
        Assert.Equal("Add Ctrl, Alt, Shift or Win — or use F13–F24, Scroll Lock or Pause", s.Check(RoamHotkey.Lock, new(RoamMods.None, A)));
        Assert.Equal("Add Ctrl, Alt, Shift or Win — or use F13–F24, Scroll Lock or Pause", s.Check(RoamHotkey.Lock, new(RoamMods.None, 0x3A))); // F1
        Assert.Equal("Add one more key", s.Check(RoamHotkey.Lock, new(RoamMods.Ctrl, RoamKeys.LeftAlt)));
        Assert.Null(s.Check(RoamHotkey.Lock, new(RoamMods.Ctrl | RoamMods.Alt, K)));
        Assert.Null(s.Check(RoamHotkey.Lock, new(RoamMods.Win, K)));
        Assert.Null(s.Check(RoamHotkey.JumpLeft, new(RoamMods.None, F13)));
        Assert.Null(s.Check(RoamHotkey.JumpLeft, new(RoamMods.None, F24)));
        Assert.Null(s.Check(RoamHotkey.JumpLeft, new(RoamMods.None, Pause)));
        Assert.Null(s.Check(RoamHotkey.Lock, new(RoamMods.None, ScrollLock)));
        // Duplicates name the action that has it.
        Assert.Equal("Already used for Switch the monitor", s.Check(RoamHotkey.Lock, new(Chord, M)));
        Assert.Equal("Already used for Lock", s.Check(RoamHotkey.MonitorSwitch, new(Chord, L)));
        Assert.Equal("Already used for Jump left", s.Check(RoamHotkey.JumpUp, new(Chord, RoamKeyNames.Left)));
        // Its own shortcut again is fine; Scroll Lock is Lock's while Lock is unchanged.
        Assert.Null(s.Check(RoamHotkey.Lock, new(Chord, L)));
        Assert.Equal("Already used for Lock", s.Check(RoamHotkey.MonitorSwitch, new(RoamMods.None, ScrollLock)));
        var changed = s.With(RoamHotkey.Lock, new(RoamMods.Ctrl | RoamMods.Alt, K));
        Assert.False(changed.ScrollLockLocks);
        Assert.Null(changed.Check(RoamHotkey.MonitorSwitch, new(RoamMods.None, ScrollLock)));
        Assert.Null(changed.Check(RoamHotkey.MonitorSwitch, new(Chord, L))); // L is free again
        Assert.Equal("Ctrl+Alt+K", changed.LockText);
        // Setting the default back is the same as Reset.
        Assert.True(changed.With(RoamHotkey.Lock, new(Chord, L)).AllDefault);
        Assert.True(changed.With(RoamHotkey.Lock, null).ScrollLockLocks);
    }

    [Fact]
    public void Texts_follow_the_users_shortcuts()
    {
        var s = RoamShortcuts.Defaults
            .With(RoamHotkey.Lock, new(RoamMods.None, Pause))
            .With(RoamHotkey.MonitorSwitch, new(RoamMods.Win | RoamMods.Shift, M));
        Assert.Equal("Pause", s.LockText);
        Assert.Equal("Shift+Win+M", s.MonitorText);
        // The jumps share Ctrl+Win on the arrows: still "arrows".
        foreach (var j in new[] { RoamHotkey.JumpLeft, RoamHotkey.JumpRight, RoamHotkey.JumpUp, RoamHotkey.JumpDown })
            s = s.With(j, RoamShortcuts.Default(j) with { Mods = RoamMods.Ctrl | RoamMods.Win });
        Assert.Equal("Ctrl+Win+arrows", s.JumpText);
        s = s.With(RoamHotkey.JumpUp, new(RoamMods.None, F13));
        Assert.Equal("Ctrl+Win+←, Ctrl+Win+→, F13, Ctrl+Win+↓", s.JumpText);
        Assert.Equal("Pause keeps the mouse on the computer it's on. Ctrl+Win+←, Ctrl+Win+→, F13, Ctrl+Win+↓ jump to the computer on that side. Shift+Win+M switches a shared monitor.", s.Summary);
        Assert.Equal("Game mode · the mouse stays on A Mac · Pause to leave", RoamPill.GameModeText("A Mac", s.LockText));
    }

    [Fact]
    public void The_hotkey_reader_uses_the_users_shortcuts_and_eats_only_the_key_that_fires()
    {
        var d = new RoamHotkeyDetector
        {
            Shortcuts = RoamShortcuts.Defaults
                .With(RoamHotkey.Lock, new(RoamMods.Ctrl | RoamMods.Alt, K))
                .With(RoamHotkey.MonitorSwitch, new(RoamMods.None, F13))
                .With(RoamHotkey.JumpLeft, new(RoamMods.Win, J)),
        };
        // The old Lock keys pass now: Ctrl+Alt+Shift+L types, and Scroll Lock is just Scroll Lock.
        d.Feed(RoamKeys.LeftCtrl, true); d.Feed(RoamKeys.LeftAlt, true); d.Feed(RoamKeys.LeftShift, true);
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(L, true));
        d.Feed(L, false);
        // Ctrl+Alt+Shift+K isn't Ctrl+Alt+K (the modifiers must be exactly the shortcut's).
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(K, true));
        d.Feed(K, false);
        d.Feed(RoamKeys.LeftShift, false);
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.Lock, true), d.Feed(K, true));
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.None, true), d.Feed(K, true)); // its auto-repeat
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.None, true), d.Feed(K, false)); // its release
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(RoamKeys.LeftAlt, false)); // modifiers always pass
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(RoamKeys.LeftCtrl, false));
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(ScrollLock, true));
        d.Feed(ScrollLock, false);
        // Right-hand modifiers count as the same modifier.
        d.Feed(RoamKeys.RightCtrl, true); d.Feed(RoamKeys.RightAlt, true);
        Assert.Equal(RoamHotkey.Lock, d.Feed(K, true).Fire);
        d.Feed(K, false); d.Feed(RoamKeys.RightCtrl, false); d.Feed(RoamKeys.RightAlt, false);
        // A lone key fires on its own, and with other modifiers held.
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.MonitorSwitch, true), d.Feed(F13, true));
        d.Feed(F13, false);
        d.Feed(RoamKeys.LeftShift, true);
        Assert.Equal(RoamHotkey.MonitorSwitch, d.Feed(F13, true).Fire);
        d.Feed(F13, false); d.Feed(RoamKeys.LeftShift, false);
        // Win counts as a modifier.
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(J, true));
        d.Feed(J, false);
        d.Feed(RoamKeys.LeftGui, true);
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.JumpLeft, true), d.Feed(J, true));
        Assert.Equal(RoamMods.Win, d.Held);
        d.Feed(J, false); d.Feed(RoamKeys.LeftGui, false);
        // Unchanged ones still work.
        d.Feed(RoamKeys.LeftCtrl, true); d.Feed(RoamKeys.LeftAlt, true); d.Feed(RoamKeys.LeftShift, true);
        Assert.Equal(RoamHotkey.JumpRight, d.Feed(RoamKeyNames.Right, true).Fire);
    }

    [Fact]
    public void While_recording_nothing_fires_and_nothing_is_eaten()
    {
        var d = new RoamHotkeyDetector();
        d.Feed(RoamKeys.LeftCtrl, true); d.Feed(RoamKeys.LeftAlt, true); d.Feed(RoamKeys.LeftShift, true);
        Assert.Equal(RoamHotkey.Lock, d.Feed(L, true).Fire); // L goes down before the recording starts
        d.Paused = true;
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.None, true), d.Feed(L, false)); // its release is still ours
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(L, true)); // the window sees Ctrl+Alt+Shift+L
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(L, false));
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(M, true));
        d.Feed(M, false);
        Assert.Equal(RoamHotkeyResult.Pass, d.Feed(ScrollLock, true));
        d.Feed(ScrollLock, false);
        d.Paused = false;
        Assert.Equal(RoamHotkey.MonitorSwitch, d.Feed(M, true).Fire);
    }

    [Fact]
    public void Recording_waits_for_a_key_cancels_on_esc_and_says_why_a_shortcut_cant_be_used()
    {
        var s = RoamShortcuts.Defaults;
        Assert.Equal(RoamRecordStep.Waiting, RoamShortcutRecorder.Press(s, RoamHotkey.Lock, RoamMods.Ctrl, RoamKeys.LeftAlt).Step);
        Assert.Equal(RoamRecordStep.Cancel, RoamShortcutRecorder.Press(s, RoamHotkey.Lock, RoamMods.None, RoamKeys.Escape).Step);
        var bare = RoamShortcutRecorder.Press(s, RoamHotkey.Lock, RoamMods.None, A);
        Assert.Equal(RoamRecordStep.Rejected, bare.Step);
        Assert.StartsWith("Add Ctrl, Alt, Shift or Win", bare.Error);
        var dup = RoamShortcutRecorder.Press(s, RoamHotkey.Lock, Chord, M);
        Assert.Equal((RoamRecordStep.Rejected, "Already used for Switch the monitor"), (dup.Step, dup.Error));
        var esc = RoamShortcutRecorder.Press(s, RoamHotkey.Lock, RoamMods.Ctrl, RoamKeys.Escape); // Ctrl+Esc is a shortcut
        Assert.Equal((RoamRecordStep.Done, (RoamShortcut?)new RoamShortcut(RoamMods.Ctrl, RoamKeys.Escape)), (esc.Step, esc.Shortcut));
        var ok = RoamShortcutRecorder.Press(s, RoamHotkey.Lock, RoamMods.Ctrl | RoamMods.Alt, K);
        Assert.Equal((RoamRecordStep.Done, (RoamShortcut?)new RoamShortcut(RoamMods.Ctrl | RoamMods.Alt, K)), (ok.Step, ok.Shortcut));
    }

    [Fact]
    public void Roam_json_keeps_only_the_changed_shortcuts_and_a_swap_survives_a_restart()
    {
        var dir = TempDir();
        try
        {
            var store = new RoamStore(dir);
            Assert.True(store.Shortcuts.AllDefault);
            Assert.False(store.SetShortcuts(RoamShortcuts.Defaults));
            // Swap Lock and Switch the monitor (two changes that only work together).
            var swapped = RoamShortcuts.Defaults
                .With(RoamHotkey.MonitorSwitch, new(RoamMods.Ctrl | RoamMods.Alt, K))
                .With(RoamHotkey.Lock, new(Chord, M))
                .With(RoamHotkey.MonitorSwitch, new(Chord, L));
            Assert.True(store.SetShortcuts(swapped));
            var json = File.ReadAllText(Path.Combine(dir, "roam.json"));
            Assert.Contains("\"lock\": \"Ctrl+Alt+Shift+M\"", json);
            Assert.Contains("\"monitorSwitch\": \"Ctrl+Alt+Shift+L\"", json);
            Assert.DoesNotContain("jumpLeft", json);
            var again = new RoamStore(dir).Shortcuts;
            Assert.Equal(new RoamShortcut(Chord, M), again.Get(RoamHotkey.Lock));
            Assert.Equal(new RoamShortcut(Chord, L), again.Get(RoamHotkey.MonitorSwitch));
            Assert.False(again.ScrollLockLocks);
            // Back to defaults: the key goes away.
            store.SetShortcuts(RoamShortcuts.Defaults);
            Assert.DoesNotContain("Shortcuts", File.ReadAllText(Path.Combine(dir, "roam.json")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Unreadable_or_clashing_entries_in_roam_json_keep_their_default()
    {
        var s = RoamShortcuts.FromStore(new Dictionary<string, string>
        {
            ["lock"] = "Hyper+Q",                     // unreadable
            ["jumpLeft"] = "A",                        // no modifier
            ["jumpRight"] = "Ctrl+Alt+Shift+M",        // Switch the monitor's
            ["JUMPUP"] = "Ctrl+Win+Up",                // fine (names ignore case)
            ["somethingElse"] = "Ctrl+K",
        });
        Assert.True(s.IsDefault(RoamHotkey.Lock));
        Assert.True(s.IsDefault(RoamHotkey.JumpLeft));
        Assert.True(s.IsDefault(RoamHotkey.JumpRight));
        Assert.Equal(new RoamShortcut(RoamMods.Ctrl | RoamMods.Win, RoamKeyNames.Up), s.Get(RoamHotkey.JumpUp));
        Assert.True(RoamShortcuts.FromStore(null).AllDefault);
    }

    [Fact]
    public async Task The_engine_hands_the_shortcuts_to_the_keyboard_logs_the_change_and_says_them()
    {
        var input = new FakeRoamPlatform();
        await using var host = new TestHost(name: "Office PC", roam: new RoamOptions { Platform = () => input });
        var roam = host.Core.Roam;
        var logs = new List<string>();
        roam.Log += l => { lock (logs) logs.Add(l); };
        var changed = 0;
        roam.ShortcutsChanged += () => changed++;
        Assert.True(input.Shortcuts!.AllDefault);

        // Scroll Lock locks the mouse here (as before).
        Assert.True(input.Tap(ScrollLock));
        Assert.True(roam.UserLock);
        Assert.True(input.Tap(L, RoamKeys.LeftCtrl, RoamKeys.LeftAlt, RoamKeys.LeftShift));
        Assert.False(roam.UserLock);

        // A duplicate is refused and nothing changes.
        Assert.Equal("Already used for Switch the monitor", roam.SetShortcut(RoamHotkey.Lock, new(Chord, M)));
        Assert.Equal(0, changed);

        Assert.Null(roam.SetShortcut(RoamHotkey.Lock, new(RoamMods.Ctrl | RoamMods.Alt, K)));
        Assert.Equal(1, changed);
        Assert.Equal("Ctrl+Alt+K", input.Shortcuts!.Get(RoamHotkey.Lock).Text);
        lock (logs) Assert.Contains("Roam: shortcut lock: Ctrl+Alt+K", logs);
        // The old keys type again; the new one locks.
        Assert.False(input.Tap(ScrollLock));
        Assert.False(input.Tap(L, RoamKeys.LeftCtrl, RoamKeys.LeftAlt, RoamKeys.LeftShift));
        Assert.False(roam.UserLock);
        Assert.True(input.Tap(K, RoamKeys.LeftCtrl, RoamKeys.LeftAlt));
        Assert.True(roam.UserLock);
        input.Tap(K, RoamKeys.LeftCtrl, RoamKeys.LeftAlt);
        Assert.False(roam.UserLock);

        // While Settings records, the keyboard fires nothing.
        roam.PauseShortcuts(true);
        Assert.True(input.HotkeysPaused);
        Assert.False(input.Tap(K, RoamKeys.LeftCtrl, RoamKeys.LeftAlt));
        Assert.False(roam.UserLock);
        roam.PauseShortcuts(false);

        // A fresh engine on the same data folder reads them back.
        roam.ResetShortcuts();
        Assert.True(input.Shortcuts!.AllDefault);
        lock (logs) Assert.Contains("Roam: shortcut lock: Ctrl+Alt+Shift+L (default)", logs);
        Assert.Equal(2, changed);
        roam.ResetShortcuts(); // nothing to reset: no event, no log
        Assert.Equal(2, changed);
    }
}
