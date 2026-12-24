using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Music;
using HIB.Core.Music.Windows;
using HIB.Core.Space;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>Players that are only made up: they do what they're told and say so.</summary>
sealed class FakeMusic : IMusicSource
{
    readonly object _gate = new();
    Action _changed = () => { };
    MusicState _s = new() { Volume = 40 };
    public List<string> Did { get; } = [];
    public Dictionary<string, MusicLink> Links { get; } = [];
    public byte[]? Cover { get; set; }
    public bool HasLahn { get; set; }
    public bool Muted { get { lock (_gate) return _s.Muted; } }
    public void Start(Action changed) => _changed = changed;
    public void Set(Func<MusicState, MusicState> f) { lock (_gate) _s = f(_s); _changed(); }
    public void Play(string id, string title, long length = 200_000, string app = "Chrome", string artist = "Somebody", long at = 0, bool playing = true, string[]? moves = null)
        => Set(s => s with { Players = [new(id) { App = app, Title = title, Artist = artist, Playing = playing, At = at, Long = length, Can = ["play", "next", "previous", "seek"], Moves = moves ?? ["open"], Heard = new MusicOptions().Clock() }, .. s.Players.Where(p => p.Id != id)] });
    public MusicState Read(double now) { lock (_gate) return _s; }
    public Task<byte[]?> PictureAsync(string player) => Task.FromResult(Cover);
    public Task<bool> DoAsync(string player, string act, long at)
    {
        lock (_gate) { Did.Add(act == "seek" ? "seek " + at / 1000 : act); _s = _s.With(player, p => act switch { "play" => p with { Playing = true }, "pause" => p with { Playing = false }, "seek" => p with { At = at, Heard = new MusicOptions().Clock() }, _ => p }); }
        _changed();
        return Task.FromResult(true);
    }
    public bool Volume(int percent) { Set(s => s with { Volume = percent }); return true; }
    /// <summary>What it plays on, what is connected, and which of them are muted.</summary>
    public string Output { get; set; } = "speakers";
    public HashSet<string> Gone { get; } = [];
    public HashSet<string> Hushed { get; } = [];
    public bool Mute(bool on, string output = "")
    {
        if (output.Length == 0) output = Output;
        if (Gone.Contains(output)) return false;
        lock (_gate) { Did.Add(on ? "mute" : "unmute"); if (on) Hushed.Add(output); else Hushed.Remove(output); }
        if (output == Output) Set(s => s with { Muted = on });
        return true;
    }
    public Task<MusicLink?> LinkAsync(string player) => Task.FromResult(Links.GetValueOrDefault(player));
    public void Dispose() { }
}

/// <summary>Sound that is only made up: a tone at the usual pace, and somebody who listens to it.</summary>
sealed class FakeSound : ISoundSystem
{
    public Func<float> Loud { get; set; } = () => 0.4f;
    public List<float> Heard { get; } = [];
    public int Listening, Playing;
    public bool IsAvailable => true;
    sealed class End(Action a) : IDisposable { public void Dispose() => a(); }
    IDisposable Every(Action a, ref int count)
    {
        var stop = new CancellationTokenSource();
        Interlocked.Increment(ref count);
        new Thread(() => { var w = System.Diagnostics.Stopwatch.StartNew(); for (var i = 1; !stop.IsCancellationRequested; i++) { a(); var wait = i * 20 - w.ElapsedMilliseconds; if (wait > 0) Thread.Sleep((int)wait); } }) { IsBackground = true }.Start();
        return new End(stop.Cancel);
    }
    public Action? Moved;
    public IDisposable? Listen(Action<float[]> took, Action ended, Action? moved = null)
    {
        Moved = moved;
        double t = 0;
        var e = Every(() => { var s = new float[1920]; var v = Loud(); for (var i = 0; i < 960; i++, t += 1 / 48_000.0) s[2 * i] = s[2 * i + 1] = v * (float)Math.Sin(t * 440 * 2 * Math.PI); took(s); }, ref Listening);
        return new End(() => { e.Dispose(); Interlocked.Decrement(ref Listening); });
    }
    public IDisposable? Play(SoundFill fill, Action ended)
    {
        var e = Every(() => { var s = new float[1920]; fill(s); lock (Heard) { Heard.Add(SoundMath.Peak(s)); } }, ref Playing);
        return new End(() => { e.Dispose(); Interlocked.Decrement(ref Playing); });
    }
    public ISoundEncoder? Encoder() => null; // no AAC here: plain samples, as on a Windows without it
    public ISoundDecoder? Decoder(byte[] config) => null;
}

