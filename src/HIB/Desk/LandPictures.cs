// H.I.B Desk: small pictures of the landscapes to choose one by (docs/SPACE.md §33.6). The desk's own shader draws them, one with each of
// its next frames, and they are kept.
using System;
using System.Collections.Generic;

namespace HIB.Desk;

public static class LandPictures
{
    static readonly Dictionary<(string, int), DeskPicture> Kept = new();
    static readonly Queue<LandPicture> Asked = new();
    static readonly object Gate = new();
    /// <summary>A desk has something to draw. Any thread.</summary>
    public static event Action? Wanted;

    /// <summary>The picture at this hour, at once when it's there. <paramref name="done"/> comes on whichever thread draws.</summary>
    public static void Get(string scene, double hour, Action<DeskPicture> done)
    {
        // Half an hour apart nobody could tell.
        var key = (scene, scene == HIB.Core.Look.Landscapes.Blue ? 0 : (int)Math.Round(hour * 2) % 48);
        lock (Gate)
        {
            if (!Kept.TryGetValue(key, out var had))
            {
                Asked.Enqueue(new LandPicture(scene, key.Item2 / 2.0, p =>
                {
                    lock (Gate) { if (Kept.Count > 60) Kept.Clear(); Kept[key] = p; }
                    done(p);
                }));
                had = null;
            }
            if (had is not null) { done(had); return; }
        }
        Wanted?.Invoke();
    }

    public static bool Any { get { lock (Gate) return Asked.Count > 0; } }
    public static LandPicture? Next() { lock (Gate) return Asked.TryDequeue(out var p) ? p : null; }
}
