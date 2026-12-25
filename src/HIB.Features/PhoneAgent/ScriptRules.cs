// Scripts the assistant writes (docs/SPACE.md §37.1): which languages a computer has, what no script may contain, the question the user sees,
// and how a kept one is named and found. The fence around a script holds whatever is written in it; this says no sooner, and in words.
using System.Text.RegularExpressions;

namespace HIB.Features.PhoneAgent;

public static class ScriptRules
{
    public static readonly string[] OnWindows = ["powershell", "python", "javascript"], OnMac = ["applescript", "shell", "python", "javascript"];
    public const string Folder = "H.I.B Scripts";
    public const int Longest = 12_000;
    static readonly Dictionary<string, string> Endings = new() { ["shell"] = "sh", ["python"] = "py", ["javascript"] = "js", ["applescript"] = "applescript", ["powershell"] = "ps1" };

    static bool Has(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.CultureInvariant);

    /// <summary>Why a script can't run on Windows, or null.</summary>
    public static string? No(string language, string code)
    {
        var s = code.ToLowerInvariant();
        if (s.Trim().Length == 0) return "There is nothing in it.";
        if (code.Length > Longest) return "It is too long. Do it in smaller parts.";
        if (Has(s, @"\b(hib\.exe|h\.i\.b|airsync)\b")) return "H.I.B itself is the user's alone. Its own actions are in the tool hib.";
        const string offline = "Scripts have no internet. Use the browser, or send_file to the user's own devices.", closed = "That command is closed to the assistant.";
        if (Has(s, @"\.(pem|p12|pfx|ppk|kdbx|keystore|jks|(?<!\bprocess\.)env)\b|\bid_(rsa|ed25519)\b")) return "Keys and passwords stay shut.";
        switch (language)
        {
            case "powershell":
                // ` breaks a word in two without changing it
                s = s.Replace("`", "");
                if (Has(s, @"\b(runas|start-process|saps|invoke-expression|iex|encodedcommand|set-executionpolicy|set-mppreference|add-mppreference|schtasks|register-scheduledtask|new-service|set-service|sc\.exe|reg\.exe|regedit|new-itemproperty|set-itemproperty|netsh|bcdedit|vssadmin|diskpart|format-volume|clear-disk|get-credential|cmdkey|vaultcmd|convertfrom-securestring|add-type|bitsadmin|certutil|mshta|rundll32|wmic|invoke-command|enter-pssession|new-localuser|add-localgroupmember|stop-computer|restart-computer|get-clipboard|set-clipboard|set-acl|icacls|takeown)\b|\breg\s+(add|delete|save|import)\b|\bnet\s+(user|localgroup)\b|\bhk(lm|cu|cr|u):")) return closed;
                return Has(s, @"\b(invoke-webrequest|iwr|invoke-restmethod|irm|curl|wget|start-bitstransfer|send-mailmessage|test-netconnection)\b|net\.(webclient|http|sockets)") ? offline : null;
            case "python" or "javascript":
                if (Has(s, @"\b(runas|schtasks|reg\.exe|winreg|powershell|cmd\.exe|icacls|takeown|vssadmin)\b")) return closed;
                return Has(s, @"\bimport\s+(requests|httpx|aiohttp|smtplib|ftplib|paramiko)\b|\burlopen\b|\bfetch\s*\(|\baxios\b|require\(['""](https?|net)['""]\)") ? offline : null;
            default: return "On a Windows PC a script is powershell, python or javascript.";
        }
    }

    public static bool Sends(string code) => Has(code.ToLowerInvariant(), @"\b(send|reply|forward)\b");
    public static bool Deletes(string code)
        => Has(code.ToLowerInvariant().Replace("`", ""), @"\b(delete|empty|erase|remove|rm|rmdir|rd|ri|del|unlink|shred|truncate|rmtree|trash|remove-item|clear-content|clear-recyclebin)\b|\b(unlink|rm|rmdir)sync\b|\s-delete\b");

    /// <summary>The question for a script, with every word of it. What is in quotes is the script, not what the yes is about.</summary>
    public static string Question(string code, string on, string why, string input = "")
    {
        var what = (Sends(code), Deletes(code)) switch { (true, true) => " that sends something and deletes something", (true, _) => " that sends something", (_, true) => " that deletes something", _ => "" };
        return $"Run a command{what} on {on}?{(why.Length == 0 ? "" : " " + why)}\n\n“{Regex.Replace(code + (input.Length == 0 ? "" : "\n\nIt is given: " + input), "[“”«»]", "'")}”";
    }

    // ---------------- the ones that are kept ----------------

    public static string? Language(string file) => Path.GetExtension(file).TrimStart('.').ToLowerInvariant() is var e && Endings.FirstOrDefault(x => x.Value == e).Key is { } l ? l : null;
    /// <summary>"Sort my downloads.py" for a name as it was said. The language decides the ending.</summary>
    public static string File(string name, string language) => (Language(name) is null ? name : Path.GetFileNameWithoutExtension(name)) + "." + Endings.GetValueOrDefault(language, "txt");

    const string Says = "What it does: ";
    static string Mark(string language) => language switch { "javascript" => "// ", "applescript" => "-- ", _ => "# " };
    /// <summary>The script with what it does on top. H.I.B's own name in it would keep it from running.</summary>
    public static string Headed(string code, string about, string language)
    {
        var a = Regex.Replace(Regex.Replace(about, @"\s+", " ").Trim(), @"h\.i\.b", "HIB", RegexOptions.IgnoreCase);
        if (a.Length == 0) return code;
        a = Mark(language) + Says + (a.Length > 160 ? a[..160] : a);
        var lines = code.Split('\n').ToList();
        var at = lines[0].StartsWith("#!") ? 1 : 0;
        if (at < lines.Count && lines[at].StartsWith(Mark(language) + Says)) lines[at] = a; else lines.Insert(at, a);
        return string.Join('\n', lines);
    }
    public static string About(string code)
    {
        foreach (var line in code.Split('\n').Take(2)) if (line.IndexOf(Says, StringComparison.Ordinal) is >= 0 and var i) return line[(i + Says.Length)..].Trim();
        return "";
    }

    /// <summary>The one meant: its name, with or without the ending, or the only one with these words in it.</summary>
    public static string? Pick(string said, IReadOnlyList<string> files)
    {
        static string Plain(string s) => string.Concat((Language(s) is null ? s : Path.GetFileNameWithoutExtension(s)).ToLowerInvariant().Where(char.IsLetterOrDigit));
        var w = Plain(said);
        if (w.Length == 0) return null;
        if (files.FirstOrDefault(f => f.Equals(said, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        var same = files.Where(f => Plain(f) == w).ToList();
        if (same.Count == 1) return same[0];
        var some = files.Where(f => Plain(f).Contains(w)).ToList();
        return same.Count == 0 && some.Count == 1 ? some[0] : null;
    }
}