/// <summary>What plays on every device and how it moves (docs/SPACE.md §34).</summary>
public sealed class MusicTests
{
    static async Task UntilAsync(Func<bool> yes, int seconds) { for (var i = 0; i < seconds * 50 && !yes(); i++) await Task.Delay(20); Assert.True(yes()); }
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;
    static MusicPlayer P(string id = "p1", string app = "Chrome", bool playing = true, params string[] moves) => new(id) { App = app, Title = "A Song", Artist = "Somebody", Playing = playing, Long = 200_000, Moves = moves, Can = ["play"] };

    // ---------------- rules ----------------

    [Fact]
    public void A_place_counts_on_by_itself_and_never_past_the_end()
    {
        var p = P() with { At = 10_000, Heard = 5 };
        Assert.Equal((10_000, 13_000, 200_000), (p.Place(5), p.Place(8), p.Place(5000)));
        Assert.Equal(16_000, (p with { Speed = 200 }).Place(8));
        Assert.Equal(10_000, (p with { Playing = false }).Place(8));
        Assert.Equal(("0:09", "3:20", "1:01:05"), (MusicRules.Clock(9_400), MusicRules.Clock(200_000), MusicRules.Clock(3_665_000)));
    }

    [Fact]
    public void Only_a_change_is_told_never_the_time_going_by()
    {
        var a = new MusicState { Volume = 40, Players = [P() with { At = 10_000, Heard = 5 }] };
        Assert.False(a.Differs(new() { Volume = 40, Players = [P() with { At = 40_500, Heard = 35 }] }, 35));
        Assert.True(a.Differs(new() { Volume = 40, Players = [P() with { At = 90_000, Heard = 35 }] }, 35));
        Assert.True(a.Differs(a with { Volume = 41 }, 5));
        Assert.True(a.Differs(a.With("p1", p => p with { Playing = false }), 5));
        var back = MusicState.Read(J(a.Wire(8).ToJsonString()), 100);
        Assert.Equal((40, 13_000), (back.Volume, back.Players[0].Place(100)));
        Assert.True(back.Players[0].Same(a.Players[0]));
    }

