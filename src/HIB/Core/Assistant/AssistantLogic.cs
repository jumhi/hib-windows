// H.I.B "The assistant can use every computer" (docs/SPACE.md §20), without anything that touches the system: key names,
// picture pixels to desktop pixels, one run at a time, waiting for real hands, which app someone means, which pages may be
// opened, and the lines that describe what's on screen.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HIB.Core.Remote;
using HIB.Core.Roam;

namespace HIB.Core.Assistant;

/// <summary><c>agentDid.error</c> (§20.1), and two of the asking side's own: "away" and "update".</summary>
public static class AssistantError
{
    public const string Off = "off", Busy = "busy", Locked = "locked", Permission = "permission", Stopped = "stopped",
        Secure = "secure", NotFound = "notFound", Failed = "failed";
    /// <summary>Not on the wire: no direct link to that computer (or it went away while it was asked).</summary>
    public const string Away = "away";
    /// <summary>Not on the wire: H.I.B there is too old to know §20.</summary>
    public const string Update = "update";
}

public static class AssistantOps
{
    static readonly HashSet<string> Known = new(StringComparer.Ordinal)
        { "ableFind", "ableState", "ableDo", "begin", "look", "apps", "open", "click", "drag", "scroll", "type", "press", "end", "what", "files", "give", "openFile", "showFile", "copyFile", "folder", "read", "write", "arrange", "picture", "script" };

    /// <summary>The op for the log line: never what a sender made up.</summary>
    public static string ForLog(string op) => Known.Contains(op) ? op : "?";
}

// ---------------------------------------------------------------- keys

/// <summary>"ctrl+shift+t" → HID usages (§20.1). <c>cmd</c> means Ctrl here; <c>win</c> is the Windows key.</summary>
public static class AssistantKeys
{
    static readonly Dictionary<string, string> Same = new(StringComparer.Ordinal)
    {
        ["command"] = "cmd", ["⌘"] = "cmd", ["super"] = "win", ["meta"] = "win", ["windows"] = "win",
        ["option"] = "alt", ["opt"] = "alt", ["⌥"] = "alt", ["control"] = "ctrl", ["⌃"] = "ctrl", ["⇧"] = "shift",
        ["return"] = "enter", ["escape"] = "esc", ["del"] = "delete", ["pgup"] = "pageup", ["pgdn"] = "pagedown", ["plus"] = "=",
    };

    static readonly Dictionary<string, int> Modifiers = new(StringComparer.Ordinal)
    {
        ["ctrl"] = RoamKeys.LeftCtrl, ["cmd"] = RoamKeys.LeftCtrl, ["shift"] = RoamKeys.LeftShift, ["alt"] = RoamKeys.LeftAlt, ["win"] = RoamKeys.LeftGui,
    };

    static readonly Dictionary<string, int> Keys = Build();

