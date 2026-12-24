// H.I.B: which of the user's devices can be reached away from home. Tailscale joins them; this looks at who is in the user's own
// Tailscale network (only reads "tailscale status --json") and says, once per device, which ones aren't. The same as the Mac's
// Anywhere.swift. H.I.B doesn't sign in or change anything there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using HIB.Core.Link;
using HIB.Core.Platform;
using HIB.Core.Space;

namespace HIB.Services;

public enum Reach { Yes, Off, No }

public sealed class Anywhere
{
    public sealed record Member(string Os, string Name, IReadOnlyList<string> Ips, bool On = true);

    readonly AppController _app;
    DateTime _last = DateTime.MinValue;
    DispatcherTimer? _watch;
    int _looks;
    bool _looking;

    public Anywhere(AppController app) => _app = app;

    /// <summary>What "tailscale status --json" says; null without Tailscale. Tests replace it.</summary>
    public Func<string?> Read { get; set; } = ReadTool;
    /// <summary>The internet pages open here (tests replace it).</summary>
    public Action<string> OpenPage { get; set; } = PlatformShell.Open;

    /// <summary>Everyone in the network except this PC; null until it's known.</summary>
    public IReadOnlyList<Member>? Members { get; private set; }
    public bool Mine { get; private set; }
    /// <summary>The device being set up right now.</summary>
    public string? Waiting { get; private set; }
    public event Action? Changed;

    /// <summary>Null: can't be told.</summary>
    public Reach? Of(string id)
    {
        if (id == "self") return Mine ? Reach.Yes : _last == DateTime.MinValue ? null : Reach.No;
        if (!Mine || Members is null || _app.Core.Space.Find(id) is not { } d) return null;
        var platform = d.IsPhone ? "android" : d.Kind == SpaceDeviceKind.Windows ? "windows" : "mac";
        var ips = d.IsPhone ? _app.Core.Settings.LastPhoneIps : _app.Core.SpaceEngine.KnownPeers.FirstOrDefault(p => p.Id == id)?.Ips ?? [];
        return Find(d.Name, id, platform, ips, d.Look?.Model ?? "", Members) is { } m ? m.On ? Reach.Yes : Reach.Off : Reach.No;
    }

    public static Member? Find(string name, string id, string platform, IReadOnlyCollection<string> ips, string model, IReadOnlyList<Member> members)
    {
        static string Plain(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        var os = platform == "mac" ? "macos" : platform;
        var same = members.Where(m => m.Os.Equals(os, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.FirstOrDefault(m => m.Ips.Any(ips.Contains) || Plain(m.Name) == Plain(name) || Plain(m.Name) == Plain(id)) is { } sure) return sure;
        if (platform != "android") return null;
        if (model.Length > 0 && same.FirstOrDefault(m => Plain(m.Name).Contains(Plain(model))) is { } byModel) return byModel;
        // A phone often calls itself nothing there. With only one it's that one, unless its name says it's another model.
        return same.Count == 1 && (model.Length == 0 || !Plain(same[0].Name).Contains("sm")) ? same[0] : null;
    }

    public static IReadOnlyList<Member>? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.Str("BackendState") != "Running") return null;
            var list = new List<Member>();
            if (doc.RootElement.Obj("Peer") is { } peers)
                foreach (var p in peers.EnumerateObject())
                    list.Add(new(p.Value.Str("OS") ?? "", p.Value.Str("HostName") ?? "",
                        p.Value.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array ? ips.EnumerateArray().Select(x => x.ToString()).ToList() : [],
                        p.Value.Bool("Online") ?? true));
            return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (JsonException) { return null; }
    }

    public IEnumerable<(string Id, string Name)> All => new[] { ("self", "This PC") }.Concat(_app.Core.Space.Devices.Where(d => !_app.Core.Style.Hidden(d.Id)).Select(d => (d.Id, d.Name)));

    /// <summary>It's on, so it can be set up now. One that's off is only named, never offered.</summary>
    public bool IsThere(string id) => id == "self" || _app.Core.Space.Find(id) is { CanReceive: true };

