// H.I.B (docs/SPACE.md §35): which files of this computer the person's other devices can see, and what never leaves it. Rules and looking only;
// nothing here changes, moves or deletes anything. What isn't allowed is as if it weren't there.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HIB.Core.Assistant;

namespace HIB.Core.Files;

/// <summary>files.json: what the person chose about it on this computer.</summary>
public sealed class FilesChoice
{
    /// <summary>Null: nobody chose. On, unless an organisation manages this computer.</summary>
    public bool? Shows { get; set; }
    public List<string> Added { get; set; } = [];
    public List<string> Removed { get; set; } = [];
    /// <summary>Files that are only in the cloud are fetched from there when another device asks.</summary>
    public bool Cloud { get; set; }
}

/// <summary>One of the folders shown first.</summary>
public sealed record SharedFolder(string Name, string Path, string Icon);

/// <summary>A file or folder, as it's told. <paramref name="Path"/> never leaves this computer.</summary>
public sealed record SharedItem(string Path, string Name, bool IsFolder, long Size, DateTime Changed, string Kind, bool Cloud);

/// <summary>Words of a search, and how well a name fits (§35.5).</summary>
public static class FileWords
{
    /// <summary>Without capitals and accents; in Arabic without the short vowels, and every alef the same.</summary>
    public static string Plain(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format || c == 'ـ') continue;
            b.Append(c switch { 'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ى' => 'ي', 'ß' => 's', _ => char.ToLowerInvariant(c) });
        }
        return b.ToString().Normalize(NormalizationForm.FormC);
    }

    public static string[] Of(string text) => Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>All words are in the name, in any order.</summary>
    public static bool Fits(string name, string[] words) { var n = Plain(name); return words.All(n.Contains); }

    /// <summary>0: the name begins with the text. 1: a word in it does. 2: it's somewhere inside.</summary>
    public static int Rank(string name, string text)
    {
        string n = Plain(name), t = Plain(text).Trim();
        if (t.Length == 0 || n.StartsWith(t, StringComparison.Ordinal)) return 0;
        for (var i = n.IndexOf(t, StringComparison.Ordinal); i >= 0; i = n.IndexOf(t, i + 1, StringComparison.Ordinal)) if (!char.IsLetterOrDigit(n[i - 1])) return 1;
        return 2;
    }

    public static readonly IReadOnlyList<string> Kinds = ["photo", "video", "audio", "document", "archive", "app", "other"];
    public static string Kind(string name) => System.IO.Path.GetExtension(name).TrimStart('.').ToLowerInvariant() switch
    {
        "jpg" or "jpeg" or "png" or "gif" or "webp" or "heic" or "heif" or "bmp" or "tif" or "tiff" or "avif" or "dng" or "cr2" or "nef" or "arw" or "svg" or "psd" => "photo",
        "mp4" or "mov" or "mkv" or "avi" or "webm" or "m4v" or "wmv" or "3gp" or "mpg" or "mpeg" or "ts" => "video",
        "mp3" or "m4a" or "wav" or "flac" or "ogg" or "opus" or "aac" or "wma" or "aiff" or "mid" => "audio",
        "pdf" or "doc" or "docx" or "docm" or "xls" or "xlsx" or "xlsm" or "ppt" or "pptx" or "pptm" or "txt" or "md" or "rtf" or "csv" or "tsv" or "odt" or "ods" or "odp" or "pages" or "numbers" or "key"
            or "epub" or "html" or "htm" or "json" or "xml" or "ics" or "vcf" or "srt" or "log" => "document",
        "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" or "xz" or "iso" or "dmg" or "cab" => "archive",
        "exe" or "msi" or "apk" or "app" or "appx" or "msix" or "bat" or "cmd" or "ps1" or "jar" or "com" or "scr" or "deb" or "pkg" => "app",
        _ => "other",
    };
}

