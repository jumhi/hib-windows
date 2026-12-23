using HIB.Core.Space;

namespace HIB.FakePhone;

/// <summary>
/// The peer beacon (docs/SPACE.md §3.3.1). The Mac and this PC were on the same Wi-Fi but never linked: each only knew
/// the other's old addresses, and only the phone's desktopsList refreshed them. The beacon refreshes them directly.
/// </summary>
public class PeerBeaconTests
{
    static readonly string[] Locals = { "192.168.1.20", "10.107.0.40" };

    static KnownPeer Peer(string id, int port = 6996, params string[] ips) => new() { Id = id, Name = id, Platform = "mac", Ips = ips.ToList(), Port = port };

    static readonly KnownPeer[] Known = { Peer("JARVIS", 6996, "192.168.1.5"), Peer("Haitham’s MacBook", 6996, "10.0.0.9") };

    // ---------------- the packet ----------------

    [Fact]
    public void Packet_is_exactly_the_contract_and_round_trips()
    {
        Assert.Equal("""{"type":"peerBeacon","v":1,"id":"Office PC","platform":"windows","port":6996}""",
            PeerBeacon.BuildJson("Office PC", "windows", 6996));
        // Non-ASCII ids stay readable UTF-8 (the Mac compares the decoded string anyway).
        var json = PeerBeacon.BuildJson("Haitham’s MacBook \"Pro\"", "mac", 6996)!;
        Assert.Equal("""{"type":"peerBeacon","v":1,"id":"Haitham’s MacBook \"Pro\"","platform":"mac","port":6996}""", json);
        Assert.Equal(new PeerBeaconPacket("Haitham’s MacBook \"Pro\"", "mac", 6996), PeerBeacon.TryParse(json));
        // No address list: the source address is all the receiver uses.
        Assert.DoesNotContain("ips", json);
        // Under 1 KB, or not sent at all.
        Assert.Null(PeerBeacon.BuildJson(new string('x', 1000), "windows", 6996));
    }

