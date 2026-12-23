// H.I.B: one monitor, two computers (docs/SPACE.md §18) — the pure rules, identical on every computer (the Mac runs the
// same ones): which input a computer uses on a shared monitor (DDC/CI VCP 0x60), what a read of that input means, which
// computer the monitor shows now, the next computer a switch goes to, the monitorSwitch message and the write limit.
// Talking to the monitor itself is behind IMonitorControl (Windows: Dxva2, Windows/WindowsMonitorControl.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Roam;

/// <summary>§18.2: the common VCP 0x60 input values (only the low byte counts) and their names.</summary>
public static class MonitorInputs
{
    public const int Unknown = 0, Vga1 = 0x01, Dvi1 = 0x03, DisplayPort1 = 0x0F, DisplayPort2 = 0x10, Hdmi1 = 0x11, Hdmi2 = 0x12, UsbC = 0x1B;

    /// <summary>What the Room's input picker offers.</summary>
    public static readonly IReadOnlyList<int> Common = new[] { Hdmi1, Hdmi2, DisplayPort1, DisplayPort2, UsbC, Vga1, Dvi1 };

    /// <summary>Only the low byte of a VCP 0x60 value counts; some monitors (a Lenovo L24e reads 0x41 on VGA 1) set bit 6
    /// on what they report, so a value 0x40–0x7F whose low 6 bits are a standard input is that input (§18.2).</summary>
    public static int Low(int value)
    {
        var b = value & 0xFF;
        return (b & 0xC0) == 0x40 && (b & 0x3F) is >= 0x01 and <= 0x1B ? b & 0x3F : b;
    }

    public static string Name(int value) => Low(value) switch
    {
        Vga1 => "VGA 1",
        Dvi1 => "DVI 1",
        DisplayPort1 => "DisplayPort 1",
        DisplayPort2 => "DisplayPort 2",
        Hdmi1 => "HDMI 1",
        Hdmi2 => "HDMI 2",
        UsbC => "USB-C",
        0 => "Unknown",
        var v => $"Input {v:X2}",
    };

    /// <summary>
    /// §18.2 guess from the connector (QueryDisplayConfig's DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY): HD15 → VGA 1, DVI → DVI 1,
    /// HDMI → HDMI 1, external DisplayPort → DisplayPort 1; anything else is unknown (0).
    /// </summary>
    /// <summary>The connector's name for the log ("VGA", "HDMI" …) from QueryDisplayConfig's output technology.</summary>
    public static string ConnectorName(uint tech) => tech switch
    {
        0 => "VGA",
        4 => "DVI",
        5 => "HDMI",
        10 => "DisplayPort",
        11 => "embedded DisplayPort",
        13 => "embedded UDI",
        0x80000000 => "internal",
        _ => $"other ({(int)tech})",
    };

    public static int FromOutputTechnology(uint tech) => tech switch
    {
        0 => Vga1,          // HD15
        4 => Dvi1,          // DVI
        5 => Hdmi1,         // HDMI
        10 => DisplayPort1, // DisplayPort (external)
        _ => Unknown,
    };
}

/// <summary>What one computer says about a shared monitor (ctlHello / screensInfo: <c>input</c>, <c>shown</c>).</summary>
public sealed record MonitorReport(string Computer, int Input, bool? Shown);

/// <summary>
/// §18.3 <c>monitorSwitch</c>: <c>{"monitor":"&lt;key&gt;","to":"&lt;computer id&gt;","at":&lt;ms&gt;}</c>, peer link, to every computer
/// that shares that monitor.
/// </summary>
public sealed record MonitorSwitch(string Monitor, string To, long At)
{
    public const string Type = "monitorSwitch";

    public JsonObject ToWire() => new() { ["monitor"] = Monitor, ["to"] = To, ["at"] = At };

    public static MonitorSwitch? Parse(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object || d.Str("monitor") is not { Length: > 0 } m || d.Str("to") is not { Length: > 0 } to) return null;
        var at = d.Double("at") is { } a && double.IsFinite(a) && a > 0 ? (long)a : 0;
        return new MonitorSwitch(m, to, at);
    }

    /// <summary>Newer than <paramref name="other"/> (a later <c>at</c>; null counts as older than anything).</summary>
    public bool IsNewerThan(MonitorSwitch? other) => other is null || At > other.At;
}

