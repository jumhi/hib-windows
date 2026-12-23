// H.I.B Guard, the sealed line (SPACE.md §23.2, §23.3): the arithmetic only. No files, no sockets, no clock.
//
// Who is kept out, and how:
// - Someone on the network who listens or changes bytes: every frame after the first two is AES-256-GCM under keys made fresh for this one
//   connection. The first two are part of the salt, so changing them gives other keys, and the next frame doesn't open.
// - Someone who pretends to be a device: the keys need ECDH(D, eG), so the private half of the D the person allowed at the PC.
// - Someone who pretends to be the PC: they need ECDH(eD, G), so the guard's private key, which only the system can read.
// - Someone who recorded a line and gets a long-term key later: ECDH(eD, eG) needs keys that were thrown away when the line opened.
// - Someone who sends a recorded frame again, leaves one out or swaps two: the nonce is the frame's number, counted on both sides.
// - Someone who stands in between while a device is allowed: G is promised (commit) before D is known and shown (reveal) after it, so nobody
//   can look for keys whose six digits match; one guess in a million remains, and the person sees the wrong digits.
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace HIB.Core.Guard;

/// <summary>P-256 keys as X9.63 points (65 bytes), the two keys of a line, and the six digits.</summary>
public static class GuardCrypto
{
    public const int PointSize = 65, SecretSize = 32, NonceSize = 16, RevealSize = 32;

    static readonly byte[] DeviceToGuard = "hib-guard-v1 d2g"u8.ToArray();
    static readonly byte[] GuardToDevice = "hib-guard-v1 g2d"u8.ToArray();

    public static ECDiffieHellman NewKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The public half as 04 ‖ X ‖ Y.</summary>
    public static byte[] Point(ECDiffieHellman key)
    {
        var q = key.ExportParameters(false).Q;
        var point = new byte[PointSize];
        point[0] = 4;
        q.X!.CopyTo(point, 33 - q.X!.Length);
        q.Y!.CopyTo(point, 65 - q.Y!.Length);
        return point;
    }

    /// <summary>A key from its private number and its public point.</summary>
    public static ECDiffieHellman Key(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> point)
    {
        if (secret.Length != SecretSize || !IsPoint(point)) throw new CryptographicException("not a P-256 key");
        var p = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = secret.ToArray(), Q = Q(point) };
        try { return ECDiffieHellman.Create(p); }
        finally { CryptographicOperations.ZeroMemory(p.D); }
    }

    static ECPoint Q(ReadOnlySpan<byte> point) => new() { X = point[1..33].ToArray(), Y = point[33..].ToArray() };

    static readonly BigInteger P = Number(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF"));
    static readonly BigInteger B = Number(Convert.FromHexString("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B"));
    static BigInteger Number(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: true);

    /// <summary>
    /// 04 ‖ X ‖ Y, and really on the curve: a point beside it could give away bits of the private key. The system checks this too; it is
    /// cheap, and every point that reaches us is somebody else's word.
    /// </summary>
    public static bool IsPoint(ReadOnlySpan<byte> point)
    {
        if (point.Length != PointSize || point[0] != 4) return false;
        var (x, y) = (Number(point[1..33]), Number(point[33..]));
        if (x >= P || y >= P) return false;
        return (y * y - (x * x * x - 3 * x + B)) % P == 0;
    }

    /// <summary>The X coordinate both sides agree on (32 bytes, not hashed). The caller wipes it.</summary>
    static byte[] Agree(ECDiffieHellman mine, ReadOnlySpan<byte> theirs)
    {
        if (!IsPoint(theirs)) throw new CryptographicException("not a point on P-256");
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = Q(theirs) });
        using var pub = other.PublicKey;
        return mine.DeriveRawSecretAgreement(pub);
    }

    public static byte[] Salt(ReadOnlySpan<byte> body1, ReadOnlySpan<byte> body2)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(body1);
        sha.AppendData(body2);
        return sha.GetHashAndReset();
    }

    /// <summary>The device's side of the three agreements.</summary>
    public static GuardKeys DeviceKeys(ECDiffieHellman d, ECDiffieHellman eD, ReadOnlySpan<byte> g, ReadOnlySpan<byte> eG, ReadOnlySpan<byte> body1, ReadOnlySpan<byte> body2) =>
        Keys(Agree(eD, eG), Agree(d, eG), Agree(eD, g), Salt(body1, body2));

    /// <summary>The guard's side of the same three.</summary>
    public static GuardKeys KeysOfGuard(ECDiffieHellman g, ECDiffieHellman eG, ReadOnlySpan<byte> d, ReadOnlySpan<byte> eD, ReadOnlySpan<byte> body1, ReadOnlySpan<byte> body2) =>
        Keys(Agree(eG, eD), Agree(eG, d), Agree(g, eD), Salt(body1, body2));

    static GuardKeys Keys(byte[] ephemeral, byte[] device, byte[] guard, byte[] salt)
    {
        var ikm = new byte[96];
        try
        {
            ephemeral.CopyTo(ikm, 0);
            device.CopyTo(ikm, 32);
            guard.CopyTo(ikm, 64);
            return new(HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, DeviceToGuard), HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, GuardToDevice));
        }
        finally
        {
            foreach (var secret in new[] { ikm, ephemeral, device, guard }) CryptographicOperations.ZeroMemory(secret);
        }
    }

    // ---- allowing a device (§23.3) ----

    /// <summary>What the PC promises before it knows the device's key: SHA256(G ‖ r).</summary>
    public static byte[] Commit(ReadOnlySpan<byte> g, ReadOnlySpan<byte> r) => Salt(g, r);

    /// <summary>The device's check when the PC shows what it promised.</summary>
    public static bool Kept(ReadOnlySpan<byte> commit, ReadOnlySpan<byte> g, ReadOnlySpan<byte> r) =>
        r.Length == RevealSize && IsPoint(g) && CryptographicOperations.FixedTimeEquals(commit, Commit(g, r));

    /// <summary>The six digits both sides show.</summary>
    public static string Digits(ReadOnlySpan<byte> g, ReadOnlySpan<byte> d, ReadOnlySpan<byte> r)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData("hib-guard-pair"u8);
        sha.AppendData(g);
        sha.AppendData(d);
        sha.AppendData(r);
        return (BinaryPrimitives.ReadUInt64BigEndian(sha.GetHashAndReset()) % 1_000_000).ToString("D6");
    }
}

