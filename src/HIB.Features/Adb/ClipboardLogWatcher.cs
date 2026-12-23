using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using HIB.Features.Abstractions;

namespace HIB.Features.Adb;

/// <summary>
/// The rules of the computer's phone-log watcher (SPACE.md §16.5), with no clock or process of their own:
/// which lines are Android refusing H.I.B a clipboard read, the 750 ms warm-up (the old log's tail), at most one
/// <c>clipPoke</c> per 700 ms, the <c>[clip] poke from adb</c> line at most once a minute, and the restart back-off
/// (2 s, doubling, up to 30 s).
/// </summary>
public sealed class ClipPokeRules
{
    /// <summary>The line Android logs when H.I.B (in the background) may not read the clipboard. Case-sensitive.</summary>
    public const string DenialText = "Denying clipboard access to " + AdbService.PhonePackage;
    public const string LogLine = "[clip] poke from adb";

    public static readonly TimeSpan Warmup = TimeSpan.FromMilliseconds(750);
    public static readonly TimeSpan PokeGap = TimeSpan.FromMilliseconds(700);
    public static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FirstRestart = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxRestart = TimeSpan.FromSeconds(30);

    DateTime _readerStarted = DateTime.MinValue;
    DateTime? _lastPoke;
    DateTime? _lastLog;
    TimeSpan? _lastRestart;

    /// <summary><c>adb -s &lt;serial&gt; logcat -v brief -T 1 ClipboardService:V *:S</c> (without the adb path).</summary>
    public static IReadOnlyList<string> LogcatArgs(string serial)
        => new[] { "-s", serial, "logcat", "-v", "brief", "-T", "1", "ClipboardService:V", "*:S" };

    /// <summary>
    /// The line names H.I.B's own package being refused. The package must end there, so another app whose name only
    /// starts the same (<c>com.sameerasw.airsyncx</c>, <c>com.sameerasw.airsync.other</c>) is not a match.
    /// </summary>
    public static bool IsDenial(string? line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        var from = 0;
        while (true)
        {
            var at = line.IndexOf(DenialText, from, StringComparison.Ordinal);
            if (at < 0) return false;
            var end = at + DenialText.Length;
            if (end == line.Length || !IsPackageChar(line[end])) return true;
            from = at + 1;
        }
    }

    static bool IsPackageChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_';

    /// <summary>A reader (adb logcat) just started: its first 750 ms are the old log's tail.</summary>
    public void ReaderStarted(DateTime now) => _readerStarted = now;

    /// <summary>What to do with one log line: send a clipPoke, and also write the log line.</summary>
    public (bool Poke, bool Log) OnLine(string? line, DateTime now)
    {
        if (now - _readerStarted < Warmup) return (false, false);
        if (!IsDenial(line)) return (false, false);
        if (_lastPoke is { } last && now - last < PokeGap) return (false, false);
        _lastPoke = now;
        var log = _lastLog is not { } logged || now - logged >= LogEvery;
        if (log) _lastLog = now;
        return (true, log);
    }

    /// <summary>
    /// The reader (started at <paramref name="startedAt"/>) exited while ADB is still connected: how long to wait before
    /// starting it again. 2 s, then doubling up to 30 s; a reader that had run at least 30 s starts the back-off over.
    /// </summary>
    public TimeSpan ReaderExited(DateTime startedAt, DateTime now)
    {
        if (now - startedAt >= MaxRestart) _lastRestart = null;
        var next = _lastRestart is { } prev ? TimeSpan.FromTicks(Math.Min(prev.Ticks * 2, MaxRestart.Ticks)) : FirstRestart;
        _lastRestart = next;
        return next;
    }

    /// <summary>ADB (re)connected: the next restart waits 2 s again.</summary>
    public void ResetBackoff() => _lastRestart = null;
}

/// <summary>
/// SPACE.md §16.5: while ADB is connected to the phone, reads the phone's <c>ClipboardService</c> log over adb and, when
/// Android refuses H.I.B (in the background) a clipboard read, sends <c>clipPoke</c> so the phone reads it with a focus
/// read. The adb child runs only while ADB is connected (restarted with back-off if it exits) and is killed when ADB
/// disconnects or the app quits. The rules live in <see cref="ClipPokeRules"/>.
/// </summary>
public sealed class ClipboardLogWatcher : IDisposable
{
    readonly AdbService _adb;
    readonly IPhoneLink _link;
    readonly Func<DateTime> _clock;
    readonly ClipPokeRules _rules = new();
    readonly object _gate = new();
    bool _started;
    string? _serial;
    CancellationTokenSource? _cts;
    Process? _process;

    public ClipboardLogWatcher(AdbService adb, IPhoneLink link, Func<DateTime>? clock = null)
    {
        _adb = adb;
        _link = link;
        _clock = clock ?? (() => DateTime.UtcNow);
        Runner = RunAdbAsync;
    }

