// H.I.B Roam (docs/SPACE.md §12.8): your own shortcuts. Every H.I.B shortcut (Lock, Jump left/right/up/down, Switch the
// monitor) can be changed on this PC for its own keyboard (not synced). A shortcut is Ctrl/Alt/Shift/Win plus one ordinary
// key, or a lone F13–F24 / Scroll Lock / Pause. Defaults as before: Ctrl+Alt+Shift+L (and Scroll Lock while Lock is
// unchanged), Ctrl+Alt+Shift+arrows, Ctrl+Alt+Shift+M. Keys are HID usages (keyboard page), shown as key caps.
using System;
using System.Collections.Generic;
using System.Linq;

namespace HIB.Core.Roam;

[Flags]
public enum RoamMods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>One shortcut: modifiers plus one key (HID usage).</summary>
public readonly record struct RoamShortcut(RoamMods Mods, int Key)
{
    /// <summary>The key caps, modifiers first: ["Ctrl", "Alt", "Shift", "M"].</summary>
    public IReadOnlyList<string> Caps
    {
        get
        {
            var caps = new List<string>(5);
            if (Mods.HasFlag(RoamMods.Ctrl)) caps.Add("Ctrl");
            if (Mods.HasFlag(RoamMods.Alt)) caps.Add("Alt");
            if (Mods.HasFlag(RoamMods.Shift)) caps.Add("Shift");
            if (Mods.HasFlag(RoamMods.Win)) caps.Add("Win");
            caps.Add(RoamKeyNames.Name(Key));
            return caps;
        }
    }

    /// <summary>"Ctrl+Alt+Shift+M".</summary>
    public string Text => string.Join("+", Caps);

    public override string ToString() => Text;

    /// <summary>"Ctrl+Alt+Shift+M" → the shortcut (names as <see cref="Text"/> writes them; case ignored); null when unreadable.</summary>
    public static RoamShortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        // Modifiers come first, each followed by '+'; the rest is the key's name (which may itself hold a '+': "Num +", "+").
        var rest = text.Trim();
        var mods = RoamMods.None;
        while (true)
        {
            var plus = rest.IndexOf('+');
            if (plus <= 0 || plus == rest.Length - 1) break;
            var m = rest[..plus].Trim().ToLowerInvariant() switch
            {
                "ctrl" or "control" => RoamMods.Ctrl,
                "alt" => RoamMods.Alt,
                "shift" => RoamMods.Shift,
                "win" or "windows" or "meta" => RoamMods.Win,
                _ => (RoamMods?)null,
            };
            if (m is null) break;
            mods |= m.Value;
            rest = rest[(plus + 1)..];
        }
        return RoamKeyNames.FromName(rest.Trim()) is { } key ? new RoamShortcut(mods, key) : null;
    }
}

/// <summary>Names of keyboard-page HID usages, as key caps.</summary>
public static class RoamKeyNames
{
    public const int F1 = 0x3A, F12 = 0x45, F13 = 0x68, F24 = 0x73;
    public const int ScrollLock = 0x47, Pause = 0x48;
    public const int Right = 0x4F, Left = 0x50, Down = 0x51, Up = 0x52;

