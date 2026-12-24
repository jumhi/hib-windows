// H.I.B on Windows (docs/SPACE.md §34): what an app that plays is called, from the name Windows knows it by. Pure.
using System;
using System.Linq;

namespace HIB.Core.Music;

public static class MusicWords
{
    static readonly (string Has, string Name)[] Known =
    [
        ("msedge", "Edge"), ("microsoftedge", "Edge"), ("chrome", "Chrome"), ("brave", "Brave"), ("firefox", "Firefox"), ("308046b0af4a39cb", "Firefox"), ("opera", "Opera"), ("vivaldi", "Vivaldi"), ("librewolf", "LibreWolf"), ("zen", "Zen"),
        ("spotify", "Spotify"), ("lahn", "Lahn"), ("zunemusic", "Media Player"), ("zunevideo", "Movies & TV"), ("applemusic", "Apple Music"), ("itunes", "iTunes"), ("vlc", "VLC"), ("tidal", "TIDAL"), ("foobar", "foobar2000"),
    ];
    static readonly string[] Browsers = ["Chrome", "Edge", "Firefox", "Brave", "Opera", "Vivaldi", "Zen", "LibreWolf"];

    public static string App(string id)
    {
        var low = id.ToLowerInvariant();
        foreach (var (has, name) in Known) if (has == "zen" ? low is "zen" or "zen.exe" || low.StartsWith("zen-", StringComparison.Ordinal) : low.Contains(has)) return name;
        // Package_hash!App, a path, or just Something.exe.
        var s = id;
        if (s.IndexOf('!') is var bang and > 0) s = s[(bang + 1)..] is { Length: > 0 } app && !app.Equals("App", StringComparison.OrdinalIgnoreCase) ? app : s[..bang].Split('_')[0];
        s = s.Split('\\', '/')[^1];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        s = s.Split('.').LastOrDefault(p => p.Length > 1) ?? s;
        return s.Length is 0 or > 40 ? "Music" : char.ToUpperInvariant(s[0]) + s[1..];
    }
    public static bool IsBrowser(string app) => Browsers.Contains(app);

    /// <summary>The page in front is the one that plays: its window's words begin with, or have, the song's title.</summary>
    public static bool IsPage(string window, string title) => title.Length > 1 && window.Contains(title, StringComparison.OrdinalIgnoreCase);
}
