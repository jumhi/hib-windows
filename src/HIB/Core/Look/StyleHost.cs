// H.I.B (docs/SPACE.md §32): keeps the shared look on this computer and on every device that understands it. Changed here: at once here, and on
// the others a moment later. What comes from one goes on to those that can't have it yet, exactly as it came.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Space;

namespace HIB.Core.Look;

/// <summary>Where a device stands (§32.5): −1000…1000 from left to right, 0…1000 from the back to the front, degrees.</summary>
public readonly record struct StandAt(int X, int Z, int Turn);

public sealed class StyleHost : IDisposable
{
    /// <summary>A slider sends at most this often.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(500);

    readonly LinkBus _bus;
    readonly SpaceEngine _space;
    readonly string _path;
    readonly object _gate = new();
    readonly Dictionary<string, StyleField> _set = new(StringComparer.Ordinal);
    readonly HashSet<string> _toSend = new(StringComparer.Ordinal);
    readonly Timer _save, _send;
    DateTime _sentAt = DateTime.MinValue;
    long _skew;
    bool _on = true, _unsaved;

    public StyleHost(LinkBus bus, SpaceEngine space, string dataDir)
    {
        (_bus, _space, _path) = (bus, space, Path.Combine(dataDir, "style.json"));
        Load();
        _save = new Timer(_ => Save());
        _send = new Timer(_ => SendChanges());
        space.Abilities.Add(Abilities.Style, () => On);
        space.Abilities.Met += id => { if (On && space.Abilities.Has(id, Abilities.Style)) _ = SendAsync(id, null); };
        bus.Heard += OnHeard;
    }

    /// <summary>Something is chosen differently now: the keys, and the device it was chosen on (null: here). Any thread.</summary>
    public event Action<IReadOnlyList<string>, string?>? Changed;
    public event Action<string>? Log;
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    long Now => new DateTimeOffset(Clock()).ToUnixTimeMilliseconds();
    public long Skew { get { lock (_gate) return _skew; } }

    /// <summary>"Same look on all my devices", at this computer.</summary>
    public bool On
    {
        get { lock (_gate) return _on; }
        set
        {
            lock (_gate) { if (_on == value) return; _on = value; _toSend.Clear(); }
            Later();
            _space.Abilities.Tell();
            // On again: everything from the start, the newer change counts as always.
            if (value) foreach (var (id, _) in _bus.Devices) if (_space.Abilities.Has(id, Abilities.Style)) _ = SendAsync(id, null);
        }
    }

    // ---------------- reading ----------------