    static Dictionary<string, int> Build()
    {
        var k = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["enter"] = 0x28, ["esc"] = 0x29, ["backspace"] = 0x2A, ["tab"] = 0x2B, ["space"] = 0x2C,
            ["-"] = 0x2D, ["="] = 0x2E, ["["] = 0x2F, ["]"] = 0x30, ["\\"] = 0x31, [";"] = 0x33, ["'"] = 0x34, ["`"] = 0x35,
            [","] = 0x36, ["."] = 0x37, ["/"] = 0x38,
            ["home"] = 0x4A, ["pageup"] = 0x4B, ["delete"] = 0x4C, ["end"] = 0x4D, ["pagedown"] = 0x4E,
            ["right"] = 0x4F, ["left"] = 0x50, ["down"] = 0x51, ["up"] = 0x52,
        };
        for (var i = 0; i < 26; i++) k[((char)('a' + i)).ToString()] = 0x04 + i;
        for (var i = 1; i <= 9; i++) k[i.ToString(CultureInfo.InvariantCulture)] = 0x1D + i;
        k["0"] = 0x27;
        for (var i = 1; i <= 12; i++) k["f" + i] = 0x39 + i;
        return k;
    }

    /// <summary>What to hold and which key to press; null when any part isn't a key. A modifier alone ("win") is a key too.</summary>
    public static (IReadOnlyList<int> Hold, int Key)? Parse(string? said)
    {
        if (string.IsNullOrWhiteSpace(said) || said.Length > 64) return null;
        var text = said.Trim().ToLowerInvariant();
        if (text.EndsWith("++", StringComparison.Ordinal)) text = text[..^1] + "plus"; // "ctrl++" is zoom in
        var parts = text.Split('+').Select(p => p.Trim()).Select(p => Same.GetValueOrDefault(p, p)).ToList();
        var hold = new List<int>();
        foreach (var p in parts.Take(parts.Count - 1))
        {
            if (!Modifiers.TryGetValue(p, out var m)) return null;
            if (!hold.Contains(m)) hold.Add(m);
        }
        if (Keys.TryGetValue(parts[^1], out var key)) return (hold, key);
        return hold.Count == 0 && Modifiers.TryGetValue(parts[^1], out var alone) ? (hold, alone) : null;
    }

    /// <summary>Would this key put a character into the focused field? (Never into a password field.)</summary>
    public static bool Types(IReadOnlyList<int> hold, int key)
        => (key is (>= 0x04 and <= 0x27) or (>= 0x2C and <= 0x38)) && !hold.Any(h => h is RoamKeys.LeftCtrl or RoamKeys.LeftAlt or RoamKeys.LeftGui);
}

// ---------------------------------------------------------------- pixels

/// <summary>A monitor in physical desktop pixels (origins may be negative).</summary>
public sealed record AssistantDisplay(string Id, PixelBox Bounds, bool Main);

/// <summary>The last picture of a run: which display it shows and its size in pixels.</summary>
public sealed record AssistantPicture(AssistantDisplay Display, int W, int H)
{
    /// <summary>A point in the picture → the desktop pixel it shows, never outside that display; null when it isn't a number.</summary>
    public (int X, int Y)? ToDesktop(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || W <= 0 || H <= 0 || Display.Bounds.IsEmpty) return null;
        var b = Display.Bounds;
        return (Math.Clamp(b.X + (int)Math.Floor(Math.Clamp(x / W, 0, 1) * b.W), b.X, b.Right - 1),
                Math.Clamp(b.Y + (int)Math.Floor(Math.Clamp(y / H, 0, 1) * b.H), b.Y, b.Bottom - 1));
    }

    /// <summary>A desktop pixel → the picture, or null when it is on another display.</summary>
    public (int X, int Y)? ToPicture(double x, double y)
    {
        var b = Display.Bounds;
        if (b.IsEmpty || x < b.X || y < b.Y || x >= b.Right || y >= b.Bottom) return null;
        return ((int)Math.Floor((x - b.X) * W / b.W), (int)Math.Floor((y - b.Y) * H / b.H));
    }
}

public static class AssistantDisplays
{
    /// <summary>The display most of the front window is on, else the main one.</summary>
    public static AssistantDisplay? Pick(PixelBox? window, IReadOnlyList<AssistantDisplay> all)
    {
        var main = all.FirstOrDefault(d => d.Main) ?? all.FirstOrDefault();
        if (window is not { IsEmpty: false } w || all.Count == 0) return main;
        static long Area(PixelBox a, PixelBox b)
            => Math.Max(0L, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) * Math.Max(0L, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));
        var best = all.MaxBy(d => Area(d.Bounds, w))!;
        return Area(best.Bounds, w) > 0 ? best : main;
    }

    public const int MinWidth = 640, MaxWidth = 1920, DefaultWidth = 1280;

    /// <summary>The picture's size: at most <paramref name="maxW"/> wide (640…1920), never enlarged.</summary>
    public static (int W, int H) PictureSize(PixelBox display, int? maxW)
        => RemoteViewMath.OutputSize(display.W, display.H, Math.Clamp(maxW ?? DefaultWidth, MinWidth, MaxWidth), 0);
}

// ---------------------------------------------------------------- one run at a time