    [Fact]
    public void Nonsense_is_cut_or_left_out()
    {
        var s = MusicState.Read(J("""{"volume":900,"players":[{"id":""},{"title":"x"},{"id":"a","title":"T","at":-4,"long":1e99,"speed":9000,"art":"nothex","on":""},{"id":"b"},{"id":"c"},{"id":"d"},{"id":"e"},{"id":"f"},{"id":"g"}]}"""), 0);
        Assert.Equal((100, 6), (s.Volume, s.Players.Count));
        Assert.Equal(("a", 0, 400, "", null), (s.Players[0].Id, s.Players[0].At, s.Players[0].Speed, s.Players[0].Art, s.Players[0].On));
        Assert.Equal(200, MusicPlayer.Read(J($$"""{"id":"a","title":"{{new string('x', 900)}}"}"""), 0)!.Title.Length);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk&list=x", "youtube", "abcdefghijk")]
    [InlineData("https://music.youtube.com/watch?list=y&v=abc_efg-ijk", "youtube", "abc_efg-ijk")]
    [InlineData("https://youtu.be/abcdefghijk?t=9", "youtube", "abcdefghijk")]
    [InlineData("https://www.youtube.com/shorts/abcdefghijk", "youtube", "abcdefghijk")]
    [InlineData("https://www.youtube.com/watch?v=short", "web", "https://www.youtube.com/watch?v=short")]
    [InlineData("https://example.com/radio", "web", "https://example.com/radio")]
    [InlineData("file:///C:/song.mp3", null, null)]
    [InlineData("https://me:secret@example.com/", null, null)]
    public void An_address_becomes_a_link(string address, string? kind, string? value)
    {
        var l = MusicLink.Page(new Uri(address));
        Assert.Equal((kind, value), (l?.Kind, l?.Value));
        if (l is not null) Assert.Equal(l, MusicLink.Read(J(l.Wire().ToJsonString())));
    }

    [Fact]
    public void Nothing_but_a_song_or_a_page_is_opened()
    {
        foreach (var bad in new[] { """{"kind":"youtube","id":"../../../x"}""", """{"kind":"web","url":"file:///etc/x"}""", """{"kind":"web","url":"javascript:alert(1)"}""", """{"kind":"search","app":"calc"}""", """{"kind":"run","url":"https://a.b"}""" }) Assert.Null(MusicLink.Read(J(bad)));
        Assert.Equal("https://www.youtube.com/watch?v=abcdefghijk&t=74s", new MusicLink("youtube", "abcdefghijk").Address(74_200, false));
        Assert.Equal("lahn://play?v=abcdefghijk", new MusicLink("youtube", "abcdefghijk").Address(74_200, true));
        Assert.Null(new MusicLink("search", "lahn").Address(0, true));
    }

    [Fact]
    public void What_happens_is_known_before_it_is_let_go()
    {
        MusicRules.Device pc = new("self") { Sound = true }, phone = new("phone") { Phone = true, Sound = true }, mac = new("mac") { Sound = true };
        Assert.Equal("Plays there", MusicRules.Drop(P(moves: ["open", "sound"]), pc, mac).Words);
        Assert.Equal("Sound only", MusicRules.Drop(P(moves: "sound"), pc, mac).Words);
        Assert.Equal("Sound only", MusicRules.Drop(P(moves: ["open", "sound"]), pc, mac, mayOpen: false).Words);
        Assert.Equal("Sound only", MusicRules.Drop(P(app: "Lahn", moves: ["open", "sound"]), pc, mac).Words); // it doesn't say which song it is
        Assert.Equal("Plays there", MusicRules.Drop(P(app: "Lahn", moves: ["open", "sound"]), pc, phone).Words);
        Assert.Equal("Plays there", MusicRules.Drop(P(app: "Lahn", moves: "open"), phone, mac).Words);
        Assert.Equal("Not connected", MusicRules.Drop(P(moves: "open"), pc, mac with { Online = false }).Words);
        Assert.Equal("Not there yet", MusicRules.Drop(P(moves: "open"), pc, mac with { Music = false }).Words);
        Assert.Equal("Can't move", MusicRules.Drop(P(), pc, mac).Words);
        Assert.Equal("It plays here", MusicRules.Drop(P(), pc, pc).Words);
        Assert.Equal("Back here", MusicRules.Drop(P() with { On = "mac" }, pc, pc).Words);
        Assert.False(MusicRules.Drop(P() with { On = "mac" }, pc, mac).Takes);
    }

    [Fact]
    public void The_same_song_is_known_by_its_length_and_else_by_its_title()
    {
        Assert.True(MusicRules.Same(P() with { Long = 202_000 }, "Other", 200_000));
        Assert.False(MusicRules.Same(P() with { Long = 230_000 }, "A Song", 200_000));
        Assert.True(MusicRules.Same(P() with { Long = 0, Title = "a song (Official Video)" }, "A Song [Live]", 0));
        Assert.False(MusicRules.Same(P(playing: false), "A Song", 200_000));
    }

    [Fact]
    public void What_plays_comes_first_and_the_bubble_stays_two_minutes()
    {
        var row = MusicRules.Row(new Dictionary<string, MusicState> { ["phone"] = new() { Players = [P("a", playing: false), P("b")] }, ["self"] = new() { Players = [P("c")] }, ["mac"] = new() { Players = [P("d", playing: false)] } }, ["self", "phone", "mac"]);
        Assert.Equal(["self|c", "phone|b", "phone|a", "mac|d"], row.Select(s => s.Id));
        Assert.True(MusicRules.Shows(false, 10, 100));
        Assert.False(MusicRules.Shows(false, 10, 131));
        Assert.False(MusicRules.Shows(false, null, 1));
    }

    [Fact]
    public void Letting_go_waits_until_the_other_one_plays()
    {
        var l = new MusicLeaving("m", "phone", 0);
        Assert.Equal("wait", l.Heard("opening", null).Step);
        Assert.Equal("wait", l.Passed(14.9, true).Step);
        Assert.Equal(("stay", "timeout"), l.Passed(15, true));
        Assert.Equal("wait", l.Heard("playing", null).Step); // too late: it goes on here
        Assert.Equal(("stay", "unreachable"), new MusicLeaving("m", "phone", 0).Passed(1, false));
        Assert.Equal(("pause", null), new MusicLeaving("m", "phone", 0).Heard("playing", null));
        Assert.Equal(("stay", "notFound"), new MusicLeaving("m", "phone", 0).Heard("failed", "notFound"));
    }

    [Theory]
    [InlineData("Chrome", "Chrome")]
    [InlineData("MSEdge", "Edge")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player")]
    [InlineData("308046B0AF4A39CB", "Firefox")]
    [InlineData(@"C:\Tools\AIMP.exe", "AIMP")]
    [InlineData("Some.Radio_abc!App", "Radio")]
    [InlineData("", "Music")]
    public void Apps_have_the_name_a_person_knows(string id, string name) => Assert.Equal(name, MusicWords.App(id));

    [Fact]
    public void The_names_Windows_gives_its_events_are_made_right()
    {
        // The well-known id of "a list of texts".
        Assert.Equal(new Guid("98b9acc1-4b56-532e-ac73-03d5291cca90"), WinRtIds.Of("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};string)"));
    }

    // ---------------- sound ----------------

    [Fact]
    public void The_little_store_waits_evens_out_and_grows_after_a_gap()
    {
        var s = new SoundStore();
        var tone = Enumerable.Repeat(0.5f, 960).ToArray(); // 10 ms
        var to = new float[960];
        for (var i = 0; i < 13; i++) s.Add(tone);
        s.Take(to);
        Assert.False(s.Running);
        s.Add(tone);
        s.Take(to);
        Assert.True(s.Running);
        Assert.True(to[0] < 0.01 && to[958] > to[100]); // it fades in
        for (var i = 0; i < 40; i++) s.Take(to);
        Assert.False(s.Running);
        Assert.Equal(0.180, s.Target, 3);
        for (var i = 0; i < 200; i++) s.Add(tone);
        Assert.InRange(s.Waiting, 0.1, 0.54); // never far behind
        s.Hush(true);
        for (var i = 0; i < 80; i++) s.Take(to);
        Assert.Equal(0.180, s.Target, 3); // being quiet is no gap
        Assert.True(s.Comes(5));
        Assert.False(s.Comes(5));
        Assert.True(s.Comes(8));
        Assert.Equal(2, s.Lost);
    }

    [Fact]
    public void Packets_queue_silence_and_a_PC_that_cant_be_quiet()
    {
        var p = SoundPacket.Read(new SoundPacket(1, 7, 99, [1, 2]).Wire())!.Value;
        Assert.Equal((1, 7u, 99ul, 2), (p.Kind, p.Seq, p.Pts, p.Body.Length));
        Assert.Null(SoundPacket.Read([1, 0, 0]));
        Assert.Null(SoundPacket.Read(new SoundPacket(1, 7, 99, []).Wire()));
        var q = new SoundQueue();
        for (var i = 0; i < 50; i++) q.Add([(byte)i], 10);
        Assert.Equal((30, 20), (q.Count, q.Thrown));
        Assert.Equal(20, q.Next()![0]);
        var h = new SoundHush(0);
        Assert.Equal(["waiting", "silent"], new[] { h.Take(0, 3.9), h.Take(0, 4) });
        Assert.Equal("sound", new SoundHush(0).Take(0.1f, 5));
        // The driver gives out silence once it's muted: it is heard again here.
        var bad = new SoundQuiet();
        bad.Took(0.4f, 0);
        Assert.True(bad.Begin(1));
        Assert.False(bad.Took(0, 1.3));
        Assert.True(bad.Took(0, 1.7));
        Assert.True(bad.PlaysOnBoth);
        Assert.False(bad.End());
        var good = new SoundQuiet();
        good.Took(0.4f, 0);
        good.Begin(1);
        Assert.False(good.Took(0.4f, 1.3));
        Assert.False(good.Took(0, 9)); // a pause later on is only a pause
        Assert.True(good.End());
    }

    [Fact]
    public void A_picture_is_square_and_small()
    {
        using var b = new SKBitmap(1200, 700);
        b.Erase(SKColors.OrangeRed);
        using var png = b.Encode(SKEncodedImageFormat.Png, 100);
        var small = MusicPicture.Small(png.ToArray())!;
        Assert.InRange(small.Length, 100, MusicPicture.MostBytes);
        using var back = SKBitmap.Decode(small);
        Assert.Equal((320, 320), (back.Width, back.Height));
        Assert.Null(MusicPicture.Small([1, 2, 3]));
        Assert.Matches("^[0-9a-f]{16}$", MusicPicture.Mark(png.ToArray()));
    }

    // ---------------- two computers ----------------

    sealed record Side(TestHost Host, FakeMusic Music, FakeSound Sound, List<string> Opened);

    static Side Make(string name)
    {
        var (music, sound, opened) = (new FakeMusic(), new FakeSound(), new List<string>());
        var o = new MusicOptions { Source = () => music, Sound = () => sound, Watch = TimeSpan.FromSeconds(3), Patience = TimeSpan.FromSeconds(6), Answer = TimeSpan.FromSeconds(2), Open = a => { opened.Add(a); music.Play("t1", "A Song", 201_000); } };
        return new(new TestHost(name: name, music: o, space: RoamTests.FastSpace()), music, sound, opened);
    }

    static async Task<(Side A, Side B)> TwoAsync()
    {
        Side a = Make("Home PC"), b = Make("Work PC");
        var key = HIB.Core.Link.LinkCrypto.GenerateKey();
        a.Host.Core.SpaceEngine.SetSpaceKey(key);
        b.Host.Core.SpaceEngine.SetSpaceKey(key);
        a.Host.Core.SpaceEngine.RememberPeer("Work PC", "Work PC", "windows", ["127.0.0.1"], b.Host.Core.Link.Port);
        await UntilAsync(() => a.Host.Core.Bus.Has("Work PC") && b.Host.Core.Bus.Has("Home PC"), 15);
        return (a, b);
    }

    [Fact]
    public async Task What_plays_there_is_seen_here_with_its_picture_and_can_be_controlled()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        using var bmp = new SKBitmap(600, 600);
        bmp.Erase(SKColors.Teal);
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        b.Music.Cover = png.ToArray();
        b.Music.Play("p1", "Night Drive", at: 73_000);
        MusicPlayer? Seen() => a.Host.Core.Music.All.GetValueOrDefault("Work PC")?.Players.FirstOrDefault();
        await UntilAsync(() => Seen() is { Art.Length: 16 }, 6);
        Assert.Equal(("Night Drive", true), (Seen()!.Title, Seen()!.Playing));
        Assert.InRange(Seen()!.Place(a.Host.Core.Music.Time), 73_000, 79_000);
        await UntilAsync(() => a.Host.Core.Music.Picture("Work PC", Seen()!.Art) is not null, 5);
        // Shown at once, done there.
        var doing = a.Host.Core.Music.DoAsync("Work PC", "p1", "pause");
        Assert.False(Seen()!.Playing);
        Assert.Null(await doing);
        Assert.Null(await a.Host.Core.Music.DoAsync("Work PC", "p1", "seek", 120_000));
        Assert.Null(await a.Host.Core.Music.DoAsync("Work PC", "", "volume", 15));
        Assert.Equal(["pause", "seek 120"], b.Music.Did);
        await UntilAsync(() => a.Host.Core.Music.All["Work PC"].Volume == 15, 5);
        Assert.Equal("gone", await a.Host.Core.Music.DoAsync("Work PC", "p9", "play"));
        // Titles are nobody's business.
        Assert.DoesNotContain(a.Host.Core.LogLines.Concat(b.Host.Core.LogLines), l => l.Contains("Night Drive"));
    }

    [Fact]
    public async Task A_song_that_comes_again_and_a_slow_one_have_their_pictures()
    {
        var m = Make("PC");
        await using var host = m.Host;
        byte[] Png(SKColor c) { using var b = new SKBitmap(400, 400); b.Erase(c); using var p = b.Encode(SKEncodedImageFormat.Png, 100); return p.ToArray(); }
        string Art() => host.Core.Music.All[MusicHost.Self].Players.FirstOrDefault()?.Art ?? "";
        void Song(string title, SKColor? c) { m.Music.Cover = c is { } x ? Png(x) : null; m.Music.Play("p1", title); }
        Song("One", SKColors.Teal);
        await UntilAsync(() => Art().Length == 16, 5);
        var one = Art();
        Song("Two", SKColors.Red);
        await UntilAsync(() => Art().Length == 16 && Art() != one, 5);
        Song("One", SKColors.Teal);
        await UntilAsync(() => Art() == one, 5);
        // Its picture comes only after the first two looks.
        Song("Three", null);
        await Task.Delay(2300);
        Assert.Equal("", Art());
        m.Music.Cover = Png(SKColors.Gold);
        await UntilAsync(() => Art().Length == 16, 8);
    }

    [Fact]
    public async Task The_last_of_several_volumes_arrives()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        b.Music.Play("p1", "One");
        await UntilAsync(() => a.Host.Core.Music.Plays("Work PC"), 5);
        var heard = new List<int>();
        a.Host.Core.Music.Changed += () => { var v = a.Host.Core.Music.All["Work PC"].Volume; lock (heard) if (heard.Count == 0 || heard[^1] != v) heard.Add(v); };
        await Task.Delay(600);
        // A slider pulled for a second and a half: now and then on the way, and where it was let go.
        for (var v = 20; v <= 35; v++) { b.Music.Volume(v); await Task.Delay(100); }
        await UntilAsync(() => a.Host.Core.Music.All["Work PC"].Volume == 35, 3);
        b.Music.Mute(true);
        await UntilAsync(() => a.Host.Core.Music.All["Work PC"].Muted, 3);
        lock (heard) Assert.InRange(heard.Count, 2, 7);
    }

