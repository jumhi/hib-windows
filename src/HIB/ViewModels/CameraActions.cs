using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HIB.Core.Phone;
using HIB.Core.Space;
using HIB.Services;

namespace HIB.ViewModels;

/// <summary>"Take a picture" and "Send a file…" (SPACE.md §19.3), the same words in the tray menu and in the app.</summary>
public static class CameraActions
{
    public const string TakeText = "Take a picture";
    public const string SendText = "Send a file…";

    /// <summary>Opens the phone's camera for this PC, or closes it when it is open for this PC.</summary>
    public static Task ToggleAsync(AppController app)
        => app.Core.Camera.IsWaiting ? app.Core.Camera.CancelAsync() : app.Core.Camera.TakePictureAsync();

    /// <summary>The tray item: what it does, what it waits for, or why it's greyed.</summary>
    public static string TrayText(PhoneCamera camera)
        => camera.Unavailable is { } why ? $"{TakeText} ({Lower(why)})"
            : camera.Status is { } status ? $"{status} (close it)" : TakeText;

    public static string Tip(PhoneCamera camera)
        => camera.Unavailable is { } why ? $"{TakeText}: {Lower(why)}"
            : camera.Status is { } status ? status
            : "Take a picture with your phone. It lands here and on the clipboard.";

    /// <summary>One "Send a file…" per device that can take one: with several, each says who gets it. Greyed with the reason when none can.</summary>
    public static IReadOnlyList<(string Header, SpaceDevice? Device)> SendEntries(IEnumerable<SpaceDevice> devices)
    {
        var ready = devices.Where(d => d.CanReceive).OrderByDescending(d => d.IsPhone).ToList();
        if (ready.Count == 0) return new[] { ($"Send a file ({Lower(PhoneCamera.NoPhoneText)})", (SpaceDevice?)null) };
        if (ready.Count == 1 && ready[0].IsPhone) return new[] { (SendText, (SpaceDevice?)ready[0]) };
        return ready.Select(d => ($"Send a file to {d.Name}…", (SpaceDevice?)d)).ToList();
    }

    public static async Task SendFileAsync(AppController app, string deviceId)
    {
        app.ShowMainWindow(); // the file picker belongs to a window
        var device = app.Core.Space.Devices.FirstOrDefault(d => d.Id == deviceId);
        if (device is null) return;
        var paths = await SpaceActions.PickFilesAsync(app, "Send to " + device.Name);
        if (paths.Count > 0) await SpaceActions.SendFilesAsync(app, device, paths);
    }

    static string Lower(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
