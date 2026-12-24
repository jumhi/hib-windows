// H.I.B on Windows: the microphone (open only while somebody talks with the assistant) and Windows' own voice.
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using HIB.Features.PhoneAgent;

namespace HIB.Core.Assistant.Windows;

/// <summary>The microphone Windows uses for everything else, as 16 000 samples a second.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsMicrophone : IMicrophone
{
    const uint Mapper = 0xFFFFFFFF, CallbackEvent = 0x50000, Done = 1;
    const int Buffers = 8, Part = TalkSound.Rate / 20;

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct WaveFormat { public ushort Tag, Channels; public uint Rate, Bytes; public ushort Block, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct WaveHeader { public nint Data; public uint Length, Recorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }
    [LibraryImport("winmm.dll")] private static partial uint waveInGetNumDevs();
    [LibraryImport("winmm.dll")] private static partial uint waveInOpen(nint* handle, uint device, WaveFormat* format, nint callback, nint instance, uint flags);
    [LibraryImport("winmm.dll")] private static partial uint waveInPrepareHeader(nint handle, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInUnprepareHeader(nint handle, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInAddBuffer(nint handle, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInStart(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint waveInReset(nint handle);
    [LibraryImport("winmm.dll")] private static partial uint waveInClose(nint handle);

    public bool IsThere => waveInGetNumDevs() > 0;

    public IDisposable? Open(Action<short[]> took, Action ended)
    {
        var ready = new AutoResetEvent(false);
        var format = new WaveFormat { Tag = 1, Channels = 1, Rate = TalkSound.Rate, Bytes = TalkSound.Rate * 2, Block = 2, Bits = 16 };
        nint handle = 0;
        if (waveInOpen(&handle, Mapper, &format, ready.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent) != 0) { ready.Dispose(); return null; }
        var open = new Listening(handle, ready, took, ended);
        open.Begin();
        return open;
    }

    /// <summary>One thread that takes what was heard and gives the empty buffer back.</summary>
    sealed class Listening(nint handle, AutoResetEvent ready, Action<short[]> took, Action ended) : IDisposable
    {
        volatile bool _over;
        public void Begin() => new Thread(Run) { IsBackground = true, Name = "H.I.B microphone", Priority = ThreadPriority.AboveNormal }.Start();

        void Run()
        {
            var size = (uint)sizeof(WaveHeader);
            var memory = NativeMemory.AllocZeroed((nuint)(Buffers * (sizeof(WaveHeader) + Part * 2)));
            var headers = (WaveHeader*)memory;
            var sound = (byte*)(headers + Buffers);
            var gone = false;
            try
            {
                for (var i = 0; i < Buffers; i++)
                {
                    headers[i].Data = (nint)(sound + i * Part * 2);
                    headers[i].Length = Part * 2;
                    waveInPrepareHeader(handle, &headers[i], size);
                    waveInAddBuffer(handle, &headers[i], size);
                }
                if (waveInStart(handle) != 0) { gone = true; return; }
                var next = 0;
                while (!_over)
                {
                    // A microphone that says nothing at all for this long was unplugged.
                    if (!ready.WaitOne(3000)) { gone = !_over; return; }
                    while (!_over && (headers[next].Flags & Done) != 0)
                    {
                        var part = new ReadOnlySpan<short>((void*)headers[next].Data, (int)headers[next].Recorded / 2).ToArray();
                        headers[next].Recorded = 0;
                        if (waveInAddBuffer(handle, &headers[next], size) != 0) { gone = true; return; }
                        next = (next + 1) % Buffers;
                        if (part.Length > 0) took(part);
                    }
                }
            }
            finally
            {
                waveInReset(handle);
                for (var i = 0; i < Buffers; i++) waveInUnprepareHeader(handle, &headers[i], size);
                waveInClose(handle);
                NativeMemory.Free(memory);
                ready.Dispose();
                if (gone && !_over) ended();
            }
        }

        public void Dispose() { _over = true; try { ready.Set(); } catch (ObjectDisposedException) { } }
    }
}

/// <summary>Windows' own voice reads the answer. Nothing leaves this PC for that.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsMouth : IMouth
{
    static readonly Guid Voice = new("96749377-3391-11D2-9EE3-00C04F797396"), IidVoice = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");
    const uint Async = 1, Purge = 2, NotXml = 16;
    [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reserved, uint how);
    [LibraryImport("ole32.dll")] private static partial void CoUninitialize();
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* made);
    static void* Slot(nint p, int slot) => (*(void***)p)[slot];

    public Task SayAsync(string text, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => { try { Say(text, ct); } catch { } done.TrySetResult(); }) { IsBackground = true, Name = "H.I.B voice" }.Start();
        return done.Task;
    }

    static void Say(string text, CancellationToken ct)
    {
        if (CoInitializeEx(0, 0) < 0) return;
        nint voice = 0;
        try
        {
            Guid c = Voice, i = IidVoice;
            if (CoCreateInstance(&c, 0, 1 | 4, &i, &voice) < 0 || voice == 0) return;
            // ISpVoice: Speak is the 21st, WaitUntilDone the 33rd of its functions.
            var speak = (delegate* unmanaged[Stdcall]<nint, char*, uint, uint*, int>)Slot(voice, 20);
            var wait = (delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(voice, 32);
            fixed (char* s = text) if (speak(voice, s, Async | NotXml, null) < 0) return;
            for (var until = Environment.TickCount64 + 90_000; wait(voice, 80) == 1 && Environment.TickCount64 < until;)
                if (ct.IsCancellationRequested) break;
            speak(voice, null, Async | Purge, null); // quiet at once
        }
        finally
        {
            if (voice != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(voice, 2))(voice);
            CoUninitialize();
        }
    }
}
