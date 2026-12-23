// H.I.B Desk: a mark on disk that says whether the 3D desk got as far as its first picture. When a graphics driver takes the whole app
// with it, nothing can be caught; but the mark is still there, and the next start shows the still desk instead of doing the same again.
using System;
using System.IO;

namespace HIB.Services;

/// <summary>Why the desk shows still pictures from the start.</summary>
public enum StillReason { None, LastStart, Twice, Processor, Driver }

/// <summary>
/// desk-start.txt: <c>trying|drew|still &lt;version&gt; &lt;times it failed&gt; [processor|driver]</c>; the last word is what Setup's check found. One failed start: still pictures next time, then 3D gets one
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
            if (parts.Length is 3 or 4 && parts[1] == version && int.TryParse(parts[2], out var n)) (state, _failed) = (parts[0], Math.Max(0, n));
            if (state == "still" && parts.Length == 4) Why = parts[3] == "processor" ? StillReason.Processor : StillReason.Driver;
        }
        catch { /* never drawn yet */ }
        if (state == "trying")
        {
            _failed++;
            Why = StillReason.LastStart;
            Write("still");
        }
        else if (Why == StillReason.None && _failed >= 2) Why = StillReason.Twice;
    }

    /// <summary>The last start never got to its first picture.</summary>
    public bool LastFailed => Why == StillReason.LastStart;
    /// <summary>This time the desk shows still pictures.</summary>
    public bool StaysStill => Why != StillReason.None;
    public StillReason Why { get; private set; }

    /// <summary>The line on the desk.</summary>
    public string Line => (Why == StillReason.Twice ? "3D didn't start twice" : "3D didn't start last time") + ", so the desk shows still pictures";

    /// <summary>For Settings, in plain words.</summary>
    public string Says => Why switch
    {
        StillReason.LastStart => "It didn't start last time, so the desk shows still pictures. Switch it on to try again",
        StillReason.Twice => "It didn't start twice, so the desk shows still pictures. Switch it on to try again",
        StillReason.Processor => "This PC has no graphics card that can draw it, so the desk shows still pictures. Switch it on to try anyway",
        StillReason.Driver => "This PC's graphics stopped when Setup tried it out, so the desk shows still pictures. Switch it on to try anyway",
        _ => "",
    };

    /// <summary>The 3D desk is about to be made.</summary>
    public void Trying() { if (_trying) return; _trying = true; Write("trying"); }
    /// <summary>Its first picture is there.</summary>
    public void Drew() { if (!_trying) return; _trying = false; _failed = 0; Write("drew"); }
    /// <summary>It was closed, or said itself that it can't, before the first picture: nobody's fault.</summary>
    public void Left() { if (!_trying) return; _trying = false; Write("still"); }
    /// <summary>The user wants it again.</summary>
    public void TryAgain() { _failed = 0; Why = StillReason.None; Write("still"); }

    /// <summary>A later check found that 3D works: what an earlier one said doesn't count any more. A start that failed still does.</summary>
    public static void ForgetCheck(string dir)
    {
        var path = Path.Combine(dir, "desk-start.txt");
        try { if (File.Exists(path) && File.ReadAllText(path).Trim().Split(' ').Length == 4) File.Delete(path); } catch { }
    }

    /// <summary>What a check before the first start is sure of: this version shows still pictures here.</summary>
    public static void KeepStill(string dir, string version, bool byDriver)
    {
        try { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "desk-start.txt"), $"still {version} 2 {(byDriver ? "driver" : "processor")}"); } catch { }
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
