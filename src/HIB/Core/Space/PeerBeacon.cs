// H.I.B Space (docs/SPACE.md §3.3.1): the peer beacon. Computers on the same network tell each other their address
// over UDP 8889, so known peers with stale ips (new DHCP lease, another Wi-Fi) link up again without the phone.
// The pure rules live here (packet, accept/ignore, reply limit, log once, when to send); UdpPresence does the sockets.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HIB.Core.Link;

namespace HIB.Core.Space;

/// <summary>A received <c>peerBeacon</c>: who says it is out there. The address is the packet's source, never a field.</summary>
public sealed record PeerBeaconPacket(string Id, string? Platform, int? Port);

/// <summary>What UdpPresence asks of the Space engine to send and receive beacons (SpaceEngine implements it).</summary>
public interface IPeerBeaconHost
{
    /// <summary>This computer is in a space (has the space key, peer links on): bursts at start, network change and wake.</summary>
    bool CanBeacon { get; }
    /// <summary>The periodic beacon is due: a space key and at least one known peer with no live link.</summary>
    bool ShouldBeacon { get; }
    /// <summary>Which computers it's for: a change starts the quick pace over. Empty: none.</summary>
    string Missing => ShouldBeacon ? "someone" : "";
    /// <summary>Finding them just became likely: try their last addresses again too.</summary>
    void LookAgain() { }
    /// <summary>This computer's beacon packet (null: none to send).</summary>
    string? BeaconJson();
    /// <summary>Handles a received beacon; true when a unicast beacon should go back to <paramref name="sourceIp"/>.</summary>
    bool OnPeerBeacon(PeerBeaconPacket packet, string sourceIp);
}

/// <summary>What to do with a beacon (<see cref="PeerBeacon.Decide"/>).</summary>
public enum PeerBeaconVerdict
{
    /// <summary>Refresh the peer's address, reset its backoff (and maybe log / reply).</summary>
    Accept,
    /// <summary>Our own beacon (looped back, or another app instance with this name).</summary>
    OwnId,
    /// <summary>Not a known peer: new computers still come from the phone.</summary>
    UnknownId,
    /// <summary>The source isn't a private IPv4 address (10/8, 172.16/12, 192.168/16), or it is one of ours.</summary>
    BadSource,
    /// <summary>That peer already has a live link.</summary>
    Linked,
}

/// <summary>
/// The outcome for one beacon: <see cref="PeerId"/> is the known peer's id as stored (ids match case-insensitively),
/// <see cref="Port"/> the port to take (1–65535 only), <see cref="Log"/> true the first time this (id, address) pair is
/// heard, <see cref="Reply"/> true when a unicast beacon goes back to the source (at most once per 5 s per address).
/// </summary>
public sealed record PeerBeaconDecision(PeerBeaconVerdict Verdict, string? PeerId = null, int? Port = null, bool Log = false, bool Reply = false)
{
    public bool Accepted => Verdict == PeerBeaconVerdict.Accept;
}

/// <summary>
/// The beacon's rules (SPACE.md §3.3.1), without sockets: build and parse the packet, decide accept/ignore, limit replies
/// to one per 5 s per address, log each new (id, address) pair once, and say when the periodic beacon is due.
/// Thread-safe (the listen loop and the sender share it).
/// </summary>
public sealed class PeerBeacon
{
    public const string Type = "peerBeacon";
    public const int Version = 1;
    /// <summary>The packet stays under 1 KB.</summary>
    public const int MaxBytes = 1024;
    /// <summary>A computer answers one address at most this often.</summary>
    public static readonly TimeSpan ReplyInterval = TimeSpan.FromSeconds(5);
    /// <summary>The periodic beacon while a known peer has no live link.</summary>
    public static readonly TimeSpan PeriodicInterval = TimeSpan.FromSeconds(10);
    /// <summary>Burst: 3 beacons, 100 ms apart (start, network change, wake).</summary>
    public const int BurstCount = 3;
    public static readonly TimeSpan BurstGap = TimeSpan.FromMilliseconds(100);

    static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly Func<DateTime> _clock;
    readonly object _gate = new();
    readonly Dictionary<string, DateTime> _lastReply = new(StringComparer.Ordinal);
    readonly HashSet<string> _logged = new(StringComparer.Ordinal);

    public PeerBeacon(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.UtcNow);

    // ---------------- the packet ----------------