public sealed class SharedFiles(Func<IReadOnlyList<SharedFolder>> usual, Func<FilesChoice> choice)
{
    static readonly StringComparison Same = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    static readonly StringComparer Alike = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    /// <summary>§35.4: nobody means these.</summary>
    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".git", "build", "DerivedData", "__pycache__", "venv", "$RECYCLE.BIN", "Library", "AppData", "System Volume Information" };
    /// <summary>FILE_ATTRIBUTE_RECALL_ON_OPEN, …ON_DATA_ACCESS and OFFLINE: only the name is here.</summary>
    const FileAttributes Elsewhere = (FileAttributes)0x00040000 | (FileAttributes)0x00400000 | FileAttributes.Offline;
    static readonly EnumerationOptions Plain = new() { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true, RecurseSubdirectories = false };

    /// <summary>The folders other devices can see, as the person has them.</summary>
    public IReadOnlyList<SharedFolder> Folders()
    {
        var c = choice();
        return usual().Where(f => !c.Removed.Contains(f.Path, Alike)).Concat(c.Added.Select(p => new SharedFolder(NameOf(p), p, IsDisk(p) ? "disk" : "folder")))
            .Where(f => f.Path.Length > 0 && Directory.Exists(f.Path)).DistinctBy(f => f.Path, Alike).ToList();
    }

    static bool IsDisk(string p) => string.Equals(Path.GetPathRoot(p)?.TrimEnd('\\', '/'), p.TrimEnd('\\', '/'), Same);
    static string NameOf(string p) => Path.GetFileName(p.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : p.TrimEnd('\\', '/');

    /// <summary>A folder that may be added: never one of the system's, another person's or a hidden one.</summary>
    /// <param name="home">The person's own folder.</param>
    public static bool MayAdd(string path, string home)
    {
        string full;
        try { full = Real(Path.GetFullPath(path)); } catch { return false; }
        if (!Directory.Exists(full) || full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        home = Real(home);
        // All of the person's own folder holds what no other device needs to see.
        if (string.Equals(full, home, Same) || Within(home, full)) return false;
        if (Within(full, home)) return Under(full, home);
        // Else a disk of its own, or a folder on one: never the one the system is on.
        var system = Path.GetPathRoot(Environment.SystemDirectory.Length > 0 ? Environment.SystemDirectory : "/");
        return OperatingSystem.IsWindows() && !string.Equals(Path.GetPathRoot(full), system, Same) && Under(full, Path.GetPathRoot(full)!);
    }

    static bool Within(string path, string root) => path.Equals(root, Same) || path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, Same);

    /// <summary>Nothing on the way from the root to it is hidden, the system's or never meant.</summary>
    static bool Under(string full, string root)
    {
        var at = root;
        foreach (var part in full.Length <= root.Length ? [] : full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith('.') || Never.Contains(part)) return false;
            at = Path.Combine(at, part);
            try { if ((File.GetAttributes(at) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false; } catch { return false; }
        }
        return true;
    }

    /// <summary>Where it really is, with every link on the way followed.</summary>
    public static string Real(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        var at = root;
        var left = 40;
        var parts = new Stack<string>(path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse());
        while (parts.TryPop(out var part))
        {
            var next = Path.Combine(at, part);
            string? to = null;
            try { to = new FileInfo(next).LinkTarget ?? new DirectoryInfo(next).LinkTarget; } catch { /* it isn't a link anybody can read */ }
            if (to is null || --left < 0) { at = next; continue; }
            var full = Path.GetFullPath(to, at);
            root = Path.GetPathRoot(full) ?? "";
            at = root;
            foreach (var p in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse()) parts.Push(p);
        }
        return at;
    }

    /// <summary>
    /// The place itself when other devices may see it now, else null. Links are followed first and looked at again, at every question: a file
    /// that was moved out of the folders after it was listed is closed.
    /// </summary>
    public string? Open(string path)
    {
        string real;
        try { real = Real(Path.GetFullPath(path)); } catch { return null; }
        var name = Path.GetFileName(real);
        foreach (var f in Folders())
        {
            var root = Real(f.Path);
            if (!Within(real, root)) continue;
            return Under(real, root) && !(name.Length > 0 && !string.Equals(real, root, Same) && WorkPlaces.Secret(name)) ? real : null;
        }
        return null;
    }

    /// <summary>One file or folder, or null when it's gone or was never allowed.</summary>
    public SharedItem? Look(string path)
    {
        if (Open(path) is not { } real) return null;
        try
        {
            if (Directory.Exists(real)) return Item(new DirectoryInfo(real), path);
            var f = new FileInfo(real);
            return f.Exists ? Item(f, path) : null;
        }
        catch { return null; }
    }

    /// <summary>It is there, but shut; or not there at all.</summary>
    public string Why(string path) { try { return (File.Exists(path) || Directory.Exists(path)) && Open(path) is null ? "denied" : "notFound"; } catch { return "notFound"; } }

    static SharedItem Item(FileSystemInfo i, string path)
    {
        var name = NameOf(path);
        var cloud = i is FileInfo && (i.Attributes & Elsewhere) != 0;
        return i is FileInfo f ? new(path, name, false, f.Length, f.LastWriteTimeUtc, FileWords.Kind(name), cloud) : new(path, name, true, 0, i.LastWriteTimeUtc, "other", false);
    }

    /// <summary>What is in a folder, without what is never shown.</summary>
    public IEnumerable<SharedItem> List(string dir)
    {
        if (Open(dir) is not { } real) yield break;
        foreach (var e in Each(new DirectoryInfo(real)))
        {
            var path = Path.Combine(dir, e.Name);
            if (e.LinkTarget is not null) { if (Look(path) is { } to) yield return to; }
            else yield return Item(e, path);
        }
    }

    static IEnumerable<FileSystemInfo> Each(DirectoryInfo dir)
    {
        IEnumerator<FileSystemInfo> all;
        try { all = dir.EnumerateFileSystemInfos("*", Plain).GetEnumerator(); } catch { yield break; }
        using var _ = all;
        while (true)
        {
            try { if (!all.MoveNext()) yield break; } catch { yield break; }
            var e = all.Current;
            if (e.Name.StartsWith('.') || Never.Contains(e.Name) || e is FileInfo && WorkPlaces.Secret(e.Name)) continue;
            yield return e;
        }
    }

    /// <summary>
    /// Looks through the folders for names, those on top first. Links aren't followed here (what they lead to is found where it is), and
    /// folders that are only in the cloud aren't opened.
    /// </summary>
    /// <param name="go">False ends it.</param>
    public IEnumerable<(SharedItem Item, string Where)?> Walk(string? dir, int deepest, Func<bool> go)
    {
        var next = new Queue<(DirectoryInfo Dir, string[] Where, int Level)>();
        if (dir is null) foreach (var f in Folders()) next.Enqueue((new(f.Path), [f.Name], 1));
        else if (Open(dir) is { } real) next.Enqueue((new(real), Above(dir), 1));
        while (next.TryDequeue(out var at))
            foreach (var e in Each(at.Dir))
            {
                if (!go()) yield break;
                if (e.LinkTarget is not null) { yield return null; continue; }
                if (e is DirectoryInfo sub && at.Level < deepest && (sub.Attributes & Elsewhere) == 0) next.Enqueue((sub, [.. at.Where, sub.Name], at.Level + 1));
                yield return (Item(e, e.FullName), string.Join(" › ", at.Where.TakeLast(3)));
            }
    }

    /// <summary>The names from the folder shown first down to this one.</summary>
    string[] Above(string dir)
    {
        var real = Real(dir);
        foreach (var f in Folders())
        {
            var root = Real(f.Path);
            if (Within(real, root)) return [f.Name, .. real.Length > root.Length ? real[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries) : []];
        }
        return [NameOf(dir)];
    }

    /// <summary>The files in a folder and below, for packing it: what is never shown isn't in it either.</summary>
    public IEnumerable<(string Path, string Inside, long Size)> Whole(string dir, bool cloud)
    {
        if (Open(dir) is not { } real) yield break;
        var next = new Queue<(DirectoryInfo Dir, string Inside)>();
        next.Enqueue((new(real), NameOf(dir)));
        while (next.TryDequeue(out var at))
            foreach (var e in Each(at.Dir))
            {
                if (e.LinkTarget is not null) continue;
                if (e is DirectoryInfo sub) next.Enqueue((sub, at.Inside + "/" + sub.Name));
                else if (e is FileInfo f && (cloud || (f.Attributes & Elsewhere) == 0)) yield return (f.FullName, at.Inside + "/" + f.Name, f.Length);
            }
    }
}

/// <summary>
/// What a file is called to one device: made up, for this computer alone to read, never a path (§35.2). An id holds as long as it's used and
/// an hour longer; the longest unused go first.
/// </summary>
public sealed class FileIds(Func<DateTime> clock, int most = 20_000)
{
    static readonly TimeSpan Holds = TimeSpan.FromHours(1);
    sealed class Entry { public required string Id, Path; public DateTime Used; public required LinkedListNode<string> Place; }
    readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal), _byPath = new(StringComparer.Ordinal);
    readonly LinkedList<string> _order = new();
    readonly object _gate = new();

    public string Of(string path)
    {
        lock (_gate)
        {
            if (_byPath.TryGetValue(path, out var had)) { Touch(had); return had.Id; }
            string id;
            do id = "f:" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9)).Replace('+', '-').Replace('/', '_'); while (_byId.ContainsKey(id));
            var e = new Entry { Id = id, Path = path, Used = clock(), Place = _order.AddLast(id) };
            _byId[id] = _byPath[path] = e;
            while (_byId.Count > most) Drop(_byId[_order.First!.Value]);
            return id;
        }
    }

    public string? Path(string id)
    {
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var e)) return null;
            Touch(e);
            return e.Path;
        }
    }

    /// <summary>The device went: what it knows holds for an hour. Called now and then while it's away.</summary>
    public void Tidy() { lock (_gate) while (_order.First is { } first && clock() - _byId[first.Value].Used > Holds) Drop(_byId[first.Value]); }
    public int Count { get { lock (_gate) return _byId.Count; } }

    void Touch(Entry e) { e.Used = clock(); _order.Remove(e.Place); _order.AddLast(e.Place); }
    void Drop(Entry e) { _byId.Remove(e.Id); _byPath.Remove(e.Path); _order.Remove(e.Place); }
}
