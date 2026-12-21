using System.Text.Json;
using HIB.Core.Link;
using HIB.Core.Phone;
using HIB.Core.Roam;

namespace HIB.FakePhone;

/// <summary>Stands in for the shell: what is under a point, the Desktop folder, and the items it was asked to place.</summary>
sealed class FakeDropPlaces : IDropPlaces
{
    public Func<double, double, DropSpot> Spot { get; set; } = (_, _) => DropSpot.Other;
    public required string DesktopDir { get; init; }
    public readonly List<(double X, double Y)> Asked = new();
    public readonly List<(string Path, double X, double Y)> Positioned = new();

    public DropSpot At(double px, double py)
    {
        lock (Asked) Asked.Add((px, py));
        return Spot(px, py);
    }

    public void Position(string path, double px, double py)
    {
        lock (Positioned) Positioned.Add((path, px, py));
    }
}

/// <summary>SPACE.md §9.5.1: file drag round 2 — where it lands, never lost, one card with the real icon, the wire.</summary>
public class DragTests
{
    static string TempDir(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "hib-drag-" + Guid.NewGuid().ToString("N")[..8], name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ---------------- where it lands (target) ----------------

    [Fact]
    public void What_is_under_the_drop_point_decides_where_the_files_go()
    {
        var desktop = @"C:\Users\h\Desktop";
        var exists = (string d) => d is @"C:\Users\h\Documents" or @"D:\";
        Assert.Equal(new DropLanding(DropSpotKind.Desktop, desktop, "Desktop"), RoamDropRules.Decide(new DropSpot(DropSpotKind.Desktop), desktop, exists));
        Assert.Equal(new DropLanding(DropSpotKind.Folder, @"C:\Users\h\Documents", "Documents"),
            RoamDropRules.Decide(new DropSpot(DropSpotKind.Folder, @"C:\Users\h\Documents"), desktop, exists));
        Assert.Equal("D:", RoamDropRules.Decide(new DropSpot(DropSpotKind.Folder, @"D:\"), desktop, exists).Where);
        // An Explorer window showing something that isn't a folder on disk ("This PC"), an app, nothing: Downloads + the card.
        Assert.Equal(DropLanding.Downloads, RoamDropRules.Decide(new DropSpot(DropSpotKind.Folder, "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"), desktop, exists));
        Assert.Equal(DropLanding.Downloads, RoamDropRules.Decide(new DropSpot(DropSpotKind.Folder, null), desktop, exists));
        Assert.Equal(DropLanding.Downloads, RoamDropRules.Decide(DropSpot.Other, desktop, exists));
        Assert.Equal(DropLanding.Downloads, RoamDropRules.Decide(new DropSpot(DropSpotKind.Desktop), "", exists));
        Assert.Equal("on the Desktop", RoamDropRules.WhereWords("Desktop"));
        Assert.Equal("in Downloads", RoamDropRules.WhereWords("Downloads"));
        Assert.Equal("in Documents", RoamDropRules.WhereWords("Documents"));
    }

    [Fact]
    public void A_taken_name_gets_a_number_like_explorer_does()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine("dir", "report.pdf"), Path.Combine("dir", "report (2).pdf"), Path.Combine("dir", "notes"),
        };
        bool Exists(string p) => taken.Contains(p);
        Assert.Equal("report (3).pdf", RoamDropRules.UniqueName("dir", "report.pdf", Exists));
        Assert.Equal("photo.png", RoamDropRules.UniqueName("dir", "photo.png", Exists));
        Assert.Equal("notes (2)", RoamDropRules.UniqueName("dir", "notes", Exists));
        // On disk.
        var dir = TempDir("unique");
        File.WriteAllText(Path.Combine(dir, "a.txt"), "x");
        Assert.Equal("a (2).txt", RoamDropRules.UniqueName(dir, "a.txt"));
    }

    [Fact]
    public void Kinds_badges_and_names()
    {
        var dir = TempDir("kinds");
        Assert.Equal("pdf", RoamDropRules.Kind(@"C:\x\Report.PDF"));
        Assert.Equal("folder", RoamDropRules.Kind(dir));
        Assert.Equal("", RoamDropRules.Kind("/Users/h/Makefile"));
        Assert.Equal("PDF", RoamDropRules.Badge("pdf"));
        Assert.Equal("DOCX", RoamDropRules.Badge("docx"));
        Assert.Equal("NUMB", RoamDropRules.Badge("numbers"));
        Assert.Equal("FILE", RoamDropRules.Badge(""));
        Assert.Equal("report.pdf", RoamDropRules.What(new[] { "report.pdf" }));
        Assert.Equal("3 files", RoamDropRules.What(new[] { "a", "b", "c" }));
        Assert.True(RoamDropRules.IsImageKind("JPG"));
        Assert.False(RoamDropRules.IsImageKind("pdf"));
    }

    // ---------------- never lost (controller) ----------------

    static (RoamDragTracker T, List<string> Log) Tracker()
    {
        var log = new List<string>();
        return (new RoamDragTracker(log.Add), log);
    }

    static readonly DateTime T0 = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_drag_is_delivered_once_the_target_says_where_in_either_order()
    {
        var (t, log) = Tracker();
        t.Begin("d1", "mac", "Haitham’s MacBook", new[] { @"C:\Users\h\report.pdf" });
        Assert.Equal(RoamDragState.Dragging, t.Get("d1")!.State);
        t.Dropped("d1", 640.4, 300);
        Assert.Equal(RoamDragState.Sending, t.Get("d1")!.State);
        Assert.Null(t.Sent("d1", new[] { new RoamDragResult("report.pdf", true, null) }, T0)); // waits for ctlDragLanded
        Assert.Equal(RoamDragState.Sent, t.Get("d1")!.State);
        var n = t.Landed("d1", "Desktop")!;
        Assert.Equal(RoamDragNoticeKind.Delivered, n.Kind);
        Assert.Equal("Sent report.pdf to Haitham’s MacBook · Desktop", n.Title);
        Assert.Null(t.Get("d1")); // ended
        Assert.Equal(new[]
        {
            "Roam: drag begin 1 file → Haitham’s MacBook",
            "Roam: drag drop at 640,300 on Haitham’s MacBook",
            "Roam: drag sent report.pdf → Haitham’s MacBook",
            "Roam: drag landed Desktop",
        }, log);

        // The target saved it before this PC heard the send was over.
        t.Begin("d2", "mac", "Mac", new[] { "a.txt", "b.txt" });
        t.Dropped("d2", 1, 1);
        Assert.Null(t.Landed("d2", "Documents"));
        Assert.Equal("Sent 2 files to Mac · Documents", t.Sent("d2", new[] { new RoamDragResult("a.txt", true, null), new RoamDragResult("b.txt", true, null) }, T0)!.Title);
    }

    [Fact]
    public void An_older_computer_that_never_says_where_still_ends_delivered()
    {
        var (t, _) = Tracker();
        t.Begin("d1", "mac", "Mac", new[] { "report.pdf" });
        t.Dropped("d1", 1, 1);
        t.Sent("d1", new[] { new RoamDragResult("report.pdf", true, null) }, T0);
        Assert.Empty(t.Tick(T0 + TimeSpan.FromSeconds(2)));
        var n = Assert.Single(t.Tick(T0 + RoamDragTracker.LandedWait));
        Assert.Equal("Sent report.pdf to Mac", n.Title);
        Assert.Empty(t.Tick(T0 + TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void A_failed_drag_says_why_and_try_again_sends_it_again()
    {
        var (t, log) = Tracker();
        t.Begin("d1", "mac", "Mac", new[] { "a.pdf", "b.pdf" });
        t.Dropped("d1", 10, 20);
        var n = t.Sent("d1", new[] { new RoamDragResult("a.pdf", true, null), new RoamDragResult("b.pdf", false, "File not found") }, T0)!;
        Assert.Equal(RoamDragNoticeKind.Failed, n.Kind);
        Assert.Equal("Couldn't send 2 files to Mac", n.Title);
        Assert.Equal("b.pdf: File not found", n.Body);
        Assert.Equal("d1", n.RetryId);
        Assert.Contains("Roam: drag failed 2 files → Mac: b.pdf: File not found", log);
        Assert.Equal(RoamDragState.Failed, t.Get("d1")!.State); // kept for Try again
        Assert.Empty(t.Tick(T0 + TimeSpan.FromMinutes(5))); // a failure never turns into "delivered"

        var again = t.Retry("d1")!;
        Assert.Equal((10.0, 20.0), again.DropAt);
        Assert.Equal(new[] { "a.pdf", "b.pdf" }, again.Files);
        Assert.Equal(RoamDragState.Sending, again.State);
        Assert.Null(t.Retry("d1")); // already going
        Assert.Null(t.Sent("d1", new[] { new RoamDragResult("a.pdf", true, null), new RoamDragResult("b.pdf", true, null) }, T0));
        Assert.Equal("Sent 2 files to Mac · Downloads", t.Landed("d1", "Downloads")!.Title);

        // The transfer couldn't even start.
        t.Begin("d2", "mac", "Mac", new[] { "c.pdf" });
        t.Dropped("d2", 0, 0);
        Assert.Equal("Mac isn't connected", t.Failed("d2", "Mac isn't connected")!.Body);
        Assert.Equal("Nothing was sent", (t.Retry("d2") is not null ? t.Sent("d2", Array.Empty<RoamDragResult>(), T0) : null)!.Body);
    }

    [Fact]
    public void Esc_says_not_sent_and_going_home_with_it_says_nothing()
    {
        var (t, log) = Tracker();
        t.Begin("d1", "mac", "Mac", new[] { "report.pdf" });
        var n = t.Cancelled("d1", "esc")!;
        Assert.Equal(RoamDragNoticeKind.NotSent, n.Kind);
        Assert.Equal(("report.pdf", "Not sent"), (n.Title, n.Body));
        Assert.Contains("Roam: drag cancelled (esc)", log);
        t.Begin("d2", "mac", "Mac", new[] { "report.pdf" });
        Assert.Null(t.Cancelled("d2", "home")); // the drag carries on here
        Assert.Null(t.Get("d2"));
        // A drop already on its way isn't cancelled.
        t.Begin("d3", "mac", "Mac", new[] { "report.pdf" });
        t.Dropped("d3", 0, 0);
        Assert.Null(t.Cancelled("d3", "home"));
        Assert.Equal(RoamDragState.Sending, t.Get("d3")!.State);
    }

    // ---------------- the controller ----------------

    [Fact]
    public void The_drop_is_sent_on_the_button_up_even_if_the_local_drag_already_ended()
    {
        var (c, h, clock) = RoamTests.Controller(RoamTests.Mac());
        c.Handle(RoamInput.Pointer(1919, 540, true));
        clock.Advance(150);
        c.Handle(RoamInput.Pointer(1919, 540, true));
        c.SetFileDrag(new[] { @"C:\Users\h\report.pdf" });
        c.Handle(RoamInput.Pointer(1921, 540, true));
        Assert.Equal(RoamMode.Away, c.Mode);
        Assert.NotNull(h.BegunDragId);
        c.SetFileDrag(null); // the drop catcher says the local drag is over: the files are kept for the crossing
        c.Handle(RoamInput.Motion(100, 0));
        c.Handle(RoamInput.Press(RoamButton.Left, false));
        Assert.Equal(new[] { @"C:\Users\h\report.pdf" }, h.Dropped!.Value.Files);
        Assert.Equal(h.BegunDragId, h.DroppedDragId);
        Assert.Empty(h.DragCancels);

        // Esc while dragging over there: ctlDragCancel and "esc".
        var (c2, h2, clock2) = RoamTests.Controller(RoamTests.Mac());
        c2.Handle(RoamInput.Pointer(1919, 540, true));
        clock2.Advance(150);
        c2.Handle(RoamInput.Pointer(1919, 540, true));
        c2.SetFileDrag(new[] { "report.pdf" });
        c2.Handle(RoamInput.Pointer(1921, 540, true));
        c2.Handle(RoamInput.KeyEvent(RoamKeys.Escape, true));
        Assert.Equal((h2.BegunDragId!, "esc"), Assert.Single(h2.DragCancels));
        Assert.Contains(h2.Sent, m => m.Type == RoamWire.DragCancel);
        Assert.Null(h2.Dropped);
    }

    // ---------------- the wire ----------------

    [Fact]
    public void Drag_messages_have_the_spec_shape_and_older_ones_still_read()
    {
        Assert.Equal("""{"type":"ctlDragBegin","data":{"id":"d1","count":2,"name":"2 files","kinds":["pdf","txt"],"size":1234,"thumb":null}}""",
            LinkServer.BuildEnvelope(RoamWire.DragBegin, RoamWire.DragBeginData("d1", 2, "2 files", new[] { "pdf", "txt" }, 1234, null)));
        Assert.Contains("\"thumb\":\"AQID\"", LinkServer.BuildEnvelope(RoamWire.DragBegin, RoamWire.DragBeginData("d1", 1, "a.png", new[] { "png" }, 3, new byte[] { 1, 2, 3 })));
        Assert.Equal("""{"type":"ctlDragLanded","data":{"id":"d1","where":"Desktop"}}""", LinkServer.BuildEnvelope(RoamWire.DragLanded, RoamWire.DragLandedData("d1", "Desktop")));
        using var mac = JsonDocument.Parse("""{"id":"d1","count":3,"name":"3 files","kinds":["PDF","txt",7,"zip"],"size":99}""");
        Assert.Equal(new[] { "pdf", "txt", "zip" }, RoamWire.Kinds(mac.RootElement));
        using var old = JsonDocument.Parse("""{"id":"d1","count":1,"name":"report.pdf"}""");
        Assert.Empty(RoamWire.Kinds(old.RootElement));
        // The engine's ctlDragBegin: kinds, total size, and a thumbnail only for one image.
        var dir = TempDir("wire");
        var pdf = Path.Combine(dir, "report.pdf");
        File.WriteAllBytes(pdf, new byte[1500]);
        var png = SpaceTests.MakePng(dir, "photo.png", 320, 200);
        var one = RoamEngine.DragBeginData("d2", new[] { png });
        Assert.Equal("photo.png", (string)one["name"]!);
        Assert.False(string.IsNullOrEmpty((string?)one["thumb"]));
        Assert.True(Convert.FromBase64String((string)one["thumb"]!).Length <= 64 * 1024);
        var two = RoamEngine.DragBeginData("d3", new[] { pdf, dir });
        Assert.Equal(new[] { "pdf", "folder" }, two["kinds"]!.AsArray().Select(k => (string)k!).ToArray());
        Assert.True((long)two["size"]! >= 1500);
        Assert.Null(two["thumb"]);
        Assert.Equal("2 files", (string)two["name"]!);
    }

    // ---------------- both computers ----------------

    [Fact]
    public async Task A_file_dropped_on_the_desktop_is_saved_there_placed_at_the_point_and_both_sides_say_where()
    {
        var desktop = TempDir("Desktop");
        var docs = TempDir("Documents");
        File.WriteAllText(Path.Combine(desktop, "holiday.png"), "taken"); // the name is taken: "holiday (2).png"
        // B (2560×1440 px): the left half is the desktop, the right half an Explorer window on Documents.
        var places = new FakeDropPlaces
        {
            DesktopDir = desktop,
            Spot = (px, _) => px < 1280 ? new DropSpot(DropSpotKind.Desktop) : new DropSpot(DropSpotKind.Folder, docs),
        };
        await using var p = await RoamTests.LinkedAsync(placesB: places);
        var file = SpaceTests.MakePng(p.A.Root, "holiday.png", 320, 200);
        var aNotices = new List<RoamDragNotice>();
        var bNotices = new List<RoamDragNotice>();
        IReadOnlyDictionary<string, string>? placed = null;
        p.A.Core.Roam.DragNotice += n => { lock (aNotices) aNotices.Add(n); };
        p.B.Core.Roam.DragNotice += n => { lock (bNotices) bNotices.Add(n); };
        p.B.Core.Roam.DropPlaced += d => placed = d;
        RoamGhost? ghost = null;
        p.B.Core.Roam.GhostChanged += g => { if (g is not null) ghost = g; };
        var aLog = new List<string>();
        p.A.Core.Roam.Log += l => { lock (aLog) aLog.Add(l); };

        await DragAcross(p, file, 300, -100); // lands at (300, 260) points = (600, 520) px: the desktop
        Assert.True(await Eventually.TrueAsync(() => ghost is not null));
        Assert.Equal(new[] { "png" }, ghost!.Kinds);
        Assert.True(ghost.Size > 0);
        Assert.NotNull(ghost.Thumb);

        Assert.True(await Eventually.TrueAsync(() => { lock (aNotices) return aNotices.Count == 1; }, TimeSpan.FromSeconds(10)));
        var saved = Path.Combine(desktop, "holiday (2).png");
        Assert.True(File.Exists(saved));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(saved));
        Assert.Equal("Sent holiday.png to B PC · Desktop", aNotices[0].Title);
        Assert.True(await Eventually.TrueAsync(() => { lock (bNotices) return bNotices.Count == 1; }));
        Assert.Equal("holiday (2).png from A PC · on the Desktop", bNotices[0].Title);
        Assert.Equal(saved, bNotices[0].Path);
        Assert.True(await Eventually.TrueAsync(() => { lock (places.Positioned) return places.Positioned.Count == 1; }));
        Assert.Equal((saved, 600.0, 520.0), places.Positioned[0]);
        Assert.Equal(saved, Assert.Single(placed!).Value);
        Assert.True(p.B.Core.Roam.WasPlaced(placed!.Keys.Single()));
        Assert.Empty(p.A.Core.Roam.DragSessions); // ended
        lock (aLog)
        {
            Assert.Contains(aLog, l => l.StartsWith("Roam: drag begin 1 file → B PC"));
            Assert.Contains(aLog, l => l.StartsWith("Roam: drag drop at 300,260"));
            Assert.Contains(aLog, l => l.StartsWith("Roam: drag sent holiday.png"));
            Assert.Contains("Roam: drag landed Desktop", aLog);
        }

        // Back home, then a second drag onto the Explorer window: saved in Documents, not placed.
        p.PA.Raise(RoamInput.Motion(-3000, 0)); // back across B's left edge
        Assert.True(await Eventually.TrueAsync(() => p.A.Core.Roam.Mode == RoamMode.Home));
        await DragAcross(p, file, 900, -100); // (900, 260) points = (1800, 520) px: the folder window
        Assert.True(await Eventually.TrueAsync(() => { lock (aNotices) return aNotices.Count == 2; }, TimeSpan.FromSeconds(10)));
        Assert.Equal($"Sent holiday.png to B PC · {Path.GetFileName(docs)}", aNotices[1].Title);
        Assert.True(File.Exists(Path.Combine(docs, "holiday.png")));
        Assert.Single(places.Positioned);
    }

    [Fact]
    public async Task Dropped_over_an_app_it_goes_to_downloads_and_the_card_stays()
    {
        var places = new FakeDropPlaces { DesktopDir = TempDir("Desktop") };
        await using var p = await RoamTests.LinkedAsync(placesB: places);
        var file = Path.Combine(p.A.Root, "notes.txt");
        Directory.CreateDirectory(p.A.Root);
        File.WriteAllText(file, "hello");
        var aNotices = new List<RoamDragNotice>();
        var placed = false;
        ReceivedFile? received = null;
        p.A.Core.Roam.DragNotice += n => { lock (aNotices) aNotices.Add(n); };
        p.B.Core.Roam.DropPlaced += _ => placed = true;
        p.B.Core.Files.Received += f => received = f;
        await DragAcross(p, file, 300, -100);
        Assert.True(await Eventually.TrueAsync(() => { lock (aNotices) return aNotices.Count == 1; }, TimeSpan.FromSeconds(10)));
        Assert.Equal("Sent notes.txt to B PC · Downloads", aNotices[0].Title);
        Assert.Equal(p.B.Downloads, Path.GetDirectoryName(received!.Path));
        Assert.False(placed);
        Assert.Empty(places.Positioned);
    }

    [Fact]
    public async Task A_drop_that_cannot_be_sent_says_so_with_try_again_and_the_source_stays()
    {
        await using var p = await RoamTests.LinkedAsync();
        var file = Path.Combine(p.A.Root, "gone.pdf");
        Directory.CreateDirectory(p.A.Root);
        File.WriteAllText(file, "x");
        var notices = new List<RoamDragNotice>();
        p.A.Core.Roam.DragNotice += n => { lock (notices) notices.Add(n); };
        await DragAcross(p, file, 300, -100, beforeDrop: () => File.Move(file, file + ".moved"));
        Assert.True(await Eventually.TrueAsync(() => { lock (notices) return notices.Count == 1; }, TimeSpan.FromSeconds(10)));
        var n = notices[0];
        Assert.Equal(RoamDragNoticeKind.Failed, n.Kind);
        Assert.Equal("Couldn't send gone.pdf to B PC", n.Title);
        Assert.Equal("File not found", n.Body);
        Assert.Equal(RoamDragState.Failed, Assert.Single(p.A.Core.Roam.DragSessions).State);
        // Put it back and try again: delivered.
        File.Move(file + ".moved", file);
        p.A.Core.Roam.RetryDrag(n.RetryId!);
        Assert.True(await Eventually.TrueAsync(() => { lock (notices) return notices.Count == 2; }, TimeSpan.FromSeconds(10)));
        Assert.Equal("Sent gone.pdf to B PC · Downloads", notices[1].Title);
        Assert.True(File.Exists(file)); // a copy went; the source is never moved or deleted
    }

    /// <summary>A's user drags <paramref name="file"/> over A's right edge onto B, moves (dx, dy) pixels there and lets go.</summary>
    static async Task DragAcross(RoamTests.Pair p, string file, double dx, double dy, Action? beforeDrop = null)
    {
        p.PA.Raise(RoamInput.Pointer(1919, 540, true));
        await Task.Delay(150);
        p.PA.Raise(RoamInput.Pointer(1919, 540, true));
        p.A.Core.Roam.SetFileDrag(new[] { file });
        p.PA.Raise(RoamInput.Pointer(1921, 540, true));
        Assert.Equal(RoamMode.Away, p.A.Core.Roam.Mode);
        p.PA.Raise(RoamInput.Motion(dx, dy));
        beforeDrop?.Invoke();
        p.PA.Raise(RoamInput.Press(RoamButton.Left, false));
    }
}
