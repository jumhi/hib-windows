// H.I.B Guard, the sealed line (SPACE.md §23.2): frames on a stream, and who says what first. Who is kept out: GuardCrypto.cs.
// Besides that: until the other side has shown that it holds an allowed key, nothing it says is acted on, a frame is at most 4 KB, and an
// unknown device gets the same answer as a known one, after the same work, so nobody can ask which devices are allowed.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HIB.Core.Guard;

/// <summary>The line could not be opened or is over. The reason is ours, never something the other side sent.</summary>
public sealed class GuardLineException(string why) : IOException(why);

/// <summary>u32 little-endian length ‖ body.</summary>
public static class GuardFrames
{
    public const int MaxBody = 4 * 1024 * 1024, MaxHello = 4096;

    /// <summary>Null: the other side closed between two frames.</summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, int max, CancellationToken ct)
    {
        var head = new byte[4];
        var got = await stream.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new GuardLineException("cut off");
        var length = BinaryPrimitives.ReadUInt32LittleEndian(head);
        if (length == 0 || length > max) throw new GuardLineException("a frame of the wrong size");
        var body = new byte[length];
        if (await stream.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false) < body.Length) throw new GuardLineException("cut off");
        return body;
    }

    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)body.Length);
        body.CopyTo(frame.AsMemory(4));
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>The two frames that go over the wire in the open.</summary>
public static class GuardHello
{
    public static byte[] Device(string device, ReadOnlySpan<byte> e, ReadOnlySpan<byte> n) =>
        Encoding.UTF8.GetBytes($$"""{"v":1,"device":{{JsonSerializer.Serialize(device)}},"e":"{{Convert.ToBase64String(e)}}","n":"{{Convert.ToBase64String(n)}}"}""");

    public static byte[] Guard(ReadOnlySpan<byte> e, ReadOnlySpan<byte> n) =>
        Encoding.UTF8.GetBytes($$"""{"v":1,"e":"{{Convert.ToBase64String(e)}}","n":"{{Convert.ToBase64String(n)}}"}""");

    /// <summary>The device id (empty in the guard's frame) and the ephemeral key, or null when it isn't such a frame.</summary>
    public static (string Device, byte[] E)? Read(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var o = doc.RootElement;
            if (o.GetProperty("v").GetInt32() != 1) return null;
            var e = o.GetProperty("e").GetBytesFromBase64();
            if (!GuardCrypto.IsPoint(e) || o.GetProperty("n").GetBytesFromBase64().Length != GuardCrypto.NonceSize) return null;
            return (o.TryGetProperty("device", out var d) ? d.GetString() ?? "" : "", e);
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException or System.Collections.Generic.KeyNotFoundException) { return null; }
    }
}

/// <summary>An open sealed line. Frames may be sent from any thread; one reader at a time.</summary>
public sealed class GuardLine : IDisposable
{
    readonly Stream _stream;
    readonly GuardSeal _out, _in;
    readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>The other side: the device's id on the guard's end, empty on the device's end.</summary>
    public string Device { get; }

    GuardLine(Stream stream, GuardSeal @out, GuardSeal @in, string device) => (_stream, _out, _in, Device) = (stream, @out, @in, device);

    /// <summary>The device's end. Throws when it isn't the guard that holds <paramref name="g"/>, or the guard doesn't know this device.</summary>
    /// <returns>The line and the guard's first frame (<c>state</c>).</returns>
    public static async Task<(GuardLine Line, byte[] First)> OpenAsync(Stream stream, string device, string name, ECDiffieHellman d, byte[] g, CancellationToken ct)
    {
        using var eD = GuardCrypto.NewKey();
        var body1 = GuardHello.Device(device, GuardCrypto.Point(eD), RandomNumberGenerator.GetBytes(GuardCrypto.NonceSize));
        await GuardFrames.WriteAsync(stream, body1, ct).ConfigureAwait(false);
        var body2 = await GuardFrames.ReadAsync(stream, GuardFrames.MaxHello, ct).ConfigureAwait(false) ?? throw new GuardLineException("closed before it answered");
        var hello = GuardHello.Read(body2) ?? throw new GuardLineException("not a guard");
        using var keys = GuardCrypto.DeviceKeys(d, eD, g, hello.E, body1, body2);
        var line = new GuardLine(stream, new(keys.ToGuard), new(keys.ToDevice), "");
        try
        {
            await line.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { t = "hi", name }), ct).ConfigureAwait(false);
            var first = await line.ReceiveAsync(ct).ConfigureAwait(false) ?? throw new GuardLineException("this device isn't allowed there");
            return (line, first);
        }
        catch { line.Dispose(); throw; }
    }

    /// <summary>
    /// The guard's end. <paramref name="find"/> gives the allowed key of a device or null. Returns when the device has proven itself
    /// with its first frame; everything else throws, and the caller counts it against the address.
    /// </summary>
    public static async Task<GuardLine> AcceptAsync(Stream stream, ECDiffieHellman g, Func<string, byte[]?> find, CancellationToken ct)
    {
        var body1 = await GuardFrames.ReadAsync(stream, GuardFrames.MaxHello, ct).ConfigureAwait(false) ?? throw new GuardLineException("closed before it spoke");
        var hello = GuardHello.Read(body1) ?? throw new GuardLineException("not a device");
        using var eG = GuardCrypto.NewKey();
        using var nobody = GuardCrypto.NewKey();   // made every time, so knowing a device costs the same as not knowing it
        var stand = GuardCrypto.Point(nobody);
        var d = find(hello.Device) ?? stand;
        var body2 = GuardHello.Guard(GuardCrypto.Point(eG), RandomNumberGenerator.GetBytes(GuardCrypto.NonceSize));
        using var keys = GuardCrypto.KeysOfGuard(g, eG, d, hello.E, body1, body2);
        await GuardFrames.WriteAsync(stream, body2, ct).ConfigureAwait(false);
        var line = new GuardLine(stream, new(keys.ToDevice), new(keys.ToGuard), hello.Device);
        try
        {
            var hi = await line.ReceiveAsync(ct, GuardFrames.MaxHello).ConfigureAwait(false);
            if (hi is null || !IsHi(hi)) throw new GuardLineException("not allowed");
            return line;
        }
        catch { line.Dispose(); throw; }
    }

    static bool IsHi(byte[] plain)
    {
        try { using var doc = JsonDocument.Parse(plain); return doc.RootElement.TryGetProperty("t", out var t) && t.ValueEquals("hi"); }
        catch (Exception x) when (x is JsonException or InvalidOperationException) { return false; }
    }

    /// <summary>Seals and sends one frame. The caller wipes <paramref name="plain"/> when it held typed text.</summary>
    public async Task SendAsync(ReadOnlyMemory<byte> plain, CancellationToken ct = default)
    {
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var frame = new byte[4 + plain.Length + GuardSeal.TagSize];
            BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)(frame.Length - 4));
            _out.Seal(plain.Span, frame.AsSpan(4));
            // A frame half sent would leave the other side waiting for the rest for ever: only the caller's own end stops it.
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { _writing.Release(); }
    }

    /// <summary>The next frame opened, or null when the other side closed. Throws when it doesn't open: the line is over.</summary>
    public async Task<byte[]?> ReceiveAsync(CancellationToken ct = default, int max = GuardFrames.MaxBody)
    {
        var body = await GuardFrames.ReadAsync(_stream, max, ct).ConfigureAwait(false);
        return body is null ? null : _in.Open(body) ?? throw new GuardLineException("a frame that doesn't open");
    }

    public void Dispose()
    {
        _stream.Dispose();
        _out.Dispose();
        _in.Dispose();
    }
}
