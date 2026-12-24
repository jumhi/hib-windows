// H.I.B (docs/SPACE.md §34): the music of every device in one place. What plays here is told to the devices that understand it, what plays
// there is heard, any of it can be controlled from here, and a song moves from one device to another without anybody ending up with silence.
// Titles are never logged and nothing of it is kept but two switches.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HIB.Core.Link;
using HIB.Core.Phone;
using HIB.Core.Space;

namespace HIB.Core.Music;

/// <summary>What plays on this computer. Windows' own list of players; nothing elsewhere; made-up in tests. It says when something changed.</summary>
public interface IMusicSource : IDisposable
{
    void Start(Action changed);
    /// <summary>As it is now, without the picture's fingerprint and without <see cref="MusicPlayer.Moves"/>'s sound.</summary>
    MusicState Read(double now);
    /// <summary>The picture of what this player plays, as Windows has it.</summary>
    Task<byte[]?> PictureAsync(string player);
    /// <summary>play, pause, next, previous, seek. False: it didn't take it.</summary>
    Task<bool> DoAsync(string player, string act, long at);
    bool Volume(int percent);
    /// <summary>The speakers or headphones this computer plays on now, by the name the system has for them; empty: not known.</summary>
    string Output { get; }
    /// <param name="output">Which ones; empty: those of now.</param>
    bool Mute(bool on, string output = "");
    /// <summary>The address of what this player plays; null: it doesn't tell.</summary>
    Task<MusicLink?> LinkAsync(string player);
    bool HasLahn { get; }
}

public sealed class NoMusicSource : IMusicSource
{
    public void Start(Action changed) { }
    public MusicState Read(double now) => new();
    public Task<byte[]?> PictureAsync(string player) => Task.FromResult<byte[]?>(null);
    public Task<bool> DoAsync(string player, string act, long at) => Task.FromResult(false);
    public bool Volume(int percent) => false;
    public string Output => "";
    public bool Mute(bool on, string output = "") => false;
    public Task<MusicLink?> LinkAsync(string player) => Task.FromResult<MusicLink?>(null);
    public bool HasLahn => false;
    public void Dispose() { }
}