/// <summary>The two keys of one line. Wiped when the line has made its seals of them.</summary>
public sealed record GuardKeys(byte[] ToGuard, byte[] ToDevice) : IDisposable
{
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(ToGuard);
        CryptographicOperations.ZeroMemory(ToDevice);
    }

    /// <summary>Never the keys, wherever this ends up being written.</summary>
    public override string ToString() => nameof(GuardKeys);
}

/// <summary>One direction of a line: frame n is sealed with nonce 0000 ‖ n. Not for two threads at once (<see cref="GuardLine"/> sees to that).</summary>
public sealed class GuardSeal(byte[] key) : IDisposable
{
    public const int TagSize = 16;
    readonly AesGcm _gcm = new(key, TagSize);
    ulong _next;
    bool _broken;

    void Nonce(Span<byte> nonce)
    {
        nonce[..4].Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], _next);
    }

    /// <summary>ct ‖ tag of the next frame, into <paramref name="body"/> (plain.Length + 16 bytes).</summary>
    public void Seal(ReadOnlySpan<byte> plain, Span<byte> body)
    {
        Span<byte> nonce = stackalloc byte[12];
        Nonce(nonce);
        _next = checked(_next + 1);
        _gcm.Encrypt(nonce, plain, body[..plain.Length], body.Slice(plain.Length, TagSize));
    }

    public byte[] Seal(ReadOnlySpan<byte> plain)
    {
        var body = new byte[plain.Length + TagSize];
        Seal(plain, body);
        return body;
    }

    /// <summary>
    /// What the next frame says, or null: not sealed with this key, changed, or not the next one. After a null nothing opens any more, the
    /// line is over. The caller wipes the answer when it may hold typed text.
    /// </summary>
    public byte[]? Open(ReadOnlySpan<byte> body)
    {
        if (_broken || body.Length < TagSize) { _broken = true; return null; }
        Span<byte> nonce = stackalloc byte[12];
        Nonce(nonce);
        var plain = new byte[body.Length - TagSize];
        try { _gcm.Decrypt(nonce, body[..plain.Length], body[plain.Length..], plain); }
        catch (CryptographicException) { _broken = true; return null; }
        _next = checked(_next + 1);
        return plain;
    }

    public void Dispose() => _gcm.Dispose();
}
