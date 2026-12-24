using Avalonia;
using Avalonia.Headless.XUnit;
using HIB.Core.Look;
using HIB.Core.Space;
using HIB.Desk;
using HIB.ViewModels;
using HIB.Views.Desk;

namespace HIB.FakePhone;

/// <summary>"Your desk" in the window: landscapes, arranging, hiding, and how the devices act (docs/SPACE.md §32, §33).</summary>
public class LookUiTests
{
    static async Task<DeskHarness> StartAsync(Size? size = null)
    {
        var h = await DeskHarness.StartAsync(size);
        h.Desk.Local = () => new DateTime(2026, 12, 24, 18, 0, 0);
        h.Desk.Saves = () => false;
        return h;
    }

    static LookViewModel Look(DeskHarness h) => (LookViewModel)h.Main.CurrentContent!;

    [AvaloniaFact]
    public async Task Touching_a_landscape_puts_it_behind_the_desk_at_once()
    {
        await using var h = await StartAsync();
        h.Go("look");
        var look = Look(h);
        Assert.True(look.Scenes[0].IsSelected);
        Assert.False(look.HasWeather);
        if (OperatingSystem.IsMacOS())
        {
            for (var i = 0; i < 40 && look.Scenes.Any(s => s.IsComing); i++) { Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); h.Desk.Step(0.03); await RoamUiTests.PumpUntil(() => false, 20); }
            Assert.DoesNotContain(look.Scenes, s => s.IsComing);
        }
        h.Shot("look-blue");
        look.Scenes[3].PickCommand.Execute(null);
        Assert.Equal("shore", h.Host.Core.Style.Scene);
        h.Desk.Step(0.1);
        Assert.Equal(("shore", "blue"), (h.Desk.Land.Scene, h.Desk.Land.Old));
        h.Settle();
        Assert.Null(h.Desk.Land.Old);
        Assert.True(look.Scenes[3].IsSelected && look.HasWeather && h.Desk.Scene.HasSky);
        h.Shot("look-shore");
        if (h.Desk.Surface is PaintedSurface paint)
        {
            var land = paint.Frame!.Land;
            Assert.Equal(("shore", 18.0), (land.Scene, land.Hour));
            Assert.InRange(land.Names.Count, 2, 12);
        }
        look.Times[4].PickCommand.Execute(null);
        h.Settle();
        Assert.Equal(22.5, h.Desk.Land.Hour);
        h.Go("desk");
        h.Shot("desk-shore-night");
        foreach (var scene in new[] { "meadow", "aurora", "peaks", "dunes" })
        {
            h.Host.Core.Style.Set("scene", scene);
            h.Host.Core.Style.Set("scene.time", scene == "meadow" ? "day" : scene == "aurora" ? "night" : "dusk");
            h.Settle();
            h.Settle();
            h.Shot("desk-" + scene);
        }
        h.Go("device:" + DeskHarness.Mac);
        h.Shot("device-dunes");
    }

    [AvaloniaFact]
    public async Task Hidden_put_somewhere_and_tidied_up()
    {
        await using var h = await StartAsync();
        h.Host.Core.Style.Set("scene", "meadow");
        h.Go("look");
        var look = Look(h);
        look.Panes[1].PickCommand.Execute(null);
        h.Settle();
        h.Shot("look-things");
        Assert.Equal(5, look.OnDesk.Count);
        look.OnDesk.First(o => o.Id == DeskHarness.Office).IsShown = false;
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.All(t => t.Device != DeskHarness.Office), 2000);
        Assert.DoesNotContain(h.Main.Desk.Labels, l => l.Device == DeskHarness.Office);
        Assert.True(h.Host.Core.Style.Hidden(DeskHarness.Office));
        look.OnDesk.First(o => o.Id == DeskHarness.Office).IsShown = true;
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.Any(t => t.Device == DeskHarness.Office), 2000);
        // Everything away: this PC stands there all the same.
        foreach (var o in look.OnDesk) o.IsShown = false;
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.Count == 1, 2000);
        Assert.Equal(DeskViewModel.Self, h.Main.Desk.Things[0].Device);
        foreach (var o in look.OnDesk) o.IsShown = true;

        look.ArrangeCommand.Execute(null);
        h.Settle();
        Assert.True(h.Main is { IsArranging: true, IsDesk: false, CanGoBack: true });
        h.Shot("arrange");
        var s = h.Desk.Scene;
        var phone = s.Things.First(t => t.Device == SpaceIds.Phone).Id;
        var foot = new Point(s.Bounds(phone).Center.X, s.Bounds(phone).Bottom - 6);
        s.Take(phone, foot);
        s.Carry(foot + new Vector(-330, 40));
        for (var i = 0; i < 12; i++) h.Desk.Step(1 / 60.0);
        h.Shot("arrange-carried");
        h.Host.Core.Style.SetStand(s.Put()!.Value is var put ? put.Place : "", put.At);
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.First(t => t.Id == phone).At is not null, 2000);
        h.Settle();
        Assert.True(h.Host.Core.Style.Stand("phone")!.Value.X < -100);
        h.Main.BackCommand.Execute(null);
        Assert.Equal("look", h.Main.Place);
        Assert.True(Look(h).IsPlaced);
        Look(h).TidyUpCommand.Execute(null);
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.First(t => t.Id == phone).At is null, 2000);
        Assert.Null(h.Host.Core.Style.Stand("phone"));
    }

    [AvaloniaFact]
    public async Task Each_device_acts_as_it_was_chosen_to()
    {
        await using var h = await StartAsync();
        var acted = new List<(string, string, bool)>();
        h.Main.Desk.Acted += (d, how, came) => acted.Add((d, how, came is not null));
        h.Go("look");
        var look = Look(h);
        look.Panes[2].PickCommand.Execute(null);
        h.Settle();
        h.Shot("look-acts");
        Assert.Equal(SpaceIds.Phone, look.Who.First(w => w.IsSelected).Id);
        var message = look.Acts.First(a => a.Title == "When a message comes");
        Assert.Equal("buzz", message.Choices.First(c => c.IsSelected).Id);
        message.Choices.First(c => c.Id == "note").PickCommand.Execute(null);
        Assert.Equal((SpaceIds.Phone, "note", false), acted[^1]);
        acted.Clear();
        await Task.Delay(4100);
        await h.Phone!.SendAsync("notification", new { id = "x1", title = "Ali", body = "hi", app = "WhatsApp", package = "com.whatsapp", priority = "alerting" });
        await RoamUiTests.PumpUntil(() => acted.Count >= 2, 3000);
        Assert.Equal([(SpaceIds.Phone, "note", false), (DeskViewModel.Self, "nod", false)], acted);
        // It rings: again and again until somebody answers.
        acted.Clear();
        await h.Phone!.SendAsync("call_event", new { eventId = "c1", direction = "incoming", state = "ringing", number = "123" });
        await RoamUiTests.PumpUntil(() => acted.Count(a => a.Item2 == "ring") >= 2, 5000);
        Assert.Equal(2, acted.Count(a => a.Item2 == "ring"));
        await h.Phone!.SendAsync("call_event", new { eventId = "c1", direction = "incoming", state = "offhook", number = "123" });
        await RoamUiTests.PumpUntil(() => false, 2200);
        Assert.InRange(acted.Count(a => a.Item2 == "ring"), 2, 3);
        // It plays: it breathes. Nearly empty is more important.
        Assert.Equal(DeskMood.Breathe, h.Main.Desk.Things.First(t => t.Device == SpaceIds.Phone).Mood);
        await h.Phone!.SendAsync("status", new { battery = new { level = 9, isCharging = false }, isPaired = true, music = new { isPlaying = true, title = "Midnight City", artist = "M83", volume = 60 } });
        await RoamUiTests.PumpUntil(() => h.Main.Desk.Things.First(t => t.Device == SpaceIds.Phone).Mood == DeskMood.Dim, 3000);
        Assert.Equal(DeskMood.Dim, h.Main.Desk.Things.First(t => t.Device == SpaceIds.Phone).Mood);
        // Pressed: only its page opens, or the camera goes there.
        h.Host.Core.Style.Set(StyleRules.Act("press", "phone"), "still");
        h.Go("device:phone");
        Assert.Null(h.Desk.Scene.At);
        h.Go("desk");
        h.Host.Core.Style.Set(StyleRules.Act("press", "phone"), (string?)null);
        h.Go("device:phone");
        Assert.Equal("phone", h.Desk.Scene.At);
    }

    [AvaloniaFact]
    public async Task The_land_rests_with_the_desk_and_comes_to_a_soft_stop()
    {
        await using var h = await StartAsync();
        h.Host.Core.Style.Set("scene", "meadow");
        h.Settle();
        var now = DateTime.UtcNow;
        h.Desk.Clock = () => now;
        h.Window.Activate();
        await RoamUiTests.PumpUntil(() => false, 200);
        if (h.Desk.Surface is not PaintedSurface paint) return;
        // Nobody has moved anything for a while: it slows down, then nothing is drawn any more.
        now += TimeSpan.FromSeconds(46);
        h.Desk.Wake();
        await RoamUiTests.PumpUntil(() => !h.Desk.IsRunning, 6000);
        Assert.False(h.Desk.IsRunning, $"{h.Desk.Land.Speed} {h.Desk.Land.Old} {h.Desk.Land.Settling} {h.Desk.Scene.Busy} {h.Desk.Scene.Moving}");
        Assert.Equal(0, h.Desk.Land.Speed);
        Assert.True(paint.Frame!.Last && paint.Frame.Land.Rests);
        var had = paint.Frames;
        await RoamUiTests.PumpUntil(() => false, 700);
        Assert.Equal(had, paint.Frames);
        // Saving power: one picture, at once where it ends.
        h.Desk.Saves = () => true;
        await RoamUiTests.PumpUntil(() => paint.Frames > had, 4000);
        h.Host.Core.Style.Set("scene.time", "night");
        await RoamUiTests.PumpUntil(() => !h.Desk.IsRunning && h.Desk.Land.Hour == 22.5, 4000);
        Assert.Equal((22.5, 0.0), (h.Desk.Land.Hour, h.Desk.Land.Speed));
    }
}