    public IReadOnlyDictionary<string, StyleField> All { get { lock (_gate) return new Dictionary<string, StyleField>(_set, StringComparer.Ordinal); } }
    JsonElement? Value(string key) { lock (_gate) return _set.TryGetValue(key, out var f) && f.V.ValueKind != JsonValueKind.Null ? f.V : null; }
    public string? Text(string key) => Value(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    public int? Number(string key) => Value(key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;
    public bool? YesNo(string key) => Value(key) is { ValueKind: JsonValueKind.True or JsonValueKind.False } v ? v.GetBoolean() : null;

    public string Scene => Text("scene") is { } s && Landscapes.Ids.Contains(s) ? s : Landscapes.Blue;
    public string Time => Text("scene.time") is { } t && Landscapes.Times.Contains(t) ? t : "auto";
    public int Wind => Number("scene.wind") is { } w ? Math.Clamp(w, 0, 100) : 45;
    public bool Bubble => YesNo("bubble") ?? true;
    public static readonly IReadOnlyList<string> Corners = ["topRight", "topLeft", "bottomRight", "bottomLeft"];
    public string BubbleCorner => Text("bubble.corner") is { } c && Corners.Contains(c) ? c : "topRight";
    public bool Hidden(string device) => YesNo(StyleRules.Hide(device)) ?? false;
    public string Act(string what, string device) => Acts.Of(what, device, Text);

    public StandAt? Stand(string device)
    {
        if (Value(StyleRules.Stand(device)) is not { ValueKind: JsonValueKind.Object } v || v.Int("x") is not { } x || v.Int("z") is not { } z) return null;
        return new(Math.Clamp(x, -1000, 1000), Math.Clamp(z, 0, 1000), Math.Clamp(v.Int("turn") ?? 0, -60, 60));
    }

    // ---------------- changing ----------------

    public void Set(string key, string? v) => Change((key, v is null ? null : JsonValue.Create(v)));
    public void Set(string key, bool? v) => Change((key, v is { } b ? JsonValue.Create(b) : null));
    public void Set(string key, int? v) => Change((key, v is { } n ? JsonValue.Create(n) : null));
    public void SetStand(string device, StandAt? at) => Change(Stands(device, at));
    static (string, JsonNode?) Stands(string device, StandAt? at) => (StyleRules.Stand(device), at is { } a ? new JsonObject { ["x"] = a.X, ["z"] = a.Z, ["turn"] = a.Turn } : null);
    /// <summary>Several at once, one change for whoever looks.</summary>
    public void SetStands(IEnumerable<(string Device, StandAt At)> all) => Change(all.Select(a => Stands(a.Device, a.At)).ToArray());

    /// <summary>Everything stands where H.I.B puts it.</summary>
    public void TidyUp()
    {
        List<string> placed;
        lock (_gate) placed = _set.Where(p => p.Key.StartsWith("stand.", StringComparison.Ordinal) && p.Value.V.ValueKind != JsonValueKind.Null).Select(p => p.Key).ToList();
        Change(placed.Select(k => (k, (JsonNode?)null)).ToArray());
    }

    public void Change(params (string Key, JsonNode? V)[] all)
    {
        var changed = new List<string>();
        lock (_gate)
        {
            foreach (var (key, v) in all)
            {
                var value = JsonSerializer.SerializeToElement(v);
                var had = _set.GetValueOrDefault(key);
                if (had is null && v is null || had is not null && JsonElement.DeepEquals(had.V, value)) continue;
                if (!StyleRules.MakeRoom(_set, key)) continue;
                _set[key] = new(value, StyleRules.Stamp(Now, _skew, had?.T), _space.ThisDeviceName);
                changed.Add(key);
                if (_on) _toSend.Add(key);
            }
        }
        if (changed.Count == 0) return;
        Later();
        var wait = _sentAt + Gap - DateTime.UtcNow;
        if (wait <= TimeSpan.Zero) SendChanges(); else _send.Change(wait, Timeout.InfiniteTimeSpan);
        Changed?.Invoke(changed, null);
    }

    /// <summary>This computer has another name, so another id: what was chosen for it goes along.</summary>
    public void Renamed(string from, string to)
    {
        var (was, now) = (StyleRules.Small(from), StyleRules.Small(to));
        if (was == now) return;
        List<(string, JsonNode?)> all = [];
        lock (_gate)
            foreach (var (key, f) in _set.Where(p => StyleRules.Device(p.Key) == was && p.Value.V.ValueKind != JsonValueKind.Null).ToList())
            {
                all.Add((key[..^was.Length] + now, JsonNode.Parse(f.V.GetRawText())));
                all.Add((key, null));
            }
        Change([.. all]);
    }

    // ---------------- the other devices ----------------

    JsonObject Message(IEnumerable<string>? keys)
    {
        var set = new JsonObject();
        lock (_gate)
        {
            foreach (var key in keys ?? _set.Keys) if (_set.TryGetValue(key, out var f)) set[key] = f.ToWire();
            return new JsonObject { ["v"] = 1, ["now"] = Now + _skew, ["set"] = set };
        }
    }

    /// <param name="keys">Null: the whole record.</param>
    Task<bool> SendAsync(string id, IReadOnlyCollection<string>? keys)
    {
        // A sleeping phone gets the whole record once, when it wakes: the changes before it said other things.
        if (id == SpaceIds.Phone) return _space.PhoneLink.PhoneIdle ? _space.PhoneLink.SendStateAsync("style", () => On ? Message(null) : null) : _bus.SendAsync(id, "style", Message(keys));
        return _bus.SendAsync(id, "style", Message(keys));
    }

    void SendChanges()
    {
        List<string> keys;
        lock (_gate) { if (!_on || _toSend.Count == 0) return; keys = [.. _toSend]; _toSend.Clear(); _sentAt = DateTime.UtcNow; }
        SendAll(keys, null);
    }

    void SendAll(IReadOnlyCollection<string> keys, string? except)
    {
        foreach (var (id, _) in _bus.Devices) if (id != except && _space.Abilities.Has(id, Abilities.Style)) _ = SendAsync(id, keys);
    }

    void OnHeard(string from, string type, JsonElement data)
    {
        if (type != "style" || !On || StyleRules.Read(data) is not { } got) return;
        List<string> pass;
        lock (_gate)
        {
            if (from == SpaceIds.Phone && got.Now is { } now && StyleRules.Skew(Now, now, _skew) is var skew && skew != _skew) { _skew = skew; _unsaved = true; }
            pass = StyleRules.Merge(_set, got.Set);
        }
        if (pass.Count == 0) return;
        Later();
        SendAll(pass, from);
        Log?.Invoke($"[look] {pass.Count} changed by {_space.Find(from)?.Name ?? from}");
        Changed?.Invoke(pass, from);
    }

    // ---------------- keeping it ----------------

    void Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            _on = !(doc.RootElement.Bool("off") ?? false);
            _skew = doc.RootElement.Long("skew") ?? 0;
            var old = new DateTimeOffset(DateTime.UtcNow - StyleRules.Forgets).ToUnixTimeMilliseconds();
            foreach (var (key, f) in StyleRules.Fields(doc.RootElement.Obj("set") ?? default)) if (f.V.ValueKind != JsonValueKind.Null || f.T > old) _set[key] = f;
        }
        catch { /* nothing chosen yet */ }
    }

    void Later() { lock (_gate) _unsaved = true; try { _save.Change(600, Timeout.Infinite); } catch (ObjectDisposedException) { } }

    void Save()
    {
        string text;
        lock (_gate)
        {
            if (!_unsaved) return;
            _unsaved = false;
            var set = new JsonObject();
            foreach (var (key, f) in _set) set[key] = f.ToWire();
            text = new JsonObject { ["v"] = 1, ["off"] = !_on, ["skew"] = _skew, ["set"] = set }.ToJsonString();
            try
            {
                File.WriteAllText(_path + ".tmp", text);
                File.Move(_path + ".tmp", _path, true);
            }
            catch { _unsaved = true; /* it still holds until H.I.B closes */ }
        }
    }

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _send.Dispose();
        _save.Dispose();
        Save();
    }
}
