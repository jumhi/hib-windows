// H.I.B assistant: which places on this computer are open to it, and which files stay shut (docs/SPACE.md §20.5). These limits hold however
// much the user allowed: a web page or a message must never talk the assistant past them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HIB.Core.Assistant;

/// <param name="Home">The user's own folder.</param>
/// <param name="Known">Desktop, Documents…: name → where it is now (OneDrive or another disk may hold them).</param>
/// <param name="Drives">The user's other disks, never the one Windows is on.</param>
public sealed record WorkPlaces(string Home, IReadOnlyDictionary<string, string> Known, IReadOnlyList<string> Drives)
{
    public const string Closed = "That place is closed to the assistant. It works in the user's own folders: Desktop, Documents, Downloads, Pictures, Videos, Music, OneDrive, others in the user's folder, and other disks.";
    public const string Main = "That is one of the user's main folders. It stays where it is.";

    static readonly StringComparison Same = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    static readonly HashSet<string> NotTheUsers = new(StringComparer.OrdinalIgnoreCase) { "AppData", "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information", "Recovery" };

    /// <summary>"Desktop/Work", "~/Documents", a full path, or "" for the user's folder → a full path; null when it isn't one.</summary>
    public string? Resolve(string said)
    {
        var s = said.Trim();
        if (s is "~" or "") return Home;
        if (s.StartsWith("~/") || s.StartsWith(@"~\")) s = s[2..];
        try
        {
            if (Path.IsPathFullyQualified(s)) return Path.GetFullPath(s);
            if (Path.IsPathRooted(s) || s.Contains(':')) return null;
            var parts = s.Split('/', '\\');
            var root = Known.FirstOrDefault(k => k.Key.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).Value;
            return Path.GetFullPath(root is null ? Path.Combine(Home, Path.Combine(parts)) : Path.Combine([root, .. parts[1..]]));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>
    /// Null: open to the assistant. Else why not. <paramref name="change"/>: it would be moved, renamed or thrown away. Every folder on the way is
    /// looked at as it is on the disk, so a short name (APPDAT~1) or a link leads nowhere else.
    /// </summary>
    public string? Shut(string path, bool change = false)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); } catch { return Closed; }
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.IndexOf(':', Math.Min(2, full.Length)) >= 0) return Closed; // another computer, a device, a hidden stream
        var roots = Known.Values.Append(Home).Concat(Drives).Where(r => r.Length > 0).Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)));
        if (roots.Where(r => Within(full, r)).OrderByDescending(r => r.Length).FirstOrDefault() is not { } root) return Closed;
        var rest = full.Length <= root.Length ? [] : full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var at = root.EndsWith(':') ? root + Path.DirectorySeparatorChar : root;
        foreach (var part in rest)
        {
            if (part.StartsWith('.') || NotTheUsers.Contains(part)) return Closed;
            at = Path.Combine(at, part);
            try
            {
                FileSystemInfo i = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
                if (!i.Exists) continue;
                if ((i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || i.LinkTarget is not null) return Closed;
            }
            catch { return Closed; }
        }
        return change && (rest.Length == 0 || roots.Any(r => Within(r, full))) ? Main : null;
    }

    static bool Within(string path, string root) => path.Equals(root, Same) || path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, Same);

    // ---------------- names ----------------

    static readonly HashSet<string> Keys = ["pem", "p12", "pfx", "ppk", "keystore", "jks", "kdbx", "env", "asc", "gpg", "ovpn", "rdp", "keychain", "wallet"];
    static readonly string[] Telling = ["password", "passwort", "passcode", "seed phrase", "recovery code", "recovery-code", "recovery key", "backup-code", "backup code", "private key", "credential", "كلمة السر", "كلمات السر"];
    /// <summary>Keys and lists of passwords are never read out, wherever they lie.</summary>
    public static bool Secret(string name)
    {
        var n = name.ToLowerInvariant();
        return Keys.Contains(Path.GetExtension(n).TrimStart('.')) || n.StartsWith(".env") || n.StartsWith("id_rsa") || n.StartsWith("id_ed25519") || Telling.Any(n.Contains);
    }

    /// <summary>What it may write itself: words, never something that could run.</summary>
    public static readonly HashSet<string> Written = ["txt", "md", "csv", "tsv", "json", "html", "xml", "ics", "vcf", "srt", "docx", "rtf"];

    static readonly HashSet<string> Devices = new(new[] { "CON", "PRN", "AUX", "NUL" }.Concat(Enumerable.Range(1, 9).SelectMany(i => new[] { "COM" + i, "LPT" + i })), StringComparer.OrdinalIgnoreCase);
    public static string NewName(string said, string fallback)
    {
        var n = string.Concat(said.Where(c => !char.IsControl(c)).Select(c => "<>:\"/\\|?*".Contains(c) ? '-' : c)).Trim().TrimStart('.');
        n = (n.Length > 120 ? n[..120] : n).TrimEnd(' ', '.');
        return n.Length == 0 || Devices.Contains(n.Split('.')[0].TrimEnd()) ? fallback : n;
    }
    /// <summary>A new name keeps what kind of file it is.</summary>
    public static string Renamed(string old, string said)
    {
        string ext = Path.GetExtension(old), n = NewName(said, old);
        return ext.Length < 2 || Path.GetExtension(n).Equals(ext, StringComparison.OrdinalIgnoreCase) ? n : n + ext;
    }
}