public sealed class MusicOptions
{
    public Func<IMusicSource> Source { get; set; } = () => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("HIB_PORT") is null ? new Windows.WindowsMusic() : new NoMusicSource();
    public Func<ISoundSystem> Sound { get; set; } = () => OperatingSystem.IsWindows() ? new Windows.WindowsSound() : new NoSoundSystem();
    /// <summary>Seconds of a clock that never jumps.</summary>
    public Func<double> Clock { get; set; } = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
    public Action<string> Open { get; set; } = Platform.PlatformShell.Open;
    /// <summary>How long a device may take to say that it plays, to open a song here, and to answer a button.</summary>
    public TimeSpan Watch { get; set; } = TimeSpan.FromSeconds(12);
    public TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(MusicLeaving.Patience);
    public TimeSpan Answer { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>A move, for whoever looks at it: "going", "playing" or "failed".</summary>
public sealed record MusicMoving(string Id, string From, string Player, string To, string How, string State, string? Why);

public sealed class MusicHost : IDisposable
{
    public const string Self = "self";
    sealed class Choice
    {
        public bool Sound { get; set; }
        /// <summary>What older versions wrote: the speakers were made quiet, whichever they are.</summary>
        public bool Quiet { get; set; }
        /// <summary>The speakers and headphones that were made quiet here and aren't heard again yet.</summary>
        public List<string> Hushed { get; set; } = [];
    }

    readonly LinkBus _bus;
    readonly LinkServer _phone;
    readonly SpaceEngine _space;
    readonly PhoneHub _hub;
    readonly MusicOptions _o;
    readonly IMusicSource _source;
    readonly ISoundSystem _sound;
    readonly Func<bool> _locked;
    readonly string _path;
    readonly object _gate = new(), _hushing = new(); // the second one first, never the other way round
    readonly Choice _choice;
    readonly Dictionary<string, MusicState> _there = new();
    readonly Dictionary<string, MusicState> _told = new();
    readonly Dictionary<string, double> _paused = new();
    readonly Dictionary<string, (string Key, string Art)> _artOf = new();
    /// <summary>The song of each player whose picture is looked for or was.</summary>
    readonly Dictionary<string, string> _lookedFor = new();
    readonly List<(string Art, byte[] Image)> _pictures = [];
    readonly Dictionary<string, double> _asked = new();
    readonly Dictionary<string, (string Device, string Player, string Act, long At, double Until)> _meant = new();
    readonly Dictionary<string, TaskCompletionSource<string?>> _answers = new();
    readonly Dictionary<string, TaskCompletionSource<(string State, string? Why)>> _moves = new();
    readonly Timer _later, _again;
    MusicState _here = new();
    double _volumeTold = -10;
    /// <summary>Somebody still has to hear the last volume.</summary>
    bool _owed;
    // A song that leaves here, and one that comes here; one of each at a time.
    string? _leaving, _coming;
    string? _soundTo, _soundPlayer;
    readonly SoundQuiet _quiet = new();
    SoundCall? _call;
    string? _callFrom;

    public MusicHost(LinkBus bus, LinkServer phone, SpaceEngine space, PhoneHub hub, string dataDir, MusicOptions options, Func<string?, byte[]?> key, Func<bool> locked)
    {
        (_bus, _phone, _space, _hub, _o, _locked, _path) = (bus, phone, space, hub, options, locked, Path.Combine(dataDir, "music.json"));
        (_source, _sound) = (options.Source(), options.Sound());
        try { _choice = JsonSerializer.Deserialize<Choice>(File.ReadAllText(_path)) ?? new(); } catch { _choice = new(); }
        Server = new SoundServer(_sound, key, options.Clock);
        Server.Took += OnTook;
        Server.Ended += OnEnded;
        Server.Moved += () => _ = Task.Run(Hush);
        _later = new Timer(_ => Look());
        _again = new Timer(_ => Look());
        space.Abilities.Add(Abilities.Music, () => true);
        space.Abilities.Add(Abilities.Sound, () => _sound.IsAvailable);
        space.Abilities.Met += OnMet;
        bus.Heard += OnHeard;
        bus.Linked += OnLinked;
        hub.NowPlayingChanged += OnOldPhone;
    }

    public SoundServer Server { get; }
    public event Action? Changed;
    public event Action<string>? Log;
    /// <summary>The bubble's picture came. Its fingerprint.</summary>
    public event Action<string>? Pictured;
    double Now => _o.Clock();

    public void Start()
    {
        // H.I.B stopped while this PC was made quiet: it's heard again.
        if (_choice.Quiet) Save(c => { c.Quiet = false; if (c.Hushed.Count == 0) c.Hushed.Add(""); });
        Unhush();
        _source.Start(() => _later.Change(60, Timeout.Infinite));
        _later.Change(0, Timeout.Infinite);
    }

    void Save(Action<Choice> f)
    {
        lock (_gate) { f(_choice); try { File.WriteAllText(_path, JsonSerializer.Serialize(_choice)); } catch (Exception ex) { Log?.Invoke("[music] couldn't save: " + ex.GetType().Name); } }
    }

    // ---------------- what plays, everywhere ----------------

    public bool SoundIsPossible => _sound.IsAvailable;
    /// <summary>"Play this PC's sound on my other devices". Off until it's switched on.</summary>
    public bool SoundOut { get { lock (_gate) return _choice.Sound; } set { Save(c => c.Sound = value); if (!value) EndSound(); Look(); Changed?.Invoke(); } }

    /// <summary>Every device where something plays or played; this one is <see cref="Self"/>. What was just pressed already counts.</summary>
    public IReadOnlyDictionary<string, MusicState> All
    {
        get
        {
            lock (_gate)
            {
                var now = Now;
                var all = new Dictionary<string, MusicState>(_there) { [Self] = _here };
                foreach (var (id, m) in _meant.ToList())
                {
                    if (m.Until < now) { _meant.Remove(id); continue; }
                    if (all.TryGetValue(m.Device, out var s)) all[m.Device] = Meant(s, m, now);
                }
                return all;
            }
        }
    }

    static MusicState Meant(MusicState s, (string Device, string Player, string Act, long At, double Until) m, double now) => m.Act switch
    {
        "volume" => s with { Volume = (int)m.At },
        "mute" => s with { Muted = true },
        "unmute" => s with { Muted = false },
        "play" or "pause" => s.With(m.Player, p => p with { Playing = m.Act == "play", At = p.Place(now), Heard = now }),
        "seek" => s.With(m.Player, p => p with { At = m.At, Heard = now }),
        _ => s,
    };

    public IReadOnlyList<MusicSeat> Row(IReadOnlyList<string> first) => MusicRules.Row(All, first);
    public bool Plays(string device) => All.TryGetValue(device, out var s) && s.Players.Any(p => p.Playing || p.On is not null);
    public double Time => Now;

    public MusicRules.Device About(string id) => id == Self
        ? new(Self) { Sound = _sound.IsAvailable }
        : new(id) { Online = _bus.Has(id), Phone = id == SpaceIds.Phone, Music = _space.Abilities.Has(id, Abilities.Music), Sound = _space.Abilities.Has(id, Abilities.Sound) };

    /// <summary>A small picture, if it's here; else it's asked for and <see cref="Pictured"/> says when it came.</summary>
    public byte[]? Picture(string device, string art)
    {
        if (art.Length == 0) return null;
        lock (_gate)
        {
            var i = _pictures.FindIndex(p => p.Art == art);
            if (i >= 0) { var p = _pictures[i]; _pictures.RemoveAt(i); _pictures.Add(p); return p.Image; }
            if (device == Self || _asked.TryGetValue(art, out var at) && Now - at < 20) return null;
            _asked[art] = Now;
        }
        _ = _bus.SendAsync(device, "musicArt", new JsonObject { ["art"] = art });
        return null;
    }
    void Keep(string art, byte[] image)
    {
        lock (_gate)
        {
            _pictures.RemoveAll(p => p.Art == art);
            _pictures.Add((art, image));
            if (_pictures.Count > 20) _pictures.RemoveAt(0);
            _asked.Remove(art);
        }
        Pictured?.Invoke(art);
        MusicState? phone;
        lock (_gate) phone = _there.GetValueOrDefault(SpaceIds.Phone);
        if (phone?.Players.FirstOrDefault()?.Art == art && _space.Abilities.Has(SpaceIds.Phone, Abilities.Music)) TellHub(phone);
    }

    /// <summary>The phone's own page and the volume in Settings read it from there.</summary>
    void TellHub(MusicState s)
    {
        if (s.Players.FirstOrDefault() is not { } p) { _hub.Plays(null); return; }
        _hub.Plays(new NowPlaying
        {
            IsPlaying = p.Playing, Title = p.Title, Artist = p.Artist, Volume = Math.Max(0, s.Volume), IsMuted = s.Muted, AlbumArt = Picture(SpaceIds.Phone, p.Art), DurationMs = p.Long, PositionMs = p.Place(Now),
            PositionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        });
    }

    // ---------------- this computer ----------------

    void Look()
    {
        try
        {
            var now = Now;
            bool owing;
            lock (_gate) owing = _choice.Hushed.Count > 0 && !_quiet.IsQuiet;
            if (owing) Unhush();
            var s = _source.Read(now);
            var soon = double.MaxValue;
            bool changed;
            lock (_gate)
            {
                // Paused for half an hour: it isn't told any more.
                foreach (var p in s.Players) if (p.Playing) _paused.Remove(p.Id); else _paused.TryAdd(p.Id, now);
                foreach (var gone in _paused.Keys.Where(k => s.Players.All(p => p.Id != k)).ToList()) _paused.Remove(gone);
                foreach (var gone in _artOf.Keys.Where(k => s.Players.All(p => p.Id != k)).ToList()) _artOf.Remove(gone);
                foreach (var gone in _lookedFor.Keys.Where(k => s.Players.All(p => p.Id != k)).ToList()) _lookedFor.Remove(gone);
                foreach (var at in _paused.Values) if (at + MusicState.Forget.TotalSeconds is var t && t > now) soon = Math.Min(soon, t - now);
                s = s with
                {
                    Players = s.Players.Where(p => !_paused.TryGetValue(p.Id, out var at) || now - at < MusicState.Forget.TotalSeconds).OrderByDescending(p => p.Playing).Take(MusicState.Most)
                        .Select(p => p with { Art = _artOf.TryGetValue(p.Id, out var a) && a.Key == Song(p) ? a.Art : "", Moves = _choice.Sound && _sound.IsAvailable ? [.. p.Moves, "sound"] : p.Moves, On = _soundTo is { } to && p.Playing ? to : null }).ToList(),
                };
                if (soon < double.MaxValue) _again.Change(TimeSpan.FromSeconds(soon + 1), Timeout.InfiniteTimeSpan);
                // Once for each song, and again when it comes again.
                foreach (var p in s.Players) if (_lookedFor.GetValueOrDefault(p.Id) != Song(p)) { _lookedFor[p.Id] = Song(p); if (p.Art.Length == 0) _ = PictureHereAsync(p); }
                if (_asked.Count > 60) foreach (var k in _asked.OrderBy(a => a.Value).Take(20).Select(a => a.Key).ToList()) _asked.Remove(k);
                changed = s.Differs(_here, now);
                if (!changed && !_owed) return;
                if (changed)
                {
                    foreach (var (id, m) in _meant.ToList()) if (m.Device == Self) _meant.Remove(id);
                    _here = s;
                }
            }
            Tell();
            if (changed) Changed?.Invoke();
        }
        catch (Exception ex) { Log?.Invoke("[music] couldn't look: " + ex.GetType().Name); }
    }

    static string Song(MusicPlayer p) => p.Title + "\n" + p.Artist + "\n" + p.Album;

    async Task PictureHereAsync(MusicPlayer p)
    {
        try
        {
            // The picture comes a moment after the title, sometimes many: a few more looks while that song is still there.
            byte[]? raw = null;
            foreach (var wait in new[] { 0.25, 1.5, 5, 15 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
                lock (_gate) if (_lookedFor.GetValueOrDefault(p.Id) != Song(p)) return;
                raw = await _source.PictureAsync(p.Id).ConfigureAwait(false);
                if (raw is not null) break;
            }
            if (raw is null || MusicPicture.Small(raw) is not { } small) return;
            var art = MusicPicture.Mark(raw);
            Keep(art, small);
            lock (_gate) _artOf[p.Id] = (Song(p), art);
            Look();
        }
        catch (Exception ex) { Log?.Invoke("[music] no picture: " + ex.GetType().Name); }
    }

    /// <summary>To every device that understands it, when it isn't what it heard last. Only the volume: at most twice a second.</summary>
    void Tell()
    {
        var now = Now;
        lock (_gate) _owed = false;
        var told = false;
        foreach (var (id, _) in _bus.Devices)
        {
            if (!_space.Abilities.Has(id, Abilities.Music)) continue;
            lock (_gate)
            {
                if (_told.TryGetValue(id, out var had))
                {
                    if (!_here.Differs(had, now)) continue;
                    if (!(_here with { Volume = had.Volume, Muted = had.Muted }).Differs(had, now) && now - _volumeTold < 0.5) { _owed = true; _later.Change((int)((0.5 - now + _volumeTold) * 1000) + 10, Timeout.Infinite); continue; }
                }
                _told[id] = _here;
                told = true;
            }
            if (id == SpaceIds.Phone) _ = _phone.SendStateAsync("music", () => { lock (_gate) return _here.Wire(Now); });
            else _ = _bus.SendAsync(id, "music", _here.Wire(now));
        }
        if (told) _volumeTold = now;
    }

    // ---------------- hearing ----------------

    void OnMet(string id) { lock (_gate) _told.Remove(id); if (_space.Abilities.Has(id, Abilities.Music)) { if (id == SpaceIds.Phone) lock (_gate) _there.Remove(id); Tell(); } Changed?.Invoke(); }

    void OnLinked(string id, bool on)
    {
        if (on) return;
        lock (_gate) { _there.Remove(id); _told.Remove(id); }
        if (_callFrom == id) EndCall();
        Changed?.Invoke();
    }

    /// <summary>A phone without `music` says one song in its `status`: it's shown like the others, only it can't go anywhere.</summary>
    void OnOldPhone(NowPlaying? np)
    {
        if (_space.Abilities.Has(SpaceIds.Phone, Abilities.Music)) return;
        lock (_gate)
        {
            if (np is not { HasTrack: true }) _there.Remove(SpaceIds.Phone);
            else
            {
                var art = np.AlbumArt is { Length: > 0 } a ? MusicPicture.Mark(a) : "";
                if (art.Length > 0 && _pictures.All(p => p.Art != art) && MusicPicture.Small(np.AlbumArt!) is { } small) _pictures.Add((art, small));
                _there[SpaceIds.Phone] = new()
                {
                    Volume = np.Volume, Muted = np.IsMuted,
                    Players = [new("status") { Title = np.Title, Artist = np.Artist, Playing = np.IsPlaying, At = np.CurrentPositionMs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), Long = np.DurationMs, Art = art, Can = ["play", "next", "previous", "seek"], Heard = Now }],
                };
            }
        }
        Changed?.Invoke();
    }

    void OnHeard(string from, string type, JsonElement d)
    {
        switch (type)
        {
            case "music":
                var s = MusicState.Read(d, Now);
                s = s with { Players = s.Players.Select(p => SpaceIds.Same(p.On, _space.ThisDeviceName) ? p with { On = Self } : p).ToList() };
                lock (_gate) { _there[from] = s; foreach (var (id, m) in _meant.ToList()) if (m.Device == from && Now - (m.Until - _o.Answer.TotalSeconds) > 0.15) _meant.Remove(id); }
                if (from == SpaceIds.Phone) TellHub(s);
                Changed?.Invoke();
                break;
            case "musicArt": OnArt(from, d); break;
            case "musicDo": _ = Task.Run(() => OnDoAsync(from, d.Clone())); break;
            case "musicDid": if (d.Str("id") is { } did && Answers(did) is { } done) done.TrySetResult(d.Bool("ok") == true ? null : d.Str("why") ?? "failed"); break;
            case "musicMove": var move = d.Clone(); _ = Task.Run(() => OnMoveAsync(from, move)); break;
            case "musicOpen": var open = d.Clone(); _ = Task.Run(() => OnOpenAsync(from, open)); break;
            case "musicIs":
                if (d.Str("id") is not { } mid || d.Str("state") is not ("playing" or "failed") and not null || d.Str("state") is not { } state) return;
                TaskCompletionSource<(string, string?)>? moving;
                lock (_gate) moving = _moves.GetValueOrDefault(mid);
                moving?.TrySetResult((state, d.Str("why")));
                break;
        }
    }
    TaskCompletionSource<string?>? Answers(string id) { lock (_gate) return _answers.GetValueOrDefault(id); }

    void OnArt(string from, JsonElement d)
    {
        if (d.Str("art") is not { Length: 16 } art) return;
        if (d.Str("image") is { Length: > 0 and < 120_000 } image && LenientJson.Base64(image) is { } bytes)
        {
            // Only what was asked for, and only a picture.
            lock (_gate) if (!_asked.ContainsKey(art)) return;
            if (MusicPicture.Small(bytes) is { } small) Keep(art, small);
            return;
        }
        if (d.Bool("gone") == true) return;
        byte[]? have;
        lock (_gate) have = _here.Players.Any(p => p.Art == art) ? _pictures.FirstOrDefault(p => p.Art == art).Image : null;
        _ = _bus.SendAsync(from, "musicArt", have is null ? new JsonObject { ["art"] = art, ["gone"] = true } : new JsonObject { ["art"] = art, ["image"] = Convert.ToBase64String(have) });
    }

    // ---------------- controlling ----------------

    /// <summary>play, pause, next, previous, seek, volume, mute or unmute on any device. Shown at once; null: done, else why not.</summary>
    public async Task<string?> DoAsync(string device, string player, string act, long at = 0)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            foreach (var (k, m) in _meant.ToList()) if (m.Device == device && (m.Act == act || act is "play" or "pause" && m.Act is "play" or "pause")) _meant.Remove(k);
            _meant[id] = (device, player, act, at, Now + _o.Answer.TotalSeconds + 0.2);
        }
        Changed?.Invoke();
        string? why;
        if (device == Self) { why = await HereAsync(player, act, at).ConfigureAwait(false); _later.Change(120, Timeout.Infinite); }
        else if (device == SpaceIds.Phone && !_space.Abilities.Has(device, Abilities.Music)) why = await OldAsync(act, at).ConfigureAwait(false) ? null : "unreachable";
        else
        {
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) _answers[id] = done;
            var o = new JsonObject { ["id"] = id, ["do"] = act };
            if (act is "volume") o["volume"] = at; else if (act is not ("mute" or "unmute")) o["player"] = player;
            if (act is "seek") o["at"] = at;
            why = !await _bus.SendAsync(device, "musicDo", o).ConfigureAwait(false) ? "unreachable" : await Task.WhenAny(done.Task, Task.Delay(_o.Answer)).ConfigureAwait(false) == done.Task ? await done.Task.ConfigureAwait(false) : "timeout";
            lock (_gate) _answers.Remove(id);
        }
        if (why is not null) { lock (_gate) _meant.Remove(id); Changed?.Invoke(); }
        return why;
    }

    Task<bool> OldAsync(string act, long at) => act switch
    {
        "seek" => _hub.SeekAsync(at),
        "volume" => _hub.SetVolumeAsync((int)at),
        "mute" or "unmute" => _phone.SendAsync("volumeControl", new { action = "toggleMute" }),
        "play" or "pause" => _hub.MediaControlAsync("playPause"),
        _ => _hub.MediaControlAsync(act),
    };

    async Task<string?> HereAsync(string player, string act, long at)
    {
        if (act == "volume") return _source.Volume((int)Math.Clamp(at, 0, 100)) ? null : "cant";
        if (act is "mute" or "unmute") return _source.Mute(act == "mute") ? null : "cant";
        MusicPlayer? p;
        lock (_gate) p = _here.Players.FirstOrDefault(x => x.Id == player);
        if (p is null) return "gone";
        if (!p.Can.Contains(act == "pause" ? "play" : act)) return "cant";
        return await _source.DoAsync(player, act, at).ConfigureAwait(false) ? null : "failed";
    }

    async Task OnDoAsync(string from, JsonElement d)
    {
        if (d.Str("id") is not { } id || d.Str("do") is not { } act || act is not ("play" or "pause" or "next" or "previous" or "seek" or "volume" or "mute" or "unmute")) return;
        var why = await HereAsync(d.Str("player") ?? "", act, act == "volume" ? d.Int("volume") ?? 0 : d.Long("at") ?? 0).ConfigureAwait(false);
        _later.Change(120, Timeout.Infinite);
        await _bus.SendAsync(from, "musicDid", Did(id, why)).ConfigureAwait(false);
    }
    static JsonObject Did(string id, string? why) => why is null ? new() { ["id"] = id, ["ok"] = true } : new() { ["id"] = id, ["ok"] = false, ["why"] = why };

    // ---------------- moving ----------------

    /// <summary>What moves right now, or how the last move ended (for a few seconds).</summary>
    public MusicMoving? Moving { get; private set; }
    void Say(MusicMoving m) { Moving = m; Changed?.Invoke(); }
    public void Forget(MusicMoving m) { if (Moving == m) { Moving = null; Changed?.Invoke(); } }

    /// <summary>Takes a song from one device to another; null: it plays there, else why not. "back" takes the sound home again.</summary>
    public async Task<string?> MoveAsync(string from, MusicPlayer player, string to, string how)
    {
        if (Moving is { State: "going" }) return "busy";
        var id = Guid.NewGuid().ToString("N");
        var m = new MusicMoving(id, from, player.Id, to, how, "going", null);
        Say(m);
        string? why;
        if (from == Self) why = to == Self ? EndSound() : await LeaveAsync(id, player.Id, to, how).ConfigureAwait(false);
        else
        {
            var heard = Expect(id);
            var o = new JsonObject { ["id"] = id, ["player"] = player.Id, ["to"] = Wire(how == "back" ? from : to) };
            if (how is "open" or "sound") o["how"] = how;
            why = !await _bus.SendAsync(from, "musicMove", o).ConfigureAwait(false) ? "unreachable" : await HearAsync(heard, _o.Patience + TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            lock (_gate) _moves.Remove(id);
        }
        Log?.Invoke($"[music] {how}: {why ?? "plays"}");
        Say(m with { State = why is null ? "playing" : "failed", Why = why });
        return why;
    }
    /// <summary>What the others call a device; this one is known by its name.</summary>
    string Wire(string device) => device == Self ? _space.ThisDeviceName : device;
    bool IsMe(string? id) => id is not null && SpaceIds.Same(id, _space.ThisDeviceName);

    TaskCompletionSource<(string State, string? Why)> Expect(string id)
    {
        var t = new TaskCompletionSource<(string, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _moves[id] = t;
        return t;
    }
    static async Task<string?> HearAsync(TaskCompletionSource<(string State, string? Why)> t, TimeSpan patience)
        => await Task.WhenAny(t.Task, Task.Delay(patience)).ConfigureAwait(false) != t.Task ? "timeout" : (await t.Task.ConfigureAwait(false)) is { State: "failed" } f ? f.Why ?? "failed" : null;

    /// <summary>Somebody asks that a song from here goes to another device.</summary>
    async Task OnMoveAsync(string from, JsonElement d)
    {
        if (d.Str("id") is not { } id || d.Str("player") is not { } player || d.Str("to") is not { } to) return;
        string? why;
        if (IsMe(to)) why = EndSound();
        else
        {
            MusicPlayer? p;
            lock (_gate) p = _here.Players.FirstOrDefault(x => x.Id == player);
            var how = d.Str("how") ?? (p is not null && MusicRules.Drop(p, About(Self), About(to)) is { Kind: "sound" } ? "sound" : "open");
            why = await LeaveAsync(id, player, to, how).ConfigureAwait(false);
        }
        await _bus.SendAsync(from, "musicIs", Is(id, why)).ConfigureAwait(false);
    }
    static JsonObject Is(string id, string? why) => why is null ? new() { ["id"] = id, ["state"] = "playing" } : new() { ["id"] = id, ["state"] = "failed", ["why"] = why };

    /// <summary>This computer lets go: it goes on playing until the other one really plays.</summary>
    async Task<string?> LeaveAsync(string id, string player, string to, string how)
    {
        MusicPlayer? p;
        lock (_gate)
        {
            p = _here.Players.FirstOrDefault(x => x.Id == player);
            if (p is null) return "gone";
            if (_leaving is not null) return "busy";
            _leaving = id;
        }
        try
        {
            if (!_bus.Has(to)) return "unreachable";
            if (!_space.Abilities.Has(to, Abilities.Music)) return "cant";
            var o = new JsonObject { ["id"] = id, ["how"] = how, ["from"] = _space.ThisDeviceName, ["title"] = p.Title, ["artist"] = p.Artist, ["at"] = p.Place(Now), ["long"] = p.Long };
            if (how == "open")
            {
                if (await _source.LinkAsync(player).ConfigureAwait(false) is not { } link || link.Kind == "search" && to != SpaceIds.Phone) return "cant";
                o["link"] = link.Wire();
            }
            else
            {
                if (!SoundOut) return "off";
                // What another device gives us would go round in a circle.
                if (_callFrom is not null || to == SpaceIds.Phone && PhoneIsHeard?.Invoke() == true) return "busy";
                lock (_gate) _soundPlayer = player;
                Server.Expect(id, to);
            }
            var heard = Expect(id);
            if (!await _bus.SendAsync(to, "musicOpen", o).ConfigureAwait(false)) return "unreachable";
            var leaving = new MusicLeaving(id, to, Now);
            (string Step, string? Why) step = ("wait", null);
            while (step.Step == "wait")
            {
                if (await Task.WhenAny(heard.Task, Task.Delay(200)).ConfigureAwait(false) == heard.Task) step = leaving.Heard((await heard.Task.ConfigureAwait(false)).State, (await heard.Task.ConfigureAwait(false)).Why);
                else step = leaving.Passed(Now + (MusicLeaving.Patience - _o.Patience.TotalSeconds), _bus.Has(to));
            }
            if (step.Step == "stay") { Server.Forget(id); return step.Why; }
            if (how == "open") await _source.DoAsync(player, "pause", 0).ConfigureAwait(false);
            else
            {
                bool mute;
                lock (_gate)
                {
                    // It said that it plays, and hung up before we came to read that: nothing gets quiet here for nobody.
                    if (!Server.Hears(to)) { _soundPlayer = null; return "gone"; }
                    _soundTo = to;
                    mute = _quiet.Begin(Now);
                }
                if (mute) Hush();
            }
            Look();
            return null;
        }
        finally { lock (_gate) { _leaving = null; _moves.Remove(id); } }
    }

    /// <summary>Somebody gives this computer a song.</summary>
    async Task OnOpenAsync(string from, JsonElement d)
    {
        if (d.Str("id") is not { } id) return;
        lock (_gate) { if (_coming is not null) { _ = _bus.SendAsync(from, "musicIs", Is(id, "busy")); return; } _coming = id; }
        try
        {
            if (_locked()) { await _bus.SendAsync(from, "musicIs", Is(id, "locked")).ConfigureAwait(false); return; }
            var came = Now;
            await _bus.SendAsync(from, "musicIs", new JsonObject { ["id"] = id, ["state"] = "opening" }).ConfigureAwait(false);
            var why = d.Str("how") == "sound" ? await HearFromAsync(id, from).ConfigureAwait(false)
                : await OpenHereAsync(MusicLink.Read(d.Obj("link")), d.Str("title") ?? "", d.Long("at") ?? 0, d.Long("long") ?? 0, came).ConfigureAwait(false);
            await _bus.SendAsync(from, "musicIs", Is(id, why)).ConfigureAwait(false);
            Log?.Invoke($"[music] from {from}: {why ?? "plays"}");
            Look();
        }
        catch (Exception ex) { Log?.Invoke("[music] couldn't open: " + ex.GetType().Name); await _bus.SendAsync(from, "musicIs", Is(id, "failed")).ConfigureAwait(false); }
        finally { lock (_gate) _coming = null; }
    }

    async Task<string?> OpenHereAsync(MusicLink? link, string title, long at, long length, double came)
    {
        if (link is null) return "cant";
        if (link.Address(at, _source.HasLahn) is not { } address) return "noApp";
        var before = _source.Read(Now).Players.Where(p => p.Playing).Select(p => (p.Id, p.Title)).ToHashSet();
        _o.Open(address);
        MusicPlayer? other = null;
        while (Now - came < _o.Watch.TotalSeconds)
        {
            await Task.Delay(Math.Min(250, (int)_o.Watch.TotalMilliseconds / 8)).ConfigureAwait(false);
            var now = Now;
            var new_ = _source.Read(now).Players.Where(p => p.Playing && !before.Contains((p.Id, p.Title))).ToList();
            // A page starts from its beginning and has no length to compare: whatever new plays in a browser is it.
            var it = new_.FirstOrDefault(p => MusicRules.Same(p, title, length)) ?? (link.Kind == "web" ? new_.FirstOrDefault() : null);
            if (it is null) { other = new_.FirstOrDefault() ?? other; continue; }
            var should = at + (long)((now - came) * 1000);
            if (link.Kind != "web" && it.Can.Contains("seek") && Math.Abs(it.Place(now) - should) > 3000) await _source.DoAsync(it.Id, "seek", length > 0 ? Math.Min(should, length) : should).ConfigureAwait(false);
            return null;
        }
        if (other is not null) await _source.DoAsync(other.Id, "pause", 0).ConfigureAwait(false);
        return "notFound";
    }

    // ---------------- sound of one device on another ----------------

    /// <summary>The phone's own sound comes over its cable or Wi-Fi link, as "Play phone sound on this PC" does: null when it's heard, else why not.</summary>
    public Func<Task<string?>>? PhoneSound { get; set; }
    public Action? EndPhoneSound { get; set; }
    /// <summary>The phone's sound is on here, however it was switched on.</summary>
    public Func<bool>? PhoneIsHeard { get; set; }
    public void PhoneSoundEnded() { if (_callFrom != SpaceIds.Phone) return; _callFrom = null; Changed?.Invoke(); }
    /// <summary>The device whose sound is heard here.</summary>
    public string? HearsFrom => _callFrom;

    async Task<string?> HearFromAsync(string id, string from)
    {
        if (Server.Any || _call is not null || _callFrom is not null) return "busy";
        if (from == SpaceIds.Phone)
        {
            if (PhoneSound is not { } start) return "cant";
            var no = await start().ConfigureAwait(false);
            if (no is null) _callFrom = from;
            return no;
        }
        if (_space.Network.Get(from) is not { } link || _space.Network.Key() is not { } key) return "unreachable";
        var hosts = new[] { link.RemoteIp }.Concat(link.Hello?.Ips ?? []).Where(h => h.Length > 0).Distinct().ToList();
        var call = new SoundCall(_sound, id, _space.ThisDeviceName, key, hosts, link.Hello?.Port ?? LinkServerOptions.PortFromEnvironment(), _o.Clock);
        (_call, _callFrom) = (call, from);
        call.Over += () => { if (_call == call) { (_call, _callFrom) = (null, null); Changed?.Invoke(); } };
        call.Start();
        var why = await call.Result.ConfigureAwait(false);
        if (why is not null && _call == call) (_call, _callFrom) = (null, null);
        return why;
    }

    void EndCall()
    {
        var (call, from) = (_call, _callFrom);
        (_call, _callFrom) = (null, null);
        call?.Dispose();
        if (from == SpaceIds.Phone) EndPhoneSound?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>"Back here": whoever hears this computer stops hearing it, and it is heard here again. Always works.</summary>
    string? EndSound() { Server.Stop(); HearHere(); return null; }
    void HearHere()
    {
        bool unmute;
        lock (_gate) { unmute = _quiet.End(); _soundTo = null; _soundPlayer = null; }
        if (unmute) Unhush();
        Look();
        Changed?.Invoke();
    }
    /// <summary>This PC can't be quiet while it is heard elsewhere.</summary>
    public bool PlaysOnBoth { get { lock (_gate) return _quiet.PlaysOnBoth; } }

    void OnTook(float peak)
    {
        lock (_gate) if (!_quiet.Took(peak, Now)) return;
        Unhush();
        Changed?.Invoke();
    }

    /// <summary>Quiet, whatever this PC plays on now: headphones that were connected meanwhile too.</summary>
    void Hush()
    {
        lock (_hushing)
        {
            var on = _source.Output;
            lock (_gate)
            {
                if (!_quiet.IsQuiet) return;
                if (!_choice.Hushed.Contains(on)) Save(c => { c.Hushed.Add(on); if (c.Hushed.Count > 8) c.Hushed.RemoveAt(0); });
            }
            _source.Mute(true, on);
            lock (_gate) _quiet.Moved(Now);
        }
    }

    /// <summary>Everything that was made quiet is heard again. What isn't connected now, once it is.</summary>
    void Unhush()
    {
        lock (_hushing)
        {
            List<string> all;
            lock (_gate) { if (_quiet.IsQuiet) return; all = [.. _choice.Hushed]; }
            var heard = all.Where(o => _source.Mute(false, o)).ToList();
            if (heard.Count > 0) Save(c => c.Hushed.RemoveAll(heard.Contains));
        }
    }

    void OnEnded(string who, bool lost)
    {
        if (Server.Any) return;
        string? player;
        lock (_gate) player = _soundPlayer;
        // The line broke: nothing suddenly plays aloud here.
        if (lost && player is not null) _ = Task.Run(async () => { await _source.DoAsync(player, "pause", 0).ConfigureAwait(false); await Task.Delay(400).ConfigureAwait(false); HearHere(); });
        else HearHere();
    }

    public void Dispose()
    {
        _bus.Heard -= OnHeard;
        _bus.Linked -= OnLinked;
        _hub.NowPlayingChanged -= OnOldPhone;
        _later.Dispose();
        _again.Dispose();
        Server.Stop();
        lock (_gate) _quiet.End();
        Unhush();
        _call?.Dispose();
        _source.Dispose();
    }
}
