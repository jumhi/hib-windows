// H.I.B Space (docs/SPACE.md §21.3): the last look of every device, kept across runs (looks.json in the data folder,
// apart from space.json because a look carries a wallpaper and changes rarely).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using HIB.Core.Link;

namespace HIB.Core.Space;

public sealed class SpaceLookStore
{
    /// <param name="Of">The phone's own id: every phone is "phone" here, and one phone's look isn't another's.</param>
    sealed record Entry(string? Of, DeviceLook Look, string Json);

    readonly string _path;
    readonly object _gate = new();
    readonly Dictionary<string, Entry> _looks = new(StringComparer.Ordinal);

    public SpaceLookStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "looks.json");
        try
        {
            if (!File.Exists(_path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            foreach (var p in doc.RootElement.EnumerateObject())
                if (DeviceLook.Parse(p.Value.Obj("look")) is { } look) _looks[p.Name] = new Entry(p.Value.Str("of"), look, JsonSerializer.Serialize(look.ToWire()));
        }
        catch { /* start empty */ }
    }

    public DeviceLook? Get(string id) { lock (_gate) return _looks.TryGetValue(id, out var e) ? e.Look : null; }

    /// <summary>
    /// Keeps <paramref name="look"/> as the device's last known one. Without a look the known one stays, unless it was
    /// another phone's. True when something changed.
    /// </summary>
    public bool Set(string id, DeviceLook? look, string? of = null)
    {
        lock (_gate)
        {
            _looks.TryGetValue(id, out var old);
            if (look is null)
            {
                if (old is null || old.Of == of) return false;
                _looks.Remove(id);
            }
            else
            {
                var json = JsonSerializer.Serialize(look.ToWire());
                if (old is not null && old.Of == of && old.Json == json) return false;
                _looks[id] = new Entry(of, look, json);
            }
            Save();
            return true;
        }
    }

    void Save()
    {
        try
        {
            var model = new Dictionary<string, object?>();
            foreach (var (id, e) in _looks) model[id] = new Dictionary<string, object?> { ["of"] = e.Of, ["look"] = e.Look.ToWire() };
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(model));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* best effort */ }
    }
}
