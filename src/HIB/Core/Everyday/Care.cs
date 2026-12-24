// H.I.B (docs/SPACE.md §29): it looks after itself while nobody needs it. Only H.I.B's own things, nothing of the person's.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;

namespace HIB.Core.Everyday;

public sealed class Care : IDisposable
{
    public static readonly TimeSpan Rested = TimeSpan.FromMinutes(5), First = TimeSpan.FromMinutes(20), Every = TimeSpan.FromHours(6), Old = TimeSpan.FromDays(1);
    const long Heavy = 600L << 20;

    readonly EverydayStore _store;
    readonly DateTime _started = DateTime.UtcNow;
    Timer? _timer;
    int _running;

    public Care(EverydayStore store) => _store = store;

    /// <summary>Folders only H.I.B puts things in.</summary>
    public Func<IReadOnlyList<string>> Folders { get; set; } = () => [];
    public Func<double?> Idle { get; set; } = HIB.Core.Space.DesktopActivity.Idle;
    /// <summary>Calls known devices that aren't linked; how many.</summary>
    public Func<int> LookAgain { get; set; } = () => 0;
    /// <summary>Its window is seen: what makes it quick stays.</summary>
    public Func<bool> Seen { get; set; } = () => true;
    public Func<long?> Free { get; set; } = () => { try { return new DriveInfo(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!).AvailableFreeSpace; } catch { return null; } };
    /// <summary>The only thing the person has to do something about: how many GB are left.</summary>
    public event Action<long>? NearlyFull;
    public event Action<string>? Log;

    public bool On { get => !_store.Data.NoCare; set => _store.Change(d => d.NoCare = !value); }
    public string Last => _store.Data.CareAt == default ? "While you're away: tidies its own old files and finds lost devices" : $"{_store.Data.CareAt.ToLocalTime():d MMM, HH:mm}: {_store.Data.CareSaid}";

    public void Start() => _timer = new Timer(_ => _ = LookAsync(DateTime.UtcNow), null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2));

    public static bool Due(double? idle, TimeSpan up, DateTime last, DateTime now) => idle >= Rested.TotalSeconds && up >= First && (now - last >= Every || last > now);

    public async Task LookAsync(DateTime now)
    {
        if (!On || !Due(Idle(), now - _started, _store.Data.CareAt, now) || Interlocked.Exchange(ref _running, 1) != 0) return;
        try { await Task.Run(() => Do(now)).ConfigureAwait(false); }
        catch (Exception ex) { Log?.Invoke("[care] " + ex.GetType().Name); }
        finally { Volatile.Write(ref _running, 0); }
    }

    public void Do(DateTime now)
    {
        var (files, bytes) = Sweep(Folders(), now);
        var looked = LookAgain();
        if (Environment.WorkingSet > Heavy && !Seen())
        {
            var was = Environment.WorkingSet >> 20;
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            Log?.Invoke($"[care] memory {was} → {Environment.WorkingSet >> 20} MB");
        }
        var said = Said(files, bytes, looked);
        var free = Free();
        var full = free < 5_000_000_000 && now - _store.Data.FullSaidAt > TimeSpan.FromDays(7);
        _store.Change(d => { (d.CareAt, d.CareSaid) = (now, said); if (full) d.FullSaidAt = now; });
        Log?.Invoke("[care] " + said);
        if (full) NearlyFull?.Invoke(free!.Value / 1_000_000_000);
    }

    public static string Said(int files, long bytes, int looked)
    {
        var p = new List<string>();
        if (files > 0) p.Add($"cleared {files} old {(files == 1 ? "file" : "files")} of its own{(bytes > 1_000_000 ? $" ({bytes / 1_000_000} MB)" : "")}");
        if (looked > 0) p.Add($"looked for {looked} {(looked == 1 ? "device" : "devices")}");
        var s = string.Join(", ", p);
        return s.Length == 0 ? "Everything was fine" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>What lies in these folders and is older than a day. A file that is still being written is in use and stays.</summary>
    public static (int Files, long Bytes) Sweep(IEnumerable<string> folders, DateTime now)
    {
        var (n, b) = (0, 0L);
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).ToList())
                try { var i = new FileInfo(f); if (now - i.LastWriteTimeUtc <= Old) continue; var size = i.Length; i.Delete(); n++; b += size; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            foreach (var d in Directory.EnumerateDirectories(folder).ToList())
                try { if (now - Directory.GetLastWriteTimeUtc(d) > Old && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (n, b);
    }

    public void Dispose() => _timer?.Dispose();
}
