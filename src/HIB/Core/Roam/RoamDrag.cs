// H.I.B Roam (docs/SPACE.md §9.5.1): file drag across the edge, round 2 — never lost, lands where you let go.
//  - Target side: what is under the drop point decides where the files are saved (the desktop → the Desktop folder,
//    placed at the point; an Explorer window → the folder it shows; anything else → Downloads and the Flick card).
//  - Controller side: every drag that crossed ends in exactly one of delivered / cancelled / failed (with Try again),
//    each step logged ("Roam: drag begin …", "drag drop at", "drag sent", "drag landed", "drag cancelled").
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HIB.Core.Roam;

public enum DropSpotKind { Other, Desktop, Folder }

/// <summary>What is under a drop point: the desktop, a folder window (its folder), or anything else.</summary>
public sealed record DropSpot(DropSpotKind Kind, string? Folder = null)
{
    public static readonly DropSpot Other = new(DropSpotKind.Other);
}

/// <summary>The OS side of §9.5.1 on the target: what's under a point (pixels), the Desktop folder, placing a saved item.</summary>
public interface IDropPlaces
{
    DropSpot At(double px, double py);
    string DesktopDir { get; }
    /// <summary>Best effort: puts the desktop item for <paramref name="path"/> at pixel (<paramref name="px"/>, <paramref name="py"/>).</summary>
    void Position(string path, double px, double py);
}

public sealed class NullDropPlaces : IDropPlaces
{
    public DropSpot At(double px, double py) => DropSpot.Other;
    public string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public void Position(string path, double px, double py) { }
}

public static class DropPlaces
{
    /// <summary>Windows: WindowFromPoint + the shell. Elsewhere: everything is "Other" (Downloads + the card).</summary>
    public static IDropPlaces CreateDefault()
    {
        if (OperatingSystem.IsWindows())
        {
            try { return new Windows.WindowsDropPlaces(); }
            catch { /* fall through */ }
        }
        return new NullDropPlaces();
    }
}

/// <summary>Where a drop's files go: the kind, the folder (null = the usual Downloads) and the word ctlDragLanded says.</summary>
public sealed record DropLanding(DropSpotKind Kind, string? Dir, string Where)
{
    public static readonly DropLanding Downloads = new(DropSpotKind.Other, null, "Downloads");
}

public static class RoamDropRules
{
    public const string DesktopWord = "Desktop";
    public const string DownloadsWord = "Downloads";

    /// <summary>§9.5.1: the desktop → the Desktop folder; a folder window → its folder (if it exists); else Downloads.</summary>
    public static DropLanding Decide(DropSpot spot, string desktopDir, Func<string, bool>? dirExists = null)
    {
        dirExists ??= Directory.Exists;
        return spot.Kind switch
        {
            DropSpotKind.Desktop when desktopDir.Length > 0 => new DropLanding(DropSpotKind.Desktop, desktopDir, DesktopWord),
            DropSpotKind.Folder when spot.Folder is { Length: > 0 } f && dirExists(f) => new DropLanding(DropSpotKind.Folder, f, FolderName(f)),
            _ => DropLanding.Downloads,
        };
    }

    /// <summary>"C:\Users\h\Documents" → "Documents"; a drive root → "C:".</summary>
    public static string FolderName(string dir)
    {
        var trimmed = dir.TrimEnd('\\', '/');
        var name = LastPart(trimmed);
        return string.IsNullOrEmpty(name) ? (trimmed.Length > 0 ? trimmed : dir) : name;
    }

    /// <summary>The last part of a path, whichever separator it uses (a Windows path read anywhere).</summary>
    public static string LastPart(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var i = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return i < 0 ? trimmed : trimmed[(i + 1)..];
    }

    /// <summary>"report.pdf", or "report (2).pdf", "report (3).pdf"… when taken (Explorer's way).</summary>
    public static string UniqueName(string dir, string name, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        if (!exists(Path.Combine(dir, name))) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (!exists(Path.Combine(dir, candidate))) return candidate;
        }
    }

    /// <summary>"on the Desktop" / "in Downloads" / "in Documents".</summary>
    public static string WhereWords(string where) => where switch
    {
        DesktopWord => "on the Desktop",
        "" => "",
        _ => "in " + where,
    };

    /// <summary>"report.pdf" or "3 files".</summary>
    public static string What(IReadOnlyList<string> names) => names.Count == 1 ? names[0] : $"{names.Count} files";

    /// <summary>A file's kind for ctlDragBegin: its lower-case extension ("pdf"), "folder", or "" (none).</summary>
    public static string Kind(string path)
    {
        try
        {
            if (Directory.Exists(path)) return "folder";
        }
        catch { }
        var ext = Path.GetExtension(path.TrimEnd('\\', '/'));
        return ext.Length > 1 ? ext[1..].ToLowerInvariant() : "";
    }

    static readonly HashSet<string> ImageKinds = new(StringComparer.OrdinalIgnoreCase) { "png", "jpg", "jpeg", "gif", "bmp", "webp", "heic", "tif", "tiff" };

    public static bool IsImageKind(string kind) => ImageKinds.Contains(kind);

    /// <summary>The badge a card shows for a kind when the OS has no icon for it: "PDF", "TXT", "ZIP"… (≤ 4 letters).</summary>
    public static string Badge(string? kind) => kind switch
    {
        null or "" => "FILE",
        "folder" => "",
        _ => kind.Length <= 4 ? kind.ToUpperInvariant() : kind[..4].ToUpperInvariant(),
    };
}

