using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using HIB.Core.Look;
using HIB.Core.Music;
using HIB.Core.Space;
using HIB.Views.Desk;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>What plays, in its bubble on the desk (docs/SPACE.md §34.6).</summary>
public sealed class MusicUiTests
{
    static async Task For(Func<bool> yes) { await RoamUiTests.PumpUntil(yes, 6000); Assert.True(yes()); }

    /// <summary>A cover nobody owns: two hills and a sun.</summary>
    static byte[] Cover(uint sky, uint low, uint hill, uint sun)
    {
        using var b = new SKBitmap(600, 600);
        using (var c = new SKCanvas(b))
        {
            using var p = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new(0, 0), new(0, 600), [new(sky), new(low)], SKShaderTileMode.Clamp) };
            c.DrawRect(0, 0, 600, 600, p);
            using var s = new SKPaint { IsAntialias = true, Color = new(sun) };
            c.DrawCircle(390, 270, 105, s);
            using var h = new SKPaint { IsAntialias = true, Color = new(hill) };
            c.DrawOval(150, 640, 360, 230, h);
            using var h2 = new SKPaint { IsAntialias = true, Color = new SKColor(hill).WithAlpha(190) };
            c.DrawOval(520, 650, 320, 190, h2);
        }
        using var d = b.Encode(SKEncodedImageFormat.Png, 90);
        return d.ToArray();
    }

    sealed class Room : IAsyncDisposable
    {
        public required DeskHarness H;
        public required FakeMusic Here;
        public required FakeSound Sound;
        public List<(string Type, JsonElement Data)> Asked { get; } = [];
        public MusicBubble Bubble => H.Window.GetVisualDescendants().OfType<MusicBubble>().Single();
        public HIB.ViewModels.MusicViewModel Music => H.Main.Music;
        public ValueTask DisposeAsync() => H.DisposeAsync();
        public async Task Rest()
        {
            H.Settle(60);
            Bubble.Settle();
            // What was changed is drawn a moment later.
            for (var i = 0; i < 5; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await RoamUiTests.PumpUntil(() => false, 30); }
            H.Settle(30);
        }
        public void Shot(string name) { for (var i = 0; i < 4; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); } H.Shot(name); }

        /// <summary>The Mac plays something, and takes what it's given.</summary>
        public async Task MacPlays(string title = "Slow Tide", bool playing = true, string? answer = null)
        {
            var art = Cover(0xFFFFB36B, 0xFFB3406B, 0xFF3A1743, 0xFFFFE6B0);
            var small = MusicPicture.Small(art)!;
            var mark = MusicPicture.Mark(art);
            H.Link!.Hears = (type, d) =>
            {
                if (!type.StartsWith("music")) return;
                lock (Asked) Asked.Add((type, d.Clone()));
                if (type == "musicArt") _ = H.Link!.SendAsync("musicArt", new { art = mark, image = Convert.ToBase64String(small) });
                if (type == "musicDo") _ = H.Link!.SendAsync("musicDid", new { id = d.GetProperty("id").GetString(), ok = true });
                if (type == "musicOpen" && answer is not null) _ = H.Link!.SendAsync("musicIs", answer == "playing" ? new { id = d.GetProperty("id").GetString(), state = "playing" } : (object)new { id = d.GetProperty("id").GetString(), state = "failed", why = answer });
            };
            await H.Link!.SendAsync("peerHello", new { id = DeskHarness.Mac, name = DeskHarness.Mac, platform = "mac", type = "MacBook Pro", port = 1, ips = new[] { "127.0.0.1" }, v = 1, can = new[] { "style", "music", "sound" } });
            await H.Link!.SendAsync("music", new { volume = 62, muted = false, players = new[] { new { id = "m1", app = "Chrome", title, artist = "The Harbour", album = "", playing, at = 61_000, @long = 214_000, speed = 100, art = mark, can = new[] { "play", "next", "previous", "seek" }, moves = new[] { "open", "sound" } } } });
            await For(() => H.Host.Core.Music.All.ContainsKey(DeskHarness.Mac));
        }
    }

    static async Task<Room> StartAsync(Size? size = null, bool phonePlays = false, Action<string>? before = null)
    {
        var music = new FakeMusic { Cover = Cover(0xFF7FD6FF, 0xFF2F6BE0, 0xFF0D1E55, 0xFFF4FBFF) };
        var sound = new FakeSound();
        var h = await DeskHarness.StartAsync(size ?? new Size(1440, 900), others: true, before: before,
            music: new() { Source = () => music, Sound = () => sound, Watch = TimeSpan.FromSeconds(2), Patience = TimeSpan.FromSeconds(3), Answer = TimeSpan.FromSeconds(1), Open = _ => { } });
        var r = new Room { H = h, Here = music, Sound = sound };
        if (!phonePlays)
        {
            await h.Phone!.SendAsync("status", new { music = new { isPlaying = false, title = "", artist = "", volume = 40, isMuted = false, albumArt = "", duration = 0, position = 0, positionTimestamp = 0 } });
            await For(() => h.Host.Core.Hub.NowPlaying is { HasTrack: false });
        }
        return r;
    }

    [AvaloniaFact]
    public async Task What_plays_lies_in_a_corner_and_goes_when_nothing_does()
    {
        await using var r = await StartAsync();
        await r.Rest();
        Assert.False(r.Bubble.IsVisible);
        r.Here.Play("p1", "Glass Morning", 201_000, artist: "Northern Lights", at: 74_000);
        await For(() => r.Music.Shows && r.Music.Cover is not null);
        await r.Rest();
        Assert.True(r.Bubble.IsVisible);
        var t = r.Bubble.Taken;
        Assert.InRange(1440 - t.Right, 14, 20);
        Assert.InRange(t.Y, 66, 80); // below the window's own buttons
        Assert.Equal((56, 56), (t.Width, t.Height));
        r.Shot("music-small");
        r.H.Go("files");
        Assert.False(r.Bubble.IsVisible); // it lives on the desk
        r.H.Go("desk");
        await r.Rest();
        Assert.True(r.Bubble.IsVisible);
        r.H.Host.Core.Style.Set("bubble", false);
        await For(() => !r.Music.Shows);
        r.H.Host.Core.Style.Set("bubble", true);
        r.H.Host.Core.Style.Set("bubble.corner", "bottomLeft");
        await For(() => r.Music is { Shows: true, Corner: "bottomLeft" });
        await r.Rest();
        Assert.True(r.Bubble.Taken.X < 20 && r.Bubble.Taken.Bottom > 860);
        r.Shot("music-corner");
    }

    [AvaloniaFact]
    public async Task Pressed_it_opens_and_every_button_does_something()
    {
        await using var r = await StartAsync();
        r.Here.Play("p1", "Glass Morning", 201_000, artist: "Northern Lights", at: 74_000);
        await For(() => r.Music.Shows);
        await r.MacPlays();
        await For(() => r.Music is { Shows: true, HasNext: true } && r.Music.Cover is not null && r.Music.NextCover is not null);
        await r.Rest();
        r.Shot("music-two");
        var at = r.Bubble.Taken.Center;
        r.H.Window.MouseDown(at, MouseButton.Left);
        r.H.Window.MouseUp(at, MouseButton.Left);
        Assert.True(r.Music.IsOpen);
        await r.Rest();
        r.Shot("music-open");
        Assert.Equal(("Glass Morning", DeskHarness.Pc), (r.Music.Title, r.Music.Where));
        void Press(string name) { var b = r.Bubble.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == name && b.IsEffectivelyVisible); var p = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), r.H.Window)!.Value; r.H.Window.MouseDown(p, MouseButton.Left); r.H.Window.MouseUp(p, MouseButton.Left); }
        Press("Pause");
        await For(() => r.Here.Did.Contains("pause"));
        await For(() => !r.Music.IsPlaying);
        Press("Play");
        Press("Next");
        await For(() => r.Here.Did.Contains("next") && r.Here.Did.Contains("play"));
        r.Music.Seek(0.5);
        await For(() => r.Here.Did.Contains("seek 100"));
        r.Music.Volume = 25;
        await For(() => r.Here.Read(0).Volume == 25);
        // The next one is the Mac's.
        r.Music.Step(1);
        await For(() => r.Music.Where == DeskHarness.Mac);
        Press("Next");
        await For(() => { lock (r.Asked) return r.Asked.Any(a => a.Type == "musicDo" && a.Data.GetProperty("do").GetString() == "next"); });
        r.Music.IsWhere = true;
        await r.Rest();
        r.Shot("music-where");
        Assert.True(r.Music.Targets.First(t => t.Id == "self").Takes);
        Assert.Equal("Not there yet", r.Music.Targets.First(t => t.Id == "phone").Words);
    }

    [AvaloniaFact]
    public async Task Pulled_onto_a_device_it_plays_there()
    {
        await using var r = await StartAsync();
        r.Here.Links["p1"] = new("youtube", "abcdefghijk");
        r.Here.Play("p1", "Glass Morning", 201_000, artist: "Northern Lights", at: 74_000);
        await r.MacPlays("Paused one", playing: false, answer: "playing");
        await For(() => r.Music.Shows && r.Music.Cover is not null && r.H.Host.Core.Music.About(DeskHarness.Mac).Music);
        await r.Rest();
        var scene = r.H.Desk.Scene;
        var mac = scene.Bounds(scene.Things.First(t => t.Device == DeskHarness.Mac).Id).Center;
        r.Bubble.Hold(new Point(700, 300));
        r.Bubble.Hold(mac);
        for (var i = 0; i < 60; i++) r.Bubble.Step(1 / 60.0);
        r.H.Settle(60);
        r.Shot("music-hold");
        Assert.Contains("Plays there", r.H.Texts());
        Assert.Contains("Not there yet", r.H.Texts()); // the phone says why not
        r.Bubble.LetGo();
        for (var i = 0; i < 24; i++) r.Bubble.Step(1 / 60.0);
        await For(() => r.Here.Did.Contains("pause"));
        lock (r.Asked) Assert.Equal("abcdefghijk", r.Asked.First(a => a.Type == "musicOpen").Data.GetProperty("link").GetProperty("id").GetString());
        Assert.DoesNotContain("Plays there", r.H.Texts());
        // Let go beside every device near another corner: it stays there.
        await For(() => r.H.Host.Core.Music.Moving is null);
        r.Bubble.Hold(new Point(120, 800));
        r.Bubble.LetGo();
        Assert.Equal("bottomLeft", r.H.Host.Core.Style.BubbleCorner);
    }

    [AvaloniaFact]
    public async Task When_it_isnt_found_the_sound_can_go_instead()
    {
        await using var r = await StartAsync();
        r.H.Host.Core.Music.SoundOut = true;
        r.Here.Links["p1"] = new("youtube", "abcdefghijk");
        r.Here.Play("p1", "Glass Morning", 201_000, artist: "Northern Lights", at: 74_000);
        await r.MacPlays("Paused one", playing: false, answer: "notFound");
        await For(() => r.Music.Shows && r.Music.Cover is not null && r.H.Host.Core.Music.About(DeskHarness.Mac).Music);
        await r.Rest();
        r.Music.Move(DeskHarness.Mac);
        await For(() => r.Music.HasNote);
        await r.Rest();
        Assert.Equal(("The song wasn't found on " + DeskHarness.Mac, "Send the sound instead"), (r.Music.Note, r.Music.NoteButton));
        r.Shot("music-note");
        Assert.DoesNotContain("pause", r.Here.Did);
        await For(() => r.H.Host.Core.Music.Moving is null);
        r.Music.RunNoteCommand.Execute(null);
        await For(() => { lock (r.Asked) return r.Asked.Any(a => a.Type == "musicOpen" && a.Data.GetProperty("how").GetString() == "sound"); });
    }

    [AvaloniaFact]
    public async Task On_a_landscape_and_on_its_way()
    {
        await using var r = await StartAsync();
        r.H.Host.Core.Style.Set("scene", "aurora");
        r.Here.Links["p1"] = new("youtube", "abcdefghijk");
        r.Here.Play("p1", "Glass Morning", 201_000, artist: "Northern Lights", at: 74_000);
        await r.MacPlays("Paused one", playing: false); // it never answers
        await For(() => r.Music.Shows && r.Music.Cover is not null);
        await r.Rest();
        r.Music.Move(DeskHarness.Mac);
        await For(() => r.Music.Moving is { State: "going" });
        for (var i = 0; i < 70; i++) r.Bubble.Step(1 / 60.0);
        r.H.Settle(60);
        r.Shot("music-going");
        await For(() => r.Music.HasNote);
        Assert.Contains("didn't answer", r.Music.Note);
        Assert.DoesNotContain("pause", r.Here.Did);
    }

    [AvaloniaFact]
    public async Task It_beats_only_while_something_plays()
    {
        await using var r = await StartAsync();
        r.Here.Play("p1", "Glass Morning", 201_000, at: 74_000);
        await For(() => r.Music.Shows);
        await r.Rest();
        Assert.True(r.Bubble.IsBeating);
        r.Here.Play("p1", "Glass Morning", 201_000, at: 75_000, playing: false);
        await For(() => !r.Music.IsPlaying);
        Assert.False(r.Bubble.IsBeating);
        Assert.True(r.Bubble.IsVisible); // it stays for two minutes
        r.H.Go("files");
        r.Here.Play("p1", "Glass Morning", 201_000, at: 75_000);
        await For(() => r.Music.IsPlaying);
        Assert.False(r.Bubble.IsBeating); // nobody sees it
    }
}
