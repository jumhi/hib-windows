// H.I.B Guard: what it keeps (its own key and the devices a person allowed), how a device gets in (SPACE.md §23.3), and who may knock how
// often. No Windows in here; where it is kept, and who can read that, is IGuardVault's business (Windows/GuardVault.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HIB.Core.Guard;

/// <summary>A few small secrets by name. On Windows: files only the system can read, sealed to this PC.</summary>
public interface IGuardVault
{
    byte[]? Read(string name);
    void Write(string name, byte[] data);
    void Delete(string name);
}

public sealed class MemoryVault : IGuardVault
{
    readonly Dictionary<string, byte[]> _kept = new();
    public byte[]? Read(string name) { lock (_kept) return _kept.TryGetValue(name, out var b) ? (byte[])b.Clone() : null; }
    public void Write(string name, byte[] data) { lock (_kept) _kept[name] = (byte[])data.Clone(); }
    public void Delete(string name) { lock (_kept) _kept.Remove(name); }
}

/// <summary>A device a person allowed: its public key and the name it had then.</summary>
/// <param name="Link">Under which name H.I.B knows its link ("phone", or a computer's id): for the list and guardState only.</param>
public sealed record GuardDevice(string Id, string Name, byte[] Key, string Link = "");

/// <summary>The guard's long-term key and the allowed devices.</summary>
public sealed class GuardBook : IDisposable
{
    public const int MostDevices = 32;
    readonly IGuardVault _vault;
    readonly object _gate = new();
    Dictionary<string, GuardDevice> _devices = new(StringComparer.Ordinal);

    public ECDiffieHellman Key { get; }
    public byte[] Point { get; }

    /// <summary>Makes the key the first time. A key that can't be read is never replaced behind the person's back: every device would have to be allowed again.</summary>
    public GuardBook(IGuardVault vault)
    {
        _vault = vault;
        if (vault.Read("key") is { } kept)
        {
            try { Key = GuardCrypto.Key(kept.AsSpan(0, GuardCrypto.SecretSize), kept.AsSpan(GuardCrypto.SecretSize)); }
            finally { CryptographicOperations.ZeroMemory(kept); }
            Point = GuardCrypto.Point(Key);
        }
        else
        {
            Key = GuardCrypto.NewKey();
            Point = GuardCrypto.Point(Key);
            var p = Key.ExportParameters(true);
            var both = new byte[GuardCrypto.SecretSize + GuardCrypto.PointSize];
            p.D!.CopyTo(both, GuardCrypto.SecretSize - p.D!.Length);
            Point.CopyTo(both, GuardCrypto.SecretSize);
            try { vault.Write("key", both); }
            finally { CryptographicOperations.ZeroMemory(both); CryptographicOperations.ZeroMemory(p.D); }
        }
        if (vault.Read("devices") is { } list)
            foreach (var d in JsonNode.Parse(list) as JsonArray ?? [])
                if (d?["id"]?.GetValue<string>() is { Length: > 0 } id && d["key"]?.GetValue<string>() is { } key && Convert.FromBase64String(key) is var point && GuardCrypto.IsPoint(point))
                    _devices[id] = new(id, d["name"]?.GetValue<string>() ?? id, point, d["link"]?.GetValue<string>() ?? "");
    }

    public event Action? Changed;

    public IReadOnlyList<GuardDevice> Devices { get { lock (_gate) return _devices.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList(); } }
    public GuardDevice? Get(string id) { lock (_gate) return _devices.GetValueOrDefault(id); }

    public bool Allow(GuardDevice device)
    {
        lock (_gate)
        {
            if (!_devices.ContainsKey(device.Id) && _devices.Count >= MostDevices) return false;
            Keep(new(_devices, StringComparer.Ordinal) { [device.Id] = device });
        }
        Changed?.Invoke();
        return true;
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var fewer = new Dictionary<string, GuardDevice>(_devices, StringComparer.Ordinal);
            if (!fewer.Remove(id)) return false;
            Keep(fewer);
        }
        Changed?.Invoke();
        return true;
    }

    void Keep(Dictionary<string, GuardDevice> devices)
    {
        var list = new JsonArray();
        foreach (var d in devices.Values) list.Add(new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["key"] = Convert.ToBase64String(d.Key), ["link"] = d.Link });
        _vault.Write("devices", JsonSerializer.SerializeToUtf8Bytes(list));
        _devices = devices;
    }

    public void Dispose() => Key.Dispose();
}