/// <summary>One task at a time, until it ends, is stopped, or goes quiet (90 s). Its owner is the computer that began it.</summary>
public sealed class AssistantRunGate
{
    const int Remembered = 50;
    readonly TimeSpan _quiet;
    readonly LinkedList<(string Owner, string Run)> _stopped = new();
    (string Owner, string Run)? _run;
    DateTime _last;

    public AssistantRunGate(TimeSpan quiet) => _quiet = quiet;

    public (string Owner, string Run)? Current => _run;

    /// <summary>Null when it may go on, else the error.</summary>
    public string? Begin(string owner, string run, DateTime now)
    {
        var me = (owner, run);
        if (_stopped.Contains(me)) return AssistantError.Stopped;
        if (_run is { } r && r != me && now - _last < _quiet) return AssistantError.Busy;
        _run = me;
        _last = now;
        return null;
    }

    public string? Use(string owner, string run, DateTime now)
    {
        var me = (owner, run);
        if (_stopped.Contains(me)) return AssistantError.Stopped;
        if (_run is not { } r) return AssistantError.Failed;
        if (r != me) return AssistantError.Busy;
        _last = now;
        return null;
    }

    public bool End(string owner, string run)
    {
        if (_run != (owner, run)) return false;
        _run = null;
        return true;
    }

    /// <summary>The person pressed Stop: every later op of this run answers <c>stopped</c>.</summary>
    public bool Stop()
    {
        if (_run is not { } r) return false;
        _stopped.AddLast(r);
        while (_stopped.Count > Remembered) _stopped.RemoveFirst();
        _run = null;
        return true;
    }

    public bool WasStopped(string owner, string run) => _stopped.Contains((owner, run));

    public bool Expire(DateTime now)
    {
        if (_run is null || now - _last < _quiet) return false;
        _run = null;
        return true;
    }
}

// ---------------------------------------------------------------- apps and pages

/// <summary>An installed app: its name and the id Windows starts it by (never a path a caller could choose).</summary>
public sealed record InstalledApp(string Name, string LaunchId, string? ExePath = null);

/// <summary>A window on the taskbar: whose it is and what it's called. <see cref="Handle"/> is the platform's own.</summary>
public sealed record AssistantWindow(nint Handle, string Title, string? ExePath, string? AppId, string? ProcessName, PixelBox Box, bool Front);

/// <summary>One line of <c>apps</c>: an installed app, or one that only runs.</summary>
public sealed record AssistantApp(string Name, bool Running, bool Front, IReadOnlyList<AssistantWindow> Windows, InstalledApp? Installed);

public static class AssistantApps
{
    public const int MaxListed = 80;
    const int MaxWindows = 8;

