// H.I.B: waking a computer from anywhere (SPACE.md §23.7). Every computer tells the linked devices which network cards it has; whoever is at
// home then sends the "magic packet" for one that sleeps, asked by a device that may be far away. Addresses are kept in wake.json beside
// the other settings and never written to the log.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Pairing;
using HIB.Core.Space;

namespace HIB.Core.Wake;

/// <summary>A real network card. <paramref name="Kind"/>: "wifi" or "cable".</summary>
public sealed record WakeNet(string Mac, string Kind, string Ip, string Mask, bool Up);

/// <param name="Can">"yes", "no" or "unknown".</param>
/// <param name="Why">"adapter", "bios", "battery", "modernStandby" or "".</param>
public sealed record WakeInfo(string Id, IReadOnlyList<WakeNet> Nets, string Can, string Why)
{
    public object ToWire() => new
    {
        id = Id, nets = Nets.Select(n => new { mac = n.Mac, kind = n.Kind, ip = n.Ip, mask = n.Mask, up = n.Up }).ToArray(), can = Can, why = Why,
    };

    public static WakeInfo? Parse(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object || d.Str("id") is not { Length: > 0 and <= 200 } id) return null;
        var nets = new List<WakeNet>();
        if (d.TryGetProperty("nets", out var all) && all.ValueKind == JsonValueKind.Array)
            foreach (var n in all.EnumerateArray().Take(8))
                if (n.ValueKind == JsonValueKind.Object && WakePacket.Mac(n.Str("mac")) is { } mac)
                    nets.Add(new(WakePacket.Text(mac), n.Str("kind") == "wifi" ? "wifi" : "cable", V4(n.Str("ip")), V4(n.Str("mask")), n.Bool("up") ?? false));
        return new(id, nets, d.Str("can") is ("yes" or "no") and var can ? can : "unknown", d.Str("why") is ("adapter" or "bios" or "battery" or "modernStandby") and var why ? why : "");
        static string V4(string? s) => IPAddress.TryParse(s, out var a) && a.AddressFamily == AddressFamily.InterNetwork ? a.ToString() : "";
    }

    public bool Same(WakeInfo o) => Id == o.Id && Can == o.Can && Why == o.Why && Nets.SequenceEqual(o.Nets);
}

public static class WakePacket
{
    public static readonly int[] Ports = [9, 7];

    public static byte[]? Mac(string? text)
    {
        var hex = new string((text ?? "").Where(char.IsAsciiHexDigit).ToArray());
        if (hex.Length != 12) return null;
        var mac = Convert.FromHexString(hex);
        // Nobody's, everybody's and group addresses are no network card.
        return mac.All(b => b == 0) || (mac[0] & 1) != 0 ? null : mac;
    }
    public static string Text(byte[] mac) => string.Join(":", mac.Select(b => b.ToString("X2")));

    /// <summary>6 × FF, then the address 16 times.</summary>
    public static byte[] Make(byte[] mac)
    {
        var p = new byte[6 + 16 * 6];
        p.AsSpan(0, 6).Fill(0xFF);
        for (var i = 0; i < 16; i++) mac.CopyTo(p, 6 + i * 6);
        return p;
    }

    /// <summary>Everybody here, everybody on its network, and where it was last. Only addresses of a home network: a packet for a stranger's is never sent.</summary>
    public static IReadOnlyList<IPAddress> Targets(WakeNet net)
    {
        var to = new List<IPAddress> { IPAddress.Broadcast };
        if (!IPAddress.TryParse(net.Ip, out var ip) || !IsHome(ip)) return to;
        if (IPAddress.TryParse(net.Mask, out var mask))
        {
            byte[] a = ip.GetAddressBytes(), m = mask.GetAddressBytes();
            if (m[0] == 255) to.Add(new IPAddress(a.Select((b, i) => (byte)(b | ~m[i])).ToArray()));
        }
        to.Add(ip);
        return to.Distinct().ToList();
    }

    static bool IsHome(IPAddress ip) => ip.GetAddressBytes() is var b && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 169 && b[1] == 254);
}

/// <summary>What waking needs from the operating system.</summary>
public interface IWakeSystem
{
    /// <summary>This computer's cards and whether they may wake it.</summary>
    (IReadOnlyList<WakeNet> Nets, string Can, string Why) Read();
    /// <summary>One packet from every network this computer is on. True when at least one went out.</summary>
    Task<bool> SendAsync(byte[] packet, IReadOnlyList<IPAddress> to, CancellationToken ct);
    /// <summary>Sleeps, and wakes by itself after <paramref name="longest"/> at the latest. How long it slept, or null when it can't.</summary>
    Task<TimeSpan?> SleepAsync(TimeSpan longest);
}