// ---------------- controller side: never lost ----------------

public enum RoamDragState { Dragging, Sending, Sent, Delivered, Cancelled, Failed }

public enum RoamDragNoticeKind { Delivered, Failed, NotSent, Received }

/// <summary>What the user is told about a drag (a notification). <see cref="RetryId"/> set = "Try again" sends it again.</summary>
public sealed record RoamDragNotice(RoamDragNoticeKind Kind, string Title, string Body, string? RetryId = null)
{
    public string Key { get; init; } = Guid.NewGuid().ToString("N");
    /// <summary>Received here: the saved file (one) or its folder — clicking the notification shows it.</summary>
    public string? Path { get; init; }
}

/// <summary>One file's send result for <see cref="RoamDragTracker.Sent"/>.</summary>
public readonly record struct RoamDragResult(string Name, bool Ok, string? Error);

/// <summary>
/// The controller's record of every file drag that crossed (§9.5.1): begin → dropped (sending) → sent → delivered, or
/// cancelled, or failed. A sent drag is "delivered" when ctlDragLanded says where, or after <see cref="LandedWait"/> without
/// one (an older computer that doesn't say). Not thread-safe: the engine calls it under its lock.
/// </summary>
public sealed class RoamDragTracker
{
    public static readonly TimeSpan LandedWait = TimeSpan.FromSeconds(5);

    public sealed class Session
    {
        public required string Id;
        public required string PeerId;
        public required string PeerName;
        public required IReadOnlyList<string> Files;
        public RoamDragState State = RoamDragState.Dragging;
        public (double X, double Y)? DropAt;
        public string? Where;
        public string? Reason;
        public DateTime SentAt;
        public string What => RoamDropRules.What(Files.Select(RoamDropRules.LastPart).ToList());
    }

    readonly Dictionary<string, Session> _sessions = new();
    readonly Action<string> _log;

    public RoamDragTracker(Action<string> log) => _log = log;

    public Session? Get(string id) => _sessions.TryGetValue(id, out var s) ? s : null;

    public IEnumerable<Session> Sessions => _sessions.Values;

    public void Begin(string id, string peerId, string peerName, IReadOnlyList<string> files)
    {
        _sessions[id] = new Session { Id = id, PeerId = peerId, PeerName = peerName, Files = files.ToList() };
        _log($"Roam: drag begin {files.Count} file{(files.Count == 1 ? "" : "s")} → {peerName}");
    }

    /// <summary>The drop: the files start going (the session is never forgotten from here until it ends).</summary>
    public void Dropped(string id, double x, double y)
    {
        if (Get(id) is not { } s) return;
        s.State = RoamDragState.Sending;
        s.DropAt = (x, y);
        _log($"Roam: drag drop at {Math.Round(x)},{Math.Round(y)} on {s.PeerName}");
    }

    /// <summary>The transfer is over. All sent → "sent" (delivered now if the target already said where); else failed.</summary>
    public RoamDragNotice? Sent(string id, IReadOnlyList<RoamDragResult> results, DateTime now)
    {
        if (Get(id) is not { State: RoamDragState.Sending } s) return null;
        if (results.Count == 0) return Fail(s, "Nothing was sent");
        if (results.Any(r => !r.Ok))
        {
            var bad = results.First(r => !r.Ok);
            var reason = bad.Error is { Length: > 0 } e ? e : "It didn't go";
            return Fail(s, results.Count > 1 ? $"{bad.Name}: {reason}" : reason);
        }
        s.State = RoamDragState.Sent;
        s.SentAt = now;
        _log($"Roam: drag sent {s.What} → {s.PeerName}");
        return s.Where is not null ? Deliver(s) : null;
    }

    /// <summary>The transfer couldn't even start (or threw).</summary>
    public RoamDragNotice? Failed(string id, string reason)
        => Get(id) is { State: RoamDragState.Sending or RoamDragState.Dragging } s ? Fail(s, reason) : null;

    /// <summary>ctlDragLanded from the target.</summary>
    public RoamDragNotice? Landed(string id, string where)
    {
        if (Get(id) is not { } s) return null;
        _log($"Roam: drag landed {where}");
        s.Where = where;
        return s.State == RoamDragState.Sent ? Deliver(s) : null; // still sending: said when the send is over
    }

