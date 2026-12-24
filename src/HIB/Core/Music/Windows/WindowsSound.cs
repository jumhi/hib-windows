// H.I.B on Windows (docs/SPACE.md §34.5): what this PC plays, taken with WASAPI's loopback, and another device's sound, played. AAC is made and
// opened by Media Foundation; a Windows without it sends plain samples at home. Nothing runs while nobody listens.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Vortice.MediaFoundation;

namespace HIB.Core.Music.Windows;

[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsSound : ISoundSystem
{
    static readonly Guid IidClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), IidCapture = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), IidRender = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    const uint Loopback = 0x0002_0000, Convert = 0x8000_0000, GoodConvert = 0x0800_0000;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormat { public ushort Tag, Channels; public uint Rate, BytesASecond; public ushort Block, Bits, Extra; }
    static readonly WaveFormat Floats = new() { Tag = 3, Channels = 2, Rate = 48_000, BytesASecond = 48_000 * 8, Block = 8, Bits = 32 };

    public bool IsAvailable => true;

    /// <summary>An open sound device: its client and the part that takes or gives samples. 48 000 pairs of floats; Windows converts.</summary>
    static (nint Client, nint Part, uint Size, string On) Open(uint flags, Guid part, long buffer)
    {
        var dev = WindowsMusic.Speakers();
        if (dev == 0) return default;
        nint client;
        string on;
        try { (client, on) = (WindowsMusic.Activate(dev, IidClient), WindowsMusic.NameOf(dev)); } finally { WinRt.Release(dev); }
        if (client == 0) return default;
        var f = Floats;
        nint p = 0;
        uint size = 0;
        if (((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormat*, Guid*, int>)WinRt.Slot(client, 3))(client, 0, flags | Convert | GoodConvert, buffer, 0, &f, null) < 0
            || ((delegate* unmanaged[Stdcall]<nint, uint*, int>)WinRt.Slot(client, 4))(client, &size) < 0
            || ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)WinRt.Slot(client, 14))(client, &part, &p) < 0
            || ((delegate* unmanaged[Stdcall]<nint, int>)WinRt.Slot(client, 10))(client) < 0)
        {
            WinRt.Release(p);
            WinRt.Release(client);
            return default;
        }
        return (client, p, size, on);
    }
    static void Close(nint client, nint part)
    {
        ((delegate* unmanaged[Stdcall]<nint, int>)WinRt.Slot(client, 11))(client);
        WinRt.Release(part);
        WinRt.Release(client);
    }

    sealed class Running(Action stop) : IDisposable { public void Dispose() => stop(); }

    static IDisposable? Run(string name, uint flags, Guid part, Func<CancellationToken, (nint Client, nint Part, uint Size, string On), bool> loop, Action ended, Action? moved = null)
    {
        var stop = new CancellationTokenSource();
        var open = new ManualResetEventSlim();
        var ok = false;
        new Thread(() =>
        {
            var d = Open(flags, part, 2_000_000 /* 200 ms */);
            ok = d.Client != 0;
            open.Set();
            // The speakers were unplugged, or others were chosen: the new ones, twice in a row at most.
            for (var again = 0; d.Client != 0 && !stop.IsCancellationRequested; again++)
            {
                var began = Environment.TickCount64;
                if (Turn(loop, d, stop.Token)) again = -1; // that is no trouble, however often
                Close(d.Client, d.Part);
                if (stop.IsCancellationRequested) return;
                if (Environment.TickCount64 - began > 5000) again = 0;
                if (again >= 2) break;
                Thread.Sleep(300);
                d = Open(flags, part, 2_000_000);
                if (d.Client != 0) try { moved?.Invoke(); } catch { }
            }
            if (ok && !stop.IsCancellationRequested) ended();
        }) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal }.Start();
        open.Wait();
        return ok ? new Running(stop.Cancel) : null;
    }

    /// <summary>Until it is stopped or breaks. True: this PC plays on other speakers now; Windows doesn't say that to who already listens or plays.</summary>
    static bool Turn(Func<CancellationToken, (nint Client, nint Part, uint Size, string On), bool> loop, (nint Client, nint Part, uint Size, string On) d, CancellationToken stop)
    {
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var others = false;
        using var look = new Timer(_ =>
        {
            try { if (!others && WindowsMusic.SpeakersNow() is { Length: > 0 } now && now != d.On) { others = true; turn.Cancel(); } } catch { /* it is over */ }
        }, null, 1000, 1000);
        try { loop(turn.Token, d); } catch { }
        return others;
    }

    public IDisposable? Listen(Action<float[]> took, Action ended, Action? moved = null) => Run("hib sound out", Loopback, IidCapture, (stop, d) =>
    {
        // Loopback gives nothing at all while nothing plays: the time that goes by is silence then.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double given = 0;
        while (!stop.IsCancellationRequested)
        {
            Thread.Sleep(8);
            while (true)
            {
                byte* data;
                uint frames, flags;
                var hr = ((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int>)WinRt.Slot(d.Part, 3))(d.Part, &data, &frames, &flags, null, null);
                if (hr < 0) return false;
                if (frames == 0) break;
                var pairs = new float[frames * 2];
                if ((flags & 2 /* silent */) == 0) new ReadOnlySpan<float>(data, pairs.Length).CopyTo(pairs);
                ((delegate* unmanaged[Stdcall]<nint, uint, int>)WinRt.Slot(d.Part, 4))(d.Part, frames);
                given = Math.Max(given, clock.Elapsed.TotalSeconds - 0.05) + frames / 48_000.0;
                took(pairs);
            }
            if (clock.Elapsed.TotalSeconds - given > 0.1) { given += 0.05; took(new float[4800]); }
        }
        return true;
    }, ended, moved);

    public IDisposable? Play(SoundFill fill, Action ended) => Run("hib sound in", 0, IidRender, (stop, d) =>
    {
        var pairs = new float[d.Size * 2];
        while (!stop.IsCancellationRequested)
        {
            uint waiting;
            if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)WinRt.Slot(d.Client, 6))(d.Client, &waiting) < 0) return false;
            // 30 ms are always there; more would only make it later.
            var room = Math.Min((int)d.Size, 1440) - (int)waiting;
            if (room >= 240)
            {
                byte* data;
                if (((delegate* unmanaged[Stdcall]<nint, uint, byte**, int>)WinRt.Slot(d.Part, 3))(d.Part, (uint)room, &data) < 0) return false;
                fill(pairs.AsSpan(0, room * 2));
                pairs.AsSpan(0, room * 2).CopyTo(new Span<float>(data, room * 2));
                ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)WinRt.Slot(d.Part, 4))(d.Part, (uint)room, 0);
            }
            Thread.Sleep(5);
        }
        return true;
    }, ended);

    public ISoundEncoder? Encoder() { try { return AacEncoder.Make(); } catch { return null; } }
    public ISoundDecoder? Decoder(byte[] config) { try { return AacDecoder.Make(config); } catch { return null; } }
}

