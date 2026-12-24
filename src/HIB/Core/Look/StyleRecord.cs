// H.I.B (docs/SPACE.md §32): the look, shared. One record for all devices of a person: which landscape, where everything stands, what isn't
// shown, how each one acts. Pure rules, the same cases on every platform (docs/style-vectors.json).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Space;

namespace HIB.Core.Look;

/// <summary>One choice: its value as it came, when it was made and on which device.</summary>
public sealed record StyleField(JsonElement V, long T, string By)
{
    public JsonObject ToWire() => new() { ["v"] = V.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(V.GetRawText()), ["t"] = T, ["by"] = By };
}

public static class StyleRules
{
    public const long LastTime = 4102444800000, FirstNow = 1735689600000; // the year 2100; the year 2025
    public const int MostFields = 400, MostBytes = 64 * 1024, MostKey = 160;
    public static readonly TimeSpan Forgets = TimeSpan.FromDays(180);

    /// <summary>A–Z small, everything else as it is.</summary>
    public static string Small(string id) => string.Create(id.Length, id, (to, from) => { for (var i = 0; i < to.Length; i++) to[i] = from[i] is >= 'A' and <= 'Z' and var c ? (char)(c + 32) : from[i]; });
    public static string Stand(string device) => "stand." + Small(device);
    public static string Hide(string device) => "hide." + Small(device);
    public static string Act(string what, string device) => $"act.{what}.{Small(device)}";
    /// <summary>The device a key is about: everything after the first dot (after the second for <c>act</c>), or null.</summary>
    public static string? Device(string key)
    {
        var from = key.StartsWith("act.", StringComparison.Ordinal) ? key.IndexOf('.', 4) : key.StartsWith("stand.", StringComparison.Ordinal) || key.StartsWith("hide.", StringComparison.Ordinal) ? key.IndexOf('.') : -1;
        return from < 0 || from + 1 >= key.Length ? null : key[(from + 1)..];
    }

    static bool Plain(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False => true,
        JsonValueKind.Number => v.TryGetInt64(out _),
        JsonValueKind.String => v.GetString()!.Length <= 64,
        _ => false,
    };

    static StyleField? Field(string key, JsonElement f)
    {
        if (key.Length is 0 or > MostKey || f.ValueKind != JsonValueKind.Object) return null;
        if (!f.TryGetProperty("v", out var v) || !(Plain(v) || v.ValueKind == JsonValueKind.Object && v.EnumerateObject().Count() <= 8 && v.EnumerateObject().All(p => p.Name.Length <= 64 && Plain(p.Value)))) return null;
        if (!f.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.Number || !t.TryGetInt64(out var at) || at is < 1 or > LastTime) return null;
        if (!f.TryGetProperty("by", out var by) || by.ValueKind != JsonValueKind.String || by.GetString() is not { Length: >= 1 and <= 100 } who) return null;
        return new(v.Clone(), at, who);
    }

    /// <summary>The good fields; a broken one is left out by itself.</summary>
    public static Dictionary<string, StyleField> Fields(JsonElement set)
    {
        var all = new Dictionary<string, StyleField>(StringComparer.Ordinal);
        if (set.ValueKind != JsonValueKind.Object) return all;
        foreach (var p in set.EnumerateObject()) if (Field(p.Name, p.Value) is { } f) all[p.Name] = f;
        return all;
    }

    /// <summary>What a <c>style</c> message says, or null when it isn't one.</summary>
    public static (Dictionary<string, StyleField> Set, long? Now)? Read(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !(v.GetDouble() >= 1)) return null;
        if (Encoding.UTF8.GetByteCount(data.GetRawText()) > MostBytes || !data.TryGetProperty("set", out var set) || set.ValueKind != JsonValueKind.Object) return null;
        return (Fields(set), data.TryGetProperty("now", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var now) ? now : null);
    }

    /// <summary>The higher time counts; at the same time the lower device, by its UTF-8 bytes. The same change again is nothing new.</summary>
    public static bool Wins(StyleField next, StyleField? had) => had is null || next.T > had.T || next.T == had.T && SpaceIds.Compare(next.By, had.By) < 0;

    /// <summary>Takes over what is newer, field by field; returns the keys that go on to the other links.</summary>
    public static List<string> Merge(Dictionary<string, StyleField> mine, IReadOnlyDictionary<string, StyleField> get)
    {
        var pass = new List<string>();
        foreach (var (key, f) in get)
        {
            if (!Wins(f, mine.GetValueOrDefault(key)) || !MakeRoom(mine, key)) continue;
            mine[key] = f;
            pass.Add(key);
        }
        return pass;
    }

    /// <summary>Full: the oldest one that only says "as if never chosen" goes. Without one there is no room.</summary>
    public static bool MakeRoom(Dictionary<string, StyleField> set, string key)
    {
        if (set.ContainsKey(key) || set.Count < MostFields) return true;
        var oldest = set.Where(p => p.Value.V.ValueKind == JsonValueKind.Null).OrderBy(p => p.Value.T).Select(p => p.Key).FirstOrDefault();
        return oldest is not null && set.Remove(oldest);
    }

    /// <summary>When a change made here was made: always after what the person saw then, however wrong a clock is.</summary>
    public static long Stamp(long clock, long skew, long? had) => Math.Max(clock + skew, had is { } h ? h + 1 : long.MinValue);

    /// <summary>How far this computer's clock is from the phone's: under two seconds of difference to what is known is only the network.</summary>
    public static long Skew(long clock, long now, long had) => now is < FirstNow or > LastTime || Math.Abs(now - clock - had) < 2000 ? had : now - clock;
}

/// <summary>§32.6: how a device moves when something happens at it.</summary>
public static class Acts
{
    public const string Message = "message", Call = "call", File = "file", Music = "music", Low = "low", Press = "press", Everyone = "*";
    public static readonly IReadOnlyList<string> Events = [Message, Call, File, Music, Low, Press];

    public static IReadOnlyList<string> Choices(string what) => what switch
    {
        Message => ["none", "glow", "nod", "hop", "shake", "buzz", "note"],
        Call => ["none", "glow", "ring"],
        File => ["none", "glow", "nod", "catch"],
        Music => ["none", "glow", "breathe"],
        Low => ["none", "glow", "dim"],
        Press => ["forward", "lift", "still"],
        _ => [],
    };

    public static string Usual(string what, bool phone) => what switch { Message => phone ? "buzz" : "nod", Call => phone ? "ring" : "glow", File => "catch", Music => "breathe", Low => "dim", _ => "forward" };

    /// <summary>This device's own choice, else the one for all, else the usual. A choice this H.I.B doesn't know counts as none made.</summary>
    /// <param name="chosen">The value of a key, or null.</param>
    public static string Of(string what, string device, Func<string, string?> chosen)
    {
        var known = Choices(what);
        foreach (var key in new[] { StyleRules.Act(what, device), StyleRules.Act(what, Everyone) })
            if (chosen(key) is { } v && known.Contains(v)) return v;
        return Usual(what, device == SpaceIds.Phone);
    }
}