    /// <summary>Esc ("esc": "Not sent") or the cursor went home with it (the drag carries on here: no notice).</summary>
    public RoamDragNotice? Cancelled(string id, string why)
    {
        if (Get(id) is not { State: RoamDragState.Dragging } s) return null;
        s.State = RoamDragState.Cancelled;
        _sessions.Remove(id);
        _log($"Roam: drag cancelled ({why})");
        return why == "esc" ? new RoamDragNotice(RoamDragNoticeKind.NotSent, s.What, "Not sent") : null;
    }

    /// <summary>Sent drags whose target never said where (an older H.I.B): delivered without the place.</summary>
    public IReadOnlyList<RoamDragNotice> Tick(DateTime now)
    {
        var due = _sessions.Values.Where(s => s.State == RoamDragState.Sent && now - s.SentAt >= LandedWait).ToList();
        return due.Select(Deliver).ToList();
    }

    /// <summary>"Try again": the failed drag's files and where they were going; it is sending again.</summary>
    public Session? Retry(string id)
    {
        if (Get(id) is not { State: RoamDragState.Failed } s) return null;
        s.State = RoamDragState.Sending;
        s.Reason = null;
        s.Where = null;
        _log($"Roam: drag try again {s.What} → {s.PeerName}");
        return s;
    }

    RoamDragNotice Deliver(Session s)
    {
        s.State = RoamDragState.Delivered;
        _sessions.Remove(s.Id);
        var title = $"Sent {s.What} to {s.PeerName}" + (s.Where is { Length: > 0 } w ? " · " + w : "");
        return new RoamDragNotice(RoamDragNoticeKind.Delivered, title, "");
    }

    RoamDragNotice Fail(Session s, string reason)
    {
        s.State = RoamDragState.Failed;
        s.Reason = reason;
        _log($"Roam: drag failed {s.What} → {s.PeerName}: {reason}");
        // Kept (not removed) so "Try again" can send it again; the source files were never moved or deleted.
        return new RoamDragNotice(RoamDragNoticeKind.Failed, $"Couldn't send {s.What} to {s.PeerName}", reason, s.Id);
    }
}

/// <summary>
/// The target's record of a drop (§9.5.1): its files, where they go, and which have been saved; when every file of the
/// drop is done, the engine sends ctlDragLanded and says "report.pdf from Mac · on the Desktop".
/// </summary>
public sealed class RoamDropLandings
{
    public sealed class Drop
    {
        public required string DragId;
        public required string PeerId;
        public required string PeerName;
        public required double Px, Py;
        public required System.Threading.Tasks.Task<DropLanding> Landing;
        public int Expected = 1;
        public readonly HashSet<string> Flicks = new();
        public readonly List<string> Saved = new();
        public readonly List<string> SavedNames = new();
        /// <summary>Flick id → where its file was saved.</summary>
        public readonly Dictionary<string, string> PathByFlick = new();
        public int FailedCount;
        public bool Reported;
    }

    readonly Dictionary<string, Drop> _byDrag = new();
    readonly Dictionary<string, Drop> _byFlick = new();

    /// <summary>A dropped file was announced (flickStart with "at"). Returns its drop (new or the one it belongs to).</summary>
    public Drop Add(string flickId, string dragId, Func<Drop> create, int expected)
    {
        if (!_byDrag.TryGetValue(dragId, out var d))
        {
            d = create();
            _byDrag[dragId] = d;
        }
        d.Expected = Math.Max(d.Expected, Math.Max(1, expected));
        d.Flicks.Add(flickId);
        _byFlick[flickId] = d;
        return d;
    }

    public Drop? ForFlick(string flickId) => _byFlick.TryGetValue(flickId, out var d) ? d : null;

    /// <summary>A file was saved (its final path) or failed; true when the drop is now complete (report it once).</summary>
    public bool Done(Drop d, string? savedPath, string? flickId = null)
    {
        if (savedPath is not null)
        {
            if (flickId is not null) d.PathByFlick[flickId] = savedPath;
            d.Saved.Add(savedPath);
            d.SavedNames.Add(Path.GetFileName(savedPath));
        }
        else d.FailedCount++;
        if (d.Reported || d.Saved.Count + d.FailedCount < d.Expected) return false;
        d.Reported = true;
        _byDrag.Remove(d.DragId);
        foreach (var f in d.Flicks) _byFlick.Remove(f);
        return true;
    }

    /// <summary>Where the saved files actually are: "Desktop", a folder's name, or "Downloads".</summary>
    public static string WhereFor(Drop d, DropLanding landing)
    {
        if (landing.Dir is { } dir && d.Saved.Count > 0
            && d.Saved.All(p => string.Equals(Path.GetDirectoryName(p)?.TrimEnd('\\', '/'), dir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
            return landing.Where;
        return RoamDropRules.DownloadsWord;
    }
}