public class PlainWakeSystem : IWakeSystem
{
    public virtual (IReadOnlyList<WakeNet>, string, string) Read() => ([], "unknown", "");
    public virtual Task<TimeSpan?> SleepAsync(TimeSpan longest) => Task.FromResult<TimeSpan?>(null);

    public async Task<bool> SendAsync(byte[] packet, IReadOnlyList<IPAddress> to, CancellationToken ct)
    {
        var from = NetworkInfo.GetLocalIPv4().Select(a => IPAddress.TryParse(a.Address, out var ip) ? ip : null).OfType<IPAddress>().Append(IPAddress.Any).Distinct();
        var any = false;
        foreach (var here in from)
        {
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
                s.Bind(new IPEndPoint(here, 0));
                foreach (var a in to)
                    foreach (var port in WakePacket.Ports)
                        try { any |= await s.SendToAsync(packet, SocketFlags.None, new IPEndPoint(a, port), ct).ConfigureAwait(false) > 0; } catch (SocketException) { }
            }
            catch (SocketException) { }
        }
        return any;
    }
}

public sealed class WakeOptions
{
    public Func<IWakeSystem> System { get; set; } = () => OperatingSystem.IsWindows() ? new Windows.WindowsWakeSystem() : new PlainWakeSystem();
    public TimeSpan ReadEvery { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan Between { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan PacketGap { get; set; } = TimeSpan.FromMilliseconds(900);
    public TimeSpan Longest { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan TestLead { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan TestLongest { get; set; } = TimeSpan.FromSeconds(150);
    public TimeSpan TestAnswer { get; set; } = TimeSpan.FromSeconds(5);
}

public enum WakeResult { Awake, NothingSent, NoAnswer, Unknown, TooSoon }

public sealed class WakeHost : IDisposable
{
    readonly LinkBus _bus;
    readonly Func<string> _own;
    readonly WakeOptions _options;
    readonly IWakeSystem _system;
    readonly string _file;
    readonly object _gate = new();
    readonly Dictionary<string, WakeInfo> _known = new(StringComparer.Ordinal);
    readonly Dictionary<string, DateTime> _last = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, bool> _waking = new();
    readonly CancellationTokenSource _cts = new();
    WakeInfo? _mine;

    public WakeHost(LinkBus bus, Func<string> own, string dataDir, WakeOptions? options = null)
    {
        (_bus, _own, _options) = (bus, own, options ?? new());
        _system = _options.System();
        _file = Path.Combine(dataDir, "wake.json");
        Load();
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
    }

    /// <summary>What's known, or what is being woken, changed. Any thread.</summary>
    public event Action? Changed;
    /// <summary>A device said it sent (or couldn't): who, for whom, ok, and whether it will send later.</summary>
    event Action<string, string, bool, bool>? Sent;
    public event Action<string>? Log;

    /// <summary>This computer's own, once read.</summary>
    public WakeInfo? Mine => _mine;
    public WakeInfo? Of(string id) { lock (_gate) return _known.GetValueOrDefault(id); }
    public bool IsWaking(string id) => _waking.ContainsKey(id);
    public bool CanAsk(string id) => id != SpaceIds.Phone && (Of(id) is { Nets.Count: > 0 } || _bus.Devices.Count > 0) && !_bus.Has(id);

    public void Start() => _ = Task.Run(async () =>
    {
        while (!_cts.IsCancellationRequested)
        {
            Read();
            try { await Task.Delay(_options.ReadEvery, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    });

    /// <summary>Looks at the own cards; whoever is linked hears it when something is different.</summary>
    public void Read()
    {
        try
        {
            var (nets, can, why) = _system.Read();
            var now = new WakeInfo(_own(), nets, can, why);
            if (_mine is { } before && before.Same(now)) return;
            _mine = now;
            _bus.SendAll("wakeInfo", _ => now.ToWire());
            Changed?.Invoke();
        }
        catch (Exception e) { Write("[wake] reading the network cards: " + e.GetType().Name); }
    }

    void OnLinked(string id, bool on) { if (on && _mine is { } me) _ = _bus.SendAsync(id, "wakeInfo", me.ToWire()); }

    void OnHeard(string from, string type, JsonElement d)
    {
        switch (type)
        {
            case "wakeInfo":
                // A computer speaks for itself; the phone may pass on what it was told.
                if (WakeInfo.Parse(d) is not { } info || info.Id == _own() || from != SpaceIds.Phone && info.Id != from) return;
                lock (_gate)
                {
                    if (_known.GetValueOrDefault(info.Id)?.Same(info) == true || !_known.ContainsKey(info.Id) && _known.Count >= 32) return;
                    _known[info.Id] = info;
                    Save();
                }
                Changed?.Invoke();
                break;
            case "wakeDevice" when d.ValueKind == JsonValueKind.Object && d.Str("id") is { Length: > 0 } id:
                _ = Task.Run(async () =>
                {
                    var after = Math.Clamp(d.Double("after") ?? 0, 0, 60);
                    if (after > 0)
                    {
                        // The test: it sleeps first. Said before it does, or nobody would hear it.
                        await _bus.SendAsync(from, "wakeSent", new { id, ok = Of(id) is { Nets.Count: > 0 }, after }).ConfigureAwait(false);
                        try { await Task.Delay(TimeSpan.FromSeconds(after), _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                    }
                    var ok = await SendAsync(id).ConfigureAwait(false);
                    if (after == 0) await _bus.SendAsync(from, "wakeSent", new { id, ok }).ConfigureAwait(false);
                });
                break;
            case "wakeSent" when d.ValueKind == JsonValueKind.Object && d.Str("id") is { } of:
                Sent?.Invoke(from, of, d.Bool("ok") ?? false, d.Double("after") is > 0);
                break;
        }
    }

    /// <summary>The packet from here, three times in two seconds. False: nothing is known of it, nothing went out, or it was sent just now.</summary>
    public async Task<bool> SendAsync(string id)
    {
        WakeInfo? info;
        lock (_gate)
        {
            info = _known.GetValueOrDefault(id);
            if (info is not { Nets.Count: > 0 } || _last.TryGetValue(id, out var at) && DateTime.UtcNow - at < _options.Between) return false;
            _last[id] = DateTime.UtcNow;
        }
        Write($"[wake] sending the wake-up call for {id}");
        var any = false;
        for (var i = 0; i < 3; i++)
        {
            foreach (var n in info.Nets) if (WakePacket.Mac(n.Mac) is { } mac) any |= await _system.SendAsync(WakePacket.Make(mac), WakePacket.Targets(n), _cts.Token).ConfigureAwait(false);
            if (i < 2) try { await Task.Delay(_options.PacketGap, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
        return any;
    }

    /// <summary>Wakes a computer: the packet from here, and from every device that is linked. Ends when it answers, after a minute at the latest.</summary>
    public async Task<WakeResult> WakeAsync(string id)
    {
        if (_bus.Has(id)) return WakeResult.Awake;
        if (!_waking.TryAdd(id, true)) return WakeResult.TooSoon;
        Changed?.Invoke();
        var sent = 0;
        void OnSent(string from, string of, bool ok, bool later) { if (of == id && ok) Interlocked.Exchange(ref sent, 1); }
        Sent += OnSent;
        try
        {
            var others = _bus.Devices;
            if (Of(id) is not { Nets.Count: > 0 } && others.Count == 0) return WakeResult.Unknown;
            foreach (var (other, _) in others) _ = _bus.SendAsync(other, "wakeDevice", new { id });
            if (await SendAsync(id).ConfigureAwait(false) && AtHome(id)) Interlocked.Exchange(ref sent, 1);
            var until = DateTime.UtcNow + _options.Longest;
            for (var i = 0; DateTime.UtcNow < until; i++)
            {
                if (_bus.Has(id)) return WakeResult.Awake;
                // Woken from "off" it stands at sign-in, where only its guard answers.
                if (i % 6 == 5 && await GuardAnswersAsync(id).ConfigureAwait(false)) return WakeResult.Awake;
                try { await Task.Delay(500, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
            return _bus.Has(id) ? WakeResult.Awake : Volatile.Read(ref sent) == 0 ? WakeResult.NothingSent : WakeResult.NoAnswer;
        }
        finally
        {
            Sent -= OnSent;
            _waking.TryRemove(id, out _);
            Changed?.Invoke();
        }
    }

    /// <summary>This computer is on the network where the other one was last, so a packet from here can reach it.</summary>
    bool AtHome(string id)
    {
        var mine = _mine?.Nets.Where(n => n.Up).ToList() ?? [];
        return Of(id) is { } o && o.Nets.Any(n => mine.Any(m => Net(m.Ip, m.Mask) is { } a && a == Net(n.Ip, m.Mask)));
        static string? Net(string ip, string mask) => IPAddress.TryParse(ip, out var a) && IPAddress.TryParse(mask, out var m)
            ? string.Join(".", a.GetAddressBytes().Zip(m.GetAddressBytes(), (x, y) => x & y)) : null;
    }

    async Task<bool> GuardAnswersAsync(string id)
    {
        foreach (var n in Of(id)?.Nets ?? [])
        {
            if (!IPAddress.TryParse(n.Ip, out var ip)) continue;
            try
            {
                using var soon = new CancellationTokenSource(700);
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await s.ConnectAsync(new IPEndPoint(ip, HIB.Core.Guard.GuardServerOptions.DefaultPort), soon.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { }
        }
        return false;
    }

    /// <summary>What a person reads when it's over.</summary>
    public string Says(string id, string name, WakeResult r)
    {
        var info = Of(id);
        return r switch
        {
            WakeResult.Awake => $"{name} is awake",
            WakeResult.TooSoon => $"{name} is already being woken",
            WakeResult.Unknown => $"H.I.B doesn't know {name}'s network yet. It learns it the next time {name} is connected",
            WakeResult.NothingSent => $"Nothing near {name} could wake it. Another device with H.I.B has to be on, on the same network as {name}",
            _ => $"{name} didn't answer. " + (info?.Why switch
            {
                "adapter" => "Windows doesn't let its network adapter wake it: switch that on there, in “Lock screen and admin windows”",
                "battery" => "It was running on battery: most computers only wake when they're plugged in",
                "modernStandby" => "This kind of computer often can't be woken over the network. “Stay reachable when plugged in” keeps it awake instead",
                _ when info?.Nets.All(n => n.Kind == "wifi") == true => "Many computers don't wake over Wi-Fi: a network cable helps",
                _ => "Look for “Wake on LAN” in its start-up settings (BIOS) and switch it on",
            }),
        };
    }

    /// <summary>"Test it": this PC sleeps and another device wakes it. Say before that it will sleep. Returns what a person reads.</summary>
    public async Task<string> TestAsync()
    {
        if (_mine is not { Nets.Count: > 0 }) return "This PC has no network card that could be woken";
        var able = new ConcurrentDictionary<string, bool>();
        void OnSent(string from, string of, bool ok, bool later) { if (of == _own() && ok && later) able[from] = true; }
        Sent += OnSent;
        try
        {
            foreach (var (other, _) in _bus.Devices) _ = _bus.SendAsync(other, "wakeDevice", new { id = _own(), after = (int)_options.TestLead.TotalSeconds });
            for (var i = 0; able.IsEmpty && i < _options.TestAnswer.TotalMilliseconds / 100; i++) await Task.Delay(100, _cts.Token).ConfigureAwait(false);
            if (able.IsEmpty) return "None of your devices could take the test. Connect one that has the newest H.I.B, then try again";
            var name = _bus.Devices.FirstOrDefault(d => able.ContainsKey(d.Id)).Name ?? "Your other device";
            if (await _system.SleepAsync(_options.TestLongest).ConfigureAwait(false) is not { } slept) return "Windows didn't let this PC sleep, so it couldn't be tested";
            Write($"[wake] the test slept {slept.TotalSeconds:0} s");
            return slept < _options.TestLongest - TimeSpan.FromSeconds(10)
                ? $"It works: this PC slept and woke up again when {name} called"
                : "This PC slept, but the call didn't wake it. " + (_mine.Why == "adapter" ? "Windows doesn't let its network adapter wake it yet" : "Look for “Wake on LAN” in its start-up settings (BIOS), or use “Stay reachable when plugged in”");
        }
        finally { Sent -= OnSent; }
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(_file));
            foreach (var e in doc.RootElement.EnumerateArray()) if (WakeInfo.Parse(e) is { } i) _known[i.Id] = i;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    void Save()
    {
        try { File.WriteAllBytes(_file + ".new", JsonSerializer.SerializeToUtf8Bytes(_known.Values.Select(i => i.ToWire()).ToArray())); File.Move(_file + ".new", _file, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Write(string line) { try { Log?.Invoke(line); } catch { } }

    public void Dispose()
    {
        _cts.Cancel();
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
    }
}
