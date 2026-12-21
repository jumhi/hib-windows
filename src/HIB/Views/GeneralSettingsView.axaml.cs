using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using HIB.Services;
using HIB.ViewModels;

namespace HIB.Views;

public partial class GeneralSettingsView : UserControl
{
    TopLevel? _top;

    public GeneralSettingsView() => InitializeComponent();

    SettingsViewModel? Settings => (DataContext as GeneralSettingsViewModel)?.S;

    // SPACE.md §12.8: while a shortcut is being recorded, the keys this window receives are the new shortcut. Read on the
    // tunnel (before buttons, Tab focus moves or access keys see them); the hotkey hook is paused meanwhile.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top is null) return;
        _top.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _top.AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (_top is Window w) w.Deactivated += OnDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Settings?.CancelRecording(); // leaving the page keeps the old shortcut
        if (_top is not null)
        {
            _top.RemoveHandler(KeyDownEvent, OnKeyDown);
            _top.RemoveHandler(KeyUpEvent, OnKeyUp);
            if (_top is Window w) w.Deactivated -= OnDeactivated;
        }
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    void OnDeactivated(object? sender, System.EventArgs e) => Settings?.CancelRecording();

    void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Settings is not { IsRecordingShortcut: true } s) return;
        e.Handled = true;
        if (ShortcutKeys.Usage(e.PhysicalKey, e.Key) is { } usage) s.RecordKey(ShortcutKeys.Mods(e.KeyModifiers), usage);
    }

    void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (Settings is not { IsRecordingShortcut: true } s) return;
        e.Handled = true;
        if (ShortcutKeys.Usage(e.PhysicalKey, e.Key) is { } usage && HIB.Core.Roam.RoamKeyNames.IsModifier(usage))
            s.RecordModifiers(ShortcutKeys.Mods(e.KeyModifiers) & ~HIB.Core.Roam.RoamKeyNames.ModOf(usage));
    }
}
