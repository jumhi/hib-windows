using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HIB.Desk;
using HIB.Services;
using HIB.Views.Desk;
using SkiaSharp;

namespace HIB.FakePhone;

/// <summary>Starting safely: errors are written and told, a start that never drew is remembered, and --check says whether H.I.B can run here.</summary>
public class StartSafelyTests
{
    static readonly DateTime T0 = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
    static string Dir() { var d = Path.Combine(Path.GetTempPath(), "hib-tests", Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

    [Fact]
    public void An_error_is_written_once_and_shown_now_and_then()
    {
        var r = new CrashRules();
        Assert.Equal(("a", true, false), r.Next("a", T0));
        Assert.Equal((null, false, false), r.Next("a", T0.AddSeconds(5))); // the same again: neither
        Assert.Equal(("b", false, false), r.Next("b", T0.AddSeconds(20))); // another: written, no second window yet
        Assert.Equal(("a\n(and 1 more like it before)", false, false), r.Next("a", T0.AddMinutes(2)));
        Assert.Equal(("c", true, false), r.Next("c", T0.AddMinutes(11)));
    }

    [Fact]
    public void The_same_thing_over_and_over_ends_it()
    {
        var r = new CrashRules();
        for (var i = 0; i < CrashRules.TooMany - 1; i++) Assert.False(r.Next("page", T0.AddMilliseconds(i * 30)).GiveUp);
        Assert.True(r.Next("page", T0.AddSeconds(1)).GiveUp);
        var slow = new CrashRules();
        for (var i = 0; i < 60; i++) Assert.False(slow.Next("page", T0.AddSeconds(i * 2)).GiveUp);
    }

    [Fact]
    public void The_box_says_what_to_do_and_where_it_is_written()
    {
        var plain = Crash.EndText(@"C:\logs\hib.log", null);
        Assert.Contains("1. Press Yes to start H.I.B again.", plain);
        Assert.Contains(@"C:\logs\hib.log", plain);
        Assert.DoesNotContain("3.", plain);
        Assert.Contains("3. If that doesn't help: open the one before.", Crash.EndText("x", "open the one before"));
    }

    [Fact]
    public void A_start_that_never_drew_gets_the_still_desk_next_time()
    {
        var dir = Dir();
        DeskStart Start(string version = "2.0.0") => new(dir, version);
        var first = Start();
        Assert.False(first.StaysStill);
        first.Trying(); // and here the driver ends the app

        var second = Start();
        Assert.True(second is { LastFailed: true, StaysStill: true });
        var third = Start(); // one more chance
        Assert.True(third is { LastFailed: false, StaysStill: false });
        third.Trying();
        Assert.Equal(StillReason.LastStart, Start().Why);
        Assert.Equal(StillReason.Twice, Start().Why); // twice: it stays that way
        Assert.False(Start("2.0.1").StaysStill); // a new H.I.B may do better

        var again = Start();
        again.TryAgain(); // or the user wants it
        Assert.False(again.StaysStill);
        again.Trying();
        again.Drew();
        Assert.False(Start().StaysStill);

        var closed = Start();
        closed.Trying();
        closed.Left(); // the window closed before the first picture
        Assert.False(Start().StaysStill);

        // What Setup's check was sure of. Settings say that, and not that a start failed.
        foreach (var driver in new[] { false, true })
        {
            DeskStart.KeepStill(dir, "2.0.0", driver);
            var kept = Start();
            Assert.True(kept is { LastFailed: false, StaysStill: true });
            Assert.StartsWith(driver ? "This PC's graphics stopped when Setup tried it out" : "This PC has no graphics card", kept.Says);
            Assert.True(Start().StaysStill);
            kept.TryAgain();
            Assert.False(Start().StaysStill);
        }
    }

    [Fact]
    public void What_a_check_that_ended_means()
    {
        Assert.Equal(new(CheckResult.Ok, "ok"), SelfCheck.Read(0, "ok\n"));
        Assert.Equal(new(CheckResult.Still, "Software"), SelfCheck.Read(2, "Software"));
        Assert.Equal(CheckResult.Still, SelfCheck.Read(-1073741819, SelfCheck.PagesDone).Code); // the driver ended it
        // Not drawn, drawn wrong, too slow: that's no verdict, the real window tries.
        Assert.Equal(new(CheckResult.Unsure, "3D took too long"), SelfCheck.Read(null, SelfCheck.PagesDone));
        Assert.Equal(new(CheckResult.Unsure, "3D never drew"), SelfCheck.Read(3, "3D never drew"));
        Assert.Equal(new(CheckResult.Bad, "s.general: boom"), SelfCheck.Read(1, "s.general: boom"));
        // Slow isn't broken; ending by itself while starting is.
        Assert.Equal(new(CheckResult.Unsure, SelfCheck.TooLong), SelfCheck.Read(null, "It ended while starting."));
        Assert.Equal(new(CheckResult.Unsure, "It took too long at: s.general"), SelfCheck.Read(3, "It took too long at: s.general"));
        Assert.Equal(CheckResult.Bad, SelfCheck.Read(-1073740791, "It ended while starting.").Code);
        Assert.Equal(CheckResult.Bad, SelfCheck.Read(-1, null).Code);
        Assert.Equal(CheckResult.Bad, SelfCheck.Read(0, "").Code); // an H.I.B that doesn't know --check says nothing
        Assert.Null(SelfCheck.From(["--minimized"]));
        Assert.Equal("a.txt", SelfCheck.From(["--check", "a.txt"])!.FilePath);
        Assert.EndsWith("check.txt", SelfCheck.From(["--check"])!.FilePath);
    }

    [AvaloniaFact]
    public void The_stored_picture_is_what_the_renderer_draws_and_a_wrong_one_is_noticed()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var painter = new MacPainter();
        using var b = painter.Draw(SelfCheck.Frame(), SelfCheck.PictureW, SelfCheck.PictureH);
        // HIB_STILLS=src/HIB/Assets/still makes it again.
        if (Environment.GetEnvironmentVariable("HIB_STILLS") is { } stills) MacPainter.Save(b, Path.Combine(stills, "..", "check.png"));
        using var stored = SKBitmap.Decode(Avalonia.Platform.AssetLoader.Open(new Uri("avares://HIB/Assets/check.png"))).Copy(SKColorType.Rgba8888);
        byte[] want = stored.GetPixelSpan().ToArray(), got = b.GetPixelSpan().ToArray();
        Assert.Null(SelfCheck.Compare(got, want));
        byte[] Changed(Func<int, byte> make) => Enumerable.Range(0, want.Length).Select(make).ToArray();
        Assert.NotNull(SelfCheck.Compare(new byte[want.Length], want)); // nothing drawn
        Assert.NotNull(SelfCheck.Compare(Changed(i => got[(SelfCheck.PictureH - 1 - i / 4 / SelfCheck.PictureW) * SelfCheck.PictureW * 4 + i % (SelfCheck.PictureW * 4)]), want)); // upside down
        Assert.NotNull(SelfCheck.Compare(Changed(i => got[i / 4 * 4 + (i % 4) switch { 0 => 2, 2 => 0, var c => c }]), want)); // red for blue
        Assert.NotNull(SelfCheck.Compare(got[..^4], want));
        // The devices missing, only the room there.
        using var bare = painter.Draw(SelfCheck.Frame() with { Bodies = [] }, SelfCheck.PictureW, SelfCheck.PictureH);
        Assert.NotNull(SelfCheck.Compare(bare.GetPixelSpan().ToArray(), want));
    }

    [AvaloniaFact]
    public async Task The_check_builds_every_page_and_hears_every_error()
    {
        DeskHarness.NoRealTools();
        try
        {
            var check = new SelfCheck(null);
            check.Listen();
            await check.PagesAsync();
            Assert.Equal("none", Wrong(check) ?? "none");
            Crash.GoOn(Crash.InTask, new System.Net.Sockets.SocketException(10065), false); // no network: not this version's fault
            Assert.Null(Wrong(check));
            Crash.GoOn("in the window", new InvalidOperationException("boom"), true);
            Assert.EndsWith("InvalidOperationException: boom", Wrong(check));
        }
        finally { Crash.Instead = null; }
        static string? Wrong(SelfCheck c) => (string?)typeof(SelfCheck).GetField("_wrong", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(c);
    }

    [AvaloniaFact]
    public async Task After_a_start_that_never_drew_the_desk_shows_still_pictures_and_the_switch_brings_it_back()
    {
        if (!OperatingSystem.IsMacOS()) return; // only there the tests can draw in 3D
        await using (var h = await DeskHarness.StartAsync()) Assert.IsType<PaintedSurface>(h.Desk.Surface);
        await using var again = await DeskHarness.StartAsync(before: dir => File.WriteAllText(Path.Combine(dir, "desk-start.txt"), $"trying {HIB.Core.Install.InstallLayout.AppVersion} 0"));
        Assert.IsType<StillDesk>(again.Desk.Surface);
        var row = (HIB.ViewModels.SwitchRow)again.Main.Catalog.Rows(HIB.ViewModels.AreaId.General).SelectMany(g => g.Rows).First(r => r.Id == "flat");
        Assert.False(row.Get());
        Assert.StartsWith("It didn't start last time", row.Says!());
        Assert.Equal(("3D didn't start last time, so the desk shows still pictures", "Try again"), (again.Main.News, again.Main.NewsButton));
        again.Main.RunNewsCommand.Execute(null);
        again.Settle(4);
        Assert.True(row.Get());
        Assert.False(again.Main.HasNews);
        Assert.IsType<PaintedSurface>(again.Desk.Surface);
    }
}