/// <summary>One of Media Foundation's sound converters: samples in, samples out.</summary>
[SupportedOSPlatform("windows")]
abstract class AacPart(IMFTransform mft) : IDisposable
{
    const int NeedMore = unchecked((int)0xC00D6D72), OtherFormat = unchecked((int)0xC00D6D61);
    static int s_started;
    long _time;

    protected static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71"), Aac = new("00001610-0000-0010-8000-00AA00389B71"), Pcm = new("00000001-0000-0010-8000-00AA00389B71"), Float = new("00000003-0000-0010-8000-00AA00389B71");
    static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        Bits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), ASecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"), Block = new("322de230-9eeb-43bd-ab7a-ff412251541d"), Payload = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188"), Profile = new("7632f0e6-9538-4d61-acda-ea29c8c14456"),
        User = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");

    protected static IMFTransform Find(Guid category, Guid from, Guid to)
    {
        if (Interlocked.Exchange(ref s_started, 1) == 0) MediaFactory.MFStartup(false).CheckError();
        using var list = MediaFactory.MFTEnumEx(category, 0x1 | 0x8 | 0x40, new RegisterTypeInfo { GuidMajorType = Audio, GuidSubtype = from }, new RegisterTypeInfo { GuidMajorType = Audio, GuidSubtype = to });
        foreach (var a in list) return a.ActivateObject<IMFTransform>();
        throw new NotSupportedException();
    }

    protected static IMFMediaType Type(Guid sub, uint bits, byte[]? user = null)
    {
        var t = MediaFactory.MFCreateMediaType();
        t.Set(Major, Audio);
        t.Set(Sub, sub);
        t.Set(Channels, 2u);
        t.Set(Rate, 48_000u);
        t.Set(Bits, bits);
        if (sub == Aac) { t.Set(Payload, 0u); t.Set(Profile, 0x29u); t.Set(Block, 1u); t.Set(ASecond, 24_000u); }
        else { t.Set(Block, bits / 4); t.Set(ASecond, 48_000 * bits / 4); }
        if (user is not null) t.SetBlob(User, user);
        return t;
    }

    protected List<byte[]> Turn(ReadOnlySpan<byte> bytes, double seconds)
    {
        using (var sample = MediaFactory.MFCreateSample())
        using (var mem = MediaFactory.MFCreateMemoryBuffer(bytes.Length))
        {
            mem.Lock(out var to, out _, out _);
            try { Marshal.Copy(bytes.ToArray(), 0, to, bytes.Length); } finally { mem.Unlock(); }
            mem.CurrentLength = bytes.Length;
            sample.AddBuffer(mem);
            sample.SampleTime = _time;
            sample.SampleDuration = (long)(seconds * 1e7);
            _time += sample.SampleDuration;
            mft.ProcessInput(0, sample, 0);
        }
        var all = new List<byte[]>();
        while (Take(all)) { }
        return all;
    }

    bool Take(List<byte[]> all)
    {
        using var ours = MediaFactory.MFCreateSample();
        using var mem = MediaFactory.MFCreateMemoryBuffer(Math.Max(64 * 1024, mft.GetOutputStreamInfo(0).Size));
        ours.AddBuffer(mem);
        var buffer = new OutputDataBuffer { StreamID = 0, Sample = ours };
        var hr = mft.ProcessOutput(ProcessOutputFlags.None, 1, ref buffer, out _);
        buffer.Events?.Dispose();
        if (hr.Code == NeedMore) return false;
        if (hr.Code == OtherFormat) { using var t = Type(Float, 32); mft.SetOutputType(0, t, 0); return true; }
        hr.CheckError();
        mem.Lock(out var p, out _, out var length);
        try { var b = new byte[length]; Marshal.Copy(p, b, 0, length); if (length > 0) all.Add(b); } finally { mem.Unlock(); }
        return true;
    }
    public void Dispose() => mft.Dispose();
}

