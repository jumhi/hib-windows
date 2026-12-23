// H.I.B Desk: what the user chose about the desk (desk.json beside the other settings, so an older H.I.B still starts).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace HIB.Services;

public sealed class DeskStore
{
    sealed class Model
    {
        public Dictionary<string, string> Off { get; set; } = new();
        public List<string> NotAway { get; set; } = new();
        public Dictionary<string, int> Paint { get; set; } = new();
        public int HintUses { get; set; }
        public bool Flat { get; set; }
        public bool LoudGames { get; set; }
        public WindowSpot? Window { get; set; }
        public bool NoUpdates { get; set; }
        public DateTime UpdateLookedAt { get; set; }
        public string? UpdateFound { get; set; }
    }

    readonly string _path;
    readonly object _gate = new();
    readonly Model _m;

    public DeskStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "desk.json");
        try { _m = JsonSerializer.Deserialize<Model>(File.ReadAllText(_path)) ?? new(); }
        catch { _m = new(); }
    }

    public event Action? Changed;

    /// <summary>Computers the user took off the desk: id and the name they had.</summary>
    public IReadOnlyList<(string Id, string Name)> Off { get { lock (_gate) return _m.Off.Select(p => (p.Key, p.Value)).ToList(); } }
    public bool IsOff(string id) { lock (_gate) return _m.Off.ContainsKey(id); }
    public void TakeOff(string id, string name) => Set(m => m.Off[id] = name);
    public void BringBack(string id) => Set(m => m.Off.Remove(id));

    /// <summary>"Not now" for reaching this device from anywhere.</summary>
    public bool NotAway(string id) { lock (_gate) return _m.NotAway.Contains(id); }
    public void SetNotAway(string id, bool on) => Set(m => { m.NotAway.Remove(id); if (on) m.NotAway.Add(id); });

    /// <summary>Which of its colours a phone has (it can't tell).</summary>
    public int Paint(string id) { lock (_gate) return _m.Paint.GetValueOrDefault(id); }
    public void SetPaint(string id, int paint) => Set(m => m.Paint[id] = paint);

    /// <summary>How often the ask bar's hint was seen: it goes after a dozen.</summary>
    public int HintUses { get { lock (_gate) return _m.HintUses; } set => Set(m => m.HintUses = value); }

    /// <summary>The user prefers the desk without moving 3D.</summary>
    public bool Flat { get { lock (_gate) return _m.Flat; } set => Set(m => m.Flat = value); }

    /// <summary>No pop-ups but calls while a game or a film fills a screen.</summary>
    public bool QuietGames { get { lock (_gate) return !_m.LoudGames; } set => Set(m => m.LoudGames = !value); }

    /// <summary>It doesn't look for new versions by itself.</summary>
    public bool NoUpdates { get { lock (_gate) return _m.NoUpdates; } set => Set(m => m.NoUpdates = value, false); }
    /// <summary>When it last asked for a new version.</summary>
    public DateTime UpdateLookedAt { get { lock (_gate) return _m.UpdateLookedAt; } set => Set(m => m.UpdateLookedAt = value, false); }
    /// <summary>The new version it found.</summary>
    public string? UpdateFound { get { lock (_gate) return _m.UpdateFound; } set { if (value != UpdateFound) Set(m => m.UpdateFound = value, false); } }

    /// <summary>Where the window was and how large. Nothing on the desk depends on it, so nobody is told.</summary>
    public WindowSpot? Window { get { lock (_gate) return _m.Window; } set { if (value != Window) Set(m => m.Window = value, false); } }

    void Set(Action<Model> change, bool tell = true)
    {
        lock (_gate)
        {
            change(_m);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_m));
                File.Move(_path + ".tmp", _path, true);
            }
            catch { /* it still holds until H.I.B closes */ }
        }
        if (tell) Changed?.Invoke();
    }
}