/// <summary>The §18.2 rules.</summary>
public static class MonitorLogic
{
    /// <summary>With nobody reporting <c>shown:true</c>, the newest switch decides for this long.</summary>
    public static readonly TimeSpan RecentSwitch = TimeSpan.FromMinutes(10);
    /// <summary>For this long after a switch (started here or received) its target wins outright.</summary>
    public static readonly TimeSpan FreshSwitch = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Which computer the monitor shows (every computer computes the same): for 4 s after the newest switch, its target outright; else
    /// the one reporting <c>shown:true</c>; if two or more do, the target of the newest switch when it is one of them (no time limit),
    /// else the lower computer id (UTF-8 bytes). Nobody reports true → the target of the newest switch if it is at most 10 minutes old,
    /// else null (unknown). <paramref name="switchAgeMs"/>: how long ago this computer started or received the newest switch — local
    /// time, never the sender's <c>at</c>.
    /// </summary>
    public static string? Shows(IReadOnlyList<MonitorReport> reports, MonitorSwitch? newest, long switchAgeMs)
    {
        string? Target() => newest is null ? null : reports.FirstOrDefault(r => SpaceIds.Same(r.Computer, newest.To))?.Computer ?? newest.To;
        if (newest is not null && switchAgeMs <= (long)FreshSwitch.TotalMilliseconds) return Target();
        var yes = reports.Where(r => r.Shown == true).Select(r => r.Computer).ToList();
        if (yes.Count == 1) return yes[0];
        if (yes.Count > 1)
        {
            if (newest is not null && yes.FirstOrDefault(c => SpaceIds.Same(c, newest.To)) is { } t) return t;
            return yes.OrderBy(c => c, Comparer<string>.Create(SpaceIds.Compare)).First();
        }
        // Two share it and one knows it isn't shown: then the other one is (its own graphics card may not be able to ask).
        if (reports.Count == 2 && reports.FirstOrDefault(r => r.Shown == false) is { } no && reports.First(r => r != no) is { Shown: null } other) return other.Computer;
        if (newest is not null && switchAgeMs <= (long)RecentSwitch.TotalMilliseconds) return Target();
        return null;
    }

    /// <summary>
    /// Two people (or two computers) switch at the same moment and the messages cross: the one with the lower <c>at</c> gives way, the same one
    /// on every computer. Only for two seconds: a computer that started again may have a slower clock, and it still has a say.
    /// </summary>
    public static bool GivesWay(MonitorSwitch got, MonitorSwitch known, TimeSpan knownFor)
        => knownFor <= Crossing && (got.At < known.At || got.At == known.At && SpaceIds.Compare(got.To, known.To) < 0);
    public static readonly TimeSpan Crossing = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A read of VCP 0x60 on this computer (§18.2). <paramref name="read"/> null (or 0) = it failed: input kept, shown unknown. The value
    /// is another sharing computer's known input → not shown. The user chose this computer's input and the value is something else →
    /// not shown (a third source). Otherwise it is this computer's input and it is shown.
    /// </summary>
    public static (int Learned, bool? Shown) Learn(int? read, int learned, int choice, IEnumerable<int> others)
    {
        if (read is not { } raw || MonitorInputs.Low(raw) == 0) return (learned, null);
        var v = MonitorInputs.Low(raw);
        if (others.Any(o => MonitorInputs.Low(o) == v && o != 0)) return (learned, false);
        if (choice != 0 && MonitorInputs.Low(choice) != v) return (learned, false);
        return (v, true);
    }

    /// <summary>This computer's input on a monitor: the user's choice, else what a read taught, else the connector's guess.</summary>
    public static int Effective(int choice, int learned, int guess) => choice != 0 ? choice : learned != 0 ? learned : guess;

    /// <summary>
    /// The computer a switch goes to (§18.3 hotkey, tray): the next one after the computer shown, in id order (UTF-8 bytes); with the
    /// shown computer unknown, the first one that isn't <paramref name="me"/>.
    /// </summary>
    public static string? Next(IReadOnlyList<string> computers, string? shows, string me)
    {
        var order = computers.OrderBy(c => c, Comparer<string>.Create(SpaceIds.Compare)).ToList();
        if (order.Count < 2) return null;
        var i = shows is null ? -1 : order.FindIndex(c => SpaceIds.Same(c, shows));
        if (i < 0) return order.FirstOrDefault(c => !SpaceIds.Same(c, me)) ?? order[0];
        return order[(i + 1) % order.Count];
    }

    /// <summary>The serial part of a key is all zeros.</summary>
    public static bool NoSerial(string key) => Parts(key) is { } p && p.Serial.Trim('0').Length == 0;

    /// <summary>A key's manufacturer (three letters) and serial (8 hex digits), or null when it isn't a key.</summary>
    public static (string Maker, string Serial)? Parts(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var parts = key.Split('-');
        if (parts.Length != 3 || parts[0].Length != 3 || parts[2].Length == 0) return null;
        return (parts[0].ToUpperInvariant(), parts[2].ToUpperInvariant());
    }

