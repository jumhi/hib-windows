// The files the assistant can see, on the phone and on a computer (docs/SPACE.md §20.4): finding by name, kind and age, and what
// may be opened. No disk and no phone in here. Same rules as the Mac's PhoneAgentFilesLogic.swift.
using System.Globalization;

namespace HIB.Features.PhoneAgent;

/// <param name="Place">Where it lies, in plain words.</param>
public sealed record AgentFile(string Path, long Size, DateTime ModifiedUtc, string Place = "")
{
    /// <summary>For the model and for a disk: no control characters, slashes or colons get through, and nothing hidden.</summary>
    public string Name => AgentFiles.CleanName(Path);
}

public static class AgentFiles
{
    public static readonly string[] Places = ["whatsapp", "telegram", "downloads", "camera", "screenshots", "desktop", "documents", "selected", "clipboard", "anywhere"];
    public static readonly string[] Kinds = ["document", "photo", "video", "audio", "any"];
    /// <summary>Ten years, in minutes: on a computer an old file is as good as a new one. On the phone 90 days.</summary>
    public const int Longest = 60 * 24 * 3650, LongestOnPhone = 60 * 24 * 90;
    public const int Most = 20;

    public static string CleanName(string path)
    {
        var last = path.Split('/', '\\').LastOrDefault(p => p.Length > 0) ?? "file";
        var clean = string.Concat(last.Select(c => char.IsControl(c) || "<>:\"|?*".Contains(c) ? '_' : c)).TrimEnd(' ', '.');
        return clean.Length == 0 || clean[0] == '.' ? "file" + clean : clean;
    }

    static string Ext(string name) => System.IO.Path.GetExtension(name).TrimStart('.').ToLowerInvariant();

    public static string KindOf(string name) => Ext(name) switch
    {
        "jpg" or "jpeg" or "png" or "webp" or "heic" or "gif" or "bmp" or "tif" or "tiff" => "photo",
        "mp4" or "mov" or "mkv" or "3gp" or "webm" or "avi" or "wmv" or "m4v" => "video",
        "opus" or "mp3" or "m4a" or "aac" or "ogg" or "wav" or "flac" or "wma" => "audio",
        _ => "document",
    };

    static readonly HashSet<string> Documents =
        ["pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "odp", "rtf", "txt", "md", "csv", "tsv", "log", "epub", "xps", "ics", "vcf"];

    /// <summary>
    /// Like a double-click, but only for what is known to be a document, a picture, a video or sound. Everything else stays shut: what Windows
    /// runs (exe, msi, bat, cmd, ps1, vbs, js, lnk, url, reg, hta, scr…), Office files with macros, web pages, archives, disk images.
    /// </summary>
    public static bool MayOpen(string name) => KindOf(name) != "document" || Documents.Contains(Ext(name));

    /// <summary>Newest first, each once. <paramref name="query"/>: words in any order in the name. Nothing found is an empty list, never a guess.</summary>
    public static List<AgentFile> Pick(IEnumerable<AgentFile> files, string query, string kind, int limit = Most)
    {
        var words = AgentWords.Words(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var any = kind == "any" || !Kinds.Contains(kind);
        return files.Where(f => IsReal(f.Path) && (any || KindOf(f.Name) == kind) && words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => f.ModifiedUtc).DistinctBy(f => f.Path).Take(limit).ToList();
    }

    public static string Age(DateTime utc, DateTime nowUtc)
    {
        var t = nowUtc - utc;
        return t.TotalSeconds < 60 ? "just now" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min ago" : t.TotalDays < 1 ? $"{(int)t.TotalHours} h ago" : $"{(int)t.TotalDays} days ago";
    }

    public static string SizeText(long bytes) => bytes < 1_000_000 ? $"{Math.Max(1, bytes / 1000)} KB" : (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>"report.pdf", "report (2).pdf"…: never in the place of another file.</summary>
    public static string FreeName(string name, Func<string, bool> taken)
    {
        if (!taken(name)) return name;
        string end = System.IO.Path.GetExtension(name), start = System.IO.Path.GetFileNameWithoutExtension(name);
        for (var i = 2; i < 10_000; i++) if ($"{start} ({i}){end}" is var next && !taken(next)) return next;
        return Guid.NewGuid().ToString("N") + end;
    }

    // ---------------- the phone ----------------

    static string[] Roots(string place)
    {
        string[] whatsapp = ["/sdcard/Android/media/com.whatsapp", "/sdcard/Android/media/com.whatsapp.w4b", "/sdcard/WhatsApp"], telegram = ["/sdcard/Android/media/org.telegram.messenger", "/sdcard/Telegram"];
        return place switch
        {
            "whatsapp" => whatsapp,
            "telegram" => telegram,
            "downloads" => ["/sdcard/Download"],
            "camera" => ["/sdcard/DCIM"],
            "screenshots" => ["/sdcard/DCIM/Screenshots", "/sdcard/Pictures/Screenshots"],
            _ => [.. whatsapp, .. telegram, "/sdcard/Download", "/sdcard/DCIM", "/sdcard/Pictures", "/sdcard/Documents"],
        };
    }

    /// <summary>One command that only reads. Nothing the model said goes into it but the number of minutes, within limits.</summary>
    public static string PhoneCommand(string place, int minutes)
        => $"find {string.Join(" ", Roots(place))} -type f -size +0 -mmin -{Math.Clamp(minutes, 1, LongestOnPhone)} ! -path '*/.*' ! -path '*/Databases/*' ! -path '*/Backups/*' -printf '%T@\\t%s\\t%p\\n' 2>/dev/null | sort -rn | head -600";

    public static List<AgentFile> ParsePhone(string output)
    {
        var files = new List<AgentFile>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.TrimEnd('\r').Split('\t', 3);
            if (p.Length == 3 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && t is > 0 and < 1e11 && long.TryParse(p[1], out var size) && p[2].StartsWith('/'))
                files.Add(new(p[2], size, DateTime.UnixEpoch.AddSeconds(t), PhonePlace(p[2])));
        }
        return files;
    }

    static string PhonePlace(string path)
    {
        var p = path.ToLowerInvariant();
        var sent = p.Contains("/sent/") ? ", sent by the user" : "";
        return p.Contains("com.whatsapp.w4b") ? "WhatsApp Business" + sent : p.Contains("com.whatsapp") ? "WhatsApp" + sent : p.Contains("telegram") ? "Telegram" + sent
            : p.Contains("/screenshots/") ? "Screenshots" : p.Contains("/dcim/") ? "Camera" : p.Contains("/download/") ? "Downloads" : "Phone storage";
    }

    /// <summary>WhatsApp keeps chat files in Media/&lt;folder&gt;/ or one folder deeper; stickers and unpacked archives aren't files anyone means.</summary>
    internal static bool IsReal(string path)
    {
        if (!path.Contains("/com.whatsapp", StringComparison.Ordinal)) return true;
        var at = path.IndexOf("/Media/", StringComparison.Ordinal);
        if (at < 0) return false;
        var rest = path[(at + 7)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        return rest.Length is 2 or 3 && !rest[0].Contains("Sticker") && !rest[0].Contains("Profile Photos");
    }
}
