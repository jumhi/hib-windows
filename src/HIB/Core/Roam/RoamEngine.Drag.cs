// H.I.B Roam (docs/SPACE.md §9.5.1): file drag across the edge, round 2.
//  - Controller (this PC → another computer): ctlDragBegin carries kinds, size and (one image) a thumbnail; the drop is
//    sent on the target's button-up; every drag ends delivered / cancelled / failed (with Try again) and is logged.
//  - Target (another computer → this PC): the ghost card; on the drop, what is under the point decides where the files are
//    saved (desktop → Desktop placed at the point, Explorer window → its folder, else Downloads + the Flick card); then
//    ctlDragLanded {id, where} goes back and a notification says "report.pdf from Mac · on the Desktop".
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Phone;

namespace HIB.Core.Roam;

public sealed partial class RoamEngine
{
    RoamDragTracker? _dragsField;
    RoamDragTracker Drags => _dragsField ??= new RoamDragTracker(WriteLog);
    readonly RoamDropLandings _landings = new();
    readonly Dictionary<string, string> _transferFlick = new();
    readonly HashSet<string> _placedFlicks = new();
    IDropPlaces? _placesField;
    IDropPlaces Places => _placesField ??= CreatePlaces();
    string? _lastGhostId;
    int _lastGhostCount = 1;

    IDropPlaces CreatePlaces()
    {
        try { return _options.Places(); }
        catch { return new NullDropPlaces(); }
    }

    /// <summary>A drag notification to show (delivered, failed with Try again, not sent, or received here).</summary>
    public event Action<RoamDragNotice>? DragNotice;

    /// <summary>Files of a drop were saved on the Desktop or in a folder: their Flick cards go (flick ids).</summary>
    public event Action<IReadOnlyDictionary<string, string>>? DropPlaced;

