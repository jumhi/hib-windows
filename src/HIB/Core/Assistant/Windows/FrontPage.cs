// H.I.B on Windows (docs/SPACE.md §27): the page the browser in front shows. Its window's words say whether it is a private one, and the
// address bar is the first box to type in. Nothing is pressed or changed.
using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using HIB.Core.Everyday;

namespace HIB.Core.Assistant.Windows;

[SupportedOSPlatform("windows")]
public static class FrontPage
{
    static readonly AssistantUia s_uia = new();

    /// <summary>What that window is called for a screen reader, and what stands in its address bar.</summary>
    public static Task<(string Title, string Address)?> LookAsync(nint window) => s_uia.AddressAsync(window, TimeSpan.FromSeconds(1.2));

    static string? Browser(string process) => process.ToLowerInvariant() switch
    {
        "chrome" => "Chrome", "msedge" => "Edge", "firefox" => "Firefox", "brave" => "Brave", "opera" => "Opera", "vivaldi" => "Vivaldi", "zen" => "Zen", "librewolf" => "LibreWolf", _ => null,
    };

    public static async Task<(Uri Url, string Title, string App)?> ReadAsync()
    {
        try
        {
            var window = WindowsAssistantPlatform.GetForegroundWindow();
            if (window == 0 || WindowsAssistantPlatform.GetWindowThreadProcessId(window, out var pid) == 0) return null;
            using var process = Process.GetProcessById((int)pid);
            if (Browser(process.ProcessName) is not { } app) return null;
            if (await LookAsync(window).ConfigureAwait(false) is not { } seen) return null;
            // The window's own title leaves "Incognito" out in Chrome; what it tells a screen reader has it. Both are looked at.
            var title = seen.Title + " " + process.MainWindowTitle;
            return HandoffRules.Address(seen.Address) is { } url ? (url, title, app) : null;
        }
        catch { return null; }
    }
}
