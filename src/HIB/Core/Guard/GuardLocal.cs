// H.I.B Guard: what it says to programs on its own PC, over two local pipes (made in Windows/GuardPipes.cs).
// - The open one (whoever is signed in): is it there, which devices are allowed, who drives; and Stop. Nothing on it moves, types or shows
//   anything, so a normal program that pretends to be H.I.B gets to know device names and can press Stop. That's all.
// - The one for the elevated window (administrators, after a yes to "allow this app?"): allow a device, remove one.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIB.Core.Guard;

public sealed class GuardLocal(GuardBook book, GuardPairing pairing, string version)
{
    public Func<string?> Driver { get; set; } = () => null;
    public Func<bool> Unlock { get; set; } = () => false;
    public Action Stop { get; set; } = () => { };
    public Action<string> Log { get; set; } = _ => { };

    /// <summary>What anyone here may know.</summary>
    public JsonObject Status()
    {
        var devices = new JsonArray();
        foreach (var d in book.Devices) devices.Add(new JsonObject { ["id"] = d.Id, ["name"] = d.Name });
        return new() { ["t"] = "status", ["v"] = version, ["devices"] = devices, ["driver"] = Driver(), ["unlock"] = Unlock() };
    }

    /// <summary>A message on the open pipe; the answer, or null.</summary>
    public JsonObject? FromAnyone(JsonObject message)
    {
        switch (Str(message, "t"))
        {
            case "status": return Status();
            case "stop": Stop(); return null;
            default: return null;
        }
    }

    /// <summary>A message on the pipe of the elevated window.</summary>
    public JsonObject FromAdmin(JsonObject message)
    {
        var device = Str(message, "device") ?? "";
        switch (Str(message, "t"))
        {
            case "status": return Status();
            case "offer":
                return pairing.Offer(device) is { } commit ? new() { ["ok"] = true, ["commit"] = Convert.ToBase64String(commit) } : No();
            case "key":
                byte[] key;
                try { key = Convert.FromBase64String(Str(message, "key") ?? ""); } catch (FormatException) { return No(); }
                return pairing.TakeKey(device, Str(message, "name") ?? "", key) is { } shown
                    ? new() { ["ok"] = true, ["key"] = Convert.ToBase64String(shown.Key), ["r"] = Convert.ToBase64String(shown.R), ["digits"] = shown.Digits } : No();
            case "allow":
                if (!pairing.Allow(device)) return No();
                Log($"{book.Get(device)?.Name} was allowed at the PC");
                return Yes();
            case "cancel": pairing.Cancel(); return Yes();
            case "remove":
                var name = book.Get(device)?.Name;
                if (!book.Remove(device)) return No();
                Log($"{name} was removed at the PC");
                return Yes();
            default: return No();
        }
    }

    static JsonObject Yes() => new() { ["ok"] = true };
    static JsonObject No() => new() { ["ok"] = false };

    public static string? Str(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static JsonObject? Parse(ReadOnlySpan<byte> json)
    {
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }
}

/// <summary>What the open pipe said, for H.I.B.</summary>
public sealed record GuardStatus(string Version, IReadOnlyList<(string Id, string Name)> Devices, string? Driver, bool Unlock)
{
    public static GuardStatus? Read(JsonObject o)
    {
        if (GuardLocal.Str(o, "t") != "status") return null;
        try
        {
            var devices = (o["devices"] as JsonArray ?? []).OfType<JsonObject>().Select(d => (GuardLocal.Str(d, "id") ?? "", GuardLocal.Str(d, "name") ?? "")).Where(d => d.Item1.Length > 0).ToList();
            return new(GuardLocal.Str(o, "v") ?? "", devices, GuardLocal.Str(o, "driver"), o["unlock"] is JsonValue u && u.TryGetValue<bool>(out var b) && b);
        }
        catch (InvalidOperationException) { return null; }
    }
}
