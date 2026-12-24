// H.I.B assistant: the files on this computer (docs/SPACE.md §20.4), for the assistant here and for the one on the user's other computer.
// A file is only ever named by an id that was handed out in a list, never by a path somebody sends. Looking reads names, sizes and
// dates and opens nothing, so files that are only in the cloud stay there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Features.PhoneAgent;

namespace HIB.Core.Assistant;

/// <summary>What it needs from the operating system.</summary>
public interface IAssistantFileSource
{
    /// <summary>The files and folders chosen in the front Explorer window, or on the desktop.</summary>
    IReadOnlyList<string> Selected();
    /// <summary>The files on the clipboard.</summary>
    IReadOnlyList<string> Copied();
    /// <summary>The user's folder of this kind (desktop, documents, downloads, screenshots, pictures, videos), or null.</summary>
    string? Folder(string kind);
    /// <summary>Like a double-click.</summary>
    bool Open(string path);
    /// <summary>Its folder in Explorer, with it chosen; a folder is opened.</summary>
    bool Show(string path) => false;
    /// <summary>The user's own folder.</summary>
    string Home => "";
    /// <summary>The user's other disks, never the one Windows is on.</summary>
    IReadOnlyList<string> Drives() => [];
    /// <summary>To the Recycle Bin; false when it couldn't go there. Never deletes for good.</summary>
    bool Recycle(string path) => false;
    /// <summary>The picture on the desktop, or null when there is none.</summary>
    byte[]? Wallpaper() => null;
}

