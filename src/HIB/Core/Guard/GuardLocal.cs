// H.I.B Guard: what it says to programs on its own PC, over two local pipes (made in Windows/GuardPipes.cs).
// - The open one (whoever is signed in): is it there, which devices are allowed, who drives; and Stop. Nothing on it moves, types or shows
//   anything, so a normal program that pretends to be H.I.B gets to know device names and can press Stop. That's all.
// - The one for the elevated window (administrators, after a yes to "allow this app?"): allow a device, remove one.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HIB.Core.Guard;

public sealed class GuardLocal(GuardBook book, GuardPairing pairing, string version)
{
    public Func<string?> Driver { get; set; } = () => null;
    /// <summary>What is in front: <see cref="GuardState.Front"/>.</summary>
    public Func<string> Front { get; init; } = () => GuardState.AtUser;
    public GuardUnlock? Unlock { get; init; }
    /// <summary>Is this the password of the person at the monitor? Their name, or null.</summary>
    public Func<char[], string?> RightPassword { get; init; } = _ => null;
    /// <summary>Whose password it would be.</summary>
    public Func<string> User { get; init; } = () => "";
    public Action Stop { get; set; } = () => { };
    public Action<string> Log { get; set; } = _ => { };

    /// <summary>What anyone here may know.</summary>
    public JsonObject Status()
    {
        var devices = new JsonArray();
        foreach (var d in book.Devices) devices.Add(new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["link"] = d.Link });
        return new() { ["t"] = "status", ["v"] = version, ["devices"] = devices, ["driver"] = Driver(), ["desk"] = Front(), ["unlock"] = Unlock?.Device };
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
            case "status":
                var status = Status();
                (status["user"], status["waits"]) = (User(), Unlock?.IsWaiting ?? false);
                return status;
            case "offer":
                return pairing.Offer(device) is { } commit ? new() { ["ok"] = true, ["commit"] = Convert.ToBase64String(commit) } : No();
            case "key":
                byte[] key;
                try { key = Convert.FromBase64String(Str(message, "key") ?? ""); } catch (FormatException) { return No(); }
                return pairing.TakeKey(device, Str(message, "id") ?? device, Str(message, "name") ?? "", key) is { } shown
                    ? new() { ["ok"] = true, ["key"] = Convert.ToBase64String(shown.Key), ["r"] = Convert.ToBase64String(shown.R), ["digits"] = shown.Digits } : No();
            case "allow":
                if (!pairing.Allow(device)) return No();
                Log($"{book.Devices.FirstOrDefault(d => d.Link == device)?.Name} was allowed at the PC");
                return Yes();
            case "cancel": pairing.Cancel(); return Yes();
            case "remove":
                var name = book.Get(device)?.Name;
                if (!book.Remove(device)) return No();
                if (Unlock?.Device == device) Unlock.Forget();
                Log($"{name} was removed at the PC");
                return Yes();
            case "forget": Unlock?.Forget(); return Yes();
            default: return No();
        }
    }

    /// <summary>The Windows password for unlocking with a fingerprint: its own frame, so it is never part of a JSON string. Wipes it when it's wrong.</summary>
    public JsonObject TakePassword(string device, string computer, char[] password)
    {
        var user = Unlock is null || book.Get(device) is null || password.Length is 0 or > GuardOrder.MaxText ? null : RightPassword(password);
        if (user is null) { GuardUnlock.Wipe(password); return No(); }
        Unlock!.Expect(device, computer, user, password);
        return Yes();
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
public sealed record GuardStatus(string Version, IReadOnlyList<GuardStatus.Allowed> Devices, string? Driver, string? Unlock)
{
    /// <summary>user, lock, signin or uac.</summary>
    public string Desk { get; init; } = GuardState.AtUser;
    public sealed record Allowed(string Id, string Name, string Link);

    public static GuardStatus? Read(JsonObject o)
    {
        if (GuardLocal.Str(o, "t") != "status") return null;
        try
        {
            var devices = (o["devices"] as JsonArray ?? []).OfType<JsonObject>().Select(d => new Allowed(GuardLocal.Str(d, "id") ?? "", GuardLocal.Str(d, "name") ?? "", GuardLocal.Str(d, "link") ?? "")).Where(d => d.Id.Length > 0).ToList();
            return new(GuardLocal.Str(o, "v") ?? "", devices, GuardLocal.Str(o, "driver"), GuardLocal.Str(o, "unlock")) { Desk = GuardLocal.Str(o, "desk") is GuardState.AtLock or GuardState.AtSignIn or GuardState.AtUac ? GuardLocal.Str(o, "desk")! : GuardState.AtUser };
        }
        catch (InvalidOperationException) { return null; }
    }
}

/// <summary>JSON messages on a local pipe.</summary>
public static class GuardTalk
{
    public static Task SayAsync(Stream pipe, JsonObject message, CancellationToken ct = default) => GuardFrames.WriteAsync(pipe, Encoding.UTF8.GetBytes(message.ToJsonString()), ct);

    /// <summary>Null: the other side is gone or doesn't speak this.</summary>
    public static async Task<JsonObject?> HearAsync(Stream pipe, CancellationToken ct = default)
    {
        var body = await GuardFrames.ReadAsync(pipe, 64 * 1024, ct).ConfigureAwait(false);
        return body is null ? null : GuardLocal.Parse(body);
    }

    public static async Task<JsonObject?> AskAsync(Stream pipe, JsonObject message, CancellationToken ct = default)
    {
        await SayAsync(pipe, message, ct).ConfigureAwait(false);
        return await HearAsync(pipe, ct).ConfigureAwait(false);
    }

    /// <summary>A password: <c>P ‖ u8 length of the device's id ‖ id ‖ u8 length of the computer's ‖ id ‖ UTF-16</c>. Never a string, wiped here when it's out.</summary>
    public static async Task<JsonObject?> AskPasswordAsync(Stream pipe, string device, string computer, char[] password, CancellationToken ct = default)
    {
        byte[] d = Encoding.UTF8.GetBytes(device), c = Encoding.UTF8.GetBytes(computer);
        if (d.Length > 255 || c.Length > 255) return null;
        var body = new byte[3 + d.Length + c.Length + password.Length * 2];
        try
        {
            (body[0], body[1], body[2 + d.Length]) = ((byte)'P', (byte)d.Length, (byte)c.Length);
            d.CopyTo(body, 2);
            c.CopyTo(body, 3 + d.Length);
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(password.AsSpan()).CopyTo(body.AsSpan(3 + d.Length + c.Length));
            await GuardFrames.WriteAsync(pipe, body, ct).ConfigureAwait(false);
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(body); }
        return await HearAsync(pipe, ct).ConfigureAwait(false);
    }

    public static (string Device, string Computer, char[] Password)? ReadPassword(ReadOnlySpan<byte> b)
    {
        if (b.Length < 3 || b[0] != 'P' || b.Length < 3 + b[1]) return null;
        var device = Encoding.UTF8.GetString(b.Slice(2, b[1]));
        var rest = b[(2 + b[1])..];
        if (rest.Length < 1 + rest[0] || (rest.Length - 1 - rest[0]) % 2 != 0) return null;
        return (device, Encoding.UTF8.GetString(rest.Slice(1, rest[0])), System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(rest[(1 + rest[0])..].ToArray()).ToArray());
    }
}