    /// <summary>Worth asking about: something isn't there yet and the user didn't say "Not now" to it. One that's only switched off is no reason to ask.</summary>
    public bool Asks => All.Any(d => Of(d.Id) is Reach.No && !_app.Desk.NotAway(d.Id));

    /// <summary>Enough for now: nothing that's missing is asked about again. A new device is.</summary>
    public void Enough()
    {
        foreach (var d in All.ToList()) if (Of(d.Id) is Reach.No or Reach.Off) _app.Desk.SetNotAway(d.Id, true);
        Changed?.Invoke();
    }

    /// <summary>Looks who is there, at most once a minute.</summary>
    public async Task LookAsync(bool now = false)
    {
        if (_looking || !now && DateTime.UtcNow - _last < TimeSpan.FromMinutes(1)) return;
        _looking = true;
        try
        {
            Members = Parse(await Task.Run(Read));
            Mine = Members is not null || _app.Core.Options.Remote.TailscaleAddrs().Count > 0;
            _last = DateTime.UtcNow;
            if (Waiting is { } w && Of(w) == Reach.Yes)
            {
                Waiting = null;
                _watch?.Stop();
                _app.SayOnDesk(w, "Can be reached from anywhere");
            }
        }
        catch { /* it stays as it was */ }
        finally { _looking = false; }
        Changed?.Invoke();
    }

    /// <summary>Opens what's needed on that device itself, then looks for a few minutes until it's there. Returns what to do now.</summary>
    public async Task<string> SetUpAsync(string id)
    {
        Waiting = id;
        Changed?.Invoke();
        string says;
        if (id == "self")
        {
            var tool = Tool;
            if (tool is not null) PlatformShell.Open(Path.Combine(Path.GetDirectoryName(tool)!, "tailscale-ipn.exe"));
            else OpenPage("https://tailscale.com/download/windows");
            says = tool is null ? "The download page is open. Install Tailscale, then sign in." : "Tailscale is opening. Sign in there.";
        }
        else if (_app.Core.Space.Find(id) is not { CanReceive: true } d) { Waiting = null; says = "It isn't connected right now. Try again when it is."; }
        else if (d.IsPhone && _app.Features is { Adb.IsConnected: true } f)
        {
            const string store = "https://play.google.com/store/apps/details?id=com.tailscale.ipn";
            _ = f.Adb.ShellAsync($"if pm path com.tailscale.ipn >/dev/null; then monkey -p com.tailscale.ipn -c android.intent.category.LAUNCHER 1; else am start -a android.intent.action.VIEW -d '{store}'; fi");
            says = "Look at your phone: Tailscale is opening. Sign in with the same account as on this PC.";
        }
        else
        {
            var link = d.IsPhone ? "https://play.google.com/store/apps/details?id=com.tailscale.ipn" : d.Kind == SpaceDeviceKind.Windows ? "https://tailscale.com/download/windows" : "https://tailscale.com/download/mac";
            var sent = await _app.Core.Space.SendTextAsync(d.Id, link);
            says = sent ? $"The download is on its way to {d.Name}. Sign in there with the same account as on this PC." : $"Couldn't reach {d.Name}. Try again when it's connected.";
        }
        _looks = 0;
        _watch ??= Make();
        if (Waiting is not null) _watch.Start(); else _watch.Stop();
        Changed?.Invoke();
        return says;

        DispatcherTimer Make()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            t.Tick += async (_, _) =>
            {
                if (Waiting is null || ++_looks > 40) { Waiting = null; t.Stop(); Changed?.Invoke(); return; }
                await LookAsync(true);
            };
            return t;
        }
    }

    static string? Tool
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return null;
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
            return File.Exists(path) ? path : null;
        }
    }

    static string? ReadTool()
    {
        if (Tool is not { } tool) return null;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(tool, "status --json") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
            if (p is null) return null;
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            var text = p.StandardOutput.ReadToEndAsync();
            if (!text.Wait(8000)) { p.Kill(); return null; }
            return text.Result;
        }
        catch { return null; }
    }
}
