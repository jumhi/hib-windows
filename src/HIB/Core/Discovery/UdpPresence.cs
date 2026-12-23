using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Pairing;
using HIB.Core.Space;

namespace HIB.Core.Discovery;

/// <summary>A phone heard over UDP presence (or mDNS).</summary>
public sealed record DiscoveredPhone(string Id, string Name, IReadOnlyList<string> Ips, DateTime LastSeenUtc);

/// <summary>
/// UDP presence on port 8889: broadcasts {"type":"presence","deviceType":"mac",…} so the phone
/// (re)connects, and listens for the phone's own presence/bye. The same port carries the peer beacon
/// (SPACE.md §3.3.1) so computers refresh each other's address without the phone.
/// </summary>
public sealed class UdpPresence : IDisposable
{
    public const int BroadcastPort = 8889;

    readonly Func<string> _name;
    readonly Func<string> _id;
    readonly Func<int> _port;
    readonly Func<bool> _isConnected;
    readonly Func<IEnumerable<string>> _knownPhoneIps;
    readonly ConcurrentDictionary<string, DiscoveredPhone> _phones = new();
    CancellationTokenSource? _cts;
    UdpClient? _listener;
    int _networkBurstPending;

    /// <summary>How often the beacon loop looks at the clock (a tick far too late means this computer slept).</summary>
    static readonly TimeSpan BeaconTick = TimeSpan.FromSeconds(2);
    /// <summary>Addresses settle for a moment after a network change before the burst goes out.</summary>
    static readonly TimeSpan NetworkSettle = TimeSpan.FromSeconds(1);

    public UdpPresence(Func<string> name, Func<string> id, Func<int> port, Func<bool> isConnected, Func<IEnumerable<string>> knownPhoneIps)
    {
        _name = name;
        _id = id;
        _port = port;
        _isConnected = isConnected;
        _knownPhoneIps = knownPhoneIps;
    }

    public event Action<string>? Log;
    public event Action? PhonesChanged;

    /// <summary>The Space engine, for the peer beacon (SPACE.md §3.3.1). Set before <see cref="Start"/>; null: no beacon.</summary>
    public IPeerBeaconHost? Beacon { get; set; }

    /// <summary>The phone is linked and asleep (SPACE.md §17): broadcasts reach its Wi-Fi too, so the periodic beacon goes out rarely.</summary>
    public Func<bool> PhoneIdle { get; set; } = () => false;

