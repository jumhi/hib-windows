// H.I.B for Windows: a small settings file that must not get lost. A file that can't be read right now (a virus scanner has it open, the
// PC lost power while it was written) isn't the same as no file: it's waited for, then the last good copy counts.
using System.Text;

namespace HIB.Features;

public static class SafeFile
{
    /// <summary>What became of the file itself.</summary>
    public enum State { Missing, Good, Broken, Locked }

    /// <summary>How long a file that can't be read is waited for.</summary>
    public static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>"features.json" → "features.last.json".</summary>
    public static string CopyOf(string path) => Path.ChangeExtension(path, ".last" + Path.GetExtension(path));

    /// <summary>
    /// Reads it, or else its last good copy, or else (only when the file is gone or broken, not when somebody has it open) one of
    /// <paramref name="older"/>. <paramref name="parse"/> returns null for a text that's no good. A broken file stays as <c>.bak</c>.
    /// </summary>
    public static (State File, T? Value) Read<T>(string path, Func<string, T?> parse, params string?[] older) where T : class
    {
        T? Try(string text) { try { return parse(text); } catch { return null; } }
        var state = State.Missing;
        for (var until = DateTime.UtcNow + Patience; File.Exists(path);)
        {
            try
            {
                var text = File.ReadAllText(path);
                if (Try(text) is { } good) { Keep(path, text); return (State.Good, good); }
                state = State.Broken;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { state = State.Missing; }
            catch { state = State.Locked; }
            if (DateTime.UtcNow >= until) break;
            Thread.Sleep(100);
        }
        if (state == State.Broken) try { File.Copy(path, path + ".bak", true); } catch { }
        foreach (var other in state == State.Locked ? [CopyOf(path)] : older.Prepend(CopyOf(path)))
        {
            try { if (File.Exists(other) && Try(File.ReadAllText(other!)) is { } value) return (state, value); } catch { }
        }
        return (state, null);
    }

    /// <summary>Writes it whole or not at all, and only then puts it in the old one's place.</summary>
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            f.Write(new UTF8Encoding(false).GetBytes(text));
            f.Flush(true); // on the disk, not only in memory: a power cut would leave an empty file
        }
        File.Move(tmp, path, true);
    }

    /// <summary>This text is good: it's the copy from now on.</summary>
    public static void Keep(string path, string text)
    {
        try
        {
            var copy = CopyOf(path);
            if (!File.Exists(copy) || File.ReadAllText(copy) != text) Write(copy, text);
        }
        catch { /* the file itself is fine */ }
    }
}