    /// <summary><c>[clip] poke from adb</c>, at most once a minute.</summary>
    public event Action<string>? Log;

    /// <summary>The phone sleeps (SPACE.md §17): nobody copies on it, so the reader rests. After a change call <see cref="PhoneIdleChanged"/>.</summary>
    public Func<bool> PhoneIdle { get; set; } = () => false;

    /// <summary>Stops the reader for a sleeping phone, starts it again for one that woke up.</summary>
    public void PhoneIdleChanged() => Evaluate();

    /// <summary>The serial the reader is watching, or null when it isn't running.</summary>
    public string? WatchingSerial { get { lock (_gate) return _serial; } }

    /// <summary>Runs one reader to its end (adb args, each stdout line, stop). Tests replace it; the default runs adb.</summary>
    internal Func<IReadOnlyList<string>, Action<string>, CancellationToken, Task> Runner { get; set; }

    /// <summary>The wait before a restart (tests make it instant).</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }
        _adb.PropertyChanged += OnAdbChanged;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        Evaluate();
    }

    void OnAdbChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AdbService.ConsoleLog) or nameof(AdbService.LastResult) or nameof(AdbService.IsConnecting)) return;
        Evaluate();
    }

    /// <summary>Starts the reader for the connected phone, restarts it for a new serial, or stops it when ADB is gone or the phone sleeps.</summary>
    void Evaluate()
    {
        var want = _adb.IsConnected && _adb.HasAdb && !PhoneIdle() ? _adb.CurrentSerial : null;
        CancellationTokenSource? old;
        CancellationTokenSource? fresh = null;
        lock (_gate)
        {
            if (!_started) want = null;
            if (want == _serial) return;
            old = _cts;
            _serial = want;
            _cts = want is null ? null : fresh = new CancellationTokenSource();
            if (want is not null) _rules.ResetBackoff();
        }
        old?.Cancel(); // its reader is killed with it
        if (fresh is not null && want is not null)
        {
            var ct = fresh.Token;
            _ = Task.Run(() => LoopAsync(want, ct));
        }
    }

    async Task LoopAsync(string serial, CancellationToken ct)
    {
        var args = ClipPokeRules.LogcatArgs(serial);
        while (!ct.IsCancellationRequested)
        {
            var started = _clock();
            lock (_gate) _rules.ReaderStarted(started);
            try { await Runner(args, OnLine, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { HibFeatures.Trace("[clip] adb log reader failed: " + ex.GetType().Name); }
            if (ct.IsCancellationRequested) return;
            TimeSpan wait;
            lock (_gate) wait = _rules.ReaderExited(started, _clock());
            try { await Delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    void OnLine(string line)
    {
        if (!_link.IsConnected) return;
        (bool Poke, bool Log) what;
        lock (_gate) what = _rules.OnLine(line, _clock());
        if (!what.Poke) return;
        if (what.Log) { try { Log?.Invoke(ClipPokeRules.LogLine); } catch { } }
        _ = SendPokeAsync();
    }

    async Task SendPokeAsync()
    {
        try { await _link.SendAsync("clipPoke", new JsonObject()).ConfigureAwait(false); }
        catch (Exception ex) { HibFeatures.Trace("[clip] poke send failed: " + ex.GetType().Name); }
    }

    /// <summary>The real reader: <c>adb …logcat…</c>, one callback per stdout line; killed on cancel.</summary>
    async Task RunAdbAsync(IReadOnlyList<string> args, Action<string> onLine, CancellationToken ct)
    {
        var adb = _adb.AdbPath ?? throw new InvalidOperationException("adb not found");
        var process = new Process { StartInfo = ProcessRunner.CreateStartInfo(adb, args) };
        try
        {
            if (!process.Start()) return;
            lock (_gate) _process = process;
            try { process.StandardInput.Close(); } catch { }
            process.ErrorDataReceived += (_, _) => { }; // drained, never read
            process.BeginErrorReadLine();
            using var kill = ct.Register(() => ProcessRunner.KillQuietly(process));
            while (!ct.IsCancellationRequested)
            {
                string? line;
                try { line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                if (line is null) break; // adb exited
                onLine(line);
            }
        }
        finally
        {
            ProcessRunner.KillQuietly(process);
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
            lock (_gate) { if (ReferenceEquals(_process, process)) _process = null; }
            process.Dispose();
        }
    }

    void OnProcessExit(object? sender, EventArgs e) => KillReader();

    void KillReader()
    {
        Process? p;
        lock (_gate) p = _process;
        if (p is not null) ProcessRunner.KillQuietly(p);
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            cts = _cts;
            _cts = null;
            _serial = null;
        }
        _adb.PropertyChanged -= OnAdbChanged;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        cts?.Cancel();
        KillReader();
    }
}