    /// <summary>The longest a finished file waits for the "what's under the drop point" answer.</summary>
    public static TimeSpan LandingWait { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Wires the file receiver: drops are saved where they were let go (HibCore calls it once).</summary>
    public void AttachFiles(FileReceiver files)
    {
        files.DestinationFor = DestinationFor;
        files.Progress += p =>
        {
            if (p.FlickId is null) return;
            lock (_gate)
            {
                if (_landings.ForFlick(p.FlickId) is not null) _transferFlick[p.Id] = p.FlickId;
            }
        };
        files.Received += OnFileSaved;
        files.Failed += (transferId, _) =>
        {
            string? flick;
            lock (_gate) flick = _transferFlick.Remove(transferId, out var f) ? f : null;
            if (flick is not null) FinishDropFile(flick, null);
        };
    }

    void Notify(RoamDragNotice? n)
    {
        if (n is null) return;
        After(() => DragNotice?.Invoke(n));
    }

    // ---------------- controller side ----------------

    /// <summary>ctlDragBegin with §9.5.1's kinds, size and thumbnail — read off the lock, sent in order.</summary>
    internal static JsonObject DragBeginData(string id, IReadOnlyList<string> files)
    {
        var names = files.Select(RoamDropRules.LastPart).ToList();
        var kinds = files.Select(RoamDropRules.Kind).ToList();
        long size = 0;
        foreach (var f in files)
        {
            try
            {
                if (File.Exists(f)) size += new FileInfo(f).Length;
            }
            catch { }
        }
        byte[]? thumb = null;
        if (files.Count == 1 && RoamDropRules.IsImageKind(kinds[0]))
        {
            try { thumb = HIB.Core.Space.FlickThumbnail.TryMakeJpeg(files[0], HIB.Core.Space.FlickThumbnail.MaxBytes, 160); }
            catch { thumb = null; }
        }
        return RoamWire.DragBeginData(id, files.Count, RoamDropRules.What(names), kinds, size, thumb);
    }

    async Task SendDropAsync(string peerId, string dragId, IReadOnlyList<string> files, double x, double y)
    {
        try
        {
            var results = await _space.SendFilesDroppedAsync(peerId, files, x, y, drag: dragId).ConfigureAwait(false);
            Locked(() => Notify(Drags.Sent(dragId, results.Select(r => new RoamDragResult(r.Name, r.Ok, r.Error)).ToList(), _clock())));
        }
        catch (Exception ex)
        {
            Locked(() => Notify(Drags.Failed(dragId, ex.Message)));
        }
    }

    /// <summary>"Try again" on a failed drag: the same files to the same computer and point.</summary>
    public void RetryDrag(string dragId)
    {
        RoamDragTracker.Session? s = null;
        Locked(() => s = Drags.Retry(dragId));
        if (s is null) return;
        var (x, y) = s.DropAt ?? (0, 0);
        _ = SendDropAsync(s.PeerId, s.Id, s.Files, x, y);
    }

    /// <summary>The drags this PC sent that haven't ended yet (tests, diagnostics).</summary>
    public IReadOnlyList<(string Id, RoamDragState State)> DragSessions
    {
        get { lock (_gate) return Drags.Sessions.Select(s => (s.Id, s.State)).ToList(); }
    }

    void DragHousekeep()
    {
        foreach (var n in Drags.Tick(_clock())) Notify(n);
    }

    void OnDragLanded(Peer p, System.Text.Json.JsonElement d)
    {
        if (d.Str("id") is not { Length: > 0 } id) return;
        Notify(Drags.Landed(id, d.Str("where") is { Length: > 0 } w ? w : RoamDropRules.DownloadsWord));
    }

    // ---------------- target side ----------------

    void OnDragBeginHere(System.Text.Json.JsonElement d)
    {
        var count = Math.Max(1, d.Int("count") ?? 1);
        var ghost = new RoamGhost(d.Str("id") ?? "", d.Str("name") ?? "", count, _remoteCursor.X, _remoteCursor.Y)
        {
            Kinds = RoamWire.Kinds(d),
            Size = d.Long("size") ?? 0,
            Thumb = LenientJson.Base64(d.Str("thumb")) is { Length: > 0 and <= 96 * 1024 } t ? t : null,
        };
        _lastGhostId = ghost.Id;
        _lastGhostCount = count;
        SetGhost(ghost);
    }

    /// <summary>A file dropped here was announced (flickStart with "at"): decide where it goes from what is under the point.</summary>
    void OnDroppedFlick(FlickInfo f)
    {
        Locked(() =>
        {
            var ghostId = _ghost?.Id ?? _lastGhostId;
            SetGhost(null); // the dropped file's card (or the file itself) replaces the ghost
            if (f.IsTransferless || f.At is not { } at) return;
            var dragId = f.Drag ?? ghostId ?? f.Id;
            var peer = f.FromPeer is { Length: > 0 } fp ? PeerFor(fp) : null;
            var expected = Math.Max(f.Bundle?.Count ?? 1, dragId == _lastGhostId ? _lastGhostCount : 1);
            var (px, py) = _displays.Count > 0 ? RoamGeometry.DipToPixel(at.X, at.Y, _displays) : (at.X, at.Y);
            var places = Places;
            _landings.Add(f.Id, dragId, () =>
            {
                WriteLog($"Roam: drag drop at {Math.Round(at.X)},{Math.Round(at.Y)} from {peer?.Name ?? f.From ?? "?"}");
                return new RoamDropLandings.Drop
                {
                    DragId = dragId,
                    PeerId = peer?.Id ?? f.FromPeer ?? "",
                    PeerName = peer?.Name ?? f.From ?? "another computer",
                    Px = px,
                    Py = py,
                    Landing = Task.Run(() =>
                    {
                        try { return RoamDropRules.Decide(places.At(px, py), places.DesktopDir); }
                        catch { return DropLanding.Downloads; }
                    }),
                };
            }, expected);
        });
    }

    /// <summary>FileReceiver asks where a finished file goes: the decided folder (a unique name in it), or null = Downloads.</summary>
    string? DestinationFor(string flickId, string name)
    {
        RoamDropLandings.Drop? d;
        lock (_gate) d = _landings.ForFlick(flickId);
        if (d is null) return null;
        DropLanding landing;
        try { landing = d.Landing.Wait(LandingWait) ? d.Landing.Result : DropLanding.Downloads; }
        catch { landing = DropLanding.Downloads; }
        if (landing.Dir is not { } dir) return null;
        return Path.Combine(dir, RoamDropRules.UniqueName(dir, name));
    }

    void OnFileSaved(ReceivedFile f)
    {
        if (f.FlickId is null) return;
        FinishDropFile(f.FlickId, f.Path);
    }

    void FinishDropFile(string flickId, string? savedPath)
    {
        Locked(() =>
        {
            if (_landings.ForFlick(flickId) is not { } d) return;
            var landing = d.Landing.IsCompletedSuccessfully ? d.Landing.Result : DropLanding.Downloads;
            if (savedPath is not null && landing.Kind == DropSpotKind.Desktop
                && string.Equals(Path.GetDirectoryName(savedPath)?.TrimEnd('\\', '/'), landing.Dir?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                var places = Places;
                var (px, py, path) = (d.Px, d.Py, savedPath);
                After(() => Task.Run(() =>
                {
                    try { places.Position(path, px, py); }
                    catch { }
                }));
            }
            if (!_landings.Done(d, savedPath, flickId)) return;
            if (d.Saved.Count == 0)
            {
                WriteLog($"Roam: drag from {d.PeerName} not saved");
                return;
            }
            var where = RoamDropLandings.WhereFor(d, landing);
            WriteLog($"Roam: drag landed {where} ({d.Saved.Count} file{(d.Saved.Count == 1 ? "" : "s")} from {d.PeerName})");
            if (PeerFor(d.PeerId) is { } p) Enqueue(p, RoamWire.DragLanded, RoamWire.DragLandedData(d.DragId, where));
            var what = RoamDropRules.What(d.SavedNames);
            Notify(new RoamDragNotice(RoamDragNoticeKind.Received, $"{what} from {d.PeerName} · {RoamDropRules.WhereWords(where)}", "")
            {
                Path = d.Saved.Count == 1 ? d.Saved[0] : Path.GetDirectoryName(d.Saved[0]),
            });
            if (where != RoamDropRules.DownloadsWord)
            {
                var placed = new Dictionary<string, string>(d.PathByFlick);
                foreach (var id in placed.Keys) _placedFlicks.Add(id);
                if (_placedFlicks.Count > 500) _placedFlicks.Clear();
                After(() => DropPlaced?.Invoke(placed));
            }
        });
    }

    /// <summary>True when this flick's file was saved on the Desktop or in a folder (no card for it).</summary>
    public bool WasPlaced(string flickId)
    {
        lock (_gate) return _placedFlicks.Contains(flickId);
    }
}
