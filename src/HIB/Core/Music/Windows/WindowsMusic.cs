// H.I.B on Windows (docs/SPACE.md §34.2): what plays on this PC, as Windows' own player card knows it, and its volume. Windows says when
// something changes; nothing is asked again and again. A browser's address is looked at only while it is in front, and kept in memory only.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using HIB.Core.Assistant.Windows;
using HIB.Core.Everyday;
using Microsoft.Win32;

namespace HIB.Core.Music.Windows;

[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsMusic : IMusicSource
{
    const string Ns = "Windows.Media.Control.", Manager = Ns + "GlobalSystemMediaTransportControlsSessionManager", Session = Ns + "GlobalSystemMediaTransportControlsSession";
    const string IidManager = "cace8eac-e86e-504a-ab31-5ff8ff1bce49", IidSession = "7148c835-9b14-5ae2-ab85-dc9b1c14e1a8";
    static readonly Guid IidStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    static Guid ManagerEvent(string args, string id) => WinRtIds.EventOf(Manager, IidManager, Ns + args, id);
    static Guid SessionEvent(string args, string id) => WinRtIds.EventOf(Session, IidSession, Ns + args, id);

    sealed class Seat { public required string Id, Source, App; public nint Session; public long[] Tokens = []; public string Title = ""; }

    readonly object _gate = new();
    readonly List<Seat> _seats = [];
    readonly Dictionary<string, string> _ids = new();
    readonly Dictionary<string, MusicLink> _pages = new();
    readonly WinCallback _onSessions, _onChange, _onVolume;
    readonly long[] _managerTokens = new long[2];
    Action _changed = () => { };
    nint _manager, _endpoint;
    string? _endpointId;
    bool _stale = true, _disposed;

    public WindowsMusic()
    {
        _onSessions = new(() => { _stale = true; _changed(); }, ManagerEvent("SessionsChangedEventArgs", "bbf0cd32-42c4-5a58-b317-f34bbfbd26e0"), ManagerEvent("CurrentSessionChangedEventArgs", "6969cb39-0bfa-5fe0-8d73-09cc5e5408e1"));
        _onChange = new(() => _changed(), SessionEvent("TimelinePropertiesChangedEventArgs", "29033a2f-c923-5a77-bcaf-055ff415ad32"),
            SessionEvent("PlaybackInfoChangedEventArgs", "786756c2-bc0d-50a5-8807-054291fef139"), SessionEvent("MediaPropertiesChangedEventArgs", "7d3741cb-adf0-5cef-91ba-cfabcdd77678"));
        _onVolume = new(() => _changed(), new Guid("657804fa-d6ad-4496-8a60-352752af4f89"));
    }

    public void Start(Action changed) => _changed = changed;

    // ---------------- reading ----------------

    public MusicState Read(double now)
    {
        lock (_gate)
        {
            if (_disposed) return new();
            Players();
            var (volume, muted) = Volume();
            return new() { Volume = volume, Muted = muted, Players = _seats.Select(s => Player(s, now)).OfType<MusicPlayer>().ToList() };
        }
    }

    void Players()
    {
        if (_manager == 0)
        {
            var statics = WinRt.Factory(Manager, IidStatics);
            if (statics == 0) return;
            try { _manager = WinRt.Result(WinRt.Get(statics, 6), 3000); } finally { WinRt.Release(statics); }
            if (_manager == 0) return;
            for (var i = 0; i < 2; i++) _managerTokens[i] = Add(_manager, 8 + 2 * i, _onSessions);
            _stale = true;
        }
        if (!_stale) return;
        _stale = false;
        var list = WinRt.Get(_manager, 7);
        if (list == 0) return;
        try
        {
            var old = _seats.ToList();
            _seats.Clear();
            var nth = new Dictionary<string, int>();
            var count = Math.Min(20, WinRt.Int(list, 7));
            for (var i = 0; i < count; i++)
            {
                nint s = 0;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)WinRt.Slot(list, 6))(list, (uint)i, &s) < 0 || s == 0) continue;
                var source = WinRt.Text(s, 6);
                nth[source] = nth.GetValueOrDefault(source) + 1;
                var key = source + "#" + nth[source];
                if (!_ids.TryGetValue(key, out var id)) _ids[key] = id = "p" + (_ids.Count + 1);
                _seats.Add(new Seat { Id = id, Source = source, App = MusicWords.App(source), Session = s, Tokens = [Add(s, 25, _onChange), Add(s, 27, _onChange), Add(s, 29, _onChange)] });
            }
            foreach (var s in old) LetGo(s);
        }
        finally { WinRt.Release(list); }
    }

    static long Add(nint p, int slot, WinCallback c) { long token = 0; return ((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)WinRt.Slot(p, slot))(p, c.Pointer, &token) >= 0 ? token : 0; }
    static void Drop(nint p, int slot, long token) { if (token != 0) ((delegate* unmanaged[Stdcall]<nint, long, int>)WinRt.Slot(p, slot))(p, token); }
    static void LetGo(Seat s) { for (var i = 0; i < s.Tokens.Length; i++) Drop(s.Session, 26 + 2 * i, s.Tokens[i]); WinRt.Release(s.Session); s.Session = 0; }

    MusicPlayer? Player(Seat s, double now)
    {
        var properties = WinRt.Result(WinRt.Get(s.Session, 7), 800);
        var info = WinRt.Get(s.Session, 9);
        var controls = WinRt.Get(info, 6);
        var line = WinRt.Get(s.Session, 8);
        try
        {
            var title = WinRt.Text(properties, 6);
            var status = WinRt.Int(info, 7); // 0 closed, 1 opened, 2 changing, 3 stopped, 4 playing, 5 paused
            if (title.Length == 0 || status is 0 or 3) return null;
            var speed = 100;
            if (WinRt.Get(info, 10) is var rate and not 0) { double r = 1; if (((delegate* unmanaged[Stdcall]<nint, double*, int>)WinRt.Slot(rate, 6))(rate, &r) >= 0 && r is > 0.05 and < 5) speed = (int)Math.Round(r * 100); WinRt.Release(rate); }
            long start = WinRt.Long(line, 6), end = WinRt.Long(line, 7), at = WinRt.Long(line, 10), stamp = WinRt.Long(line, 11);
            var playing = status is 4;
            at -= start;
            // Windows says where it was when the app last told it.
            if (playing && stamp > 0) { var gone = DateTime.UtcNow.ToFileTimeUtc() - stamp; if (gone is > 0 and < 10_000L * 1000 * 3600 * 12) at += gone * speed / 100; }
            var can = new List<string>();
            if (WinRt.Yes(controls, 6) || WinRt.Yes(controls, 7) || WinRt.Yes(controls, 16)) can.Add("play");
            if (WinRt.Yes(controls, 12)) can.Add("next");
            if (WinRt.Yes(controls, 13)) can.Add("previous");
            if (WinRt.Yes(controls, 20) && end > start) can.Add("seek");
            if (title != s.Title) { s.Title = title; if (MusicWords.IsBrowser(s.App)) _ = LookAtPageAsync(title); }
            return new MusicPlayer(s.Id)
            {
                App = s.App, Title = Short(title), Artist = Short(WinRt.Text(properties, 9)), Album = Short(WinRt.Text(properties, 10)), Playing = playing, At = Math.Max(0, at / 10_000), Long = Math.Max(0, (end - start) / 10_000), Speed = speed,
                Can = can, Moves = s.App is "Lahn" or "Spotify" || _pages.ContainsKey(title) ? ["open"] : [], Heard = now,
            };
        }
        finally { WinRt.Release(properties); WinRt.Release(controls); WinRt.Release(info); WinRt.Release(line); }
    }
    static string Short(string s) => s.Length > 200 ? s[..200] : s;

    Seat? Find(string player) => _seats.FirstOrDefault(s => s.Id == player);

    public Task<byte[]?> PictureAsync(string player) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (_disposed || Find(player) is not { } s) return null;
            var properties = WinRt.Result(WinRt.Get(s.Session, 7), 800);
            var picture = WinRt.Get(properties, 15);
            var stream = picture == 0 ? 0 : WinRt.Result(WinRt.Get(picture, 6), 1500);
            try { return WinRt.Bytes(stream, 12_000_000); } finally { WinRt.Release(stream); WinRt.Release(picture); WinRt.Release(properties); }
        }
    });

    public Task<bool> DoAsync(string player, string act, long at) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (_disposed || Find(player) is not { } s) return false;
            if (act == "seek") { nint o = 0; return ((delegate* unmanaged[Stdcall]<nint, long, nint*, int>)WinRt.Slot(s.Session, 24))(s.Session, at * 10_000, &o) >= 0 && WinRt.YesResult(o, 1500); }
            var slot = act switch { "play" => 10, "pause" => 11, "next" => 16, "previous" => 17, _ => 0 };
            return slot != 0 && WinRt.YesResult(WinRt.Get(s.Session, slot), 1500);
        }
    });

    // ---------------- the address ----------------

    public bool HasLahn { get { try { using var k = Registry.ClassesRoot.OpenSubKey(@"lahn\shell\open\command"); return k is not null; } catch { return false; } } }

    // ---------------- the volume ----------------

    static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), IidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6"), IidVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    [LibraryImport("ole32.dll")] internal static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* o);
    [LibraryImport("ole32.dll")] internal static partial void CoTaskMemFree(nint p);

    /// <summary>What this PC plays its sound on, or 0.</summary>
    internal static nint Speakers()
    {
        Guid clsid = ClsidEnumerator, iid = IidEnumerator;
        nint en = 0, dev = 0;
        if (CoCreateInstance(&clsid, 0, 0x17, &iid, &en) < 0) return 0;
        try { return ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)WinRt.Slot(en, 4))(en, 0, 1, &dev) >= 0 ? dev : 0; } finally { WinRt.Release(en); }
    }
    /// <summary>These speakers, or 0 when they aren't there any more.</summary>
    internal static nint Speakers(string id)
    {
        Guid clsid = ClsidEnumerator, iid = IidEnumerator;
        nint en = 0, dev = 0;
        if (CoCreateInstance(&clsid, 0, 0x17, &iid, &en) < 0) return 0;
        try { fixed (char* p = id) return ((delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)WinRt.Slot(en, 5))(en, p, &dev) >= 0 ? dev : 0; } finally { WinRt.Release(en); }
    }
    /// <summary>What Windows calls them.</summary>
    internal static string NameOf(nint device)
    {
        nint name = 0;
        if (device == 0 || ((delegate* unmanaged[Stdcall]<nint, nint*, int>)WinRt.Slot(device, 5))(device, &name) < 0) return "";
        try { return Marshal.PtrToStringUni(name) ?? ""; } finally { CoTaskMemFree(name); }
    }
    internal static string SpeakersNow() { var dev = Speakers(); try { return NameOf(dev); } finally { WinRt.Release(dev); } }
    internal static nint Activate(nint device, Guid iid) { nint o = 0; return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)WinRt.Slot(device, 3))(device, &iid, 0x17, 0, &o) >= 0 ? o : 0; }

    /// <summary>The volume of what is played on now; when that is another one than before, that one says when it changes.</summary>
    nint Endpoint()
    {
        var dev = Speakers();
        if (dev == 0) { DropEndpoint(); return 0; }
        try
        {
            var id = NameOf(dev);
            if (_endpoint != 0 && id == _endpointId) return _endpoint;
            DropEndpoint();
            _endpoint = Activate(dev, IidVolume);
            _endpointId = id;
            if (_endpoint != 0) ((delegate* unmanaged[Stdcall]<nint, nint, int>)WinRt.Slot(_endpoint, 3))(_endpoint, _onVolume.Pointer);
            return _endpoint;
        }
        finally { WinRt.Release(dev); }
    }
    void DropEndpoint()
    {
        if (_endpoint == 0) return;
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)WinRt.Slot(_endpoint, 4))(_endpoint, _onVolume.Pointer);
        WinRt.Release(_endpoint);
        (_endpoint, _endpointId) = (0, null);
    }

    (int, bool) Volume()
    {
        var v = Endpoint();
        if (v == 0) return (-1, false);
        float level = 0;
        var muted = 0;
        if (((delegate* unmanaged[Stdcall]<nint, float*, int>)WinRt.Slot(v, 9))(v, &level) < 0) return (-1, false);
        ((delegate* unmanaged[Stdcall]<nint, int*, int>)WinRt.Slot(v, 15))(v, &muted);
        return ((int)Math.Round(level * 100), muted != 0);
    }
    public bool Volume(int percent) { lock (_gate) { var v = Endpoint(); return v != 0 && ((delegate* unmanaged[Stdcall]<nint, float, Guid*, int>)WinRt.Slot(v, 7))(v, Math.Clamp(percent, 0, 100) / 100f, null) >= 0; } }
    public string Output => SpeakersNow();
    public bool Mute(bool on, string output = "")
    {
        static bool Set(nint v, bool on) => v != 0 && ((delegate* unmanaged[Stdcall]<nint, int, Guid*, int>)WinRt.Slot(v, 14))(v, on ? 1 : 0, null) >= 0;
        if (output.Length == 0) lock (_gate) return !_disposed && Set(Endpoint(), on);
        var dev = Speakers(output);
        var volume = dev == 0 ? 0 : Activate(dev, IidVolume);
        try { return Set(volume, on); } finally { WinRt.Release(volume); WinRt.Release(dev); }
    }

    public void Dispose()
    {
        _changed = () => { };
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var s in _seats) LetGo(s);
            _seats.Clear();
            if (_manager != 0) { for (var i = 0; i < 2; i++) Drop(_manager, 9 + 2 * i, _managerTokens[i]); WinRt.Release(_manager); _manager = 0; }
            DropEndpoint();
        }
    }
}

// Waiting can't be mixed with pointers, so it stands by itself.
public sealed partial class WindowsMusic
{
    async Task LookAtPageAsync(string title)
    {
        await Task.Delay(700).ConfigureAwait(false); // the window's title comes a moment after the song's
        if (await FrontPage.ReadAsync().ConfigureAwait(false) is not { } f || HandoffRules.IsPrivate(f.Title) || !MusicWords.IsPage(f.Title, title) || MusicLink.Page(f.Url) is not { } link) return;
        lock (_gate)
        {
            if (_pages.Count > 30) _pages.Clear();
            _pages[title] = link;
        }
        _changed();
    }

    public async Task<MusicLink?> LinkAsync(string player)
    {
        string title, app;
        lock (_gate) { if (Find(player) is not { } s) return null; (title, app) = (s.Title, s.App); }
        if (app is "Lahn" or "Spotify") return new("search", app.ToLowerInvariant());
        lock (_gate) if (_pages.TryGetValue(title, out var known)) return known;
        await LookAtPageAsync(title).ConfigureAwait(false);
        lock (_gate) return _pages.GetValueOrDefault(title);
    }
}