    [Fact]
    public async Task A_song_is_opened_there_at_its_place_and_stops_here_only_then()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        a.Music.Links["p1"] = new("youtube", "abcdefghijk");
        a.Music.Play("p1", "A Song", 200_000, at: 74_000);
        await UntilAsync(() => a.Host.Core.Music.Plays("self"), 4);
        var p = a.Host.Core.Music.All["self"].Players[0];
        Assert.Null(await a.Host.Core.Music.MoveAsync("self", p, "Work PC", "open"));
        Assert.StartsWith("https://www.youtube.com/watch?v=abcdefghijk&t=7", b.Opened.Single());
        Assert.StartsWith("seek 7", b.Music.Did.Single());
        Assert.Equal(["pause"], a.Music.Did);
        Assert.Equal("playing", a.Host.Core.Music.Moving!.State);
        // Asked for from the side it goes to, it comes the same way.
        a.Music.Did.Clear();
        a.Music.Play("p1", "A Song", 200_000, at: 10_000);
        await UntilAsync(() => b.Host.Core.Music.Plays("Home PC"), 4);
        b.Music.Set(s => s with { Players = [] });
        Assert.Null(await b.Host.Core.Music.MoveAsync("Home PC", b.Host.Core.Music.All["Home PC"].Players[0], "self", "open"));
        Assert.Equal(["pause"], a.Music.Did);
    }

    [Fact]
    public async Task When_it_isnt_found_there_it_goes_on_here()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        a.Music.Links["p1"] = new("youtube", "abcdefghijk");
        a.Music.Play("p1", "Another", 90_000);
        await UntilAsync(() => a.Host.Core.Music.Plays("self"), 4);
        Assert.Equal("notFound", await a.Host.Core.Music.MoveAsync("self", a.Host.Core.Music.All["self"].Players[0], "Work PC", "open"));
        Assert.Empty(a.Music.Did);
        Assert.Equal(["pause"], b.Music.Did); // what came up instead
        a.Music.Links.Clear();
        Assert.Equal("cant", await a.Host.Core.Music.MoveAsync("self", a.Host.Core.Music.All["self"].Players[0], "Work PC", "open"));
        Assert.Equal("off", await a.Host.Core.Music.MoveAsync("self", a.Host.Core.Music.All["self"].Players[0], "Work PC", "sound"));
    }

    [Fact]
    public async Task The_sound_goes_there_is_quiet_here_and_comes_back()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        a.Host.Core.Music.SoundOut = true;
        a.Music.Play("p1", "A Song", 200_000);
        await UntilAsync(() => b.Host.Core.Music.All.GetValueOrDefault("Home PC")?.Players.FirstOrDefault()?.Moves.Contains("sound") == true, 4);
        Assert.Null(await a.Host.Core.Music.MoveAsync("self", a.Host.Core.Music.All["self"].Players[0], "Work PC", "sound"));
        Assert.True(a.Music.Muted);
        await UntilAsync(() => { lock (b.Sound.Heard) return b.Sound.Heard.Any(h => h > 0.3f); }, 5);
        await UntilAsync(() => b.Host.Core.Music.All["Home PC"].Players[0].On == "self", 4);
        Assert.Equal("Home PC", b.Host.Core.Music.HearsFrom);
        // Taken back from the other side.
        Assert.Null(await b.Host.Core.Music.MoveAsync("Home PC", b.Host.Core.Music.All["Home PC"].Players[0], "Home PC", "back"));
        await UntilAsync(() => !a.Music.Muted && a.Sound.Listening == 0 && b.Sound.Playing == 0, 5);
        Assert.Null(b.Host.Core.Music.HearsFrom);
        Assert.DoesNotContain("pause", a.Music.Did);
    }

    [Fact]
    public async Task An_app_that_keeps_its_sound_and_a_line_that_breaks()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        a.Host.Core.Music.SoundOut = true;
        a.Music.Play("p1", "A Film", 0);
        await UntilAsync(() => a.Host.Core.Music.Plays("self"), 4);
        a.Sound.Loud = () => 0;
        Assert.Equal("silent", await a.Host.Core.Music.MoveAsync("self", a.Host.Core.Music.All["self"].Players[0], "Work PC", "sound"));
        Assert.False(a.Music.Muted);
        a.Sound.Loud = () => 0.4f;
        await UntilAsync(() => !a.Host.Core.Music.Server.Any, 4);
        Assert.Null(await a.Host.Core.Music.MoveAsync("self", a.Host.Core.Music.All["self"].Players[0], "Work PC", "sound"));
        await b.Host.DisposeAsync();
        await UntilAsync(() => a.Music.Did.Contains("pause") && !a.Music.Muted, 8); // it doesn't suddenly play aloud here
    }

    [Fact]
    public async Task Headphones_that_are_connected_meanwhile_are_quiet_too_and_all_are_heard_again()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        var music = a.Host.Core.Music;
        music.SoundOut = true;
        a.Music.Play("p1", "A Song", 200_000);
        await UntilAsync(() => music.Plays("self"), 4);
        Assert.Null(await music.MoveAsync("self", music.All["self"].Players[0], "Work PC", "sound"));
        Assert.Equal(["speakers"], a.Music.Hushed);
        a.Music.Output = "headphones";
        a.Sound.Moved!();
        await UntilAsync(() => a.Music.Hushed.Count == 2, 3);
        // They were taken off before it comes back: the speakers are heard at once, the headphones as soon as they are there again.
        a.Music.Gone.Add("headphones");
        a.Music.Output = "speakers";
        Assert.Null(await music.MoveAsync("self", music.All["self"].Players[0], "self", "back"));
        await UntilAsync(() => a.Music.Hushed.SetEquals(["headphones"]), 5);
        Assert.Contains("headphones", File.ReadAllText(Path.Combine(a.Host.Root, "data", "music.json"))); // also after a restart
        a.Music.Gone.Clear();
        a.Music.Set(s => s with { Volume = 41 });
        await UntilAsync(() => a.Music.Hushed.Count == 0, 3);
        await UntilAsync(() => !File.ReadAllText(Path.Combine(a.Host.Root, "data", "music.json")).Contains("headphones"), 3);
    }

    /// <summary>Only asked for its name: nothing is heard, changed or listened to.</summary>
    [Fact]
    public void Windows_finds_its_speakers_again_by_their_name()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' own");
        if (!OperatingSystem.IsWindows()) return;
        var name = WindowsMusic.SpeakersNow();
        Assert.SkipWhen(name.Length == 0, "Nothing to play on here");
        var dev = WindowsMusic.Speakers(name);
        Assert.NotEqual(0, dev);
        try { Assert.Equal(name, WindowsMusic.NameOf(dev)); } finally { WinRt.Release(dev); }
        Assert.Equal(0, WindowsMusic.Speakers("{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}"));
    }

    [Fact]
    public async Task Who_hung_up_already_doesnt_make_it_quiet_here()
    {
        var m = Make("PC");
        await using var host = m.Host;
        var key = HIB.Core.Link.LinkCrypto.GenerateKey();
        host.Core.SpaceEngine.SetSpaceKey(key);
        await using var mac = await RawMac.DialAsync(host.Core.Link.Port, key);
        await mac.SendAsync("peerHello", new { id = "A Mac", name = "A Mac", platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1, can = new[] { "music", "sound" } });
        await UntilAsync(() => host.Core.SpaceEngine.Abilities.Has("A Mac", Abilities.Sound), 5);
        var music = host.Core.Music;
        music.SoundOut = true;
        m.Music.Play("p1", "A Song");
        await UntilAsync(() => music.Plays("self"), 4);
        string? heard = "nothing";
        mac.Hears = (type, d) =>
        {
            if (type != "musicOpen") return;
            var id = d.GetProperty("id").GetString()!;
            _ = Task.Run(async () =>
            {
                var call = new SoundCall(new FakeSound(), id, "A Mac", key, ["127.0.0.1"], host.Core.Link.Port, new MusicOptions().Clock);
                call.Start();
                heard = await call.Result;
                call.Dispose();
                await UntilAsync(() => !music.Server.Any, 5);
                await mac.SendAsync("musicIs", new { id, state = "playing" });
            });
        };
        Assert.Equal("gone", await music.MoveAsync("self", music.All["self"].Players[0], "A Mac", "sound"));
        Assert.Null(heard); // it really was heard there for a moment
        Assert.False(m.Music.Muted);
        Assert.Null(music.All["self"].Players[0].On);
        Assert.DoesNotContain("mute", m.Music.Did);
    }

    /// <summary>A phone that knows music, answers and can hear.</summary>
    static async Task<FakePhone> MusicalPhoneAsync(TestHost host)
    {
        var phone = new FakePhone(host.Core.BuildQr());
        await phone.ConnectAsync();
        await phone.SendAsync("device", new { id = "p1", name = "Phone", ipAddress = "192.168.1.33", port = 1, version = "4.2", can = new[] { "music", "sound" } });
        await UntilAsync(() => host.Core.SpaceEngine.Abilities.Has(SpaceIds.Phone, Abilities.Sound), 5);
        return phone;
    }

    [Fact]
    public async Task The_phones_own_sound_never_goes_back_to_it()
    {
        var m = Make("PC");
        await using var host = m.Host;
        await using var phone = await MusicalPhoneAsync(host);
        var music = host.Core.Music;
        music.SoundOut = true;
        m.Music.Play("p1", "A Song");
        await UntilAsync(() => music.Plays("self"), 4);
        // Switched on by hand…
        var on = true;
        music.PhoneIsHeard = () => on;
        Assert.Equal("busy", await music.MoveAsync("self", music.All["self"].Players[0], SpaceIds.Phone, "sound"));
        // …or pulled over from the phone.
        on = false;
        music.PhoneSound = () => Task.FromResult<string?>(null);
        await phone.SendAsync("musicOpen", new { id = "m1", how = "sound", from = "phone", title = "x" });
        await UntilAsync(() => music.HearsFrom == SpaceIds.Phone, 5);
        Assert.Equal("busy", await music.MoveAsync("self", music.All["self"].Players[0], SpaceIds.Phone, "sound"));
        Assert.False(await phone.ReceivesWithinAsync("musicOpen", TimeSpan.FromSeconds(1)));
        Assert.False(m.Music.Muted);
    }

    [Fact]
    public async Task Nobody_else_may_listen()
    {
        var (a, b) = await TwoAsync();
        await using var _ = a.Host;
        await using var __ = b.Host;
        a.Host.Core.Music.SoundOut = true;
        var key = a.Host.Core.SpaceEngine.Network.Key()!;
        // The right key, but no move was agreed on; and a wrong key.
        foreach (var k in new[] { key, HIB.Core.Link.LinkCrypto.GenerateKey() })
        {
            using var call = new SoundCall(new FakeSound(), "nobody-agreed", "Work PC", k, ["127.0.0.1"], a.Host.Core.Link.Port, new MusicOptions().Clock);
            call.Start();
            Assert.Equal("off", await call.Result);
        }
        Assert.Equal(0, a.Sound.Listening);
    }

    [Fact]
    public async Task A_song_from_an_old_phone_is_shown_and_controlled_as_before()
    {
        var m = Make("PC");
        await using var host = m.Host;
        await using var phone = new FakePhone(host.Core.BuildQr());
        await phone.ConnectAsync();
        await phone.SendDeviceAsync();
        await phone.SendAsync("status", new { battery = new { level = 50, isCharging = false }, music = new { isPlaying = true, title = "Old Song", artist = "X", volume = 30, isMuted = false, duration = 100_000, position = 5_000 } });
        await UntilAsync(() => host.Core.Music.Plays("phone"), 5);
        var p = host.Core.Music.All["phone"].Players[0];
        Assert.Equal("Not there yet", MusicRules.Drop(p, host.Core.Music.About("self"), host.Core.Music.About("phone")).Words);
        Assert.Null(await host.Core.Music.DoAsync("phone", p.Id, "pause"));
        var sent = await phone.WaitForAsync("mediaControl");
        Assert.Equal("playPause", sent.Data.GetProperty("action").GetString());
    }
}