    [Fact]
    public void Parse_needs_the_type_and_an_id_and_takes_only_a_real_port()
    {
        Assert.Null(PeerBeacon.TryParse("""{"type":"presence","deviceType":"android","id":"S26"}"""));
        Assert.Null(PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"platform":"mac","port":6996}"""));
        Assert.Null(PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"  ","port":6996}"""));
        Assert.Null(PeerBeacon.TryParse("not json"));
        Assert.Null(PeerBeacon.TryParse("{\"type\":\"peerBeacon\",\"id\":\"A\",\"pad\":\"" + new string('x', 1100) + "\"}"));
        Assert.Equal(new PeerBeaconPacket("A", null, null), PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"A"}"""));
        Assert.Null(PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"A","port":0}""")!.Port);
        Assert.Null(PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"A","port":65536}""")!.Port);
        Assert.Null(PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"A","port":-1}""")!.Port);
        Assert.Equal(1, PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"A","port":1}""")!.Port);
        Assert.Equal(65535, PeerBeacon.TryParse("""{"type":"peerBeacon","v":1,"id":"A","port":65535}""")!.Port);
    }

    // ---------------- accept / ignore ----------------

    [Fact]
    public void Own_id_and_unknown_ids_are_ignored()
    {
        var b = new PeerBeacon();
        Assert.Equal(PeerBeaconVerdict.OwnId, b.Decide(new("office pc", "windows", 6996), "192.168.1.7", "Office PC", Known, [], Locals).Verdict);
        // New computers still come from the phone.
        Assert.Equal(PeerBeaconVerdict.UnknownId, b.Decide(new("Stranger", "mac", 6996), "192.168.1.7", "Office PC", Known, [], Locals).Verdict);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("100.64.1.2")]     // CGNAT / Tailscale: not private for the beacon
    [InlineData("127.0.0.1")]
    [InlineData("169.254.3.4")]
    [InlineData("172.32.0.1")]
    [InlineData("172.15.255.1")]
    [InlineData("192.169.1.1")]
    [InlineData("fe80::1")]
    [InlineData("10")]             // IPAddress.TryParse would read this as 0.0.0.10
    [InlineData("")]
    [InlineData("192.168.1.20")]   // our own address
    [InlineData("10.107.0.40")]    // our other one
    public void A_source_that_is_not_private_IPv4_or_is_ours_is_ignored(string source)
    {
        var d = new PeerBeacon().Decide(new("JARVIS", "windows", 6996), source, "Office PC", Known, [], Locals);
        Assert.Equal(PeerBeaconVerdict.BadSource, d.Verdict);
        Assert.False(d.Reply);
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.1")]
    [InlineData("192.168.0.1")]
    public void Private_ranges_are_10_172_16_and_192_168(string ip) => Assert.True(PeerBeacon.IsPrivateIPv4(ip));

    [Fact]
    public void A_peer_with_a_live_link_is_left_alone()
    {
        var d = new PeerBeacon().Decide(new("jarvis", "windows", 7000), "192.168.1.9", "Office PC", Known, ["JARVIS"], Locals);
        Assert.Equal(PeerBeaconVerdict.Linked, d.Verdict);
        Assert.False(d.Reply);
    }

    [Fact]
    public void An_accepted_beacon_names_the_stored_peer_and_its_port()
    {
        var d = new PeerBeacon().Decide(new("jarvis", "windows", 7000), "192.168.1.9", "Office PC", Known, ["Haitham’s MacBook"], Locals);
        Assert.True(d.Accepted);
        Assert.Equal("JARVIS", d.PeerId); // ids match case-insensitively; the store keeps its own spelling
        Assert.Equal(7000, d.Port);
        Assert.True(d.Log);
        Assert.True(d.Reply);
    }

    // ---------------- reply limit, log once ----------------

    [Fact]
    public void Replies_go_at_most_once_per_5_s_per_address()
    {
        var now = new DateTime(2026, 12, 8, 22, 0, 0, DateTimeKind.Utc);
        var b = new PeerBeacon(() => now);
        bool Reply(string ip, string id = "JARVIS") => b.Decide(new(id, "windows", 6996), ip, "Office PC", Known, [], Locals).Reply;

        Assert.True(Reply("192.168.1.9"));
        Assert.False(Reply("192.168.1.9"));
        Assert.False(Reply("192.168.1.9", "Haitham’s MacBook")); // per address, whoever says it
        Assert.True(Reply("192.168.1.10"));                      // another address has its own limit
        now += TimeSpan.FromSeconds(4.9);
        Assert.False(Reply("192.168.1.9"));
        now += TimeSpan.FromSeconds(0.1);
        Assert.True(Reply("192.168.1.9"));
        Assert.False(Reply("192.168.1.9"));
        // Ignored beacons never use up the reply.
        now += TimeSpan.FromSeconds(10);
        Assert.False(b.Decide(new("JARVIS", "windows", 6996), "192.168.1.9", "Office PC", Known, ["JARVIS"], Locals).Reply);
        Assert.True(Reply("192.168.1.9"));
    }

    [Fact]
    public void The_log_line_is_once_per_new_id_and_address()
    {
        var now = DateTime.UtcNow;
        var b = new PeerBeacon(() => now);
        bool Log(string id, string ip) => b.Decide(new(id, "windows", 6996), ip, "Office PC", Known, [], Locals).Log;

        Assert.True(Log("JARVIS", "192.168.1.9"));
        now += TimeSpan.FromMinutes(5);
        Assert.False(Log("JARVIS", "192.168.1.9"));
        Assert.False(Log("jarvis", "192.168.1.9"));
        Assert.True(Log("JARVIS", "192.168.1.11"));            // a new address
        Assert.True(Log("Haitham’s MacBook", "192.168.1.9"));  // a new id
        Assert.Equal("[peer] beacon from JARVIS at 192.168.1.9: dialling", PeerBeacon.LogLine("JARVIS", "192.168.1.9"));
    }

    // ---------------- when to send ----------------

    [Fact]
    public void Periodic_beacon_needs_a_space_key_and_an_unlinked_known_peer()
    {
        Assert.False(PeerBeacon.ShouldSendPeriodic(false, Known, [], "Office PC"));
        Assert.True(PeerBeacon.ShouldSendPeriodic(true, Known, [], "Office PC"));
        Assert.True(PeerBeacon.ShouldSendPeriodic(true, Known, ["jarvis"], "Office PC"));
        Assert.False(PeerBeacon.ShouldSendPeriodic(true, Known, ["jarvis", "HAITHAM’S MACBOOK"], "Office PC"));
        Assert.False(PeerBeacon.ShouldSendPeriodic(true, [], [], "Office PC"));
        // This computer listed among the known peers doesn't count.
        Assert.False(PeerBeacon.ShouldSendPeriodic(true, [Peer("office pc")], [], "Office PC"));
        // Nobody has seen it for 21 days: nothing goes out for it. One that was never linked is still looked for.
        var now = DateTimeOffset.Now;
        KnownPeer[] some = [Peer("Old Mac") with { LastSeen = now.AddDays(-21) }, Peer("New Mac") with { LastSeen = now.AddDays(-20) }, Peer("Never")];
        Assert.Equal("Never|New Mac", PeerBeacon.Missing(true, some, [], "Office PC", now));
        Assert.Equal("", PeerBeacon.Missing(true, some[..1], [], "Office PC", now));
        Assert.Equal("Never", PeerBeacon.Missing(true, some, ["new mac"], "Office PC", now));
    }

    // ---------------- wired into the Space engine ----------------

    [Fact]
    public async Task A_beacon_puts_the_source_first_takes_the_port_and_logs_once()
    {
        await using var host = new TestHost(name: "Office PC", space: RoamTests.FastSpace());
        var space = host.Core.SpaceEngine;
        space.RememberPeer("JARVIS", "JARVIS", "windows", ["192.168.1.5", "10.0.0.5"], 6996);

        Assert.True(space.OnPeerBeacon(new("jarvis", "windows", 7001), "192.168.1.42", Locals));
        var p = Assert.Single(space.KnownPeers, k => k.Id == "JARVIS");
        Assert.Equal(new[] { "192.168.1.42", "192.168.1.5", "10.0.0.5" }, p.Ips);
        Assert.Equal(7001, p.Port);
        Assert.Equal("windows", p.Platform);

        // Again from the same address: no second log line, no reply within 5 s; a bad port keeps the old one.
        Assert.False(space.OnPeerBeacon(new("JARVIS", "windows", null), "192.168.1.42", Locals));
        Assert.Equal(7001, Assert.Single(space.KnownPeers, k => k.Id == "JARVIS").Port);
        Assert.Single(host.Core.LogLines, l => l.EndsWith("[peer] beacon from JARVIS at 192.168.1.42: dialling"));

        // Unknown ids and public sources change nothing.
        Assert.False(space.OnPeerBeacon(new("Stranger", "mac", 6996), "192.168.1.50", Locals));
        Assert.False(space.OnPeerBeacon(new("JARVIS", "windows", 6996), "8.8.8.8", Locals));
        Assert.DoesNotContain(space.KnownPeers, k => k.Id == "Stranger");
        Assert.Equal("192.168.1.42", Assert.Single(space.KnownPeers, k => k.Id == "JARVIS").Ips[0]);
    }

    [Fact]
    public async Task ShouldBeacon_follows_the_space_key_and_live_links()
    {
        await using var host = new TestHost(name: "Office PC", space: RoamTests.FastSpace());
        var space = host.Core.SpaceEngine;
        Assert.False(space.ShouldBeacon);
        Assert.False(space.CanBeacon);
        Assert.Equal("""{"type":"peerBeacon","v":1,"id":"Office PC","platform":"windows","port":""" + host.Core.Link.Port + "}", space.BeaconJson());

        space.SetSpaceKey(RoamTests.SpaceKey);
        Assert.True(space.CanBeacon);
        Assert.False(space.ShouldBeacon); // nobody known yet

        // The Mac links: nothing left to look for → silent; a beacon from it is ignored.
        await using var mac = await RawMac.DialAsync(host.Core.Link.Port, RoamTests.SpaceKey);
        Assert.True(await Eventually.TrueAsync(() => space.Network.IsLinked("A Mac")));
        Assert.False(space.ShouldBeacon);
        var before = Assert.Single(space.KnownPeers, k => k.Id == "A Mac").Ips.ToList();
        Assert.False(space.OnPeerBeacon(new("A Mac", "mac", 6996), "192.168.1.77", Locals));
        Assert.Equal(before, Assert.Single(space.KnownPeers, k => k.Id == "A Mac").Ips);

        // Another known computer without a link → the periodic beacon is due.
        space.RememberPeer("JARVIS", "JARVIS", "windows", ["192.168.1.5"], 6996);
        Assert.True(space.ShouldBeacon);
    }

    [Fact]
    public async Task Peer_links_off_means_no_beacon()
    {
        var options = RoamTests.FastSpace();
        options.PeerLinks = false;
        await using var host = new TestHost(name: "Office PC", space: options);
        var space = host.Core.SpaceEngine;
        space.SetSpaceKey(RoamTests.SpaceKey);
        space.RememberPeer("JARVIS", "JARVIS", "windows", ["192.168.1.5"], 6996);
        Assert.False(space.CanBeacon);
        Assert.False(space.ShouldBeacon);
        Assert.False(space.OnPeerBeacon(new("JARVIS", "windows", 6996), "192.168.1.42", Locals));
        Assert.Equal("192.168.1.5", Assert.Single(space.KnownPeers).Ips[0]);
    }
}