    static readonly Dictionary<int, string> Names = Build();
    static readonly Dictionary<string, int> ByName = Names.GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);

    static Dictionary<int, string> Build()
    {
        var n = new Dictionary<int, string>();
        for (var i = 0; i < 26; i++) n[0x04 + i] = ((char)('A' + i)).ToString();
        for (var i = 0; i < 9; i++) n[0x1E + i] = ((char)('1' + i)).ToString();
        n[0x27] = "0";
        n[0x28] = "Enter"; n[0x29] = "Esc"; n[0x2A] = "Backspace"; n[0x2B] = "Tab"; n[0x2C] = "Space";
        n[0x2D] = "-"; n[0x2E] = "="; n[0x2F] = "["; n[0x30] = "]"; n[0x31] = "\\"; n[0x33] = ";"; n[0x34] = "'";
        n[0x35] = "`"; n[0x36] = ","; n[0x37] = "."; n[0x38] = "/"; n[0x39] = "Caps Lock";
        for (var i = 0; i < 12; i++) n[F1 + i] = "F" + (i + 1);
        n[0x46] = "Print Screen"; n[ScrollLock] = "Scroll Lock"; n[Pause] = "Pause";
        n[0x49] = "Insert"; n[0x4A] = "Home"; n[0x4B] = "Page Up"; n[0x4C] = "Delete"; n[0x4D] = "End"; n[0x4E] = "Page Down";
        n[Right] = "→"; n[Left] = "←"; n[Down] = "↓"; n[Up] = "↑";
        n[0x53] = "Num Lock"; n[0x54] = "Num /"; n[0x55] = "Num *"; n[0x56] = "Num -"; n[0x57] = "Num +"; n[0x58] = "Num Enter";
        for (var i = 0; i < 9; i++) n[0x59 + i] = "Num " + (i + 1);
        n[0x62] = "Num 0"; n[0x63] = "Num ."; n[0x64] = "\\ (102nd)"; n[0x65] = "Menu";
        for (var i = 0; i < 12; i++) n[F13 + i] = "F" + (13 + i);
        return n;
    }

    /// <summary>The key cap for a usage ("M", "→", "Scroll Lock"); unknown keys read "Key 0x…".</summary>
    public static string Name(int usage) => Names.TryGetValue(usage, out var s) ? s : $"Key 0x{usage:X2}";

    public static int? FromName(string name)
    {
        if (ByName.TryGetValue(name, out var u)) return u;
        var alias = name.ToLowerInvariant() switch
        {
            "right" => Right, "left" => Left, "down" => Down, "up" => Up,
            "escape" => 0x29, "return" => 0x28, "del" => 0x4C, "pgup" => 0x4B, "pgdn" => 0x4E, "+" => 0x2E,
            "scrolllock" => ScrollLock, "break" => Pause,
            _ => -1,
        };
        if (alias >= 0) return alias;
        return name.StartsWith("Key 0x", StringComparison.OrdinalIgnoreCase)
               && int.TryParse(name.AsSpan(6), System.Globalization.NumberStyles.HexNumber, null, out var raw) ? raw : null;
    }

    /// <summary>A modifier key's flag (either side), or None.</summary>
    public static RoamMods ModOf(int usage) => usage switch
    {
        RoamKeys.LeftCtrl or RoamKeys.RightCtrl => RoamMods.Ctrl,
        RoamKeys.LeftAlt or RoamKeys.RightAlt => RoamMods.Alt,
        RoamKeys.LeftShift or RoamKeys.RightShift => RoamMods.Shift,
        RoamKeys.LeftGui or RoamKeys.RightGui => RoamMods.Win,
        _ => RoamMods.None,
    };

    public static bool IsModifier(int usage) => ModOf(usage) != RoamMods.None;

    /// <summary>§12.8: keys that may be a shortcut on their own (F13–F24, Scroll Lock, Pause).</summary>
    public static bool CanBeAlone(int usage) => usage is >= F13 and <= F24 or ScrollLock or Pause;
}

/// <summary>This PC's shortcuts: the defaults plus the user's changes. Immutable.</summary>
public sealed class RoamShortcuts
{
    public static readonly IReadOnlyList<RoamHotkey> Actions = new[]
    {
        RoamHotkey.Lock, RoamHotkey.JumpLeft, RoamHotkey.JumpRight, RoamHotkey.JumpUp, RoamHotkey.JumpDown, RoamHotkey.MonitorSwitch,
    };

    const RoamMods Chord = RoamMods.Ctrl | RoamMods.Alt | RoamMods.Shift;

