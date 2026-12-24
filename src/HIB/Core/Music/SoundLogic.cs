// H.I.B (docs/SPACE.md §34.5): the sound of one device on another: the packets, the little store that hides the unevenness of a network,
// noticing silence, and whether a PC can be quiet while its sound goes away. Pure; the same as the Mac's SoundLogic.swift.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace HIB.Core.Music;

/// <summary>u8 kind (1 sound, 2 nothing to hear) · u32 seq · u64 ptsMicros, little-endian, then the sound.</summary>
public readonly record struct SoundPacket(byte Kind, uint Seq, ulong Pts, byte[] Body)
{
    public const byte Sound = 1, Quiet = 2;
    public static SoundPacket? Read(byte[]? d)
    {
        if (d is not { Length: >= 13 and <= 65_536 } || d[0] is not (Sound or Quiet) || d[0] == Sound && d.Length == 13) return null;
        return new(d[0], BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(1)), BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(5)), d[13..]);
    }
    public byte[] Wire()
    {
        var d = new byte[13 + Body.Length];
        d[0] = Kind;
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(1), Seq);
        BinaryPrimitives.WriteUInt64LittleEndian(d.AsSpan(5), Pts);
        Body.CopyTo(d, 13);
        return d;
    }
}

/// <summary>
/// What has come and isn't heard yet, as pairs of samples (left, right). It waits until enough is there, follows the other device's pace by
/// going a hair faster or slower, and never clicks. One thread at a time.
/// </summary>
public sealed class SoundStore
{
    public const double Rate = 48_000;
    readonly float[] _ring = new float[1 << 17]; // 65 536 pairs, more than a second
    long _in;
    double _out;
    uint? _last;
    double _calm;
    float _loud;
    bool _off;
    int Pairs => _ring.Length / 2;

    public double Target { get; private set; } = 0.140;
    public int Lost { get; private set; }
    public bool Running { get; private set; }
    /// <summary>Seconds waiting to be heard.</summary>
    public double Waiting => Math.Max(0, _in - _out) / Rate;

    /// <summary>True: use it. Something older than the last one, or twice the same, isn't.</summary>
    public bool Comes(uint seq)
    {
        if (_last is { } l) { if (seq <= l) return false; Lost += (int)Math.Min(1000, seq - l - 1); }
        _last = seq;
        return true;
    }

    /// <param name="s">Left, right, left, right …</param>
    public void Add(ReadOnlySpan<float> s)
    {
        for (var i = 0; i + 1 < s.Length; i += 2)
        {
            var k = (int)(_in++ % Pairs) * 2;
            (_ring[k], _ring[k + 1]) = (s[i], s[i + 1]);
        }
        // Never far behind: what is more than the longest wait and a bit goes, the oldest first.
        if (_in - _out > (Target + 0.35) * Rate) { _out = _in - Target * Rate; _loud = 0; }
    }

    /// <summary>Fills it, in pairs. Silence while it gathers.</summary>
    public void Take(Span<float> to)
    {
        to.Clear();
        if (!Running) { if (Waiting < Target) return; Running = true; _loud = 0; }
        var pace = 1 + Math.Clamp((Waiting - Target) * 0.05, -0.003, 0.003);
        for (var i = 0; i + 1 < to.Length; i += 2)
        {
            var k = (long)_out;
            if (k + 1 >= _in) { Gap(); return; }
            // The last bit before it runs dry gets quieter, the first bit gets louder: no click at either end.
            var rest = _in - _out;
            _loud = Math.Min(_loud + 1 / 960f, rest < 480 ? (float)(rest / 480) : 1);
            var f = (float)(_out - k);
            int a = (int)(k % Pairs) * 2, b = (int)((k + 1) % Pairs) * 2;
            to[i] = (_ring[a] + (_ring[b] - _ring[a]) * f) * _loud;
            to[i + 1] = (_ring[a + 1] + (_ring[b + 1] - _ring[a + 1]) * f) * _loud;
            _out += pace;
        }
        _calm += to.Length / 2 / Rate;
        if (_calm >= 30) (_calm, Target) = (0, Math.Max(0.140, Target - 0.020));
    }

    void Gap()
    {
        if (!_off) Target = Math.Min(0.400, Target + 0.040);
        (Running, _calm, _out) = (false, 0, _in);
    }
    /// <summary>The other side said there is nothing to hear: running dry then is no gap.</summary>
    public void Hush(bool on) => _off = on;
}

/// <summary>Only zeros although it plays: that app keeps its sound to itself.</summary>
public sealed class SoundHush(double began)
{
    public bool Heard { get; private set; }
    /// <summary>"waiting", "sound" or "silent".</summary>
    public string Take(float peak, double now)
    {
        if (peak > 0.0001f) Heard = true;
        return Heard ? "sound" : now - began >= 4 ? "silent" : "waiting";
    }
}

/// <summary>What still has to go out. Never more than 300 ms: the oldest goes.</summary>
public sealed class SoundQueue
{
    readonly Queue<(byte[] D, double Ms)> _items = new();
    double _ms;
    public int Thrown { get; private set; }
    public int Count => _items.Count;
    public void Add(byte[] d, double ms)
    {
        _items.Enqueue((d, ms));
        for (_ms += ms; _ms > 300; Thrown++) _ms -= _items.Dequeue().Ms;
    }
    public byte[]? Next() { if (!_items.TryDequeue(out var i)) return null; _ms -= i.Ms; return i.D; }
}

/// <summary>
/// Whether this PC can be quiet while its sound is heard elsewhere depends on its sound driver: some give out silence once it's muted. So it is
/// muted, listened to for half a second, and when only silence comes, it's heard again and plays on both.
/// </summary>
public sealed class SoundQuiet
{
    double? _since;
    bool _heardBefore;
    public bool IsQuiet { get; private set; }
    public bool PlaysOnBoth { get; private set; }

    /// <summary>It is heard there. True: mute now.</summary>
    public bool Begin(double now) { if (PlaysOnBoth || IsQuiet) return false; (_since, IsQuiet) = (now, true); return true; }
    /// <summary>Other speakers were made quiet as well: whether these can be is found out anew.</summary>
    public void Moved(double now) { if (IsQuiet) _since = now; }
    /// <summary>What came out of this PC. True: unmute again, it doesn't work here.</summary>
    public bool Took(float peak, double now)
    {
        if (peak > 0.0001f) { _heardBefore = true; if (_since is { } s && now - s > 0.1) _since = null; }
        if (_since is not { } since || now - since < 0.6 || !_heardBefore) return false;
        (_since, IsQuiet, PlaysOnBoth) = (null, false, true);
        return true;
    }
    /// <summary>It's over. True: unmute.</summary>
    public bool End() { var was = IsQuiet; (_since, IsQuiet, PlaysOnBoth, _heardBefore) = (null, false, false, false); return was; }
}

public static class SoundMath
{
    public static float Peak(ReadOnlySpan<float> s) { float p = 0; foreach (var x in s) p = Math.Max(p, Math.Abs(x)); return p; }
    public static short[] ToShorts(ReadOnlySpan<float> s) { var o = new short[s.Length]; for (var i = 0; i < s.Length; i++) o[i] = (short)Math.Clamp(s[i] * 32767f, -32768f, 32767f); return o; }
    public static float[] ToFloats(ReadOnlySpan<short> s) { var o = new float[s.Length]; for (var i = 0; i < s.Length; i++) o[i] = s[i] / 32768f; return o; }
}
