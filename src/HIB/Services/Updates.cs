// H.I.B: is there a newer version? Once a day, and on "Check now", it reads the latest release on H.I.B's public page on GitHub. Nothing about
// the user or this PC is in the request. Nothing is loaded before the person presses Update; then Setup comes from that same release, has to be
// the file its SHA256SUMS.txt names, and is opened: Setup itself asks once more and does the rest.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace HIB.Services;

/// <summary>The newest release: its version and where its two files are.</summary>
public sealed record Release(Version Version, Uri Setup, Uri Sums)
{
    public const string SetupName = "H.I.B-Setup.exe", SumsName = "SHA256SUMS.txt";
    const string Home = "/jumhi/hib-windows/releases/download/";

    /// <summary>"v2.0.1" or "2.0" as three numbers; null for anything else ("2.0.1-beta": not for everybody).</summary>
    public static Version? Read(string? tag)
        => Version.TryParse(tag?.Trim().TrimStart('v', 'V'), out var v) ? new(v.Major, v.Minor, Math.Max(0, v.Build)) : null;

    /// <summary>What GitHub says about a release; null when it isn't a finished one with both files, from H.I.B's own page.</summary>
    public static Release? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            bool Is(string key) => r.TryGetProperty(key, out var b) && b.ValueKind == JsonValueKind.True;
            if (Is("draft") || Is("prerelease") || Read(r.GetProperty("tag_name").GetString()) is not { } version) return null;
            Uri? Find(string name) => r.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == name)
                .Select(a => Uri.TryCreate(a.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var u) ? u : null)
                .FirstOrDefault(u => u is { Scheme: "https", Host: "github.com" } && u.AbsolutePath.StartsWith(Home, StringComparison.Ordinal));
            return Find(SetupName) is { } setup && Find(SumsName) is { } sums ? new(version, setup, sums) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>The checksum a list ("&lt;64 letters&gt;  name", one per line) has for a file; null when it has none, or two different ones.</summary>
    public static string? SumOf(string list, string name)
    {
        var found = list.Split('\n').Select(l => l.Trim().Split((char[])[' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && p[1].TrimStart('*') == name && p[0].Length == 64 && p[0].All(char.IsAsciiHexDigit)).Select(p => p[0].ToLowerInvariant()).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }
}

public sealed class Updates : IDisposable
{
    public static readonly Uri Page = new("https://api.github.com/repos/jumhi/hib-windows/releases/latest");
    static readonly TimeSpan Day = TimeSpan.FromDays(1);
    const long Largest = 600L << 20;

    readonly DeskStore _store;
    readonly HttpClient _http;
    readonly Action<string> _log;
    readonly CancellationTokenSource _end = new();
    DispatcherTimer? _timer;
    bool _looking, _loading;

    public Updates(DeskStore store, Action<string>? log = null, HttpMessageHandler? handler = null, Version? current = null)
    {
        if (current is not null) Current = current;
        (_store, _log) = (store, log ?? (_ => { }));
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromMinutes(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("HIB-Windows"); // GitHub wants a name; the same for everybody
        if (Newer(_store.UpdateFound) is null) _store.UpdateFound = null; // it's the one that runs now
    }

    /// <summary>The version that runs (tests set it).</summary>
    public Version Current { get; set; } = Release.Read(HIB.Core.Install.InstallLayout.AppVersion) ?? new(0, 0, 0);
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    /// <summary>Opens Setup (tests replace it).</summary>
    public Action<string> Open { get; set; } = path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    public string Folder { get; set; } = Path.Combine(Path.GetTempPath(), "H.I.B-Update");
    /// <summary>Something here changed. From any thread.</summary>
    public event Action? Changed;

    /// <summary>It looks by itself once a day.</summary>
    public bool Daily { get => !_store.NoUpdates; set { _store.NoUpdates = !value; Changed?.Invoke(); } }
    /// <summary>The newer version there is ("2.0.1"); null: none that is known.</summary>
    public string? Ready => Newer(_store.UpdateFound)?.ToString();
    /// <summary>Shown on the desk only while the daily look is wanted.</summary>
    public string? News => _loading || Failed ? Says : Daily && Ready is { } v ? $"H.I.B {v} is ready" : null;
    /// <summary>What it's doing, or what went wrong with it.</summary>
    public string? Says { get; private set; }
    bool Failed { get; set; }
    public bool Busy => _looking || _loading;

    Version? Newer(string? found) => Release.Read(found) is { } v && v > Current ? v : null;

    /// <summary>Looks a minute after the start, and from then on whenever a day has passed.</summary>
    public void Start()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += (_, _) => { _timer.Interval = TimeSpan.FromHours(1); _ = LookAsync(); };
        _timer.Start();
    }

    /// <param name="asked">The person pressed "Check now": it always looks, and says what came of it.</param>
    public async Task LookAsync(bool asked = false)
    {
        var now = Clock();
        // A clock that was set back doesn't stop it for years.
        if (Busy || !asked && (!Daily || now - _store.UpdateLookedAt is var ago && ago >= TimeSpan.Zero && ago < Day)) return;
        _looking = true;
        if (asked) Tell("Looking…");
        try
        {
            var release = await FindAsync().ConfigureAwait(false);
            _store.UpdateLookedAt = now;
            _store.UpdateFound = release?.Version is { } v && v > Current ? v.ToString() : null;
            Tell(asked && _store.UpdateFound is null ? "You have the newest one" : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            // Quiet when offline: it tries again in an hour. GitHub's own no counts as today's look.
            if (ex is HttpRequestException { StatusCode: not null }) _store.UpdateLookedAt = now;
            Tell(asked ? "Couldn't reach GitHub. Try again later" : null);
        }
        finally { _looking = false; Changed?.Invoke(); }
    }

    async Task<Release?> FindAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var ask = new HttpRequestMessage(HttpMethod.Get, Page);
        ask.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var answer = await _http.SendAsync(ask, limit.Token).ConfigureAwait(false);
        if (answer.StatusCode == HttpStatusCode.NotFound) return null; // no release yet
        answer.EnsureSuccessStatusCode();
        return Release.Parse(await answer.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false));
    }

    /// <summary>The person pressed Update: Setup is loaded, checked and opened. Whatever isn't exactly the released file is thrown away.</summary>
    public async Task UpdateAsync()
    {
        if (Busy) return;
        _loading = true;
        string? path = null;
        try
        {
            Tell("Getting it…");
            if (await FindAsync().ConfigureAwait(false) is not { } release || release.Version <= Current)
            {
                _store.UpdateFound = null;
                Tell("You have the newest one");
                return;
            }
            var name = release.Version.ToString();
            _store.UpdateFound = name;
            var want = Release.SumOf(await _http.GetStringAsync(release.Sums, _end.Token).ConfigureAwait(false), Release.SetupName);
            if (want is null) { Fail("This update has no checksum, so it wasn't used"); return; }
            Clear();
            Directory.CreateDirectory(Folder);
            path = Path.Combine(Folder, Release.SetupName);
            var got = await LoadAsync(release.Setup, path, name).ConfigureAwait(false);
            if (got != want) { Fail("The update arrived damaged, so it was thrown away. Try again later"); return; }
            Open(path);
            path = null; // Setup runs from there; it's cleared before the next one
            _log($"[update] Setup {name} opened");
            Tell(null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _log("[update] " + ex.Message);
            Fail("The update couldn't be loaded. Try again later");
        }
        finally
        {
            _loading = false;
            if (path is not null) Clear();
            Changed?.Invoke();
        }
    }

    async Task<string> LoadAsync(Uri from, string path, string name)
    {
        using var answer = await _http.GetAsync(from, HttpCompletionOption.ResponseHeadersRead, _end.Token).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        var all = answer.Content.Headers.ContentLength ?? 0;
        if (all > Largest) throw new IOException("too large");
        await using var source = await answer.Content.ReadAsStreamAsync(_end.Token).ConfigureAwait(false);
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var part = new byte[1 << 17];
        long done = 0;
        int n, said = -1;
        while (true)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            patience.CancelAfter(TimeSpan.FromMinutes(1));
            if ((n = await source.ReadAsync(part, patience.Token).ConfigureAwait(false)) == 0) break;
            if ((done += n) > Largest) throw new IOException("too large");
            hash.AppendData(part, 0, n);
            await file.WriteAsync(part.AsMemory(0, n), _end.Token).ConfigureAwait(false);
            if (all > 0 && (int)(done * 100 / all) is var percent && percent != said) { said = percent; Tell($"Getting H.I.B {name}, {percent}%"); }
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    void Clear() { try { Directory.Delete(Folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    void Fail(string why) { Tell(why); Failed = true; Changed?.Invoke(); }
    void Tell(string? what) { (Says, Failed) = (what, false); Changed?.Invoke(); }

    public void Dispose() { _timer?.Stop(); _end.Cancel(); _http.Dispose(); }
}
