using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Guard;

namespace HIB.FakePhone;

/// <summary>
/// SPACE.md §23.2 and §23.3: the sealed line to H.I.B Guard. docs/guard-vectors.json is what the Mac and the phone check their code against;
/// it's made here (<c>HIB_WRITE_VECTORS=1</c>) with keys anyone can compute, so they are good for nothing else.
/// </summary>
public class GuardLineTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- the test vectors ----

    static readonly BigInteger N = new(Convert.FromHexString("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551"), true, true);
    static byte[] Secret(string name)
    {
        var d = SHA256.HashData(Encoding.UTF8.GetBytes("H.I.B TEST KEY, never use: " + name));
        Assert.True(new BigInteger(d, true, true) < N);
        return d;
    }
    static byte[] Fixed(string name) => SHA256.HashData(Encoding.UTF8.GetBytes("H.I.B test vectors: " + name));

    static string B64(ReadOnlySpan<byte> b) => Convert.ToBase64String(b);

    static byte[] PictureFrame()
    {
        // 0x01 ‖ u32 seq ‖ u16 w ‖ u16 h ‖ f32 cursorX ‖ f32 cursorY ‖ JPEG, little-endian like the other headers (§15.3).
        var head = new byte[17 + 8];
        head[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(1), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(5), 1600);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(7), 900);
        BinaryPrimitives.WriteSingleLittleEndian(head.AsSpan(9), 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(head.AsSpan(13), 0.5f);
        new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x00, 0xFF, 0xD9 }.CopyTo(head, 17);
        return head;
    }

    static JsonObject Vectors()
    {
        ECDiffieHellman K(string name) => Privates.Key(Secret(name));
        using var d = K("D"); using var g = K("G"); using var eD = K("eD"); using var eG = K("eG");
        var (pD, pG, peD, peG) = (GuardCrypto.Point(d), GuardCrypto.Point(g), GuardCrypto.Point(eD), GuardCrypto.Point(eG));
        var body1 = GuardHello.Device("Test phone é", peD, Fixed("nD")[..16]);
        var body2 = GuardHello.Guard(peG, Fixed("nG")[..16]);
        using var device = GuardCrypto.DeviceKeys(d, eD, pG, peG, body1, body2);
        using var guard = GuardCrypto.KeysOfGuard(g, eG, pD, peD, body1, body2);
        Assert.Equal(device.ToGuard, guard.ToGuard);
        Assert.Equal(device.ToDevice, guard.ToDevice);

        JsonArray Frames(byte[] key, params byte[][] plains)
        {
            using var seal = new GuardSeal(key);
            var list = new JsonArray();
            foreach (var (plain, i) in plains.Select((p, i) => (p, i)))
            {
                var body = seal.Seal(plain);
                var wire = new byte[4 + body.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(wire, (uint)body.Length);
                body.CopyTo(wire, 4);
                var o = new JsonObject { ["counter"] = i };
                if (plain[0] == '{') o["text"] = Encoding.UTF8.GetString(plain);
                o["plain"] = B64(plain);
                o["onTheWire"] = B64(wire);
                list.Add(o);
            }
            return list;
        }

        // An r whose number is above 2^63 and whose digits begin with a zero: signed 64-bit numbers and "%d" both get it wrong.
        var r = Enumerable.Range(0, 1000).Select(i => Fixed("r " + i)).First(r =>
            SHA256.HashData([.. "hib-guard-pair"u8, .. pG, .. pD, .. r])[0] >= 0x80 && GuardCrypto.Digits(pG, pD, r)[0] == '0');

        JsonObject Pair(string name, byte[] point) => new() { ["private"] = B64(Secret(name)), ["public"] = B64(point) };
        return new JsonObject
        {
            ["WARNING"] = "TEST KEYS. Everybody can read them: never use one for a real device or a real PC.",
            ["about"] = "SPACE.md 23.2 and 23.3. All bytes are base64. private = the 32-byte number, public = 04, X, Y. body1 and body2 are hashed exactly as they are on the wire.",
            ["keys"] = new JsonObject { ["D"] = Pair("D", pD), ["G"] = Pair("G", pG), ["eD"] = Pair("eD", peD), ["eG"] = Pair("eG", peG) },
            ["body1"] = Encoding.UTF8.GetString(body1),
            ["body1Bytes"] = B64(body1),
            ["body2"] = Encoding.UTF8.GetString(body2),
            ["body2Bytes"] = B64(body2),
            ["agreements"] = new JsonObject { ["eD_eG"] = B64(Privates.Agree(eD, eG)), ["D_eG"] = B64(Privates.Agree(d, eG)), ["eD_G"] = B64(Privates.Agree(eD, g)) },
            ["salt"] = B64(GuardCrypto.Salt(body1, body2)),
            ["keyDeviceToGuard"] = B64(device.ToGuard),
            ["keyGuardToDevice"] = B64(device.ToDevice),
            ["deviceToGuard"] = Frames(device.ToGuard,
                """{"t":"hi","name":"Test phone é"}"""u8.ToArray(), """{"t":"drive","on":true}"""u8.ToArray(), """{"t":"text","s":"Grüße مرحبا 👋"}"""u8.ToArray()),
            ["guardToDevice"] = Frames(device.ToDevice,
                """{"t":"state","desk":"lock","admin":false,"user":"Test","screens":[{"id":"1","x":0,"y":0,"w":1920,"h":1080,"main":true}],"unlock":false}"""u8.ToArray(),
                PictureFrame(), """{"t":"pong","n":1}"""u8.ToArray()),
            ["allowing"] = new JsonObject { ["r"] = B64(r), ["commit"] = B64(GuardCrypto.Commit(pG, r)), ["digits"] = GuardCrypto.Digits(pG, pD, r) },
        };
    }

    static string VectorFile([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../docs/guard-vectors.json"));

    [Fact]
    public void TheVectorFileIsWhatThisCodeDoes()
    {
        var now = Vectors().ToJsonString(new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("HIB_WRITE_VECTORS") == "1") File.WriteAllText(VectorFile(), now);
        Assert.Equal(File.ReadAllText(VectorFile()).ReplaceLineEndings("\n"), now);
    }

    /// <summary>The file read the way the Mac and the phone read it: nothing but what §23.2 says, without our own classes.</summary>
    [Fact]
    public void TheVectorFileFollowsTheSpec()
    {
        var v = JsonNode.Parse(File.ReadAllText(VectorFile()))!;
        byte[] Get(params string[] path) => Convert.FromBase64String(path.Aggregate(v, (n, k) => n[k]!)!.GetValue<string>());
        ECDiffieHellman K(string name) => ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, D = Get("keys", name, "private"),
            Q = new() { X = Get("keys", name, "public")[1..33], Y = Get("keys", name, "public")[33..] },
        });
        using var d = K("D"); using var g = K("G"); using var eD = K("eD"); using var eG = K("eG");
        byte[] ikm = [.. eD.DeriveRawSecretAgreement(eG.PublicKey), .. eG.DeriveRawSecretAgreement(d.PublicKey), .. g.DeriveRawSecretAgreement(eD.PublicKey)];
        var salt = SHA256.HashData([.. Encoding.UTF8.GetBytes(v["body1"]!.GetValue<string>()), .. Encoding.UTF8.GetBytes(v["body2"]!.GetValue<string>())]);
        Assert.Equal(Get("salt"), salt);
        foreach (var (info, key, frames) in new[] { ("hib-guard-v1 d2g", "keyDeviceToGuard", "deviceToGuard"), ("hib-guard-v1 g2d", "keyGuardToDevice", "guardToDevice") })
        {
            var k = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, Encoding.ASCII.GetBytes(info));
            Assert.Equal(Get(key), k);
            using var gcm = new AesGcm(k, 16);
            var n = 0;
            foreach (var f in v[frames]!.AsArray())
            {
                var wire = Convert.FromBase64String(f!["onTheWire"]!.GetValue<string>());
                Assert.Equal(wire.Length - 4, BitConverter.ToInt32(wire));
                var nonce = new byte[12];
                nonce[11] = (byte)n++;
                var plain = new byte[wire.Length - 20];
                gcm.Decrypt(nonce, wire.AsSpan(4, plain.Length), wire.AsSpan(4 + plain.Length), plain);
                Assert.Equal(Convert.FromBase64String(f["plain"]!.GetValue<string>()), plain);
                if (f["text"] is { } text) Assert.Equal(text.GetValue<string>(), Encoding.UTF8.GetString(plain));
            }
            Assert.Equal(3, n);
        }
        var (pG, pD, r) = (Get("keys", "G", "public"), Get("keys", "D", "public"), Get("allowing", "r"));
        Assert.Equal(Get("allowing", "commit"), SHA256.HashData([.. pG, .. r]));
        var hash = SHA256.HashData([.. "hib-guard-pair"u8, .. pG, .. pD, .. r]);
        Assert.Equal((new BigInteger(hash.AsSpan(0, 8), true, true) % 1_000_000).ToString("D6"), v["allowing"]!["digits"]!.GetValue<string>());
        Assert.Equal(6, v["allowing"]!["digits"]!.GetValue<string>().Length);
    }

    // ---- points and seals ----

    [Fact]
    public void OnlyPointsOnTheCurveAreTaken()
    {
        using var key = GuardCrypto.NewKey();
        var p = GuardCrypto.Point(key);
        Assert.True(GuardCrypto.IsPoint(p));
        foreach (var i in new[] { 0, 1, 40, 64 })
        {
            var bent = (byte[])p.Clone();
            bent[i] ^= 1;
            Assert.False(GuardCrypto.IsPoint(bent));
        }
        Assert.False(GuardCrypto.IsPoint(new byte[65]));
        Assert.False(GuardCrypto.IsPoint([4, .. new byte[64]]));
        Assert.False(GuardCrypto.IsPoint([4, .. Enumerable.Repeat((byte)255, 64)]));
        Assert.False(GuardCrypto.IsPoint(p.AsSpan(0, 64)));
        Assert.False(GuardCrypto.IsPoint([]));
    }

    [Fact]
    public void AFrameOpensOnceInOrderAndUnchanged()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        byte[][] Three() { using var s = new GuardSeal(key); return [s.Seal("a"u8), s.Seal("b"u8), s.Seal("c"u8)]; }
        var f = Three();
        using (var o = new GuardSeal(key)) { Assert.Equal("a"u8, o.Open(f[0])); Assert.Equal("b"u8, o.Open(f[1])); Assert.Equal("c"u8, o.Open(f[2])); }
        using (var again = new GuardSeal(key)) { Assert.NotNull(again.Open(f[0])); Assert.Null(again.Open(f[0])); Assert.Null(again.Open(f[1])); }   // after one bad one: over
        using (var gap = new GuardSeal(key)) { Assert.NotNull(gap.Open(f[0])); Assert.Null(gap.Open(f[2])); }
        f[0][0] ^= 1;
        using (var bent = new GuardSeal(key)) Assert.Null(bent.Open(f[0]));
        using (var small = new GuardSeal(key)) Assert.Null(small.Open(new byte[15]));
    }

    [Fact]
    public void TheCommitHoldsThePcToItsKey()
    {
        using var g = GuardCrypto.NewKey();
        using var other = GuardCrypto.NewKey();
        var r = RandomNumberGenerator.GetBytes(32);
        var commit = GuardCrypto.Commit(GuardCrypto.Point(g), r);
        Assert.True(GuardCrypto.Kept(commit, GuardCrypto.Point(g), r));
        Assert.False(GuardCrypto.Kept(commit, GuardCrypto.Point(other), r));
        Assert.False(GuardCrypto.Kept(commit, GuardCrypto.Point(g), RandomNumberGenerator.GetBytes(32)));
        Assert.False(GuardCrypto.Kept(commit, GuardCrypto.Point(g), r.AsSpan(0, 31)));
    }

    // ---- the line ----

    /// <summary>Two ends of a pipe, and what went over it.</summary>
    internal sealed class Wire
    {
        public readonly Stream Device, Guard;
        public Wire()
        {
            Pipe a = new(new PipeOptions(pauseWriterThreshold: 0)), b = new(new PipeOptions(pauseWriterThreshold: 0));
            Device = new Both(a.Reader.AsStream(), b.Writer.AsStream());
            Guard = new Both(b.Reader.AsStream(), a.Writer.AsStream());
        }

        sealed class Both(Stream read, Stream write) : Stream
        {
            public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => write.Flush();
            public override Task FlushAsync(CancellationToken ct) => write.FlushAsync(ct);
            public override int Read(byte[] b, int o, int c) => read.Read(b, o, c);
            public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) => read.ReadAsync(b, ct);
            public override void Write(byte[] b, int o, int c) => write.Write(b, o, c);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken ct = default) => write.WriteAsync(b, ct);
            public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
            public override void SetLength(long v) => throw new NotSupportedException();
            protected override void Dispose(bool d) { read.Dispose(); write.Dispose(); }
        }
    }

    static async Task<Exception?> Fails(Task t) { try { await t.WaitAsync(TimeSpan.FromSeconds(10), Ct); return null; } catch (Exception e) when (e is not TimeoutException) { return e; } }

    [Fact]
    public async Task AnAllowedDeviceAndTheGuardUnderstandEachOther()
    {
        using var g = GuardCrypto.NewKey(); using var d = GuardCrypto.NewKey();
        var wire = new Wire();
        var guard = GuardLine.AcceptAsync(wire.Guard, g, id => id == "Phone" ? GuardCrypto.Point(d) : null, Ct);
        var device = GuardLine.OpenAsync(wire.Device, "Phone", "My phone", d, GuardCrypto.Point(g), Ct);
        using var at = await guard;
        Assert.Equal("Phone", at.Device);
        await at.SendAsync("""{"t":"state"}"""u8.ToArray(), Ct);
        var (line, first) = await device;
        using var _ = line;
        Assert.Equal("""{"t":"state"}"""u8, first);
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => line.SendAsync(Encoding.UTF8.GetBytes("n" + i), Ct)));   // many senders, one order
        var got = new HashSet<string>();
        for (var i = 0; i < 50; i++) got.Add(Encoding.UTF8.GetString((await at.ReceiveAsync(Ct))!));
        Assert.Equal(50, got.Count);
        line.Dispose();
        Assert.Null(await at.ReceiveAsync(Ct));
    }

    [Theory]
    [InlineData("a device nobody allowed")]
    [InlineData("a known name with another key")]
    [InlineData("a PC that isn't the one")]
    public async Task EverybodyElseFailsAfterTheSameAnswer(string who)
    {
        using var g = GuardCrypto.NewKey(); using var d = GuardCrypto.NewKey(); using var other = GuardCrypto.NewKey();
        var wire = new Wire();
        var guard = GuardLine.AcceptAsync(wire.Guard, g, id => id == "Phone" ? GuardCrypto.Point(d) : null, Ct);
        var device = who switch
        {
            "a device nobody allowed" => GuardLine.OpenAsync(wire.Device, "Stranger", "", other, GuardCrypto.Point(g), Ct),
            "a known name with another key" => GuardLine.OpenAsync(wire.Device, "Phone", "", other, GuardCrypto.Point(g), Ct),
            _ => GuardLine.OpenAsync(wire.Device, "Phone", "", d, GuardCrypto.Point(other), Ct),
        };
        Assert.IsType<GuardLineException>(await Fails(guard));
        wire.Guard.Dispose();
        Assert.IsAssignableFrom<IOException>(await Fails(device));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("nonsense")]
    [InlineData("[1]")]
    [InlineData("""{"v":2,"device":"Phone","e":"","n":""}""")]
    [InlineData("""{"v":1,"device":5,"e":7,"n":null}""")]
    [InlineData("""{"v":1,"device":"Phone","e":"BAAA","n":"AAAAAAAAAAAAAAAAAAAAAA=="}""")]
    public async Task AFirstFrameThatIsNoneEndsIt(string body)
    {
        using var g = GuardCrypto.NewKey();
        var wire = new Wire();
        await GuardFrames.WriteAsync(wire.Device, Encoding.UTF8.GetBytes(body), Ct);
        Assert.IsType<GuardLineException>(await Fails(GuardLine.AcceptAsync(wire.Guard, g, _ => throw new InvalidOperationException("asked for a key"), Ct)));
    }

    [Fact]
    public async Task ABigFirstFrameIsNotEvenRead()
    {
        using var g = GuardCrypto.NewKey();
        var wire = new Wire();
        await wire.Device.WriteAsync(new byte[] { 0, 0, 0, 1, 9, 9 }, Ct);   // says 16 MB
        Assert.IsType<GuardLineException>(await Fails(GuardLine.AcceptAsync(wire.Guard, g, _ => null, Ct)));
    }

    [Fact]
    public void KeysAreNeverWrittenOut()
    {
        using var keys = new GuardKeys(new byte[32], new byte[32]);
        Assert.Equal("GuardKeys", keys.ToString());
    }

    static class Privates
    {
        /// <summary>A key from its private number alone (the public half is worked out by hand: not every system does it).</summary>
        public static ECDiffieHellman Key(byte[] secret)
        {
            var p = new BigInteger(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF"), true, true);
            var g = (X: new BigInteger(Convert.FromHexString("6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296"), true, true),
                     Y: new BigInteger(Convert.FromHexString("4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5"), true, true));
            BigInteger M(BigInteger v) => ((v % p) + p) % p;
            BigInteger Inv(BigInteger v) => BigInteger.ModPow(M(v), p - 2, p);
            (BigInteger X, BigInteger Y) Add((BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b)
            {
                var s = a == b ? M((3 * a.X * a.X - 3) * Inv(2 * a.Y)) : M((b.Y - a.Y) * Inv(b.X - a.X));
                var x = M(s * s - a.X - b.X);
                return (x, M(s * (a.X - x) - a.Y));
            }
            (BigInteger X, BigInteger Y)? sum = null;
            var add = g;
            for (var k = new BigInteger(secret, true, true); k > 0; k >>= 1)
            {
                if (!k.IsEven) sum = sum is { } s ? Add(s, add) : add;
                add = Add(add, add);
            }
            var point = new byte[65];
            point[0] = 4;
            void Put(BigInteger v, int at) { var b = v.ToByteArray(true, true); b.CopyTo(point, at + 32 - b.Length); }
            Put(sum!.Value.X, 1);
            Put(sum.Value.Y, 33);
            return GuardCrypto.Key(secret, point);
        }

        public static byte[] Agree(ECDiffieHellman a, ECDiffieHellman b) => a.DeriveRawSecretAgreement(b.PublicKey);
    }
}