/// <summary>
/// Allowing one device, one step after the other; anything out of turn is refused. Asked only by the elevated window. A new
/// <see cref="Offer"/> throws the last one away, so one promise is good for one key.
/// </summary>
public sealed class GuardPairing(GuardBook book, Func<DateTime>? clock = null)
{
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(3);
    readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow);
    readonly object _gate = new();
    string? _device; // its link
    byte[]? _r;
    GuardDevice? _shown;
    DateTime _until;

    /// <summary>The promise for this device: SHA256(G ‖ r).</summary>
    public byte[]? Offer(string device)
    {
        if (device.Length is 0 or > 200) return null;
        lock (_gate)
        {
            (_device, _r, _shown, _until) = (device, RandomNumberGenerator.GetBytes(GuardCrypto.RevealSize), null, _clock() + Longest);
            return GuardCrypto.Commit(book.Point, _r);
        }
    }

    /// <summary>The device's key came: what was promised, and the six digits to compare. Once per offer.</summary>
    public (byte[] Key, byte[] R, string Digits)? TakeKey(string device, string id, string name, byte[] key)
    {
        lock (_gate)
        {
            // An id that belongs to another link isn't given away to this one.
            if (id.Length is 0 or > 200 || book.Get(id) is { } other && other.Link != device) return null;
            if (_device != device || _r is null || _shown is not null || _clock() > _until || !GuardCrypto.IsPoint(key)) return null;
            _shown = new(id, Name(name, id), key, device);
            return (book.Point, _r, GuardCrypto.Digits(book.Point, key, _r));
        }
    }

    /// <summary>The person compared the digits and pressed Allow.</summary>
    public bool Allow(string device)
    {
        lock (_gate)
        {
            var shown = _shown;
            var late = _clock() > _until;
            Cancel();
            return shown is not null && shown.Link == device && !late && book.Allow(shown);
        }
    }

    public void Cancel() { lock (_gate) (_device, _r, _shown) = (null, null, null); }

    /// <summary>One short line without control characters: it's shown on the pill and in the log.</summary>
    public static string Name(string name, string otherwise)
    {
        var clean = new string(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        return clean.Length == 0 ? otherwise : clean.Length > 60 ? clean[..60] : clean;
    }
}

/// <summary>Who may knock: at most 8 at once, and after 5 failures from an address 30 s of silence. No clock of its own.</summary>
public sealed class GuardDoor
{
    public const int AtOnce = 8, Failures = 5, MostKnown = 4096;
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(30);
    readonly object _gate = new();
    readonly Dictionary<string, (int Count, DateTime Last)> _failed = new();
    int _open;

    /// <summary>One house, one entry: an IPv6 network can make up addresses without end.</summary>
    public static string House(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        return a.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(a.GetAddressBytes(), 0, 8) : a.ToString();
    }

    /// <summary>True: come in, and <see cref="Left"/> has to follow. False: close without a word.</summary>
    public bool Knock(string house, DateTime now)
    {
        lock (_gate)
        {
            if (_failed.TryGetValue(house, out var f) && f.Count >= Failures)
            {
                if (now - f.Last < Silence) return false;
                _failed.Remove(house);
            }
            if (_open >= AtOnce) return false;
            _open++;
            return true;
        }
    }

    /// <summary>The handshake is over. True when this failure was the one that brings the silence.</summary>
    public bool Left(string house, bool allowed, DateTime now)
    {
        lock (_gate)
        {
            _open--;
            if (allowed) { _failed.Remove(house); return false; }
            if (_failed.Count >= MostKnown) foreach (var old in _failed.Where(f => now - f.Value.Last > Silence).Select(f => f.Key).ToList()) _failed.Remove(old);
            var count = _failed.TryGetValue(house, out var f) && now - f.Last < TimeSpan.FromMinutes(10) ? f.Count + 1 : 1;
            _failed[house] = (count, now);
            return count == Failures;
        }
    }
}
