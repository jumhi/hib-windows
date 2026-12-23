// H.I.B Desk: a mark on disk that says whether the 3D desk got as far as its first picture. When a graphics driver takes the whole app
// with it, nothing can be caught; but the mark is still there, and the next start shows the still desk instead of doing the same again.
using System;
using System.IO;

namespace HIB.Services;

/// <summary>
/// desk-start.txt: <c>trying|drew|still &lt;version&gt; &lt;times it failed&gt;</c>. One failed start: still pictures next time, then 3D gets one
/// more chance. Two: still pictures until H.I.B is updated or the user switches 3D on.
/// </summary>
public sealed class DeskStart
{
    readonly string _path, _version;
    int _failed;
    bool _trying;

    public DeskStart(string dir, string version)
    {
        (_path, _version) = (Path.Combine(dir, "desk-start.txt"), version);
        var state = "";
        try
        {
            var parts = File.ReadAllText(_path).Trim().Split(' ');
            if (parts.Length == 3 && parts[1] == version && int.TryParse(parts[2], out var n)) (state, _failed) = (parts[0], Math.Max(0, n));
        }
        catch { /* never drawn yet */ }
        if (state == "trying")
        {
            _failed++;
            LastFailed = StaysStill = true;
            Write("still");
        }
        else if (_failed >= 2) StaysStill = true;
    }

    /// <summary>The last start never got to its first picture.</summary>
    public bool LastFailed { get; }
    /// <summary>This time the desk shows still pictures.</summary>
    public bool StaysStill { get; private set; }

    /// <summary>The 3D desk is about to be made.</summary>
    public void Trying() { if (_trying) return; _trying = true; Write("trying"); }
    /// <summary>Its first picture is there.</summary>
    public void Drew() { if (!_trying) return; _trying = false; _failed = 0; Write("drew"); }
    /// <summary>It was closed, or said itself that it can't, before the first picture: nobody's fault.</summary>
    public void Left() { if (!_trying) return; _trying = false; Write("still"); }
    /// <summary>The user wants it again.</summary>
    public void TryAgain() { _failed = 0; StaysStill = false; Write("still"); }

    /// <summary>What a check before the first start found: this version shows still pictures here.</summary>
    public static void KeepStill(string dir, string version)
    {
        try { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "desk-start.txt"), $"still {version} 2"); } catch { }
    }

    void Write(string state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // On the disk before the driver is touched, not in Windows' memory.
            using var f = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read);
            f.Write(System.Text.Encoding.ASCII.GetBytes($"{state} {_version} {_failed}"));
            f.Flush(true);
        }
        catch { }
    }
}