    public IReadOnlyList<DiscoveredPhone> Phones
        => _phones.Values.Where(p => DateTime.UtcNow - p.LastSeenUtc < TimeSpan.FromSeconds(35)).OrderBy(p => p.Name).ToList();

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, BroadcastPort));
            _listener = udp;
            _ = ListenLoopAsync(udp, _cts.Token);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"UDP {BroadcastPort} listen failed: {ex.Message} (broadcasting only)");
        }
        _ = BurstAsync();
        _ = BeaconBurstAsync();
        try { NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged; } catch { /* not on every platform */ }
        _ = SearchLoopAsync(_cts.Token);
    }

    public void Stop()
    {
        try { NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged; } catch { }
        _cts?.Cancel();
        _cts = null;
        try { _listener?.Dispose(); } catch { }
        _listener = null;
    }

    public void Dispose() => Stop();

    public string BuildPresenceJson()
    {
        var ips = NetworkInfo.GetLocalIPv4().Select(a => a.Address).ToArray();
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "presence",
            ["deviceType"] = "mac",
            ["id"] = _id(),
            ["name"] = _name(),
            ["ips"] = ips,
            ["port"] = _port(),
        });
    }

    /// <summary>3 sends 100 ms apart (start, network change, disconnect).</summary>
    public async Task BurstAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            SendOnce();
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    public void SendOnce()
    {
        var payload = Encoding.UTF8.GetBytes(BuildPresenceJson());
        Broadcast(payload);
        // Unicast to phones we know about (same subnet or not; harmless).
        foreach (var ip in _knownPhoneIps().Concat(_phones.Values.SelectMany(p => p.Ips)).Distinct())
        {
            if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork) continue;
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.SendTo(payload, new IPEndPoint(addr, BroadcastPort));
            }
            catch { }
        }
    }

    /// <summary>To 255.255.255.255:8889 and each IPv4 adapter's subnet broadcast, from each adapter's address.</summary>
    static void Broadcast(byte[] payload)
    {
        foreach (var local in NetworkInfo.GetLocalIPv4())
        {
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.EnableBroadcast = true;
                s.Bind(new IPEndPoint(IPAddress.Parse(local.Address), 0));
                s.SendTo(payload, new IPEndPoint(IPAddress.Broadcast, BroadcastPort));
                if (local.Broadcast is not null)
                    s.SendTo(payload, new IPEndPoint(IPAddress.Parse(local.Broadcast), BroadcastPort));
            }
            catch { /* adapter may not allow broadcast */ }
        }
    }

    // ---------------- the peer beacon (SPACE.md §3.3.1) ----------------

    /// <summary>3 beacons 100 ms apart (start, network change, wake), if this computer is in a space.</summary>
    public async Task BeaconBurstAsync()
    {
        for (var i = 0; i < PeerBeacon.BurstCount; i++)
        {
            if (Beacon is not { CanBeacon: true }) return;
            SendBeacon();
            await Task.Delay(PeerBeacon.BurstGap).ConfigureAwait(false);
        }
    }

    /// <summary>One beacon, broadcast.</summary>
    public void SendBeacon()
    {
        try
        {
            if (Beacon?.BeaconJson() is { } json) Broadcast(Encoding.UTF8.GetBytes(json));
        }
        catch { }
    }

    /// <summary>One beacon, unicast to a computer that just beaconed (so it learns this one's address too).</summary>
    void ReplyBeacon(IPAddress to)
    {
        try
        {
            if (Beacon?.BeaconJson() is not { } json) return;
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.SendTo(Encoding.UTF8.GetBytes(json), new IPEndPoint(to, BroadcastPort));
        }
        catch { }
    }

    readonly SearchPace _phonePace = new(DateTime.UtcNow), _peerPace = new(DateTime.UtcNow);
    readonly Dictionary<string, DateTime> _heard = new();

    /// <summary>Finding something just became likely (someone opened H.I.B, another network, this computer woke up): call out now and quickly again.</summary>
    public void LookAgain()
    {
        var now = DateTime.UtcNow;
        _phonePace.Quicken(now);
        _peerPace.Quicken(now);
        Beacon?.LookAgain();
    }

    /// <summary>
    /// Calls out for the phone while it isn't linked and for known computers that aren't, at the pace of <see cref="SearchPace"/>.
    /// A tick that comes far too late means this computer slept: a burst goes out on wake.
    /// </summary>
    async Task SearchLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(BeaconTick);
        var lastTick = DateTime.UtcNow;
        _phonePace.Called(lastTick); // the start bursts just went out
        _peerPace.Called(lastTick);
        var linked = _isConnected();
        var missing = Beacon?.Missing ?? "";
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var now = DateTime.UtcNow;
                var gap = now - lastTick;
                lastTick = now;
                try
                {
                    var slept = gap > BeaconTick * 5;
                    if (slept) LookAgain();
                    // It just left: look for it quickly again.
                    if (_isConnected() is var up && up != linked) { linked = up; if (!up) _phonePace.Quicken(now); }
                    if ((Beacon?.Missing ?? "") is var gone && gone != missing) { missing = gone; _peerPace.Quicken(now); }

                    if (!linked && (slept || _phonePace.Due(now))) SendOnce();
                    if (slept)
                    {
                        _peerPace.Called(now);
                        if (Beacon is { CanBeacon: true })
                        {
                            Log?.Invoke($"[peer] woke after {gap.TotalSeconds:0}s: sending a beacon burst");
                            _ = BeaconBurstAsync();
                        }
                    }
                    else if (missing.Length > 0 && _peerPace.Due(now, PhoneIdle())) SendBeacon();

                    var stale = _phones.Where(p => now - p.Value.LastSeenUtc > TimeSpan.FromSeconds(35)).Select(p => p.Key).ToList();
                    foreach (var k in stale) _phones.TryRemove(k, out _);
                    if (stale.Count > 0) PhonesChanged?.Invoke();
                }
                catch { }
            }
        }
        catch (OperationCanceledException) { }
    }

    void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        // The event comes in flurries (an address goes, another comes): one burst once it settles.
        if (Interlocked.Exchange(ref _networkBurstPending, 1) == 1) return;
        var ct = _cts?.Token ?? new CancellationToken(true);
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(NetworkSettle, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            finally { Interlocked.Exchange(ref _networkBurstPending, 0); }
            LookAgain();
            if (!_isConnected()) await BurstAsync().ConfigureAwait(false);
            if (Beacon is { CanBeacon: true })
            {
                Log?.Invoke("[peer] network changed: sending a beacon burst");
                await BeaconBurstAsync().ConfigureAwait(false);
            }
        }, CancellationToken.None);
    }

    void OnBeacon(JsonElement root, IPEndPoint from)
    {
        if (Beacon is not { } host || PeerBeacon.TryParse(root) is not { } packet) return;
        var source = from.Address.IsIPv4MappedToIPv6 ? from.Address.MapToIPv4() : from.Address;
        if (source.AddressFamily != AddressFamily.InterNetwork) return;
        if (host.OnPeerBeacon(packet, source.ToString()) && host.CanBeacon) ReplyBeacon(source);
    }

    async Task ListenLoopAsync(UdpClient udp, CancellationToken ct)
    {
        var localIps = new HashSet<string>(NetworkInfo.GetLocalIPv4().Select(a => a.Address));
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            try
            {
                var text = Encoding.UTF8.GetString(r.Buffer);
                using var doc = LenientJson.TryParse(text);
                if (doc is null) continue;
                var root = doc.RootElement;
                if (root.Str("type") == PeerBeacon.Type)
                {
                    OnBeacon(root, r.RemoteEndPoint);
                    continue;
                }
                if (root.Str("deviceType") != "android") continue;
                var id = root.Str("id") ?? r.RemoteEndPoint.Address.ToString();
                switch (root.Str("type"))
                {
                    case "presence":
                        var ips = root.StrList("ips").Where(ip => NetworkInfo.IsPrivate(ip) && !localIps.Contains(ip)).ToList();
                        var sender = r.RemoteEndPoint.Address.ToString();
                        if (!ips.Contains(sender) && NetworkInfo.IsPrivate(sender) && !localIps.Contains(sender)) ips.Insert(0, sender);
                        var isNew = !_phones.ContainsKey(id);
                        _phones[id] = new DiscoveredPhone(id, root.Str("name") ?? "Android", ips, DateTime.UtcNow);
                        // A phone that wasn't there for a while: answer it quickly. (One that merely answers us doesn't count.)
                        if (!_heard.TryGetValue(id, out var before) || DateTime.UtcNow - before > TimeSpan.FromMinutes(10)) _phonePace.Quicken(DateTime.UtcNow);
                        _heard[id] = DateTime.UtcNow;
                        if (isNew)
                        {
                            Log?.Invoke($"UDP: found phone {root.Str("name")} at {string.Join(",", ips)}");
                            PhonesChanged?.Invoke();
                        }
                        break;
                    case "bye":
                        if (_phones.TryRemove(id, out _)) PhonesChanged?.Invoke();
                        break;
                }
            }
            catch { }
        }
    }

    /// <summary>Records a phone found by other means (mDNS), so wake-up can target it.</summary>
    public void AddOrUpdate(DiscoveredPhone phone)
    {
        _phones[phone.Id] = phone;
        PhonesChanged?.Invoke();
    }
}
