using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HIB.Core.Guard;

namespace HIB.FakePhone;

/// <summary>SPACE.md §23.2–§23.4: who gets in, who drives, what goes out, and that typed text leaves no trace.</summary>
public class GuardServerTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class FakeDesk : IGuardDesk
    {
        public readonly ConcurrentQueue<(GuardOrderKind Kind, double X, double Y, long Code, bool On, string Text)> Done = new();
        GuardState _state = new(GuardState.AtLock, false, "Test", [new("1", 0, 0, 1920, 1080, true)]);
        public GuardState State { get => _state; set { _state = value; Changed?.Invoke(); } }
        public event Action? Changed;
        public event Action<byte[]>? Picture;
        public event Action? Stopped;
        public void Do(GuardOrder o) => Done.Enqueue((o.Kind, o.X, o.Y, o.Code, o.On, new string(o.Text)));
        public void Show(byte[] frame) => Picture?.Invoke(frame);
        public void PressStop() => Stopped?.Invoke();
        public bool Has(GuardOrderKind k, string? text = null) => Done.Any(d => d.Kind == k && (text is null || d.Text == text));
    }

    internal sealed class Setup : IDisposable
    {
        public readonly FakeDesk Desk = new();
        public readonly GuardBook Book = new(new MemoryVault());
        public readonly GuardServer Server;
        public readonly ConcurrentQueue<string> Lines = new();
        public readonly GuardUnlock Unlock;
        public readonly MemoryVault Vault = new();
        public Setup(GuardServerOptions? o = null)
        {
            Unlock = new(Vault);
            Server = new(Book, Desk, o ?? Options()) { Unlock = Unlock, OpensWithin = TimeSpan.FromMilliseconds(400) };
            Server.Log += Lines.Enqueue;
            Unlock.Changed += Server.Tell;
            Server.Start();
        }
        public static GuardServerOptions Options(TimeSpan? quiet = null, TimeSpan? stop = null, Func<DateTime>? clock = null) => new()
        { Port = 0, OnlyHere = true, Quiet = quiet ?? TimeSpan.FromSeconds(15), AfterStop = stop ?? TimeSpan.FromSeconds(60), Clock = clock ?? (() => DateTime.UtcNow), Handshake = TimeSpan.FromSeconds(2) };

        public ECDiffieHellman Allow(string id)
        {
            var d = GuardCrypto.NewKey();
            Assert.True(Book.Allow(new(id, id, GuardCrypto.Point(d))));
            return d;
        }

        public async Task<Device> Connect(string id, ECDiffieHellman d)
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, Server.Port, Ct);
            using var soon = new CancellationTokenSource(5000);
            var (line, first) = await GuardLine.OpenAsync(tcp.GetStream(), id, id, d, Book.Point, soon.Token);
            return new(line, first);
        }
        public void Dispose() { Server.Dispose(); Book.Dispose(); }
    }

    internal sealed class Device : IDisposable
    {
        readonly GuardLine _line;
        public readonly ConcurrentQueue<byte[]> Got = new();
        public readonly Task Reading;
        public Device(GuardLine line, byte[] first)
        {
            _line = line;
            Got.Enqueue(first);
            Reading = Task.Run(async () => { try { while (await line.ReceiveAsync() is { } f) Got.Enqueue(f); } catch { } });
        }
        public Task Say(string json) => _line.SendAsync(Encoding.UTF8.GetBytes(json), Ct);
        public JsonObject? Said(string t) => Got.Where(f => f[0] == '{').Select(f => (JsonObject)JsonNode.Parse(f)!).LastOrDefault(o => o["t"]!.GetValue<string>() == t);
        public JsonObject? State => Got.Where(f => f[0] == '{').Select(f => (JsonObject)JsonNode.Parse(f)!).LastOrDefault(o => o["t"]!.GetValue<string>() == "state");
        public string? Drive => State?["drive"]?.GetValue<string>();
        public void Dispose() => _line.Dispose();
    }

    static async Task Until(Func<bool> when, string what)
    {
        for (var i = 0; i < 500; i++) { if (when()) return; await Task.Delay(10, Ct); }
        Assert.Fail("Never: " + what);
    }

    [Fact]
    public async Task AnAllowedDeviceDrivesTypesAndLetsGo()
    {
        using var s = new Setup();
        using var key = s.Allow("Phone");
        var d = await s.Connect("Phone", key);
        Assert.Equal("lock", d.State!["desk"]!.GetValue<string>());
        Assert.Equal("Test", d.State!["user"]!.GetValue<string>());
        Assert.Equal(1920, d.State!["screens"]![0]!["w"]!.GetValue<double>());

        await d.Say("""{"t":"text","s":"too early"}""");
        await d.Say("""{"t":"drive","on":true}""");
        await d.Say("""{"t":"move","x":10.5,"y":20}""");
        await d.Say("""{"t":"button","b":"left","down":true}""");
        await d.Say("""{"t":"key","usage":4,"down":true}""");
        await d.Say("""{"t":"text","s":"Grüße \"مرحبا\" 👋"}""");
        await d.Say("""{"t":"wakeScreen"}""");
        await Until(() => s.Desk.Has(GuardOrderKind.WakeScreen), "the orders");
        Assert.False(s.Desk.Has(GuardOrderKind.Text, "too early"));
        Assert.True(s.Desk.Has(GuardOrderKind.Text, "Grüße \"مرحبا\" 👋"));
        Assert.Contains(s.Desk.Done, o => o is { Kind: GuardOrderKind.Move, X: 10.5, Y: 20 });
        Assert.Contains(s.Desk.Done, o => o is { Kind: GuardOrderKind.Pill, On: true, Text: "Phone" });
        await Until(() => d.Drive == "on", "drive on");
        Assert.Equal("Phone", s.Server.Driver);

        d.Dispose();
        await Until(() => s.Desk.Done.Last() is { Kind: GuardOrderKind.Pill, On: false }, "the pill going");
        Assert.True(s.Desk.Has(GuardOrderKind.LetGo));
        Assert.Null(s.Server.Driver);
        Assert.DoesNotContain(s.Lines, l => l.Contains("Grü") || l.Contains("text"));
    }

    [Fact]
    public async Task OneDrivesAtATimeAndTheNewestWins()
    {
        using var s = new Setup();
        using var k1 = s.Allow("Phone"); using var k2 = s.Allow("Mac");
        using var phone = await s.Connect("Phone", k1);
        using var mac = await s.Connect("Mac", k2);
        await phone.Say("""{"t":"drive","on":true}""");
        await Until(() => phone.Drive == "on", "the phone driving");
        await mac.Say("""{"t":"drive","on":true}""");
        await Until(() => mac.Drive == "on" && phone.Drive == "off", "the Mac taking over");
        await phone.Say("""{"t":"key","usage":4,"down":true}""");
        await phone.Say("""{"t":"ping","n":7}""");
        await Until(() => phone.Got.Any(f => Encoding.UTF8.GetString(f) == """{"t":"pong","n":7}"""), "the pong");
        Assert.False(s.Desk.Has(GuardOrderKind.Key));
        // Only the one that drives can end it.
        await phone.Say("""{"t":"drive","on":false}""");
        await phone.Say("""{"t":"ping","n":8}""");
        await Until(() => phone.Got.Any(f => Encoding.UTF8.GetString(f) == """{"t":"pong","n":8}"""), "the pong");
        Assert.Equal("Mac", s.Server.Driver);
    }

    [Fact]
    public async Task StopEndsItForAMinute()
    {
        var now = DateTime.UtcNow;
        using var s = new Setup(Setup.Options(clock: () => now));
        using var key = s.Allow("Phone");
        using var d = await s.Connect("Phone", key);
        await d.Say("""{"t":"drive","on":true}""");
        await Until(() => d.Drive == "on", "driving");
        s.Desk.PressStop();
        await Until(() => d.Drive == "stopped", "stopped");
        await d.Say("""{"t":"drive","on":true}""");
        await d.Say("""{"t":"key","usage":4,"down":true}""");
        await d.Say("""{"t":"ping","n":1}""");
        await Until(() => d.Got.Any(f => Encoding.UTF8.GetString(f).Contains("pong")), "the pong");
        Assert.Null(s.Server.Driver);
        Assert.False(s.Desk.Has(GuardOrderKind.Key));
        now += TimeSpan.FromSeconds(61);
        await d.Say("""{"t":"drive","on":true}""");
        await Until(() => d.Drive == "on", "driving again");
    }

    [Fact]
    public async Task PicturesOnlyGoOutWhileItIsNotTheOwnDesktopAndToWhoAsked()
    {
        using var s = new Setup();
        using var k1 = s.Allow("Phone"); using var k2 = s.Allow("Mac");
        using var phone = await s.Connect("Phone", k1);
        using var mac = await s.Connect("Mac", k2);
        await phone.Say("""{"t":"see","on":true,"maxW":99999,"display":"2"}""");
        await Until(() => s.Desk.Done.Any(o => o is { Kind: GuardOrderKind.See, On: true, Code: 3840, Text: "2" }), "looking");
        var frame = GuardPicture.Make(1, 160, 90, 0.5f, 0.25f, [1, 2, 3]);
        s.Desk.Show(frame);
        await Until(() => phone.Got.Any(f => f.SequenceEqual(frame)), "the picture");
        s.Desk.State = s.Desk.State with { Desk = GuardState.AtUser };
        s.Desk.Show(GuardPicture.Make(2, 160, 90, 0, 0, [4]));
        await Until(() => phone.State!["desk"]!.GetValue<string>() == "user", "the user's desk");
        await phone.Say("""{"t":"see","on":false}""");
        await Until(() => s.Desk.Done.Last() is { Kind: GuardOrderKind.See, On: false }, "not looking");
        Assert.Single(phone.Got, f => f[0] == 1);
        Assert.DoesNotContain(mac.Got, f => f[0] == 1);
        Assert.Equal((1u, 160, 90), GuardPicture.Read(frame) is { } p ? (p.Seq, p.W, p.H) : default);
    }

    [Fact]
    public async Task WhoeverIsRefusedHearsItAndMayAskAgainAndNothingStaysHeld()
    {
        var now = DateTime.UtcNow;
        using var s = new Setup(Setup.Options(clock: () => now));
        using var k1 = s.Allow("Phone"); using var k2 = s.Allow("Mac");
        using var phone = await s.Connect("Phone", k1);
        using var mac = await s.Connect("Mac", k2);
        int LetGo() => s.Desk.Done.Count(o => o.Kind == GuardOrderKind.LetGo);
        int States() => phone.Got.Count(f => f[0] == '{');
        await phone.Say("""{"t":"drive","on":true}""");
        await phone.Say("""{"t":"key","usage":225,"down":true}""");
        await Until(() => phone.Drive == "on" && s.Desk.Has(GuardOrderKind.Key), "driving");

        // Another takes over: held keys go, the first hears it, and hears it again when it goes on typing.
        var before = LetGo();
        await mac.Say("""{"t":"drive","on":true}""");
        await Until(() => mac.Drive == "on" && phone.Drive == "off" && LetGo() == before + 1, "the other one");
        var heard = States();
        var keys = s.Desk.Done.Count(o => o.Kind == GuardOrderKind.Key);
        await phone.Say("""{"t":"key","usage":4,"down":true}""");
        await phone.Say("""{"t":"key","usage":4,"down":false}""");
        await Until(() => States() == heard + 1, "the answer");
        Assert.Equal(keys, s.Desk.Done.Count(o => o.Kind == GuardOrderKind.Key));
        await phone.Say("""{"t":"drive","on":true}""");
        await Until(() => phone.Drive == "on" && mac.Drive == "off", "driving again");

        // The screen locks or opens under a held key.
        before = LetGo();
        s.Desk.State = s.Desk.State with { Desk = GuardState.AtUser };
        Assert.Equal(before + 1, LetGo());
        s.Desk.State = s.Desk.State with { Admin = true };
        Assert.Equal(before + 1, LetGo());

        // Stop, and after its minute the same device may ask again.
        s.Desk.PressStop();
        await Until(() => phone.Drive == "stopped" && LetGo() == before + 2, "stopped");
        await phone.Say("""{"t":"drive","on":true}""");
        await phone.Say("""{"t":"move","x":1,"y":1}""");
        await Task.Delay(100, Ct);
        Assert.Null(s.Server.Driver);
        now += TimeSpan.FromSeconds(61);
        await phone.Say("""{"t":"move","x":1,"y":1}""");
        await Until(() => phone.Drive == "off", "free again");
        await phone.Say("""{"t":"drive","on":true}""");
        await Until(() => phone.Drive == "on", "driving after Stop");
        before = LetGo();
        await phone.Say("""{"t":"drive","on":false}""");
        await Until(() => LetGo() == before + 1 && s.Server.Driver is null, "off");
    }

    [Fact]
    public async Task ARemovedDeviceIsOutAtOnceAndAQuietOneToo()
    {
        using var s = new Setup(Setup.Options(quiet: TimeSpan.FromMilliseconds(400)));
        using var k1 = s.Allow("Phone"); using var k2 = s.Allow("Mac");
        using var phone = await s.Connect("Phone", k1);
        await phone.Say("""{"t":"drive","on":true}""");
        await Until(() => phone.Drive == "on", "driving");
        s.Book.Remove("Phone");
        await phone.Reading.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(s.Desk.Has(GuardOrderKind.LetGo));
        await Assert.ThrowsAnyAsync<IOException>(async () => (await s.Connect("Phone", k1)).Dispose());
        using var mac = await s.Connect("Mac", k2);
        await mac.Reading.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task AfterFiveFailuresNobodyAnswers()
    {
        var now = DateTime.UtcNow;
        using var s = new Setup(Setup.Options(clock: () => now));
        using var good = s.Allow("Phone"); using var bad = GuardCrypto.NewKey();
        for (var i = 0; i < 5; i++) await Assert.ThrowsAnyAsync<IOException>(async () => (await s.Connect("Phone", bad)).Dispose());
        await Until(() => s.Lines.Any(l => l.Contains("silence")), "the silence");
        await Assert.ThrowsAnyAsync<IOException>(async () => (await s.Connect("Phone", good)).Dispose());
        now += TimeSpan.FromSeconds(31);
        using var d = await s.Connect("Phone", good);
    }

    [Fact]
    public void TheDoorCountsHousesAndOpenHands()
    {
        var door = new GuardDoor();
        var t = DateTime.UtcNow;
        for (var i = 0; i < GuardDoor.AtOnce; i++) Assert.True(door.Knock("a" + i, t));
        Assert.False(door.Knock("b", t));
        door.Left("a0", true, t);
        Assert.True(door.Knock("b", t));
        Assert.Equal(GuardDoor.House(IPAddress.Parse("2001:db8:1:2::1")), GuardDoor.House(IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.NotEqual(GuardDoor.House(IPAddress.Parse("2001:db8:1:2::1")), GuardDoor.House(IPAddress.Parse("2001:db8:1:3::1")));
        Assert.Equal("192.0.2.1", GuardDoor.House(IPAddress.Parse("::ffff:192.0.2.1")));
    }

    // ---- orders ----

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"t":"drive"}""")]
    [InlineData("""{"t":"drive","on":1}""")]
    [InlineData("""{"t":"letGo"}""")]
    [InlineData("""{"t":"pill","s":"x"}""")]
    [InlineData("""{"t":"key","usage":999999,"down":true}""")]
    [InlineData("""{"t":"button","b":"nose","down":true}""")]
    [InlineData("""{"t":"text"}""")]
    [InlineData("""{"t":"text","s":"\ud800"}""")]
    [InlineData("""{"t":"move","x":1,"y":2} {}""")]
    [InlineData("""{"t":"move","x":1,"y":2""")]
    public void WhatIsNoOrderIsIgnored(string json) => Assert.Null(GuardOrder.Read(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void TextIsWholeOrNotAtAllAndIsWiped()
    {
        Assert.Equal(512, GuardOrder.Read(Encoding.UTF8.GetBytes($$"""{"t":"text","s":"{{new string('ä', 512)}}"}"""))!.Text.Length);
        Assert.Null(GuardOrder.Read(Encoding.UTF8.GetBytes($$"""{"t":"text","s":"{{new string('a', 513)}}"}""")));
        var o = GuardOrder.Read("""{"s":"a\nb\u0041","later":{"x":[1]},"t":"text"}"""u8)!;
        Assert.Equal("a\nbA", new string(o.Text));
        Assert.Equal("Text", o.ToString());
        var there = GuardOrder.FromService(o.ToWorker())!;
        Assert.Equal((GuardOrderKind.Text, "a\nbA"), (there.Kind, new string(there.Text)));
        o.Wipe();
        Assert.All(o.Text, c => Assert.Equal('\0', c));
        Assert.Null(GuardOrder.FromService(new byte[25]));
    }

    // ---- allowing a device ----

    [Fact]
    public void ADeviceIsAllowedInOneOrderOnly()
    {
        var now = DateTime.UtcNow;
        using var book = new GuardBook(new MemoryVault());
        var pairing = new GuardPairing(book, () => now);
        using var d = GuardCrypto.NewKey();
        var point = GuardCrypto.Point(d);
        Assert.Null(pairing.TakeKey("Phone", "Phone", "x", point));
        Assert.False(pairing.Allow("Phone"));

        var commit = pairing.Offer("Phone")!;
        Assert.Null(pairing.TakeKey("Other", "Other", "x", point));
        Assert.Null(pairing.TakeKey("Phone", "Phone", "x", new byte[65]));
        var (key, r, digits) = pairing.TakeKey("Phone", "Phone", " My\nphone\u202e ", point)!.Value;
        Assert.True(GuardCrypto.Kept(commit, key, r));
        Assert.Equal(GuardCrypto.Digits(key, point, r), digits);
        Assert.Null(pairing.TakeKey("Phone", "Phone", "x", point));   // one promise, one key
        Assert.False(pairing.Allow("Other"));
        Assert.False(pairing.Allow("Phone"));                 // a wrong Allow ends it
        Assert.Empty(book.Devices);

        pairing.Offer("Phone");
        pairing.TakeKey("Phone", "Phone", " My\nphone\u202e ", point);
        Assert.True(pairing.Allow("Phone"));
        Assert.Equal("Myphone", book.Devices.Single().Name);
        Assert.False(pairing.Allow("Phone"));

        pairing.Offer("Mac");
        pairing.TakeKey("Mac", "Mac", "", point);
        now += TimeSpan.FromMinutes(4);
        Assert.False(pairing.Allow("Mac"));
    }

    [Fact]
    public void TheBookKeepsItsKeyAndDevicesAndNeverMakesANewKeyOverABrokenOne()
    {
        var vault = new MemoryVault();
        using var d = GuardCrypto.NewKey();
        byte[] point;
        using (var book = new GuardBook(vault))
        {
            point = book.Point;
            book.Allow(new("Phone", "My phone", GuardCrypto.Point(d)));
        }
        using (var again = new GuardBook(vault))
        {
            Assert.Equal(point, again.Point);
            Assert.Equal(point, GuardCrypto.Point(again.Key));
            Assert.Equal(GuardCrypto.Point(d), again.Get("Phone")!.Key);
        }
        vault.Write("key", new byte[97]);
        Assert.ThrowsAny<CryptographicException>(() => new GuardBook(vault));
    }

    [Fact]
    public void TheOpenPipeTellsAndStopsAndNothingElse()
    {
        using var book = new GuardBook(new MemoryVault());
        using var d = GuardCrypto.NewKey();
        var stopped = 0;
        var local = new GuardLocal(book, new(book), "9.9") { Stop = () => stopped++, Driver = () => "Phone" };
        foreach (var t in new[] { "offer", "key", "allow", "remove", "cancel", "drive", "text", "see", "key" })
            Assert.Null(local.FromAnyone(new() { ["t"] = t, ["device"] = "Phone", ["on"] = true, ["s"] = "x", ["key"] = Convert.ToBase64String(GuardCrypto.Point(d)) }));
        Assert.Empty(book.Devices);
        Assert.Null(local.FromAnyone(new() { ["t"] = "stop" }));
        Assert.Equal(1, stopped);
        Assert.True(local.FromAdmin(new() { ["t"] = "offer", ["device"] = "Phone" })["ok"]!.GetValue<bool>());
        var shown = local.FromAdmin(new() { ["t"] = "key", ["device"] = "Phone", ["name"] = "My phone", ["key"] = Convert.ToBase64String(GuardCrypto.Point(d)) });
        Assert.Equal(6, shown["digits"]!.GetValue<string>().Length);
        Assert.True(local.FromAdmin(new() { ["t"] = "allow", ["device"] = "Phone" })["ok"]!.GetValue<bool>());
        var status = GuardStatus.Read(local.FromAnyone(new() { ["t"] = "status" })!)!;
        Assert.Equal(("9.9", "Phone", "Phone", "My phone"), (status.Version, status.Driver, status.Devices.Single().Id, status.Devices.Single().Name));
        Assert.DoesNotContain(Convert.ToBase64String(GuardCrypto.Point(d)), local.Status().ToJsonString());
        Assert.False(local.FromAdmin(new() { ["t"] = "nonsense" })["ok"]!.GetValue<bool>());
        Assert.True(local.FromAdmin(new() { ["t"] = "remove", ["device"] = "Phone" })["ok"]!.GetValue<bool>());
        Assert.Empty(book.Devices);
    }
}