    /// <summary>
    /// §18.1 (2026-12-21): is a screen another computer reports (<paramref name="theirKey"/>, <paramref name="theirName"/>) the same
    /// physical monitor as this one? A monitor gives each input its own EDID (the VGA copy may carry another product code), so: the same
    /// manufacturer, and either both serials non-zero and equal, or the friendly names equal (trimmed, case ignored, not empty).
    /// </summary>
    public static bool SameMonitor(string? myKey, string myName, string? theirKey, string theirName)
    {
        if (Parts(myKey) is not { } a || Parts(theirKey) is not { } b || a.Maker != b.Maker) return false;
        if (a.Serial.Trim('0').Length > 0 && a.Serial == b.Serial) return true;
        var n = (myName ?? "").Trim();
        return n.Length > 0 && string.Equals(n, (theirName ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>§18.3: at most one write per monitor per 500 ms. Not thread-safe on its own.</summary>
public sealed class MonitorWriteLimiter
{
    public static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(500);

    readonly Dictionary<string, DateTime> _last = new(StringComparer.Ordinal);

    /// <summary>How long a write to <paramref name="monitor"/> must wait now (zero = go).</summary>
    public TimeSpan Wait(string monitor, DateTime now)
    {
        if (!_last.TryGetValue(monitor, out var last)) return TimeSpan.Zero;
        var left = last + Gap - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    public void Wrote(string monitor, DateTime now) => _last[monitor] = now;
}

/// <summary>
/// Talks to monitors over DDC/CI (§18.3): reads and writes VCP 0x60 (input source) of the monitor with this §18.1 key. Calls can take
/// 50–200 ms: never on the UI thread or under the Roam lock.
/// </summary>
public interface IMonitorControl : IDisposable
{
    /// <summary>False where DDC/CI isn't possible at all (not Windows).</summary>
    bool IsAvailable { get; }
    /// <summary>The monitor's current input (VCP 0x60, low byte), or null when it didn't answer.</summary>
    int? ReadInput(string monitor);
    /// <summary>Sets the monitor's input; false when it didn't take it.</summary>
    bool WriteInput(string monitor, int value);
}

/// <summary>No DDC/CI (the macOS dev box, tests that don't need it).</summary>
public sealed class NullMonitorControl : IMonitorControl
{
    public bool IsAvailable => false;
    public int? ReadInput(string monitor) => null;
    public bool WriteInput(string monitor, int value) => false;
    public void Dispose() { }
}

public static class MonitorControls
{
    /// <summary>Windows: Dxva2 (HIB_DDC=0 turns it off). Elsewhere: nothing.</summary>
    public static IMonitorControl CreateDefault()
    {
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("HIB_DDC") is not ("0" or "false"))
        {
            try { return new Windows.WindowsMonitorControl(); }
            catch { /* fall through */ }
        }
        return new NullMonitorControl();
    }
}

/// <summary>How far a change of the monitor is (§18.7).</summary>
public enum MonitorTurn { Working, Done, Failed }
/// <summary>What to tell the person at this PC. Screen: the one that changes, where nobody would see it.</summary>
public sealed record MonitorNews(string Text, MonitorTurn Turn, string? Screen);

/// <summary>
/// Reads come every second. One odd answer must not send the mouse somewhere, and one missing answer must not unsettle anything.
/// The same rules as the Mac's MonitorWatch.
/// </summary>
public sealed class MonitorWatch
{
    public enum Take { Use, Again, Ignore }
    /// <summary>A switch made by H.I.B explains a change this long afterwards.</summary>
    public static readonly TimeSpan Explained = TimeSpan.FromSeconds(8);
    readonly Dictionary<string, int> _good = new(StringComparer.Ordinal), _held = new(StringComparer.Ordinal), _misses = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _shown = new(StringComparer.Ordinal);

    /// <summary>A new value counts once it was read twice; no answer counts after three times.</summary>
    public Take Read(string key, int? value)
    {
        var v = value is { } raw ? MonitorInputs.Low(raw) : 0;
        if (v == 0)
        {
            _held.Remove(key);
            var n = _misses[key] = _misses.GetValueOrDefault(key) + 1;
            return _good.ContainsKey(key) && n < 3 ? Take.Ignore : Take.Use;
        }
        _misses[key] = 0;
        if (!_good.TryGetValue(key, out var g) || g == v || _held.GetValueOrDefault(key) == v) { _good[key] = v; _held.Remove(key); return Take.Use; }
        _held[key] = v;
        return Take.Again;
    }

    /// <summary>The monitor shows another computer than before, and it wasn't H.I.B that switched it: a hand on its button.</summary>
    public bool Turned(string key, string? to, TimeSpan? sinceSwitch)
    {
        if (to is null) return false;
        var had = _shown.TryGetValue(key, out var old);
        _shown[key] = to;
        return had && !SpaceIds.Same(old!, to) && (sinceSwitch is not { } ago || ago > Explained);
    }
}