public sealed class AssistantFiles(IAssistantFileSource source)
{
    public const string Forgotten = "That file isn't in the list any more. Look for it again.";
    public const string Gone = "That file isn't there any more.";
    public const string NotToOpen = "H.I.B only opens documents, pictures, videos and sound. The user has to open that one.";
    public const string AlreadyHere = "That file is already on this PC.";
    public const string DidNotOpen = "It couldn't be opened.";
    public const string DidNotCopy = "It couldn't be copied.";
    public const string DidNotPack = "The folder couldn't be packed.";
    public const string DidNotArrive = "It didn't arrive.";
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(4);
    public const int Deepest = 5;
    /// <summary>Folders of code and builds nobody means.</summary>
    static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "DerivedData", "build", "Pods", "venv", "__pycache__", "vendor", "target", "dist", "bin", "obj", "$RECYCLE.BIN" };

    /// <summary>Sends a file to a device of the user's, the way a dropped one goes; null when it arrived, else why not. Set by the app.</summary>
    public Func<string, string, CancellationToken, Task<string?>>? Send { get; set; }

    /// <summary>Puts a file on this computer's clipboard, to paste it into a chat or a mail; false when it couldn't. Set by the app.</summary>
    public Func<string, Task<bool>>? Copy { get; set; }

    readonly object _gate = new();
    readonly Dictionary<string, string> _known = new();
    readonly Queue<string> _order = new();

    public async Task<JsonObject> DoAsync(string op, JsonElement d, CancellationToken ct)
    {
        if (op == "files")
        {
            var minutes = Math.Clamp(d.Double("minutes") is { } m && double.IsFinite(m) && m >= 1 ? m : AgentFiles.Longest, 1, AgentFiles.Longest);
            var now = DateTime.UtcNow;
            var found = await Task.Run(() => List(d.Str("place") ?? "", d.Str("kind") ?? "any", d.Str("query") ?? "", now.AddMinutes(-minutes)), ct).ConfigureAwait(false);
            return new JsonObject
            {
                ["ok"] = true,
                ["files"] = new JsonArray(found.Select(f => (JsonNode)new JsonObject
                {
                    ["id"] = IdOf(f.Path), ["name"] = f.Name, ["size"] = AgentFiles.SizeText(f.Size), ["age"] = AgentFiles.Age(f.ModifiedUtc, now), ["place"] = f.Place,
                }).ToArray()),
            };
        }
        string? path;
        lock (_gate) path = _known.GetValueOrDefault(d.Str("file") ?? "");
        var problem = path is null ? Forgotten : !File.Exists(path) && !Directory.Exists(path) ? Gone
            : op == "openFile" ? !AgentFiles.MayOpen(path) || Directory.Exists(path) ? NotToOpen : source.Open(path) ? null : DidNotOpen
            : op == "showFile" ? source.Show(path) ? null : DidNotOpen
            : op == "copyFile" ? Copy is { } copy && await copy(path).ConfigureAwait(false) ? null : DidNotCopy
            : d.Str("to") is not { Length: > 0 } to || Send is not { } send ? DidNotArrive
            : await send(path, to, ct).ConfigureAwait(false);
        return problem is null ? new JsonObject { ["ok"] = true } : new JsonObject { ["ok"] = false, ["error"] = AssistantError.Failed, ["text"] = problem };
    }

    internal string? PathOf(string id) { lock (_gate) return _known.GetValueOrDefault(id); }
    /// <summary>It has another name or place now, and is still the same file to the assistant.</summary>
    internal void Moved(string from, string to)
    {
        lock (_gate) foreach (var id in _known.Where(k => k.Value.Equals(from, StringComparison.OrdinalIgnoreCase)).Select(k => k.Key).ToList()) _known[id] = to;
    }
    /// <summary>One file or folder as it is told to the assistant.</summary>
    internal JsonObject Fact(string path, string place)
    {
        FileSystemInfo i = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return new()
        {
            ["id"] = IdOf(path), ["name"] = i.Name, ["size"] = i is FileInfo { Exists: true } f ? AgentFiles.SizeText(f.Length) : i.Exists ? "folder" : "",
            ["age"] = i.Exists ? AgentFiles.Age(i.LastWriteTimeUtc, DateTime.UtcNow) : "", ["place"] = place,
        };
    }

    string IdOf(string path)
    {
        lock (_gate)
        {
            if (_known.FirstOrDefault(k => k.Value == path).Key is { } had) return had;
            var id = Guid.NewGuid().ToString("N")[..12];
            _known[id] = path;
            _order.Enqueue(id);
            if (_order.Count > 400) _known.Remove(_order.Dequeue());
            return id;
        }
    }

    List<AgentFile> List(string place, string kind, string query, DateTime since) => place switch
    {
        "selected" => AgentFiles.Pick(Facts(source.Selected(), "chosen here"), query, kind),
        "clipboard" => AgentFiles.Pick(Facts(source.Copied(), "copied"), query, kind),
        _ => AgentFiles.Pick(Walk(Roots(place), since, Longest), query, kind),
    };

    static IEnumerable<AgentFile> Facts(IEnumerable<string> paths, string place)
    {
        foreach (var p in paths.Take(50))
        {
            FileInfo f;
            AgentFile? folder = null;
            try
            {
                f = new FileInfo(p);
                // A folder the user points at can go too, as one zip.
                if (Directory.Exists(p) && Path.GetFileName(p.TrimEnd('/', '\\')).Length > 0) folder = new AgentFile(p, 0, Directory.GetLastWriteTimeUtc(p), "a folder, " + place);
                else if (!f.Exists) continue;
            }
            catch { continue; }
            if (folder is not null) { yield return folder; continue; }
            yield return new AgentFile(f.FullName, f.Length, Newer(f), place);
        }
    }

    /// <summary>An old file that was only just downloaded or copied here is new.</summary>
    static DateTime Newer(FileInfo f) => f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc;

    List<(string Dir, string Name)> Roots(string place)
    {
        (string, string)[] wanted = place switch
        {
            "desktop" => [("desktop", "Desktop")],
            "documents" => [("documents", "Documents")],
            "downloads" => [("downloads", "Downloads")],
            "screenshots" => [("screenshots", "Screenshots")],
            "camera" => [("pictures", "Pictures")],
            _ => [("desktop", "Desktop"), ("downloads", "Downloads"), ("screenshots", "Screenshots"), ("documents", "Documents"), ("pictures", "Pictures"), ("videos", "Videos")],
        };
        return wanted.Select(w => (Dir: source.Folder(w.Item1), Name: w.Item2)).Where(w => w.Dir is { Length: > 0 } && Directory.Exists(w.Dir)).Select(w => (w.Dir!, w.Name)).ToList();
    }

    static readonly EnumerationOptions Plain = new() { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true, RecurseSubdirectories = false };
    /// <summary>FILE_ATTRIBUTE_RECALL_ON_OPEN: only looking into such a folder makes OneDrive fetch it.</summary>
    const FileAttributes FetchedWhenOpened = (FileAttributes)0x00040000;

    /// <summary>The nearest folders first, so that a short time shows what lies on top. Never longer than <paramref name="limit"/>.</summary>
    internal static List<AgentFile> Walk(IReadOnlyList<(string Dir, string Name)> roots, DateTime since, TimeSpan limit)
    {
        var found = new List<AgentFile>();
        var next = new Queue<(DirectoryInfo Dir, string Name, int Level)>(roots.Select(r => (new DirectoryInfo(r.Dir), r.Name, 1)));
        var clock = Stopwatch.StartNew();
        while (next.TryDequeue(out var at))
        {
            try
            {
                foreach (var e in at.Dir.EnumerateFileSystemInfos("*", Plain))
                {
                    if (clock.Elapsed > limit) return found;
                    if (e.Name.StartsWith('.')) continue;
                    if (e is DirectoryInfo dir)
                    {
                        if (at.Level < Deepest && !Skipped.Contains(dir.Name) && (dir.Attributes & FetchedWhenOpened) == 0
                            && !((dir.Attributes & FileAttributes.ReparsePoint) != 0 && dir.LinkTarget is not null)) next.Enqueue((dir, at.Name, at.Level + 1));
                    }
                    else if (e is FileInfo f && Newer(f) is var when && when >= since) found.Add(new(f.FullName, f.Length, when, at.Name));
                }
            }
            catch { /* that folder can't be read: the others can */ }
        }
        return found;
    }
}