    public static RoamShortcut Default(RoamHotkey action) => action switch
    {
        RoamHotkey.Lock => new(Chord, 0x0F), // L
        RoamHotkey.JumpLeft => new(Chord, RoamKeyNames.Left),
        RoamHotkey.JumpRight => new(Chord, RoamKeyNames.Right),
        RoamHotkey.JumpUp => new(Chord, RoamKeyNames.Up),
        RoamHotkey.JumpDown => new(Chord, RoamKeyNames.Down),
        RoamHotkey.MonitorSwitch => new(Chord, 0x10), // M
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>What Settings calls the action.</summary>
    public static string Title(RoamHotkey action) => action switch
    {
        RoamHotkey.Lock => "Lock to this computer",
        RoamHotkey.JumpLeft => "Jump left",
        RoamHotkey.JumpRight => "Jump right",
        RoamHotkey.JumpUp => "Jump up",
        RoamHotkey.JumpDown => "Jump down",
        RoamHotkey.MonitorSwitch => "Switch the monitor",
        _ => action.ToString(),
    };

    /// <summary>The short name in an "Already used for …" message.</summary>
    public static string ShortTitle(RoamHotkey action) => action == RoamHotkey.Lock ? "Lock" : Title(action);

    /// <summary>The roam.json / log name.</summary>
    public static string Wire(RoamHotkey action) => action switch
    {
        RoamHotkey.Lock => "lock",
        RoamHotkey.JumpLeft => "jumpLeft",
        RoamHotkey.JumpRight => "jumpRight",
        RoamHotkey.JumpUp => "jumpUp",
        RoamHotkey.JumpDown => "jumpDown",
        RoamHotkey.MonitorSwitch => "monitorSwitch",
        _ => action.ToString(),
    };

    public static RoamHotkey FromWire(string? wire) => Actions.FirstOrDefault(a => string.Equals(Wire(a), wire, StringComparison.OrdinalIgnoreCase));

    public static readonly RoamShortcuts Defaults = new(new Dictionary<RoamHotkey, RoamShortcut>());

    readonly Dictionary<RoamHotkey, RoamShortcut> _changed;

    RoamShortcuts(Dictionary<RoamHotkey, RoamShortcut> changed) => _changed = changed;

    public RoamShortcut Get(RoamHotkey action) => _changed.TryGetValue(action, out var s) ? s : Default(action);

    public bool IsDefault(RoamHotkey action) => Get(action) == Default(action);

    public bool AllDefault => Actions.All(IsDefault);

    /// <summary>§12.8: Scroll Lock stays an extra way to lock while the Lock shortcut is unchanged.</summary>
    public bool ScrollLockLocks => IsDefault(RoamHotkey.Lock);

    /// <summary>A copy with <paramref name="action"/> set (null = back to its default).</summary>
    public RoamShortcuts With(RoamHotkey action, RoamShortcut? shortcut)
    {
        var next = new Dictionary<RoamHotkey, RoamShortcut>(_changed);
        if (shortcut is not { } s || s == Default(action)) next.Remove(action);
        else next[action] = s;
        return new RoamShortcuts(next);
    }

    /// <summary>Why <paramref name="shortcut"/> can't be <paramref name="action"/>'s, or null when it can (§12.8 rules).</summary>
    public string? Check(RoamHotkey action, RoamShortcut shortcut)
    {
        if (RoamKeyNames.IsModifier(shortcut.Key)) return "Add one more key";
        if (shortcut.Mods == RoamMods.None && !RoamKeyNames.CanBeAlone(shortcut.Key))
            return "Add Ctrl, Alt, Shift or Win — or use F13–F24, Scroll Lock or Pause";
        foreach (var other in Actions)
        {
            if (other == action) continue;
            if (Get(other) == shortcut) return $"Already used for {ShortTitle(other)}";
        }
        if (action != RoamHotkey.Lock && ScrollLockLocks && shortcut == new RoamShortcut(RoamMods.None, RoamKeyNames.ScrollLock))
            return $"Already used for {ShortTitle(RoamHotkey.Lock)}";
        return null;
    }

    /// <summary>The action <paramref name="key"/> fires with exactly <paramref name="held"/> modifiers down. A lone key
    /// (F13–F24, Scroll Lock, Pause) also fires with other modifiers held, unless that exact combination is another shortcut.</summary>
    public RoamHotkey Match(RoamMods held, int key)
    {
        foreach (var a in Actions)
            if (Get(a) is var s && s.Key == key && s.Mods == held) return a;
        foreach (var a in Actions)
            if (Get(a) is var s && s.Key == key && s.Mods == RoamMods.None) return a;
        if (key == RoamKeyNames.ScrollLock && ScrollLockLocks) return RoamHotkey.Lock;
        return RoamHotkey.None;
    }

    /// <summary>How the Lock shortcut reads in a sentence: "Scroll Lock or Ctrl+Alt+Shift+L".</summary>
    public string LockText => ScrollLockLocks ? $"Scroll Lock or {Get(RoamHotkey.Lock).Text}" : Get(RoamHotkey.Lock).Text;

    /// <summary>"Ctrl+Alt+Shift+M".</summary>
    public string MonitorText => Get(RoamHotkey.MonitorSwitch).Text;

    /// <summary>The four jumps in a sentence: "Ctrl+Alt+Shift+arrows" while they share the modifiers on the arrows, else each.</summary>
    public string JumpText
    {
        get
        {
            var jumps = new[] { RoamHotkey.JumpLeft, RoamHotkey.JumpRight, RoamHotkey.JumpUp, RoamHotkey.JumpDown };
            var mods = Get(RoamHotkey.JumpLeft).Mods;
            if (mods != RoamMods.None && jumps.All(j => Get(j) == Default(j) with { Mods = mods }))
                return new RoamShortcut(mods, 0).Caps.SkipLast(1).Append("arrows").Aggregate((a, b) => a + "+" + b);
            return string.Join(", ", jumps.Select(j => Get(j).Text));
        }
    }

    /// <summary>The Settings caption under the shortcuts.</summary>
    public string Summary =>
        $"{LockText} keeps the mouse on the computer it's on. {JumpText} jump to the computer on that side. {MonitorText} switches a shared monitor.";

    /// <summary>roam.json: only the changed ones ("lock" → "Ctrl+Alt+K").</summary>
    public Dictionary<string, string> ToStore() => _changed.ToDictionary(kv => Wire(kv.Key), kv => kv.Value.Text);

    /// <summary>Reads roam.json's shortcuts; unreadable, invalid or clashing entries keep their default.</summary>
    public static RoamShortcuts FromStore(IReadOnlyDictionary<string, string>? stored)
    {
        var s = Defaults;
        if (stored is null) return s;
        foreach (var a in Actions)
        {
            var text = stored.FirstOrDefault(kv => string.Equals(kv.Key, Wire(a), StringComparison.OrdinalIgnoreCase)).Value;
            if (RoamShortcut.Parse(text) is { } sc) s = s.With(a, sc);
        }
        // Checked as a whole (a swap is two changes that only work together); a bad one goes back to its default.
        for (var pass = 0; pass < Actions.Count; pass++)
        {
            var bad = Actions.FirstOrDefault(a => s.Check(a, s.Get(a)) is not null);
            if (bad == RoamHotkey.None) break;
            s = s.With(bad, null);
        }
        return s;
    }
}

/// <summary>What one key press does while Settings records a new shortcut.</summary>
public enum RoamRecordStep { Waiting, Cancel, Rejected, Done }

public readonly record struct RoamRecordResult(RoamRecordStep Step, RoamShortcut? Shortcut = null, string? Error = null);

/// <summary>§12.8 "Press the new shortcut… Esc to cancel": one key press (with the modifiers held) while recording.</summary>
public static class RoamShortcutRecorder
{
    public static RoamRecordResult Press(RoamShortcuts current, RoamHotkey action, RoamMods held, int usage)
    {
        if (RoamKeyNames.IsModifier(usage)) return new(RoamRecordStep.Waiting);
        if (usage == RoamKeys.Escape && held == RoamMods.None) return new(RoamRecordStep.Cancel);
        var s = new RoamShortcut(held, usage);
        return current.Check(action, s) is { } why ? new(RoamRecordStep.Rejected, s, why) : new(RoamRecordStep.Done, s);
    }
}