    /// <summary>
    /// Installed apps and what runs, as one list: running ones first, then by name. A window belongs to the installed app
    /// with its app id, else its program file, else it is listed by its own program's name.
    /// </summary>
    public static IReadOnlyList<AssistantApp> Merge(IReadOnlyList<InstalledApp> installed, IReadOnlyList<AssistantWindow> windows)
    {
        var byId = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var byExe = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in installed)
        {
            byId.TryAdd(a.LaunchId, a);
            // Several shortcuts can start one program ("Word", "Word (Safe Mode)"): the shortest name is the app.
            if (a.ExePath is { Length: > 0 } exe && (!byExe.TryGetValue(exe, out var known) || a.Name.Length < known.Name.Length)) byExe[exe] = a;
        }
        var groups = new Dictionary<string, (InstalledApp? App, List<AssistantWindow> Windows)>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in windows)
        {
            InstalledApp? app = null;
            if (w.AppId is { Length: > 0 } id) byId.TryGetValue(id, out app);
            if (app is null && w.ExePath is { Length: > 0 } exe) byExe.TryGetValue(exe, out app);
            var name = app?.Name ?? (w.ProcessName is { Length: > 0 } p ? p : w.Title);
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!groups.TryGetValue(name, out var g)) groups[name] = g = (app, new List<AssistantWindow>());
            g.Windows.Add(w);
        }
        var result = groups.Select(g => new AssistantApp(g.Key, true, g.Value.Windows.Any(w => w.Front), g.Value.Windows, g.Value.App)).ToList();
        var seen = new HashSet<string>(groups.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var a in installed)
            if (seen.Add(a.Name)) result.Add(new AssistantApp(a.Name, false, false, Array.Empty<AssistantWindow>(), a));
        return result.OrderBy(a => a.Running ? 0 : 1).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static IReadOnlyList<AssistantApp> Find(IReadOnlyList<AssistantApp> all, string? query)
    {
        var q = (query ?? "").Trim();
        return (q.Length == 0 ? all : all.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                                    || a.Windows.Any(w => w.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase))))
            .Take(MaxListed).ToList();
    }

    /// <summary>The app someone means, or null when none has that name. "WhatsApp" is never "WhatsApp Business" when both are there.</summary>
    public static AssistantApp? Match(string? said, IReadOnlyList<AssistantApp> all)
    {
        var s = Plain(said);
        if (s.Length == 0) return null;
        return all.FirstOrDefault(a => Plain(a.Name) == s)
               ?? all.Where(a => Plain(a.Name) is var n && (n.StartsWith(s, StringComparison.Ordinal) || (s.Length > 3 && n.Contains(s, StringComparison.Ordinal))))
                   .OrderBy(a => a.Name.Length).ThenBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault();
    }

    static string Plain(string? s) => new((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static IReadOnlyList<string> Titles(AssistantApp a)
        => a.Windows.Select(w => w.Title).Where(t => !string.IsNullOrWhiteSpace(t)).Take(MaxWindows).Select(t => Shorten(t, 120)).ToList();

    /// <summary>
    /// What the Start menu lists but isn't an app to open: uninstallers, manuals and links. (Those that stay are opened by
    /// their id only.)
    /// </summary>
    public static bool IsOpenable(string? name, string? launchId, string? target)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(launchId)) return false;
        if (launchId.Contains("://", StringComparison.Ordinal)) return false;
        if (name.StartsWith("uninstall", StringComparison.OrdinalIgnoreCase) || name.EndsWith("uninstall", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(target)) return true; // a Store app, or one with its own id
        var dot = target.LastIndexOf('.');
        return dot < 0 || target[dot..].ToLowerInvariant() is ".exe" or ".msc" or ".cpl" or ".appref-ms";
    }

    internal static string Shorten(string s, int max)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        if (s.Length <= max) return s;
        var cut = char.IsHighSurrogate(s[max - 2]) ? max - 2 : max - 1;
        return s[..cut] + "…";
    }
}

public static class AssistantPages
{
    /// <summary>A web page's address, or null: only http and https, never a file, another app's link or one with a login in it.</summary>
    public static string? Parse(string? said)
    {
        var s = (said ?? "").Trim();
        if (s.Length is 0 or > 4096 || s.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        if (u.UserInfo.Length > 0 || u.Host.Length == 0) return null;
        if (!u.Host.Contains('.') && !u.Host.Contains(':') && u.Host != "localhost") return null;
        return u.AbsoluteUri;
    }
}

// ---------------------------------------------------------------- what's on screen

/// <summary>Something UI Automation knows about: its control type id, its name and where it is (desktop pixels).</summary>
public readonly record struct ScreenElement(int ControlType, string Name, PixelBox Box, bool Enabled = true);

public static class AssistantElements
{
    public const int Max = 150;

    internal static string? Role(int type) => type switch
    {
        50000 => "button", 50002 => "checkbox", 50003 => "dropdown", 50004 => "field", 50005 => "link", 50007 => "item", 50011 => "menu",
        50013 => "option", 50015 => "slider", 50016 => "number", 50019 => "tab", 50024 => "item", 50029 => "row", 50031 => "button",
        50030 => "document", 50020 => "text", 50006 => "image", 50035 => "column",
        _ => null,
    };

