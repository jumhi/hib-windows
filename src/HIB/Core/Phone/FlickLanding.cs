// H.I.B: where something the phone threw lands (the desktop, the clipboard or the usual folder) and taking it back (docs/SPACE.md
// §22.2, §22.3). Only what this phone threw itself can be taken back, and only while it's still as it arrived; it goes to the Recycle
// Bin, never away for good.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;

namespace HIB.Core.Phone;

public sealed partial class FlickLanding
{
    /// <summary>Longer than the phone offers it, so a slow network doesn't lose one.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    sealed class Flight
    {
        public string? Land, Bundle, Path;
        public long Size;
        public DateTime Changed, At;
        public uint? Clip;
        public bool Undone;
    }

    readonly Dictionary<string, Flight> _flights = new();
    readonly object _gate = new();
    readonly Func<DateTime> _now;
    readonly Func<ClipboardSync?> _clipboard;
    readonly Func<IClipboardBridge?> _bridge;
    Task _writes = Task.CompletedTask;

    public FlickLanding(ILinkSession link, PhoneHub hub, FileReceiver files, Func<ClipboardSync?> clipboard, Func<IClipboardBridge?> bridge, Func<DateTime>? now = null)
    {
        (_clipboard, _bridge, _now) = (clipboard, bridge, now ?? (() => DateTime.UtcNow));
        hub.FlickStarted += Announced;
        files.Received += Arrived;
        link.MessageReceived += (_, e) =>
        {
            if (e.Type != "flickUndo" || e.Data.ValueKind != System.Text.Json.JsonValueKind.Object) return;
            if (e.Data.TryGetProperty("ids", out var ids) && ids.ValueKind == System.Text.Json.JsonValueKind.Array)
                TakeBack(ids.EnumerateArray().Where(i => i.ValueKind == System.Text.Json.JsonValueKind.String).Select(i => i.GetString()!).Take(200).ToList());
        };
    }

    /// <summary>The user's desktop folder (tests have their own).</summary>
    public Func<string?> DesktopDir { get; set; } = () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    /// <summary>Puts a file in the Recycle Bin; false when it couldn't (tests have their own).</summary>
    public Func<string, bool> Recycle { get; set; } = ToRecycleBin;

    /// <summary>These were taken back: their cards close.</summary>
    public event Action<IReadOnlyList<string>>? TakenBack;
    /// <summary>This file isn't here any more.</summary>
    public event Action<string>? Removed;
    public event Action<string>? Log;

    void Announced(FlickInfo f)
    {
        if (!string.IsNullOrEmpty(f.From)) return; // the phone only carries it for another computer
        var land = string.IsNullOrEmpty(f.CameraId) && f.Land is "desktop" or "clipboard" ? f.Land : null;
        lock (_gate)
        {
            var now = _now();
            foreach (var old in _flights.Where(x => now - x.Value.At > (x.Value.Path is null ? TimeSpan.FromHours(1) : Window)).Select(x => x.Key).ToList()) _flights.Remove(old);
            _flights[f.Id] = new Flight { Land = land, Bundle = f.Bundle?.Id, At = now };
        }
    }

    /// <summary>The place a finished file asked for, or null for the usual one.</summary>
    public string? DestinationFor(string flickId, string name)
    {
        lock (_gate) if (!_flights.TryGetValue(flickId, out var f) || f.Land != "desktop") return null;
        return DesktopDir() is { Length: > 0 } dir && Directory.Exists(dir) ? FileReceiver.UniquePath(dir, name) : null;
    }

    void Arrived(ReceivedFile file)
    {
        if (file.FlickId is null) return;
        bool undone, clip;
        lock (_gate)
        {
            if (!_flights.TryGetValue(file.FlickId, out var f)) return;
            (f.Size, f.Changed) = State(file.Path);
            (f.Path, f.At) = (file.Path, _now());
            (undone, clip) = (f.Undone, f.Land == "clipboard");
        }
        if (undone) { TakeBack([file.FlickId]); return; }
        if (clip) lock (_gate) _writes = _writes.ContinueWith(_ => CopyAsync(file.FlickId, file.Path), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    async Task CopyAsync(string id, string path)
    {
        try
        {
            List<string> together;
            lock (_gate)
            {
                if (!_flights.TryGetValue(id, out var f) || f.Undone) return;
                together = f.Bundle is null ? [path] : _flights.Values.Where(x => x.Bundle == f.Bundle && x is { Undone: false, Path: not null }).Select(x => x.Path!).ToList();
            }
            // One picture pastes as a picture; everything else pastes as the files.
            var png = together.Count == 1 ? Space.FlickThumbnail.TryMakePng(path, 4096) : null;
            var ok = png is not null && _clipboard() is { } sync ? await sync.WriteImageAsync(png).ConfigureAwait(false) : _bridge() is { } b && await b.SetFilesAsync(together).ConfigureAwait(false);
            Log?.Invoke(ok ? "[flick] on the clipboard" : "[flick] couldn't put it on the clipboard");
            if (!ok) return;
            var count = _bridge()?.ChangeCount;
            lock (_gate) foreach (var f in _flights.Values.Where(x => x.Path is { } p && together.Contains(p))) f.Clip = count;
        }
        catch (Exception ex) { Log?.Invoke("[flick] couldn't put it on the clipboard: " + ex.GetType().Name); }
    }

    /// <summary>The phone changed its mind about these.</summary>
    public void TakeBack(IReadOnlyList<string> ids)
    {
        var mine = new List<string>();
        var files = new List<Flight>();
        lock (_gate)
        {
            foreach (var id in ids.Distinct())
            {
                if (!_flights.TryGetValue(id, out var f) || f.Path is not null && _now() - f.At > Window) continue;
                mine.Add(id);
                f.Undone = true; // maybe it's still being saved
                if (f.Path is null) continue;
                files.Add(f);
                _flights.Remove(id);
            }
        }
        if (mine.Count == 0) return;
        TakenBack?.Invoke(mine);
        foreach (var f in files)
        {
            if (f.Clip is { } count && _bridge() is { } b && b.ChangeCount == count) _ = Clear(b);
            if (State(f.Path!) != (f.Size, f.Changed)) { Log?.Invoke("[flick] taken back, but it was changed since: it stays"); continue; }
            var gone = false;
            try { gone = Recycle(f.Path!); } catch { }
            Log?.Invoke(gone ? "[flick] taken back, it's in the Recycle Bin" : "[flick] taken back, but the file couldn't be moved to the Recycle Bin");
            if (gone) Removed?.Invoke(f.Path!);
        }

        static async Task Clear(IClipboardBridge b) { try { await b.ClearAsync().ConfigureAwait(false); } catch { } }
    }

    static (long, DateTime) State(string path)
    {
        try { var i = new FileInfo(path); return i.Exists ? (i.Length, i.LastWriteTimeUtc) : (-1, default); }
        catch { return (-1, default); }
    }

    // ---------------- the Recycle Bin ----------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOperation
    {
        public nint Window;
        public uint What;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint Names;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref FileOperation op);

    static bool ToRecycleBin(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;
        // Only this PC's own drives have a Recycle Bin; anywhere else the file would be gone for good, so it stays.
        if (Path.GetPathRoot(path) is not { Length: 3 } root || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
        const uint delete = 3;
        const ushort undo = 0x40, noQuestion = 0x10, silent = 0x4, noErrors = 0x400, askIfForGood = 0x4000;
        var op = new FileOperation { What = delete, From = path + "\0\0", Flags = undo | noQuestion | silent | noErrors | askIfForGood };
        return SHFileOperationW(ref op) == 0 && !op.Aborted && !File.Exists(path);
    }
}
