// H.I.B assistant: folders, documents and pictures on this computer (docs/SPACE.md §20.5), for the assistant here and for the one on another
// of the user's devices. Nothing is ever replaced, and what is thrown away goes to the Recycle Bin. WorkPlaces says what stays shut.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using HIB.Core.Link;
using HIB.Features.PhoneAgent;
using UglyToad.PdfPig;

namespace HIB.Core.Assistant;

public sealed class AssistantWork(IAssistantFileSource source, AssistantFiles files)
{
    public static readonly HashSet<string> Ops = ["folder", "read", "write", "arrange", "picture", "script", "shelf"];
    public const int MostRead = 20_000, MostListed = 80;

    /// <summary>The screen, or only its front window, as a JPEG at full size; null when Windows won't give one. Set by the host.</summary>
    public Func<bool, byte[]?>? Photograph { get; set; }
    /// <summary>The picture on the clipboard as a PNG, or null. Set by the app.</summary>
    public Func<Task<byte[]?>>? CopiedPicture { get; set; }

    sealed class No(string text) : Exception(text);

    WorkPlaces Places()
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "Screenshots", "OneDrive" })
            if (source.Folder(n.ToLowerInvariant()) is { Length: > 0 } at && Directory.Exists(at)) known[n] = at;
        if (known.TryGetValue("Videos", out var v)) known["Movies"] = v; // as a Mac calls it
        return new(source.Home, known, source.Drives());
    }

    public async Task<JsonObject> DoAsync(string op, JsonElement d, CancellationToken ct)
    {
        string S(string k) => d.Str(k) ?? "";
        try
        {
            switch (op)
            {
                case "folder": return await Task.Run(() => Folder(S("path")), ct).ConfigureAwait(false);
                case "read": return new() { ["ok"] = true, ["text"] = await Task.Run(() => Read(S("file")), ct).ConfigureAwait(false) };
                case "write": return Made(await Task.Run(() => Write(S("text"), S("name"), S("path")), ct).ConfigureAwait(false));
                case "arrange": return Made(await Task.Run(() => Arrange(S("do"), S("file"), S("path"), S("name")), ct).ConfigureAwait(false));
                case "picture": return Made(await PictureAsync(S("what"), S("name")).ConfigureAwait(false));
                case "script": return await ScriptAsync(S("lang"), S("code"), S("arg"), ct).ConfigureAwait(false);
                case "shelf": return await Task.Run(() => Shelf(S("do"), S("name"), S("lang"), S("code"), S("about")), ct).ConfigureAwait(false);
                default: return Not("There is no such action.");
            }
        }
        catch (No e) { return Not(e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Not("Windows didn't allow it: the file may be open in a program, or the disk is full or read-only."); }
    }

    static JsonObject Not(string text) => new() { ["ok"] = false, ["error"] = AssistantError.Failed, ["text"] = text };
    JsonObject Made(string path) => new() { ["ok"] = true, ["files"] = new JsonArray(files.Fact(path, Path.GetFileName(Path.GetDirectoryName(path)) ?? "")) };

    // ---------------- where ----------------

    string Open(string path, bool change = false) => Places().Shut(path, change) is { } no ? throw new No(no) : Path.GetFullPath(path);

    string Place(string said)
    {
        var at = files.PathOf(said) ?? Places().Resolve(said) ?? throw new No(WorkPlaces.Closed);
        at = Open(at);
        return Directory.Exists(at) ? at : throw new No($"There is no folder “{said}”. Look in its parent folder with look_in_folder.");
    }

    string File_(string id, bool change = false)
        => files.PathOf(id) is { } p && (File.Exists(p) || Directory.Exists(p)) ? Open(p, change) : throw new No("That file isn't there any more. Look for it again.");

    static bool Taken(string path) => File.Exists(path) || Directory.Exists(path);
    static string Free(string name, string folder) => Path.Combine(folder, AgentFiles.FreeName(name, n => Taken(Path.Combine(folder, n))));

    JsonObject Folder(string said)
    {
        var at = Place(said);
        var places = Places();
        var all = new DirectoryInfo(at).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true })
            .Where(i => !i.Name.StartsWith('.') && places.Shut(i.FullName) is null).Take(5_000).OrderByDescending(i => i.LastWriteTimeUtc).ToList();
        return new() { ["ok"] = true, ["count"] = all.Count, ["files"] = new JsonArray(all.Take(MostListed).Select(i => (JsonNode)files.Fact(i.FullName, Path.GetFileName(at))).ToArray()) };
    }

    // ---------------- documents ----------------

    string Read(string id)
    {
        var p = File_(id);
        if (Directory.Exists(p)) throw new No("That is a folder. Use look_in_folder.");
        if (WorkPlaces.Secret(Path.GetFileName(p))) throw new No("That looks like keys or passwords. The assistant never reads those; the user can open it.");
        string? text;
        try { text = Words(p); } catch (Exception e) when (e is not (IOException or UnauthorizedAccessException)) { text = null; }
        if (string.IsNullOrWhiteSpace(text)) throw new No("There are no words in it that can be read. Open it with open_file and look at the screen.");
        text = text.Trim();
        return text.Length <= MostRead ? text : text[..MostRead] + $"\n… ({text.Length - MostRead} more letters)";
    }

    static string? Words(string p)
    {
        var size = new FileInfo(p).Length;
        if (size > 60_000_000) return null;
        switch (Path.GetExtension(p).ToLowerInvariant())
        {
            case ".pdf":
            {
                using var doc = PdfDocument.Open(p);
                var all = new StringBuilder();
                var said = 0;
                for (var i = 1; i <= Math.Min(doc.NumberOfPages, 60) && all.Length <= MostRead; i++)
                {
                    var words = string.Join(" ", UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(doc.GetPage(i)).Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    said += words.Count(char.IsLetterOrDigit);
                    all.Append($"[page {i}]\n{words}\n");
                }
                return said > 0 ? all.ToString() : null; // only pictures of pages
            }
            case ".docx": return Packed(p, "word/document.xml", "p", "t", "tab", "br");
            case ".odt": return Packed(p, "content.xml", "p", null, "tab", "line-break");
            case ".rtf" or ".doc": return null;
            default:
            {
                if (size > 5_000_000) return null;
                var data = File.ReadAllBytes(p);
                if (data is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..]) return new StreamReader(new MemoryStream(data), Encoding.Unicode, true).ReadToEnd();
                if (data.AsSpan(0, Math.Min(4096, data.Length)).Contains((byte)0)) return null;
                try { return new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF'); } catch (DecoderFallbackException) { return Encoding.Latin1.GetString(data); }
            }
        }
    }

    /// <summary>The paragraphs of a document that is a zip of XML.</summary>
    static string? Packed(string p, string part, string paragraph, string? run, string tab, string line)
    {
        using var zip = ZipFile.OpenRead(p);
        if (zip.GetEntry(part) is not { Length: < 40_000_000 } entry) return null;
        using var s = entry.Open();
        using var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 40_000_000 });
        var all = new StringBuilder();
        foreach (var para in XDocument.Load(x).Descendants().Where(e => e.Name.LocalName == paragraph))
        {
            foreach (var n in para.DescendantNodes())
                if (n is XText t && (run is null || t.Parent?.Name.LocalName == run)) all.Append(t.Value);
                else if (n is XElement e && e.Name.LocalName == tab) all.Append('\t');
                else if (n is XElement b && b.Name.LocalName == line) all.Append('\n');
            all.Append('\n');
            if (all.Length > MostRead * 2) break;
        }
        return all.ToString();
    }

    string Write(string text, string name, string folder)
    {
        var at = Place(folder.Length == 0 ? "Desktop" : folder);
        var n = WorkPlaces.NewName(name, "Note.txt");
        if (Path.GetExtension(n).Length < 2) n += ".txt";
        var ext = Path.GetExtension(n).TrimStart('.').ToLowerInvariant();
        if (!WorkPlaces.Written.Contains(ext)) throw new No($"It can write {string.Join(", ", WorkPlaces.Written.Order())}.");
        var to = Free(n, at);
        using var s = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
        if (ext == "docx") Docx(s, text);
        else s.Write(ext == "rtf" ? Encoding.ASCII.GetBytes(Rtf(text)) : ext is "csv" or "tsv" ? [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)] /* or Excel shows Arabic wrongly */ : Encoding.UTF8.GetBytes(text));
        return to;
    }

    static string Rtf(string text)
    {
        var b = new StringBuilder(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs22 ");
        foreach (var c in text.ReplaceLineEndings("\n"))
            b.Append(c switch { '\n' => "\\par\n", '\\' or '{' or '}' => "\\" + c, < (char)128 => c.ToString(), _ => $"\\u{(short)c}?" });
        return b.Append('}').ToString();
    }

    static void Docx(Stream to, string text)
    {
        using var zip = new ZipArchive(to, ZipArchiveMode.Create, leaveOpen: true);
        void Part(string name, XElement x) { using var s = zip.CreateEntry(name).Open(); new XDocument(x).Save(s); }
        XNamespace c = "http://schemas.openxmlformats.org/package/2006/content-types", r = "http://schemas.openxmlformats.org/package/2006/relationships", w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        Part("[Content_Types].xml", new(c + "Types",
            new XElement(c + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(c + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(c + "Override", new XAttribute("PartName", "/word/document.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"))));
        Part("_rels/.rels", new(r + "Relationships", new XElement(r + "Relationship", new XAttribute("Id", "r1"),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"), new XAttribute("Target", "word/document.xml"))));
        var plain = string.Concat(text.ReplaceLineEndings("\n").Where(ch => ch is '\n' or '\t' || !char.IsControl(ch)));
        Part("word/document.xml", new(w + "document", new XAttribute(XNamespace.Xmlns + "w", w), new XElement(w + "body",
            plain.Split('\n').Select(l => new XElement(w + "p",
                l.Any(ch => ch is >= '\u0590' and <= '\u08FF') ? new XElement(w + "pPr", new XElement(w + "bidi")) : null,
                new XElement(w + "r", new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), l)))))));
    }

    // ---------------- moving things ----------------

    string Arrange(string what, string id, string folder, string name)
    {
        if (what == "new_folder")
        {
            var made = Free(WorkPlaces.NewName(name, "New folder"), Place(folder.Length == 0 ? "Desktop" : folder));
            Directory.CreateDirectory(made);
            return made;
        }
        var p = File_(id, change: what is not ("copy" or "zip"));
        string old = Path.GetFileName(p), at = Path.GetDirectoryName(p)!;
        var isFolder = Directory.Exists(p);
        switch (what)
        {
            case "move" or "copy":
            {
                var into = Place(folder);
                if (what == "move" && into.Equals(at, StringComparison.OrdinalIgnoreCase)) return p;
                if (isFolder && (into + Path.DirectorySeparatorChar).StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new No("A folder can't go into itself.");
                var to = Free(name.Length == 0 ? old : isFolder ? WorkPlaces.NewName(name, old) : WorkPlaces.Renamed(old, name), into);
                if (what == "copy") { if (isFolder) CopyFolder(p, to); else File.Copy(p, to); return to; }
                if (!isFolder) File.Move(p, to);
                else if (string.Equals(Path.GetPathRoot(p), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) Directory.Move(p, to);
                else throw new No("A folder can't move to another disk in one go. Copy it there, then put the old one in the Recycle Bin.");
                files.Moved(p, to);
                return to;
            }
            case "rename":
            {
                if (name.Trim().Length == 0) throw new No("It needs a new name.");
                var n = isFolder ? WorkPlaces.NewName(name, old) : WorkPlaces.Renamed(old, name);
                if (n == old) return p;
                var to = Free(n, at);
                if (isFolder) Directory.Move(p, to); else File.Move(p, to);
                files.Moved(p, to);
                return to;
            }
            case "trash":
                if (!source.Recycle(p)) throw new No("It couldn't be put in the Recycle Bin, so it's still there. The user can delete it.");
                return p;
            case "zip":
            {
                var to = Free((isFolder ? old : Path.GetFileNameWithoutExtension(old)) + ".zip", at);
                if (isFolder) ZipFile.CreateFromDirectory(p, to, CompressionLevel.Optimal, includeBaseDirectory: true);
                else { using var z = ZipFile.Open(to, ZipArchiveMode.Create); z.CreateEntryFromFile(p, old); }
                return to;
            }
            default: throw new No("There is no such action.");
        }
    }

    static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var i in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            if (i.LinkTarget is not null) continue;
            var there = Path.Combine(to, i.Name);
            if (i is DirectoryInfo) CopyFolder(i.FullName, there); else File.Copy(i.FullName, there);
        }
    }

    // ---------------- scripts (§37.1) ----------------

    /// <summary>What holds a script on this system; null: scripts can't run here.</summary>
    public IScriptFence? Fence { get; set; } = OperatingSystem.IsWindows() ? new ScriptFence() : null;
    int _running;

    async Task<JsonObject> ScriptAsync(string lang, string code, string input, CancellationToken ct)
    {
        if (ScriptRules.No(lang, code) is { } no) throw new No(no);
        if (Fence is not { } fence) throw new No("Scripts can't run on this computer.");
        if (fence.Program(lang) is null) throw new No($"There is no {(lang == "python" ? "Python" : "JavaScript")} on this PC. Write it for powershell.");
        if (input.Length > 2000) throw new No("What the script is given is too long.");
        if (Interlocked.Exchange(ref _running, 1) == 1) throw new No("Another command is still running.");
        try
        {
            var folders = Places().Known.Where(k => k.Key is "Desktop" or "Documents" or "Downloads" or "Pictures" or "Videos" or "Music").ToDictionary();
            var r = await fence.RunAsync(lang, code, input, folders, ct).ConfigureAwait(false);
            var text = r.Text.Length <= 8000 ? r.Text : r.Text[..8000] + $"\n… ({r.Text.Length - 8000} more letters)";
            return r.Late ? throw new No("It took longer than a minute and was stopped.") : r.Exit != 0 ? throw new No("It failed: " + (text.Length == 0 ? $"no reason given (0x{r.Exit:X})" : text)) : new() { ["ok"] = true, ["text"] = text };
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException) { throw new No("Windows couldn't build the fence around it, so it didn't run."); }
        finally { Volatile.Write(ref _running, 0); }
    }

    /// <summary>The scripts the user keeps, in Documents.</summary>
    JsonObject Shelf(string what, string name, string lang, string code, string about)
    {
        var at = Path.Combine(source.Folder("documents") is { Length: > 0 } d ? d : throw new No("There is no Documents folder."), ScriptRules.Folder);
        var kept = Directory.Exists(at) ? Directory.GetFiles(at).Select(f => Path.GetFileName(f)!).Where(f => !f.StartsWith('.') && ScriptRules.Language(f) is not null).Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
        string Text(string f)
        {
            var p = Open(Path.Combine(at, f));
            return new FileInfo(p).Length < 100_000 ? File.ReadAllText(p) : throw new No($"{f} can't be read.");
        }
        // What was there goes to the Recycle Bin, so nothing is ever lost.
        void Away(string f) { if (!source.Recycle(Open(Path.Combine(at, f)))) throw new No($"{f} couldn't be put in the Recycle Bin, so it's still there."); }
        switch (what)
        {
            case "list": return new()
            {
                ["ok"] = true,
                ["scripts"] = new JsonArray(kept.Take(200).Select(f => { string says; try { says = ScriptRules.About(Text(f)); } catch (No) { says = ""; } return (JsonNode)new JsonObject { ["name"] = f, ["lang"] = ScriptRules.Language(f), ["about"] = says }; }).ToArray()),
            };
            case "keep":
            {
                if (ScriptRules.No(lang, code) is { } no) throw new No(no);
                var f = ScriptRules.File(WorkPlaces.NewName(name, "Script"), lang);
                var old = kept.FirstOrDefault(k => k.Equals(f, StringComparison.OrdinalIgnoreCase));
                Directory.CreateDirectory(at);
                Open(at);
                if (old is not null) Away(old);
                // With the mark in front Windows PowerShell reads other alphabets rightly.
                using (var s = new FileStream(Path.Combine(at, f), FileMode.CreateNew, FileAccess.Write)) using (var w = new StreamWriter(s, new UTF8Encoding(lang == "powershell"))) w.Write(ScriptRules.Headed(code, about, lang));
                return new() { ["ok"] = true, ["name"] = f, ["changed"] = old is not null };
            }
            case "read" or "remove":
            {
                if (ScriptRules.Pick(name, kept) is not { } f) throw new No(kept.Count == 0 ? "There are no scripts yet." : $"No single script is called that. There are: {string.Join(", ", kept.Take(40))}.");
                if (what == "read") return new() { ["ok"] = true, ["name"] = f, ["lang"] = ScriptRules.Language(f), ["code"] = Text(f) };
                Away(f);
                return new() { ["ok"] = true, ["name"] = f };
            }
            default: throw new No("There is no such action.");
        }
    }

    // ---------------- pictures ----------------

    async Task<string> PictureAsync(string what, string name)
    {
        var (data, kind) = what switch
        {
            "wallpaper" => (source.Wallpaper() ?? throw new No("This PC has a plain colour or a slideshow as its background, not a picture. Offer a picture of the screen instead (what: screen)."), "Wallpaper"),
            "clipboard" => (CopiedPicture is { } copied && await copied().ConfigureAwait(false) is { } c ? c : throw new No("What was copied isn't a picture."), "Copied picture"),
            "screen" or "window" => (Photograph?.Invoke(what == "window") ?? throw new No("Windows didn't give out a picture of the screen."), what == "window" ? "Window" : "Screen"),
            _ => throw new No("It can save: wallpaper, screen, window, clipboard."),
        };
        var ext = data switch { [0x89, 0x50, 0x4E, 0x47, ..] => ".png", [0xFF, 0xD8, ..] => ".jpg", [0x42, 0x4D, ..] => ".bmp", _ => throw new No("That picture is of a kind H.I.B doesn't know.") };
        var pictures = source.Folder("pictures") is { Length: > 0 } p ? p : throw new No("There is no Pictures folder.");
        var at = Path.Combine(pictures, "H.I.B");
        Directory.CreateDirectory(at);
        var stem = name.Trim().Length == 0 ? $"{kind} {DateTime.Now:yyyy-MM-dd HH.mm}" : WorkPlaces.NewName(name, kind);
        if (Path.GetExtension(stem).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp") stem = Path.GetFileNameWithoutExtension(stem);
        var to = Free(stem + ext, at);
        await using var s = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
        await s.WriteAsync(data).ConfigureAwait(false);
        return to;
    }
}