    /// <summary>Fields to write in, a document among them: what is written there is never a button's name.</summary>
    internal static bool IsField(int type) => type is 50004 or 50003 or 50030;
    /// <summary>The window and its panes: beyond them there's no button to find.</summary>
    internal static bool IsAround(int type) => type is 50032 or 50033 or 50030 or 50021;
    /// <summary>Has a name that says what a press on it does. With the focus only real buttons do: Enter in a list opens a line.</summary>
    internal static bool IsPressed(int type, bool focused)
        => type is 50000 or 50005 or 50011 or 50031 || !focused && type is 50002 or 50013 or 50007 or 50019 or 50024 or 50029 or 50020 or 50006;

    /// <summary>A search field or an address bar, by its own name.</summary>
    internal static bool LooksUp(string? name, string? id)
        => new[] { "search", "address", "url", "omnibox", "query", "بحث" }.Any(w => (name ?? "").Contains(w, StringComparison.OrdinalIgnoreCase) || (id ?? "").Contains(w, StringComparison.OrdinalIgnoreCase))
           && !(name ?? "").Contains("mail", StringComparison.OrdinalIgnoreCase); // "Email address" isn't one

    static bool IsPlain(int type) => type is 50020 or 50006 or 50030;

    /// <summary>
    /// The way up from what is under the pointer to the button it belongs to. A browser names the words on a button first, as mere text: what is
    /// pressed is the button around them.
    /// </summary>
    internal sealed class Climb
    {
        public string Label { get; private set; } = "";
        public string Role { get; private set; } = "";

        /// <summary>One more on the way, one that <see cref="IsPressed"/>. True: that's it.</summary>
        public bool Meets(int type, string? name)
        {
            var plain = IsPlain(type);
            if (!string.IsNullOrWhiteSpace(name) && (Label.Length == 0 || !plain)) Label = name.Trim();
            if (Label.Length == 0) return false; // an icon without words: the button may have them
            if (Role.Length == 0 || !plain) Role = AssistantElements.Role(type) ?? "";
            return !plain;
        }
    }

    /// <summary>
    /// Lines <c>role "name" x,y</c> with centres in picture pixels: what can be pressed first, then plain text, at most 150.
    /// Things without a name, off the picture or too small are left out.
    /// </summary>
    public static IReadOnlyList<string>? Lines(IEnumerable<ScreenElement> elements, AssistantPicture picture)
    {
        var lines = new List<(bool Plain, string Line)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in elements)
        {
            if (Role(e.ControlType) is not { } role || e.Box.W < 2 || e.Box.H < 2) continue;
            var name = AssistantApps.Shorten(e.Name ?? "", 80).Replace('"', '\'');
            if (name.Length == 0 && e.ControlType != 50004) continue; // an unnamed field still matters
            if (picture.ToPicture(e.Box.X + e.Box.W / 2.0, e.Box.Y + e.Box.H / 2.0) is not { } at) continue;
            var line = string.Create(CultureInfo.InvariantCulture, $"{role} \"{name}\" {at.X},{at.Y}{(e.Enabled ? "" : " (off)")}");
            if (seen.Add(line)) lines.Add((IsPlain(e.ControlType), line));
        }
        if (lines.Count == 0) return null;
        return lines.OrderBy(l => l.Plain).Take(Max).Select(l => l.Line).ToList();
    }
}

public static class AssistantText
{
    public const int MaxChars = 20_000;
    const int Piece = 40;

    /// <summary>
    /// Text in pieces, so a Stop or a hand on the keyboard counts between them. A piece ends after Enter or Tab: the focus
    /// may move there (perhaps into a password field). Never inside a surrogate pair.
    /// </summary>
    public static IEnumerable<string> Pieces(string text)
    {
        text = text.ReplaceLineEndings("\n");
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var moves = text[i] is '\n' or '\t';
            if (!moves && (i - start + 1 < Piece || char.IsHighSurrogate(text[i]))) continue;
            yield return text[start..(i + 1)];
            start = i + 1;
        }
        if (start < text.Length) yield return text[start..];
    }

    public static bool MovesFocus(string piece) => piece.Length > 0 && piece[^1] is ('\n' or '\t');
}