[SupportedOSPlatform("windows")]
sealed class AacEncoder : AacPart, ISoundEncoder
{
    readonly List<float> _rest = [];
    AacEncoder(IMFTransform m) : base(m) { }
    public static AacEncoder Make()
    {
        var m = Find(new Guid("91c64bd0-f91e-4d8c-9276-db248279d975") /* audio encoders */, Pcm, Aac);
        using var to = Type(Aac, 16);
        using var from = Type(Pcm, 16);
        m.SetOutputType(0, to, 0);
        m.SetInputType(0, from, 0);
        return new(m);
    }
    /// <summary>AAC-LC, 48 000, two channels.</summary>
    public byte[] Config => [0x11, 0x90];
    public IEnumerable<byte[]> Take(float[] pairs)
    {
        // A frame's worth at a time, so that a frame comes out for each.
        _rest.AddRange(pairs);
        var all = new List<byte[]>();
        while (_rest.Count >= 2048)
        {
            var part = SoundMath.ToShorts(CollectionsMarshal.AsSpan(_rest)[..2048]);
            _rest.RemoveRange(0, 2048);
            all.AddRange(Turn(MemoryMarshal.AsBytes<short>(part), 1024 / 48_000.0));
        }
        return all;
    }
}

[SupportedOSPlatform("windows")]
sealed class AacDecoder : AacPart, ISoundDecoder
{
    AacDecoder(IMFTransform m) : base(m) { }
    public static AacDecoder Make(byte[] config)
    {
        var m = Find(new Guid("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7") /* audio decoders */, Aac, Float);
        // HEAACWAVEINFO without its WAVEFORMATEX (raw frames, AAC-LC), then what the other side said about its sound.
        using var from = Type(Aac, 16, [0, 0, 0x29, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. config]);
        using var to = Type(Float, 32);
        m.SetInputType(0, from, 0);
        m.SetOutputType(0, to, 0);
        return new(m);
    }
    public float[] Take(byte[] frame)
    {
        var all = new List<float>();
        try { foreach (var b in Turn(frame, 1024 / 48_000.0)) all.AddRange(MemoryMarshal.Cast<byte, float>(b)); } catch (SharpGen.Runtime.SharpGenException) { /* a broken frame is a short silence */ }
        return [.. all];
    }
}
