// H.I.B (docs/SPACE.md §12.8): Settings records a new shortcut from the keys the H.I.B window receives. Avalonia's
// PhysicalKey follows the USB HID keyboard page, so it maps straight onto the usages the hotkey reader uses.
using System;
using Avalonia.Input;
using HIB.Core.Roam;

namespace HIB.Services;

public static class ShortcutKeys
{
    /// <summary>The HID usage for a key the window received (physical key first, then the logical key), or null.</summary>
    public static int? Usage(PhysicalKey physical, Key key)
    {
        if (physical != PhysicalKey.None && FromPhysical(physical) is { } u) return u;
        return FromKey(key);
    }

    public static RoamMods Mods(KeyModifiers m)
    {
        var r = RoamMods.None;
        if (m.HasFlag(KeyModifiers.Control)) r |= RoamMods.Ctrl;
        if (m.HasFlag(KeyModifiers.Alt)) r |= RoamMods.Alt;
        if (m.HasFlag(KeyModifiers.Shift)) r |= RoamMods.Shift;
        if (m.HasFlag(KeyModifiers.Meta)) r |= RoamMods.Win;
        return r;
    }

    static int? FromPhysical(PhysicalKey p)
    {
        if (p is >= PhysicalKey.A and <= PhysicalKey.Z) return 0x04 + (p - PhysicalKey.A);
        if (p is >= PhysicalKey.Digit1 and <= PhysicalKey.Digit9) return 0x1E + (p - PhysicalKey.Digit1);
        if (p is >= PhysicalKey.F1 and <= PhysicalKey.F12) return 0x3A + (p - PhysicalKey.F1);
        if (p is >= PhysicalKey.F13 and <= PhysicalKey.F24) return 0x68 + (p - PhysicalKey.F13);
        if (p is >= PhysicalKey.NumPad1 and <= PhysicalKey.NumPad9) return 0x59 + (p - PhysicalKey.NumPad1);
        return p switch
        {
            PhysicalKey.Digit0 => 0x27,
            PhysicalKey.Enter => 0x28, PhysicalKey.Escape => 0x29, PhysicalKey.Backspace => 0x2A, PhysicalKey.Tab => 0x2B,
            PhysicalKey.Space => 0x2C, PhysicalKey.Minus => 0x2D, PhysicalKey.Equal => 0x2E, PhysicalKey.BracketLeft => 0x2F,
            PhysicalKey.BracketRight => 0x30, PhysicalKey.Backslash => 0x31, PhysicalKey.Semicolon => 0x33, PhysicalKey.Quote => 0x34,
            PhysicalKey.Backquote => 0x35, PhysicalKey.Comma => 0x36, PhysicalKey.Period => 0x37, PhysicalKey.Slash => 0x38,
            PhysicalKey.CapsLock => 0x39, PhysicalKey.PrintScreen => 0x46, PhysicalKey.ScrollLock => 0x47, PhysicalKey.Pause => 0x48,
            PhysicalKey.Insert => 0x49, PhysicalKey.Home => 0x4A, PhysicalKey.PageUp => 0x4B, PhysicalKey.Delete => 0x4C,
            PhysicalKey.End => 0x4D, PhysicalKey.PageDown => 0x4E, PhysicalKey.ArrowRight => 0x4F, PhysicalKey.ArrowLeft => 0x50,
            PhysicalKey.ArrowDown => 0x51, PhysicalKey.ArrowUp => 0x52, PhysicalKey.NumLock => 0x53, PhysicalKey.NumPadDivide => 0x54,
            PhysicalKey.NumPadMultiply => 0x55, PhysicalKey.NumPadSubtract => 0x56, PhysicalKey.NumPadAdd => 0x57,
            PhysicalKey.NumPadEnter => 0x58, PhysicalKey.NumPad0 => 0x62, PhysicalKey.NumPadDecimal => 0x63,
            PhysicalKey.IntlBackslash => 0x64, PhysicalKey.ContextMenu => 0x65,
            PhysicalKey.ControlLeft => RoamKeys.LeftCtrl, PhysicalKey.ShiftLeft => RoamKeys.LeftShift,
            PhysicalKey.AltLeft => RoamKeys.LeftAlt, PhysicalKey.MetaLeft => RoamKeys.LeftGui,
            PhysicalKey.ControlRight => RoamKeys.RightCtrl, PhysicalKey.ShiftRight => RoamKeys.RightShift,
            PhysicalKey.AltRight => RoamKeys.RightAlt, PhysicalKey.MetaRight => RoamKeys.RightGui,
            _ => null,
        };
    }

    static int? FromKey(Key k)
    {
        if (k is >= Key.A and <= Key.Z) return 0x04 + (k - Key.A);
        if (k is >= Key.D1 and <= Key.D9) return 0x1E + (k - Key.D1);
        if (k is >= Key.F1 and <= Key.F12) return 0x3A + (k - Key.F1);
        if (k is >= Key.F13 and <= Key.F24) return 0x68 + (k - Key.F13);
        return k switch
        {
            Key.D0 => 0x27, Key.Enter => 0x28, Key.Escape => 0x29, Key.Back => 0x2A, Key.Tab => 0x2B, Key.Space => 0x2C,
            Key.Scroll => 0x47, Key.Pause => 0x48, Key.Insert => 0x49, Key.Home => 0x4A, Key.PageUp => 0x4B, Key.Delete => 0x4C,
            Key.End => 0x4D, Key.PageDown => 0x4E, Key.Right => 0x4F, Key.Left => 0x50, Key.Down => 0x51, Key.Up => 0x52,
            Key.LeftCtrl => RoamKeys.LeftCtrl, Key.RightCtrl => RoamKeys.RightCtrl, Key.LeftShift => RoamKeys.LeftShift,
            Key.RightShift => RoamKeys.RightShift, Key.LeftAlt => RoamKeys.LeftAlt, Key.RightAlt => RoamKeys.RightAlt,
            Key.LWin => RoamKeys.LeftGui, Key.RWin => RoamKeys.RightGui,
            _ => null,
        };
    }
}
