// H.I.B Roam (docs/SPACE.md §12.8): your own shortcuts — stored in roam.json, handed to the platform's hotkey reader,
// and named in every text that says them (pills, statuses). Logged once when changed ("Roam: shortcut lock: Ctrl+Alt+K").
using System;
using System.Linq;

namespace HIB.Core.Roam;

public sealed partial class RoamEngine
{
    /// <summary>This PC's shortcuts.</summary>
    public RoamShortcuts Shortcuts => _store.Shortcuts;

    /// <summary>Raised (outside the engine's lock) after a shortcut changed.</summary>
    public event Action? ShortcutsChanged;

    void ApplyShortcuts()
    {
        var s = _store.Shortcuts;
        _platform.SetShortcuts(s);
        _controller.LeaveKeys = s.LockText;
    }

    /// <summary>Sets <paramref name="action"/>'s shortcut (null = its default). Returns why not (§12.8 rules), or null when done.</summary>
    public string? SetShortcut(RoamHotkey action, RoamShortcut? shortcut)
    {
        var current = _store.Shortcuts;
        if (shortcut is { } sc && current.Check(action, sc) is { } why) return why;
        Store(current.With(action, shortcut));
        return null;
    }

    /// <summary>"Reset all": every shortcut back to its default.</summary>
    public void ResetShortcuts() => Store(RoamShortcuts.Defaults);

    bool Store(RoamShortcuts next)
    {
        var before = _store.Shortcuts;
        if (!_store.SetShortcuts(next)) return false;
        foreach (var a in RoamShortcuts.Actions.Where(a => before.Get(a) != next.Get(a)))
            WriteLog($"Roam: shortcut {RoamShortcuts.Wire(a)}: {next.Get(a).Text}{(next.IsDefault(a) ? " (default)" : "")}");
        ApplyShortcuts();
        Locked(Recompute);
        try { ShortcutsChanged?.Invoke(); } catch { }
        return true;
    }

    /// <summary>§12.8: Settings is recording a new shortcut — the hook must not fire H.I.B actions meanwhile.</summary>
    public void PauseShortcuts(bool paused) => _platform.PauseHotkeys(paused);
}
