// H.I.B Roam (docs/SPACE.md §12.5, §12.8): hotkeys read on the controller's own keyboard — the user's own shortcuts
// (RoamShortcuts; defaults Ctrl+Alt+Shift+L or Scroll Lock to lock the mouse to the computer it is on, Ctrl+Alt+Shift+arrows
// to jump to the computer on that side, Ctrl+Alt+Shift+M to switch the shared monitor, §18.3). The key that fires a hotkey
// is eaten with its repeats and its release, so the app in front never sees it; the modifiers pass as usual. While
// Settings records a new shortcut (Paused) nothing fires and nothing is eaten.
using System.Collections.Generic;

namespace HIB.Core.Roam;

public enum RoamHotkey { None, Lock, JumpLeft, JumpRight, JumpUp, JumpDown, MonitorSwitch }

public readonly record struct RoamHotkeyResult(RoamHotkey Fire, bool Swallow)
{
    public static readonly RoamHotkeyResult Pass = new(RoamHotkey.None, false);
}

public sealed class RoamHotkeyDetector
{
    public const int L = 0x0F, M = 0x10, ScrollLock = 0x47, Right = 0x4F, Left = 0x50, Down = 0x51, Up = 0x52;

    readonly HashSet<int> _down = new();
    readonly HashSet<int> _eaten = new();
    volatile RoamShortcuts _shortcuts = RoamShortcuts.Defaults;
    volatile bool _paused;

    /// <summary>The shortcuts in force (swapped whole from any thread).</summary>
    public RoamShortcuts Shortcuts { get => _shortcuts; set => _shortcuts = value ?? RoamShortcuts.Defaults; }

    /// <summary>§12.8: Settings is recording a new shortcut — fire nothing, eat nothing new.</summary>
    public bool Paused { get => _paused; set => _paused = value; }

    public static RoamSide? JumpSide(RoamHotkey k) => k switch
    {
        RoamHotkey.JumpLeft => RoamSide.Left,
        RoamHotkey.JumpRight => RoamSide.Right,
        RoamHotkey.JumpUp => RoamSide.Above,
        RoamHotkey.JumpDown => RoamSide.Below,
        _ => null,
    };

    /// <summary>The modifiers held now (either side).</summary>
    public RoamMods Held
    {
        get
        {
            var m = RoamMods.None;
            foreach (var k in _down) m |= RoamKeyNames.ModOf(k);
            return m;
        }
    }

    /// <summary>One physical key event (HID usage).</summary>
    public RoamHotkeyResult Feed(int usage, bool down)
    {
        if (!down)
        {
            _down.Remove(usage);
            return _eaten.Remove(usage) ? new RoamHotkeyResult(RoamHotkey.None, true) : RoamHotkeyResult.Pass;
        }
        var repeat = !_down.Add(usage);
        if (_eaten.Contains(usage)) return new RoamHotkeyResult(RoamHotkey.None, true); // its auto-repeat
        if (repeat || _paused || RoamKeyNames.IsModifier(usage)) return RoamHotkeyResult.Pass;
        var held = RoamMods.None;
        foreach (var k in _down) if (k != usage) held |= RoamKeyNames.ModOf(k);
        var fire = _shortcuts.Match(held, usage);
        if (fire == RoamHotkey.None) return RoamHotkeyResult.Pass;
        _eaten.Add(usage);
        return new RoamHotkeyResult(fire, true);
    }

    public void Reset()
    {
        _down.Clear();
        _eaten.Clear();
    }
}
