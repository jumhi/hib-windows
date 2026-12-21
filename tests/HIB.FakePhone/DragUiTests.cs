using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using HIB.Core.Roam;
using static HIB.FakePhone.RoamUiTests;

namespace HIB.FakePhone;

/// <summary>
/// SPACE.md §9.5.1 in the real app: a Mac drags "Quarterly report.pdf" onto this PC — one card with the PDF icon follows
/// the cursor; let go over the desktop, it is saved on the Desktop at that point, the Mac hears "Desktop", a notification
/// says so here, and no Flick card stays. Set HIB_DESIGN_DIR to save docs/design/windows-roam-drag-ghost.png.
/// </summary>
public class DragUiTests
{
    static readonly string? ShotDir = Environment.GetEnvironmentVariable("HIB_DESIGN_DIR");

    [AvaloniaFact]
    public async Task A_pdf_dragged_in_shows_its_icon_and_lands_on_the_desktop_where_it_was_let_go()
    {
        var desktop = Path.Combine(Path.GetTempPath(), "hib-dragui-" + Guid.NewGuid().ToString("N")[..8], "Desktop");
        Directory.CreateDirectory(desktop);
        var places = new FakeDropPlaces { DesktopDir = desktop, Spot = (_, _) => new DropSpot(DropSpotKind.Desktop) };
        await using var s = await Setup.StartAsync(places: places);
        var payload = new byte[2_400_000];
        Random.Shared.NextBytes(payload);

        await s.Mac.SendRawAsync("""{"type":"ctlEnter","data":{"x":0,"y":500,"clipboard":null}}""");
        await s.Mac.SendRawAsync($$$"""{"type":"ctlDragBegin","data":{"id":"d1","count":1,"name":"Quarterly report.pdf","kinds":["pdf"],"size":{{{payload.Length}}},"thumb":null}}""");
        await s.Mac.SendRawAsync("""{"type":"ctlMove","data":{"x":700,"y":420}}""");
        await PumpUntil(() => s.Controller.Roam.Ghost is { } g && g.Position.X > 700);
        var ghost = s.Controller.Roam.Ghost!;
        Assert.Equal("Quarterly report.pdf", ghost.NameText);
        Assert.Equal("pdf", ghost.IconKind);
        Assert.Equal("2.3 MB · Drop to save it here", ghost.SubText);
        Assert.False(ghost.IsStack);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = ghost.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotDir is not null)
        {
            Directory.CreateDirectory(ShotDir);
            frame!.Save(Path.Combine(ShotDir, "windows-roam-drag-ghost.png"));
        }

        // Let go: the Mac sends the file (flickStart with "at" and "drag", then the transfer).
        await s.Mac.SendRawAsync("""{"type":"ctlButton","data":{"b":"left","down":false}}""");
        await s.Mac.SendAsync("flickStart", new
        {
            id = "f1", kind = "file", name = "Quarterly report.pdf", mime = "application/pdf", size = payload.Length,
            from = MacName, fromPlatform = "mac", at = new { x = 700, y = 420 }, drag = "d1",
        });
        await PumpUntil(() => s.Controller.Roam.Ghost is null);
        await s.Mac.SendAsync("fileTransferInit", new { id = "x1", name = "Quarterly report.pdf", size = payload.Length, mime = "application/pdf", chunkSize = 65536, flickId = "f1", relayFrom = MacName });
        for (var i = 0; i * 65536 < payload.Length; i++)
            await s.Mac.SendAsync("fileChunk", new { id = "x1", index = i, chunk = Convert.ToBase64String(payload, i * 65536, Math.Min(65536, payload.Length - i * 65536)) });
        await s.Mac.SendAsync("fileTransferComplete", new { id = "x1", name = "Quarterly report.pdf", size = payload.Length });

        await PumpUntil(() => s.Mac.Of("ctlDragLanded").Count == 1, 10_000);
        var landed = s.Mac.Of("ctlDragLanded")[0];
        Assert.Equal("d1", landed.GetProperty("id").GetString());
        Assert.Equal("Desktop", landed.GetProperty("where").GetString());
        var saved = Path.Combine(desktop, "Quarterly report.pdf");
        Assert.Equal(payload, File.ReadAllBytes(saved));
        await PumpUntil(() => s.Controller.Roam.DragToasts.Count == 1);
        Assert.Equal($"Quarterly report.pdf from {MacName} · on the Desktop", s.Controller.Roam.DragToasts[0].Title);
        Assert.Contains(s.Controller.Roam.DragToasts[0].Buttons, b => b.Label == "Show");
        await PumpUntil(() => { lock (places.Positioned) return places.Positioned.Count == 1; });
        Assert.Equal((saved, 700.0, 420.0), places.Positioned[0]);
        // No card stays: it went toward the file on the desktop.
        await PumpUntil(() => s.Controller.Cards.Windows.Count == 0, 5000);
        Assert.Empty(s.Controller.Cards.Windows);
    }
}