    /// <summary><c>{"type":"peerBeacon","v":1,"id":"…","platform":"windows","port":6996}</c>, or null if it would be 1 KB or more.</summary>
    public static string? BuildJson(string id, string platform, int port)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("type", Type);
            w.WriteNumber("v", Version);
            w.WriteString("id", id);
            w.WriteString("platform", platform);
            w.WriteNumber("port", port);
            w.WriteEndObject();
        }
        return ms.Length < MaxBytes ? Encoding.UTF8.GetString(ms.ToArray()) : null;
    }

    /// <summary>A <c>peerBeacon</c> with a non-empty id, or null. A port outside 1–65535 is dropped (the packet still counts).</summary>
    public static PeerBeaconPacket? TryParse(string json)
    {
        if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) >= MaxBytes) return null;
        using var doc = LenientJson.TryParse(json);
        if (doc is null) return null;
        return TryParse(doc.RootElement);
    }

    /// <summary>The same, from an already parsed packet (the UDP 8889 listen loop).</summary>
    public static PeerBeaconPacket? TryParse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || root.Str("type") != Type) return null;
        var id = root.Str("id")?.Trim();
        if (string.IsNullOrEmpty(id)) return null;
        var port = root.Long("port") is { } p and >= 1 and <= 65535 ? (int)p : (int?)null;
        var platform = root.Str("platform")?.Trim();
        return new PeerBeaconPacket(id, string.IsNullOrEmpty(platform) ? null : platform, port);
    }

    // ---------------- receiving ----------------

    /// <summary>
    /// SPACE.md §3.3.1 "Receiving": ignore our own id, unknown ids, a source that isn't a private IPv4 address or is one of
    /// ours, and a peer that already has a live link. Otherwise accept; <see cref="PeerBeaconDecision.Reply"/> and
    /// <see cref="PeerBeaconDecision.Log"/> are consumed (the next call for the same address/pair says false).
    /// </summary>
    public PeerBeaconDecision Decide(PeerBeaconPacket packet, string sourceIp, string selfId,
        IEnumerable<KnownPeer> known, IEnumerable<string> linkedIds, IEnumerable<string> localIps)
    {
        if (SpaceIds.Same(packet.Id, selfId)) return new(PeerBeaconVerdict.OwnId);
        var peer = known.FirstOrDefault(k => SpaceIds.Same(k.Id, packet.Id));
        if (peer is null) return new(PeerBeaconVerdict.UnknownId);
        if (!IsPrivateIPv4(sourceIp) || localIps.Any(ip => string.Equals(ip?.Trim(), sourceIp, StringComparison.Ordinal)))
            return new(PeerBeaconVerdict.BadSource);
        if (linkedIds.Any(id => SpaceIds.Same(id, peer.Id))) return new(PeerBeaconVerdict.Linked);

        var now = _clock();
        bool log, reply;
        lock (_gate)
        {
            log = _logged.Add(peer.Id.ToLowerInvariant() + "\n" + sourceIp);
            reply = !_lastReply.TryGetValue(sourceIp, out var last) || now - last >= ReplyInterval || now < last;
            if (reply)
            {
                _lastReply[sourceIp] = now;
                if (_lastReply.Count > 64)
                {
                    foreach (var old in _lastReply.Where(kv => now - kv.Value >= ReplyInterval).Select(kv => kv.Key).ToList())
                        _lastReply.Remove(old);
                }
            }
        }
        return new(PeerBeaconVerdict.Accept, peer.Id, packet.Port, log, reply);
    }

    /// <summary>Strictly 10.0.0.0/8, 172.16.0.0/12 or 192.168.0.0/16 (not CGNAT 100.64/10, not loopback, not IPv6).</summary>
    public static bool IsPrivateIPv4(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork) return false;
        // IPAddress.TryParse accepts "10" or "0xA.1" too: only a dotted quad is an address on the wire.
        if (addr.ToString() != ip) return false;
        var b = addr.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    // ---------------- sending ----------------

    /// <summary>
    /// SPACE.md §3.3.1 "Sending": the periodic beacon goes out while this computer has a space key and at least one known
    /// peer (other than itself) has no live link. Silent otherwise.
    /// </summary>
    public static bool ShouldSendPeriodic(bool hasSpaceKey, IEnumerable<KnownPeer> known, IEnumerable<string> linkedIds, string selfId)
        => Missing(hasSpaceKey, known, linkedIds, selfId, DateTimeOffset.Now).Length > 0;

    /// <summary>The computers it's sent for, without those nobody has seen for 21 days (<see cref="Discovery.SearchPace.Forgotten"/>).</summary>
    public static string Missing(bool hasSpaceKey, IEnumerable<KnownPeer> known, IEnumerable<string> linkedIds, string selfId, DateTimeOffset now)
    {
        if (!hasSpaceKey) return "";
        var linked = linkedIds.ToList();
        return string.Join("|", known.Where(k => !string.IsNullOrWhiteSpace(k.Id) && !SpaceIds.Same(k.Id, selfId) && !linked.Any(l => SpaceIds.Same(l, k.Id))
                                                 && !Discovery.SearchPace.IsForgotten(k.LastSeen, now)).Select(k => k.Id).Order(StringComparer.Ordinal));
    }

    /// <summary>The log line for an accepted beacon.</summary>
    public static string LogLine(string id, string ip) => $"[peer] beacon from {id} at {ip}: dialling";
}
