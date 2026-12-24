using System.Text.Json;
using HIB.Core.Phone;
using HIB.Core.Platform;
using HIB.Core.Roam;
using HIB.Core.Space;

namespace HIB.FakePhone;

/// <summary>One physical monitor cabled to two computers: its input (VCP 0x60) and every write any computer made to it.</summary>
sealed class FakeMonitorWire
{
    readonly object _gate = new();
    readonly List<(string Who, int Value, DateTime At)> _writes = new();
    int _input;

    public FakeMonitorWire(int input) => _input = input;

    public int Input { get { lock (_gate) return _input; } set { lock (_gate) _input = value; } }
    public List<(string Who, int Value, DateTime At)> Writes { get { lock (_gate) return _writes.ToList(); } }

    public void Write(string who, int value)
    {
        lock (_gate)
        {
            _writes.Add((who, value, DateTime.UtcNow));
            _input = value;
        }
    }
}

/// <summary>Stands in for Dxva2: one computer's DDC/CI to the shared monitor (reads may fail, like a monitor showing another input).</summary>
sealed class FakeMonitorControl : IMonitorControl
{
    readonly FakeMonitorWire _wire;
    readonly string _who, _key;
    public FakeMonitorControl(FakeMonitorWire wire, string who, string key) { _wire = wire; _who = who; _key = key; }
    public bool CanRead { get; set; } = true;
    public int Reads;
    public bool IsAvailable => true;
    public int? ReadInput(string monitor)
    {
        Interlocked.Increment(ref Reads);
        return CanRead && monitor == _key ? _wire.Input : null;
    }
    public bool WriteInput(string monitor, int value)
    {
        if (monitor != _key) return false;
        _wire.Write(_who, value);
        return true;
    }
    public void Dispose() { }
}

/// <summary>
/// One monitor, two computers (docs/SPACE.md §18): the EDID key, inputs learned and guessed, which computer the monitor shows, the
/// monitorSwitch message between two computers (each writing VCP 0x60), the glued room, dark screens left out of portals and the cursor
/// that crosses from a dark screen into the computer the monitor shows.
/// </summary>
public class MonitorTests
{
    const string Pc = RoomTests.Pc;
    const string Mac = RoomTests.Mac;
    const string Key = "DEL-A0B1-0000C0DE";

    /// <summary>The shared Dell on this PC: its only screen, 1920×1080 at 100 %, 527×296 mm, cabled on VGA.</summary>
    static readonly RoamDisplay PcDell = new(@"\\.\DISPLAY1", new RoamRect(0, 0, 1920, 1080), 1, true)
    {
        Name = "DELL P2419H", MmW = 527, MmH = 296, Monitor = Key, InputGuess = MonitorInputs.Vga1,
    };

    /// <summary>The MacBook's panel at 2× and the same Dell to its right (1920×1080 points at 2×).</summary>
    static readonly RoamDisplay MacPanel = new(RoomTests.MacBookScreen.Id, new RoamRect(0, 0, 3024, 1964), 2, true)
    {
        Name = "Built-in Retina Display", MmW = 302, MmH = 196, BuiltIn = true,
    };

    static readonly RoamDisplay MacDell = new("5A1F-DELL", new RoamRect(3024, 0, 3840, 2160), 2)
    {
        Name = "DELL P2419H", MmW = 527, MmH = 296, Monitor = Key,
    };

    // ---------------- §18.1 which monitor is which ----------------

    /// <summary>An EDID with a manufacturer id, product code and serial (bytes 8–15).</summary>
    static byte[] EdidWith(string pnp, ushort product, uint serial)
    {
        var e = RoomTests.MakeEdid(53, 30, 527, 296, "DELL P2419H");
        var v = (ushort)(((pnp[0] - 'A' + 1) << 10) | ((pnp[1] - 'A' + 1) << 5) | (pnp[2] - 'A' + 1));
        e[8] = (byte)(v >> 8);
        e[9] = (byte)v;
        e[10] = (byte)product;
        e[11] = (byte)(product >> 8);
        e[12] = (byte)serial;
        e[13] = (byte)(serial >> 8);
        e[14] = (byte)(serial >> 16);
        e[15] = (byte)(serial >> 24);
        return e;
    }

    [Fact]
    public void The_edid_key_is_the_manufacturer_product_and_serial()
    {
        Assert.Equal("DEL-A0B1-0000C0DE", Edid.MonitorKey(EdidWith("DEL", 0xA0B1, 0xC0DE)));
        Assert.Equal("SAM-7179-4A355A43", Edid.MonitorKey(EdidWith("SAM", 0x7179, 0x4A355A43)));
        // Bytes 8–9 big-endian (the Mac's CGDisplayVendorNumber), product and serial little-endian, upper-case hex, zero-padded.
        Assert.Equal("GSM-0001-00000000", Edid.Key(0x1E6D, 1, 0));
        Assert.Null(Edid.MonitorKey(new byte[128]));
        Assert.Null(Edid.Key(0, 1, 2)); // not letters
        // Two identical monitors with serial 0: the friendly name has to match too.
        Assert.True(MonitorLogic.SameMonitor("DEL-A0B1-0000C0DE", "A", "DEL-A0B1-0000C0DE", "B"));
        Assert.True(MonitorLogic.SameMonitor("GSM-0001-00000000", "LG HDR 4K", "GSM-0001-00000000", "lg hdr 4k"));
        Assert.False(MonitorLogic.SameMonitor("GSM-0001-00000000", "LG HDR 4K", "GSM-0001-00000000", "LG ULTRAFINE"));
        Assert.False(MonitorLogic.SameMonitor(null, "", null, ""));

        // 2026-12-21, real use: each input of a monitor has its own EDID — the VGA copy may carry another product code.
        Assert.True(MonitorLogic.SameMonitor("LEN-68C2-304C3759", "L24e-40", "LEN-68C3-304C3759", "LEN L24e-40"));  // same maker + serial
        Assert.True(MonitorLogic.SameMonitor("LEN-68C2-304C3759", "L24e-40", "LEN-1234-00000000", " l24e-40 "));    // serial 0, same name
        Assert.False(MonitorLogic.SameMonitor("LEN-68C2-304C3759", "L24e-40", "LEN-68C2-11111111", "L24q-30"));     // other serial, other name
        Assert.False(MonitorLogic.SameMonitor("LEN-68C2-304C3759", "L24e-40", "DEL-68C2-304C3759", "L24e-40"));     // another maker
        Assert.False(MonitorLogic.SameMonitor("LEN-68C2-00000000", "", "LEN-68C2-00000000", ""));                   // no serial, no name
        Assert.False(MonitorLogic.SameMonitor("LEN-68C2-304C3759", "L24e-40", "not-a-key", "L24e-40"));
    }

    [Fact]
    public async Task Copies_with_different_keys_are_one_monitor_whose_id_is_the_lowest_computer_s_key()
    {
        // The Mac's HDMI copy says another product code than the PC's VGA copy; the serial is the same.
        const string macKey = "DEL-A0C3-0000C0DE";
        await using var d = await SharedDeskAsync(macKey: macKey);
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        // The id is the key of the lowest computer id ("Haitham’s MacBook" < "Office PC"), on both.
        Assert.Equal(macKey, Shared(d.Pc)!.Key);
        Assert.Equal(macKey, Shared(d.Mac)!.Key);
        Assert.Equal((Key, macKey), (Shared(d.Pc)!.Self!.OwnKey, Shared(d.Pc)!.Copy(Mac)!.OwnKey));
        // This PC still reports (ctlHello / screensInfo) and reads by its own key.
        Assert.Equal((MonitorInputs.Vga1, (bool?)true), d.Pc.Core.Roam.MonitorState(Key));
        Assert.True(d.PcDdc.Reads > 0);
        // Glued: one monitor in the room.
        var map = d.Pc.Core.Roam.Room.Map;
        Assert.Equal(Mm(map.Find(Mac, MacDell.Id)!.Mm), Mm(map.Find(Pc, PcDell.Id)!.Mm));
        // A switch by the id: each computer writes through its own key.
        d.Mac.Core.Roam.SetMonitorInput(macKey, Mac, MonitorInputs.Hdmi1);
        d.Mac.Core.Roam.SwitchMonitor(macKey, Mac);
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 2));
        Assert.Equal(new[] { "mac", "pc" }, d.Wire.Writes.Select(w => w.Who).OrderBy(x => x));
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Mac));
    }

    [Fact]
    public async Task A_monitorSwitch_naming_either_copy_s_key_switches_it()
    {
        const string macKey = "DEL-A0C3-0000C0DE";
        var wire = new FakeMonitorWire(MonitorInputs.Vga1);
        var ddc = new FakeMonitorControl(wire, "pc", Key);
        var pcIn = new FakeRoamPlatform();
        await using var pc = new TestHost(name: Pc, space: RoamTests.FastSpace(), roam: new RoamOptions { Platform = () => pcIn, Monitors = () => ddc });
        var logs = new List<string>();
        pc.Core.Roam.Log += l => { lock (logs) logs.Add(l); };
        pc.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        pc.Core.Roam.SetDisplays(new[] { PcDell with { Connector = "VGA" } });
        await using var mac = await RawMac.DialAsync(pc.Core.Link.Port, RoamTests.SpaceKey, Mac);
        await mac.SendRawAsync($$$"""{"type":"ctlHello","data":{"v":1,"enabled":true,"platform":"mac","screens":[{"id":"37D8832A","x":0,"y":0,"w":1512,"h":982,"name":"Built-in Retina Display","builtIn":true},{"id":"5A1F-DELL","x":1512,"y":0,"w":1920,"h":1080,"name":"DELL P2419H","monitor":"{{{macKey}}}","input":17,"shown":null}],"manualSide":null,"cmdAsCtrl":true}}""");
        Assert.True(await Eventually.TrueAsync(() => pc.Core.Roam.SharedMonitors.FirstOrDefault()?.Shows == Pc));
        // The log says what each side's EDID reports.
        lock (logs)
        {
            Assert.Contains($"Roam: monitor this PC: DELL P2419H {Key} · guess VGA 1 · VGA", logs);
            Assert.Contains($"Roam: monitor {Mac}: DELL P2419H {macKey}", logs);
        }
        // ctlHello still carries this PC's own key.
        Assert.True(await Eventually.TrueAsync(() => mac.Of("ctlHello").Any(h => h.GetProperty("screens")[0].GetProperty("monitor").GetString() == Key)));

        // Named by this PC's own key: understood.
        await mac.SendRawAsync($$$"""{"type":"monitorSwitch","data":{"monitor":"{{{Key}}}","to":"{{{Mac}}}","at":1800000000000}}""");
        Assert.True(await Eventually.TrueAsync(() => wire.Writes.Count == 1));
        Assert.Equal(MonitorInputs.Hdmi1, wire.Writes[0].Value);
        Assert.Equal(Mac, pc.Core.Roam.SharedMonitors[0].Shows);
        // Named by the Mac's key (the id): understood too.
        await mac.SendRawAsync($$$"""{"type":"monitorSwitch","data":{"monitor":"{{{macKey}}}","to":"{{{Pc}}}","at":1800000001000}}""");
        Assert.True(await Eventually.TrueAsync(() => wire.Writes.Count == 2));
        Assert.Equal(MonitorInputs.Vga1, wire.Writes[1].Value);
        Assert.Equal(Pc, pc.Core.Roam.SharedMonitors[0].Shows);

        // An older H.I.B there (no ids at all) is named in the log.
        await mac.SendRawAsync("""{"type":"ctlHello","data":{"v":1,"enabled":true,"platform":"mac","screens":[{"id":"5A1F-DELL","x":0,"y":0,"w":1920,"h":1080,"name":"DELL P2419H"}],"manualSide":null,"cmdAsCtrl":true}}""");
        Assert.True(await Eventually.TrueAsync(() => { lock (logs) return logs.Contains($"Roam: monitor {Mac}: no monitor ids — update H.I.B there"); }));
    }

    [Fact]
    public void Screens_carry_monitor_input_and_shown_and_older_computers_still_parse()
    {
        var hello = new CtlHello(true, "windows", new[]
        {
            new RoamScreen("a", 0, 0, 1920, 1080) { Name = "DELL P2419H", Monitor = Key, Input = 0x01, Shown = true },
            new RoamScreen("b", 1920, 0, 1920, 1080) { Name = "Display 2" },
            new RoamScreen("c", 3840, 0, 1920, 1080) { Name = "LG", Monitor = "GSM-0001-00000000", Input = 0, Shown = null },
        }, null, true);
        var wire = hello.ToWire().ToJsonString();
        using var doc = JsonDocument.Parse(wire);
        var screens = doc.RootElement.GetProperty("screens");
        Assert.Equal(Key, screens[0].GetProperty("monitor").GetString());
        Assert.Equal(1, screens[0].GetProperty("input").GetInt32());
        Assert.True(screens[0].GetProperty("shown").GetBoolean());
        Assert.False(screens[1].TryGetProperty("monitor", out _)); // no EDID key: no §18 fields
        Assert.Equal(JsonValueKind.Null, screens[2].GetProperty("shown").ValueKind);
        var back = CtlHello.Parse(doc.RootElement).Screens;
        Assert.Equal((Key, 1, (bool?)true), (back[0].Monitor, back[0].Input, back[0].Shown));
        Assert.Equal((null, 0, (bool?)null), (back[1].Monitor, back[1].Input, back[1].Shown));
        Assert.Equal(("GSM-0001-00000000", 0, (bool?)null), (back[2].Monitor, back[2].Input, back[2].Shown));
        // The Mac sends input with a high byte: only the low byte counts.
        using var mac = JsonDocument.Parse($$"""{"screens":[{"id":"m","x":0,"y":0,"w":1920,"h":1080,"monitor":"{{Key}}","input":4369,"shown":false}]}""");
        Assert.Equal((0x11, (bool?)false), (CtlHello.Parse(mac.RootElement).Screens[0].Input, CtlHello.Parse(mac.RootElement).Screens[0].Shown));

        // screensInfo: the same three fields on screens with a key.
        var info = new DisplayScreen(@"\\.\DISPLAY1", "DELL P2419H", true, 0, 0, 1920, 1080) { Monitor = Key, InputGuess = 1 };
        var plain = new DisplayScreen(@"\\.\DISPLAY2", "Display 2", false, 1920, 0, 1920, 1080);
        var json = JsonSerializer.SerializeToElement(PointAim.BuildScreensInfo(new[] { info, plain }, k => k == Key ? (0x11, false) : (0, null))).GetProperty("screens");
        Assert.Equal(Key, json[0].GetProperty("monitor").GetString());
        Assert.Equal(0x11, json[0].GetProperty("input").GetInt32());
        Assert.False(json[0].GetProperty("shown").GetBoolean());
        Assert.False(json[1].TryGetProperty("monitor", out _));
        // Without the engine: the connector's guess, shown unknown.
        var guess = JsonSerializer.SerializeToElement(PointAim.BuildScreensInfo(new[] { info })).GetProperty("screens")[0];
        Assert.Equal((1, JsonValueKind.Null), (guess.GetProperty("input").GetInt32(), guess.GetProperty("shown").ValueKind));
    }

    // ---------------- §18.2 learning the inputs and what is shown ----------------

    [Fact]
    public void Inputs_are_guessed_from_the_connector_and_learned_from_reads()
    {
        Assert.Equal(MonitorInputs.Vga1, MonitorInputs.FromOutputTechnology(0));        // HD15
        Assert.Equal(MonitorInputs.Dvi1, MonitorInputs.FromOutputTechnology(4));
        Assert.Equal(MonitorInputs.Hdmi1, MonitorInputs.FromOutputTechnology(5));
        Assert.Equal(MonitorInputs.DisplayPort1, MonitorInputs.FromOutputTechnology(10));
        Assert.Equal(0, MonitorInputs.FromOutputTechnology(0x80000000));                // the laptop's own panel
        Assert.Equal(0, MonitorInputs.FromOutputTechnology(11));                        // embedded DisplayPort
        Assert.Equal(("VGA 1", "HDMI 2", "USB-C", "DisplayPort 1", "Input 21"),
            (MonitorInputs.Name(1), MonitorInputs.Name(0x12), MonitorInputs.Name(0x1B), MonitorInputs.Name(0x010F), MonitorInputs.Name(0x21)));

        // The value is ours (nobody else uses it): learned, shown.
        Assert.Equal((0x01, (bool?)true), MonitorLogic.Learn(0x01, 0, 0, new[] { 0x11 }));
        // Only the low byte counts.
        Assert.Equal((0x0F, (bool?)true), MonitorLogic.Learn(0x010F, 0x01, 0, Array.Empty<int>()));
        // Another sharing computer's input: not shown, what we knew stays.
        Assert.Equal((0x01, (bool?)false), MonitorLogic.Learn(0x11, 0x01, 0, new[] { 0x11 }));
        // A failed read (or 0): shown unknown, the input kept.
        Assert.Equal((0x01, (bool?)null), MonitorLogic.Learn(null, 0x01, 0, new[] { 0x11 }));
        Assert.Equal((0x01, (bool?)null), MonitorLogic.Learn(0, 0x01, 0, new[] { 0x11 }));
        // The user's choice wins: another value means something else is shown.
        Assert.Equal((0, (bool?)false), MonitorLogic.Learn(0x12, 0, 0x01, Array.Empty<int>()));
        Assert.Equal((0x01, (bool?)true), MonitorLogic.Learn(0x01, 0, 0x01, Array.Empty<int>()));
        // This computer's input: the choice, else what a read taught, else the guess.
        Assert.Equal(0x12, MonitorLogic.Effective(0x12, 0x11, 0x01));
        Assert.Equal(0x11, MonitorLogic.Effective(0, 0x11, 0x01));
        Assert.Equal(0x01, MonitorLogic.Effective(0, 0, 0x01));
    }

    [Fact]
    public void Every_computer_computes_the_same_computer_shown()
    {
        const long at = 1_800_000_000_000; // the sender's clock: never used for the windows
        MonitorReport R(string c, bool? shown) => new(c, 1, shown);
        MonitorSwitch To(string c) => new(Key, c, at);
        // For 4 s after a switch (started here or received — this computer's clock), its target wins outright.
        Assert.Equal(Mac, MonitorLogic.Shows(new[] { R(Mac, false), R(Pc, true) }, To(Mac), 3_900));
        Assert.Equal(Pc, MonitorLogic.Shows(new[] { R(Mac, false), R(Pc, true) }, To(Mac), 4_100));
        // The one that says shown:true (a computer that can't read, whose peer reads true, isn't shown).
        Assert.Equal(Pc, MonitorLogic.Shows(new[] { R(Mac, null), R(Pc, true) }, null, 0));
        Assert.Equal(Mac, MonitorLogic.Shows(new[] { R(Mac, true), R(Pc, false) }, null, 0));
        // Two say true: the newest switch's target (no time limit), else the lower id (UTF-8 bytes: "H…" < "O…").
        Assert.Equal(Pc, MonitorLogic.Shows(new[] { R(Mac, true), R(Pc, true) }, To(Pc), 60 * 60_000));
        Assert.Equal(Mac, MonitorLogic.Shows(new[] { R(Mac, true), R(Pc, true) }, null, 0));
        Assert.Equal(Mac, MonitorLogic.Shows(new[] { R(Pc, true), R(Mac, true) }, To("Elsewhere"), 60_000));
        // Nobody: the newest switch within 10 minutes, else unknown.
        Assert.Equal(Mac, MonitorLogic.Shows(new[] { R(Mac, null), R(Pc, false) }, To(Mac), 9 * 60_000));
        // One of two knows it isn't shown, the other can't ask its graphics card: it is the other. Also against an older switch.
        Assert.Equal(Mac, MonitorLogic.Shows(new[] { R(Mac, null), R(Pc, false) }, To(Mac), 11 * 60_000));
        Assert.Equal(Pc, MonitorLogic.Shows(new[] { R(Mac, false), R(Pc, null) }, To(Mac), 60_000));
        Assert.Null(MonitorLogic.Shows(new[] { R(Mac, false), R(Pc, false) }, null, 0));
        Assert.Null(MonitorLogic.Shows(new[] { R(Mac, null), R(Pc, null) }, null, 0));
        // Order of the reports doesn't matter.
        Assert.Equal(MonitorLogic.Shows(new[] { R(Mac, true), R(Pc, true) }, null, 0), MonitorLogic.Shows(new[] { R(Pc, true), R(Mac, true) }, null, 0));

        // The next computer a switch goes to: after the one shown in id order; unknown → the first that isn't me.
        Assert.Equal(Pc, MonitorLogic.Next(new[] { Pc, Mac }, Mac, Pc));
        Assert.Equal(Mac, MonitorLogic.Next(new[] { Pc, Mac }, Pc, Pc));
        Assert.Equal(Mac, MonitorLogic.Next(new[] { Pc, Mac }, null, Pc));
        Assert.Equal(Pc, MonitorLogic.Next(new[] { Pc, Mac }, null, Mac));
        Assert.Null(MonitorLogic.Next(new[] { Pc }, null, Pc));
    }

    [Fact]
    public void MonitorSwitch_wire_and_the_write_limit()
    {
        var sw = new MonitorSwitch(Key, Mac, 1_800_000_000_123);
        using var doc = JsonDocument.Parse(sw.ToWire().ToJsonString());
        Assert.Equal(Key, doc.RootElement.GetProperty("monitor").GetString());
        Assert.Equal(Mac, doc.RootElement.GetProperty("to").GetString());
        Assert.Equal(1_800_000_000_123, doc.RootElement.GetProperty("at").GetInt64());
        Assert.Equal(sw, MonitorSwitch.Parse(doc.RootElement));
        using var bad = JsonDocument.Parse("""{"monitor":"","to":"x","at":1}""");
        Assert.Null(MonitorSwitch.Parse(bad.RootElement));
        Assert.True(sw.IsNewerThan(null));
        Assert.False(sw.IsNewerThan(sw with { At = sw.At + 1 }));

        var limit = new MonitorWriteLimiter();
        var t = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(TimeSpan.Zero, limit.Wait(Key, t));
        limit.Wrote(Key, t);
        Assert.Equal(TimeSpan.FromMilliseconds(400), limit.Wait(Key, t.AddMilliseconds(100)));
        Assert.Equal(TimeSpan.Zero, limit.Wait("other", t.AddMilliseconds(100)));
        Assert.Equal(TimeSpan.Zero, limit.Wait(Key, t.AddMilliseconds(500)));
    }

    [Fact]
    public void Ctrl_Alt_Shift_M_on_this_pc_s_keyboard_switches_the_monitor_and_the_m_is_eaten()
    {
        var hot = new RoamHotkeyDetector();
        Assert.Equal(RoamHotkeyResult.Pass, hot.Feed(RoamHotkeyDetector.M, true)); // a plain M types
        hot.Feed(RoamHotkeyDetector.M, false);
        hot.Feed(RoamKeys.LeftCtrl, true);
        hot.Feed(RoamKeys.LeftAlt, true);
        hot.Feed(RoamKeys.RightShift, true);
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.MonitorSwitch, true), hot.Feed(RoamHotkeyDetector.M, true));
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.None, true), hot.Feed(RoamHotkeyDetector.M, true)); // its repeat
        Assert.Equal(new RoamHotkeyResult(RoamHotkey.None, true), hot.Feed(RoamHotkeyDetector.M, false)); // its release
        Assert.Equal(RoamHotkeyResult.Pass, hot.Feed(RoamKeys.LeftCtrl, false));
    }

    // ---------------- §18.4 glue ----------------

    [Fact]
    public void The_two_copies_are_glued_centre_on_centre_the_higher_id_moves()
    {
        var pc = new RoomComputer(Pc, Pc, "windows", new[] { RoomScreenSpec.From(PcDell) }, IsSelf: true);
        var mac = new RoomComputer(Mac, Mac, "mac", new[] { RoomScreenSpec.From(MacPanel), RoomScreenSpec.From(MacDell) });
        var groups = new[] { new RoomGroup(Mac, 0, -196), new RoomGroup(Pc, 900, -500) };
        var glued = RoomGeometry.Glue(new[] { pc, mac }, groups, new[] { new[] { (Pc, PcDell.Id), (Mac, MacDell.Id) } });
        Assert.Equal(new RoomGroup(Mac, 0, -196), glued.First(g => g.Computer == Mac)); // the lower id stays
        var map = RoomGeometry.Build(new[] { pc, mac }, glued);
        var a = map.Find(Pc, PcDell.Id)!.Mm;
        var b = map.Find(Mac, MacDell.Id)!.Mm;
        Assert.Equal(Mm(b), Mm(a));
        Assert.Equal(302, a.X, 6); // right of the MacBook (1512 points × 302/1512 mm)
        // Copies of different sizes (one computer doesn't know the mm): the centres meet, whole mm, half away from zero.
        var small = mac with { Screens = new[] { RoomScreenSpec.From(MacPanel), RoomScreenSpec.From(MacDell) with { MmW = 0, MmH = 0 } } };
        var g2 = RoomGeometry.Glue(new[] { pc, small }, groups, new[] { new[] { (Pc, PcDell.Id), (Mac, MacDell.Id) } });
        var m2 = RoomGeometry.Build(new[] { pc, small }, g2);
        var (pa, pb) = (m2.Find(Pc, PcDell.Id)!.Mm, m2.Find(Mac, MacDell.Id)!.Mm);
        Assert.InRange(Math.Abs(pb.X + pb.W / 2 - (pa.X + pa.W / 2)), 0, 0.5);
        Assert.InRange(Math.Abs(pb.Y + pb.H / 2 - (pa.Y + pa.H / 2)), 0, 0.5);
        Assert.Equal(new RoomGroup(Pc, RoomGeometry.Round(302 + 1920 * 0.25 / 2 - 527 / 2.0), RoomGeometry.Round(-196 + 1080 * 0.25 / 2 - 148)),
            g2.First(g => g.Computer == Pc));
        // A group moved for one monitor isn't moved again for another.
        var twice = RoomGeometry.Glue(new[] { pc, mac }, groups, new[]
        {
            new[] { (Pc, PcDell.Id), (Mac, MacDell.Id) },
            new[] { (Pc, PcDell.Id), (Mac, MacPanel.Id) },
        });
        Assert.Equal(glued.First(g => g.Computer == Pc), twice.First(g => g.Computer == Pc));
        // Nothing to glue: the same list comes back.
        Assert.Same(groups, RoomGeometry.Glue(new[] { pc, mac }, groups, Array.Empty<IReadOnlyList<(string, string)>>()));
        Assert.Equal(new[] { "B", "C" }, RoomGeometry.GluedTo("A", new[] { new[] { "A", "B" }, new[] { "B", "C" }, new[] { "D", "E" } }).OrderBy(x => x));
    }

    // ---------------- the cursor on a dark screen (controller) ----------------

    [Fact]
    public void A_cursor_on_a_dark_screen_crosses_into_the_computer_the_monitor_shows()
    {
        var h = new RecordingHost();
        var c = new RoamController(h);
        c.SetDisplays(new[] { PcDell });
        var macDellDips = new RoamRect(1512, 0, 1920, 1080);
        c.SetNeighbors(new[] { new RoamNeighbor(Mac, Mac, RoamSide.Left, new[] { new RoamRect(0, 0, 1512, 982), macDellDips }, "mac", true) });
        // Not dark: nothing happens mid-screen.
        c.Handle(RoamInput.Pointer(480, 270, false));
        Assert.Equal(RoamMode.Home, c.Mode);
        // Dark (the monitor shows the Mac): the same point of the monitor, on the Mac.
        c.SetDark(new[] { new RoamDarkScreen(PcDell.Id, Mac, macDellDips) });
        Assert.True(c.AllDark);
        c.Handle(RoamInput.Pointer(480, 270, true)); // never while a button is held
        Assert.Equal(RoamMode.Home, c.Mode);
        c.Handle(RoamInput.Pointer(480, 270, false));
        Assert.Equal(RoamMode.Away, c.Mode);
        Assert.Equal((1512 + 480.0, 270.0), (h.Entered!.Value.X, h.Entered.Value.Y));
        // Released (the Mac's own mouse moved): home where it was; it crosses again only when this PC's mouse moves.
        c.Released(Mac);
        Assert.Equal(RoamMode.Home, c.Mode);
        Assert.Equal((480.0, 270.0), h.Uncaptured);
        // The keyboard while every screen is dark: across at the cursor's point.
        Assert.True(c.CrossFromDark());
        Assert.Equal(RoamMode.Away, c.Mode);
        Assert.False(c.CrossFromDark()); // already there
        // "The cursor goes with it": a jump home to the centre of the monitor.
        c.JumpTo(null, 960, 540);
        Assert.Equal(RoamMode.Home, c.Mode);
        Assert.Equal((960.0, 540.0), h.Uncaptured);
    }

    [Fact]
    public void After_the_other_computers_own_mouse_was_used_a_shaking_desk_doesnt_take_the_cursor_back()
    {
        var h = new RecordingHost();
        var c = new RoamController(h);
        c.SetDisplays(new[] { PcDell });
        var there = new RoamRect(1512, 0, 1920, 1080);
        c.SetNeighbors(new[] { new RoamNeighbor(Mac, Mac, RoamSide.Left, new[] { new RoamRect(0, 0, 1512, 982), there }, "mac", true) });
        c.SetDark(new[] { new RoamDarkScreen(PcDell.Id, Mac, there) });
        void Used()
        {
            c.Handle(RoamInput.Pointer(480, 270, false));
            if (c.Mode == RoamMode.Home) c.Handle(RoamInput.Pointer(580, 270, false));
            Assert.Equal(RoamMode.Away, c.Mode);
            c.Released(Mac);
            Assert.Equal(RoamMode.Home, c.Mode);
        }
        Used();
        for (var i = 0; i < 20; i++) c.Handle(RoamInput.Pointer(480 + i % 3, 270 - i % 2, false));
        Assert.Equal(RoamMode.Home, c.Mode);
        c.Handle(RoamInput.Pointer(530, 300, false)); // really moved
        Assert.Equal(RoamMode.Away, c.Mode);
        // The monitor changed and came back in between: at once again.
        c.Released(Mac);
        c.SetDark(Array.Empty<RoamDarkScreen>());
        c.SetDark(new[] { new RoamDarkScreen(PcDell.Id, Mac, there) });
        c.Handle(RoamInput.Pointer(480, 270, false));
        Assert.Equal(RoamMode.Away, c.Mode);
    }

    // ---------------- over the peer link ----------------

    sealed class SharedDesk : IAsyncDisposable
    {
        public required TestHost Pc, Mac;
        public required FakeRoamPlatform PcInput, MacInput;
        public required FakeMonitorControl PcDdc, MacDdc;
        public required FakeMonitorWire Wire;
        /// <summary>What both computers wrote down and what reached the monitor, in order (printed with a test that fails).</summary>
        readonly System.Collections.Concurrent.ConcurrentQueue<(DateTime At, string Line)> _diary = new();
        public void Keep()
        {
            Pc.Core.Roam.Log += l => _diary.Enqueue((DateTime.UtcNow, "PC   " + l));
            Mac.Core.Roam.Log += l => _diary.Enqueue((DateTime.UtcNow, "Mac  " + l));
        }
        public async ValueTask DisposeAsync()
        {
            foreach (var (at, line) in _diary.Concat(Wire.Writes.Select(w => (w.At, $"WIRE {w.Who} wrote {w.Value:X2}"))).OrderBy(x => x.Item1))
                TestContext.Current.TestOutputHelper?.WriteLine($"{at:ss.fff} {line}");
            await Pc.DisposeAsync();
            await Mac.DisposeAsync();
        }
    }

    /// <summary>
    /// "Office PC" whose only screen is the Dell (on VGA), and "Haitham’s MacBook" (a second core playing the Mac) with its panel and the
    /// same Dell; the monitor shows the PC. The Mac can't read the monitor while it shows the PC (like many monitors).
    /// </summary>
    static async Task<SharedDesk> SharedDeskAsync(int input = MonitorInputs.Vga1, bool macReads = false, string macKey = Key)
    {
        var wire = new FakeMonitorWire(input);
        var pcDdc = new FakeMonitorControl(wire, "pc", Key);
        var macDdc = new FakeMonitorControl(wire, "mac", macKey) { CanRead = macReads };
        var pcIn = new FakeRoamPlatform();
        var macIn = new FakeRoamPlatform { Platform = "mac" };
        var pc = new TestHost(name: Pc, space: RoamTests.FastSpace(), roam: new RoamOptions { Platform = () => pcIn, Monitors = () => pcDdc });
        var mac = new TestHost(name: Mac, space: RoamTests.FastSpace(), roam: new RoamOptions { Platform = () => macIn, Monitors = () => macDdc });
        pc.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        mac.Core.SpaceEngine.SetSpaceKey(RoamTests.SpaceKey);
        pc.Core.SpaceEngine.RememberPeer(Mac, Mac, "mac", new[] { "127.0.0.1" }, mac.Core.Link.Port);
        mac.Core.SpaceEngine.RememberPeer(Pc, Pc, "windows", new[] { "127.0.0.1" }, pc.Core.Link.Port);
        pc.Core.Roam.SetDisplays(new[] { PcDell });
        mac.Core.Roam.SetDisplays(new[] { MacPanel, MacDell with { Monitor = macKey } });
        Assert.True(await Eventually.TrueAsync(() => pc.Core.Roam.InRoom(Mac) && mac.Core.Roam.InRoom(Pc), TimeSpan.FromSeconds(10)));
        var desk = new SharedDesk { Pc = pc, Mac = mac, PcInput = pcIn, MacInput = macIn, PcDdc = pcDdc, MacDdc = macDdc, Wire = wire };
        desk.Keep();
        return desk;
    }

    static (double, double, double, double) Mm(RoamRect r) => (Math.Round(r.X, 6), Math.Round(r.Y, 6), Math.Round(r.W, 6), Math.Round(r.H, 6));

    static SharedMonitorState? Shared(TestHost h) => h.Core.Roam.SharedMonitors.FirstOrDefault();

    [Fact]
    public async Task Both_computers_find_the_shared_monitor_learn_what_it_shows_and_glue_the_room()
    {
        await using var d = await SharedDeskAsync();
        // The PC reads VGA 1 (its own input): shown. The Mac can't read: it says null, so the PC is shown — on both.
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        var s = Shared(d.Pc)!;
        Assert.Equal(("DELL P2419H", Key), (s.Name, s.Key));
        Assert.Equal(Mac, s.Next);
        Assert.Equal("Showing this PC · VGA 1", s.Status);
        Assert.Equal($"Choose which input {Mac} uses", s.Hint); // the Mac reports no input yet
        Assert.Equal((MonitorInputs.Vga1, (bool?)true), d.Pc.Core.Roam.MonitorState(Key));
        Assert.Equal($"Showing {Pc} · VGA 1", Shared(d.Mac)!.Status);

        // Glued: the PC's copy sits exactly on the Mac's copy (the higher id, "Office PC", moved).
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.RoomLayout is { } a && d.Mac.Core.Roam.RoomLayout is { } b && a.SamePlaces(b)));
        var map = d.Pc.Core.Roam.Room.Map;
        Assert.Equal(Mm(map.Find(Mac, MacDell.Id)!.Mm), Mm(map.Find(Pc, PcDell.Id)!.Mm));

        // The Mac's copy is dark: left out of the PC's portals; the MacBook's right edge leads straight onto the PC's Dell.
        var live = d.Pc.Core.Roam.ActiveRoom;
        Assert.Null(live.Find(Mac, MacDell.Id));
        Assert.NotNull(live.Find(Pc, PcDell.Id));
        Assert.Contains(live.Portals, p => p.FromComputer == Pc && p.Side == RoamSide.Left && p.ToScreen == MacPanel.Id);
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Core.Roam.ActiveRoom.Find(Mac, MacDell.Id) is null));
        // On the PC its own screen isn't dark: moving mid-screen stays here.
        d.PcInput.Raise(RoamInput.Pointer(960, 540, false));
        Assert.Equal(RoamMode.Home, d.Pc.Core.Roam.Mode);
    }

    [Fact]
    public void Screens_that_touch_in_macOS_touch_in_the_room_whatever_their_points_measure()
    {
        // Haitham's desk on 2026-12-24 (the same numbers in the Mac's MonitorLogicTests).
        RoomScreenSpec retina = new("r", "Retina", 0, 0, 1728, 1117, 344, 223, BuiltIn: true), shared = new("l", "L24-4e", -1920, 37, 1920, 1080, 530, 301);
        var mm = RoomGeometry.LocalMm([retina, shared]);
        Assert.Equal(new RoamRect(0, 0, 344, 223), mm[0]);
        Assert.Equal(new RoamRect(-530, -78, 530, 301), mm[1]); // left of it, the lower edges in line
        var above = RoomGeometry.LocalMm([retina, shared with { X = 0, Y = -1080 }]);
        Assert.Equal(new RoamRect(0, -301, 530, 301), above[1]);
        var far = RoomGeometry.LocalMm([retina, shared with { X = 3000 }]); // touches nothing: as it was
        Assert.Equal(3000 * 344 / 1728.0, far[1].X, 6);
    }

    [Fact]
    public void One_odd_answer_is_nothing_and_a_hand_on_the_button_is_noticed_once()
    {
        var w = new MonitorWatch();
        Assert.Equal([MonitorWatch.Take.Use, MonitorWatch.Take.Use], new[] { w.Read("k", 0x11), w.Read("k", 0x11) });
        Assert.Equal([MonitorWatch.Take.Again, MonitorWatch.Take.Use], new[] { w.Read("k", 0x41), w.Read("k", 0x01) });
        Assert.Equal([MonitorWatch.Take.Again, MonitorWatch.Take.Use, MonitorWatch.Take.Again], new[] { w.Read("k", 0x11), w.Read("k", 0x01), w.Read("k", 0x11) });
        Assert.Equal([MonitorWatch.Take.Ignore, MonitorWatch.Take.Ignore, MonitorWatch.Take.Use], new[] { w.Read("k", null), w.Read("k", null), w.Read("k", null) });
        Assert.False(w.Turned("k", Mac, null));
        Assert.False(w.Turned("k", Mac, null));
        Assert.True(w.Turned("k", Pc, null));
        Assert.False(w.Turned("k", Pc, null));
        Assert.False(w.Turned("k", null, null));
        Assert.True(w.Turned("k", Mac, TimeSpan.FromMinutes(1)));
        Assert.False(w.Turned("k", Pc, TimeSpan.FromSeconds(3))); // H.I.B switched it itself
    }

    [Fact]
    public async Task The_monitors_own_button_takes_this_pc_s_mouse_along_and_back()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        d.Pc.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        var told = new System.Collections.Concurrent.ConcurrentQueue<MonitorNews>();
        d.Pc.Core.Roam.MonitorTold += told.Enqueue;
        d.PcInput.Raise(RoamInput.Pointer(960, 540, false)); // this PC's own mouse is in use
        d.Wire.Input = MonitorInputs.Hdmi1;                  // someone presses the monitor's button
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.Mode == RoamMode.Away));
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Core.Roam.ControlledById == Pc && d.MacInput.Moves.Count > 0));
        Assert.Equal((2 * 2472.0, 2 * 540.0), d.MacInput.Moves[0]);
        Assert.True(await Eventually.TrueAsync(() => told.Any(n => n.Turn == MonitorTurn.Done)));
        Assert.Empty(d.Wire.Writes); // nobody switched it back
        d.Wire.Input = MonitorInputs.Vga1;
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.Mode == RoamMode.Home));
        Assert.Empty(d.Wire.Writes);
    }

    [Fact]
    public void Of_two_switches_that_cross_the_same_one_gives_way_everywhere()
    {
        MonitorSwitch a = new(Key, Mac, 1000), b = new(Key, Pc, 1004), tie = new(Key, Pc, 1000);
        var now = TimeSpan.FromMilliseconds(5);
        Assert.True(MonitorLogic.GivesWay(a, b, now));
        Assert.False(MonitorLogic.GivesWay(b, a, now));
        Assert.True(MonitorLogic.GivesWay(a, tie, now) ^ MonitorLogic.GivesWay(tie, a, now));
        Assert.False(MonitorLogic.GivesWay(a, b, TimeSpan.FromSeconds(3))); // a slower clock still has a say
    }

    [Fact]
    public async Task Both_switch_at_the_same_moment_and_end_up_agreeing()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        d.Mac.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)!.Copy(Mac)!.Input == MonitorInputs.Hdmi1));
        for (var i = 0; i < 4; i++)
        {
            d.Mac.Core.Roam.SwitchMonitor(Key, Mac);
            d.Pc.Core.Roam.SwitchMonitor(Key, Pc);
            Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows is { } s && Shared(d.Mac)?.Shows == s
                && d.Wire.Input == (s == Pc ? MonitorInputs.Vga1 : MonitorInputs.Hdmi1), TimeSpan.FromSeconds(10)));
            await Task.Delay(700, TestContext.Current.CancellationToken);
            Assert.Equal(Shared(d.Pc)!.Shows, Shared(d.Mac)!.Shows);
        }
    }

    [Fact]
    public async Task A_command_the_monitor_lost_is_sent_once_more()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        d.Pc.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        d.Pc.Core.Roam.SwitchMonitor(Key, Mac);
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 1));
        d.Wire.Input = MonitorInputs.Vga1; // it stayed where it was
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 2 && d.Wire.Input == MonitorInputs.Hdmi1, TimeSpan.FromSeconds(10)));
        Assert.Equal(Mac, Shared(d.Pc)!.Shows);
    }

    [Fact]
    public async Task Switching_is_told_at_once_and_when_it_is_done()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        var told = new System.Collections.Concurrent.ConcurrentQueue<MonitorNews>();
        d.Pc.Core.Roam.MonitorTold += told.Enqueue;
        d.Pc.Core.Roam.SwitchMonitor(Key, Mac); // nobody knows its input yet
        Assert.True(await Eventually.TrueAsync(() => told.Any(n => n.Turn == MonitorTurn.Failed && n.Text.Contains("plugged into"))));
        told.Clear();
        d.Pc.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        d.Pc.Core.Roam.SwitchMonitor(Key, Pc);
        d.Pc.Core.Roam.SwitchMonitor(Key, Mac);
        Assert.True(await Eventually.TrueAsync(() => told.Any(n => n.Turn == MonitorTurn.Working && n.Text.StartsWith("Switching to ") && n.Screen == PcDell.Id)));
        Assert.True(await Eventually.TrueAsync(() => told.LastOrDefault() is { Turn: MonitorTurn.Done }, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Unknown_behaves_as_before_nothing_is_dark()
    {
        // Nobody can read and nobody switched: unknown.
        await using var d = await SharedDeskAsync();
        d.PcDdc.CanRead = false;
        d.Pc.Core.Roam.RefreshMonitors();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows is null && Shared(d.Mac)?.Shows is null));
        Assert.Equal("Can't tell which computer it shows", Shared(d.Pc)!.Status);
        var live = d.Pc.Core.Roam.ActiveRoom;
        Assert.NotNull(live.Find(Mac, MacDell.Id));
        Assert.NotNull(live.Find(Pc, PcDell.Id));
        d.PcInput.Raise(RoamInput.Pointer(960, 540, false));
        Assert.Equal(RoamMode.Home, d.Pc.Core.Roam.Mode);
    }

    [Fact]
    public async Task A_switch_writes_the_input_on_every_computer_and_the_cursor_goes_with_it()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        // The Mac's input isn't known: the user picks it in the Room ("Haitham’s MacBook uses: HDMI 1").
        d.Pc.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        Assert.Null(Shared(d.Pc)!.Hint);
        var changed = 0;
        d.Pc.Core.Roam.MonitorStateChanged += () => Interlocked.Increment(ref changed);

        // "Show Haitham’s MacBook" on the PC: it writes HDMI 1 itself and tells the Mac (which can't, not knowing its own input).
        d.Pc.Core.Roam.SwitchMonitor(Key, Mac);
        Assert.Equal(Mac, Shared(d.Pc)!.Shows); // at once, no waiting for a read
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 1));
        Assert.Equal(("pc", MonitorInputs.Hdmi1), (d.Wire.Writes[0].Who, d.Wire.Writes[0].Value));
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Mac)?.Shows == Mac));
        // The Mac has never read the monitor (no DDC there): it says shown = the newest switch went to it.
        Assert.True(d.Mac.Core.Roam.MonitorState(Key).Shown);
        Assert.Equal((MonitorInputs.Vga1, (bool?)false), d.Pc.Core.Roam.MonitorState(Key));
        Assert.True(changed > 0);
        // The cursor went with it: to the centre of the Dell on the Mac (1512 + 960, 540 points × 2).
        Assert.Equal(RoamMode.Away, d.Pc.Core.Roam.Mode);
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Core.Roam.ControlledById == Pc && d.MacInput.Moves.Count > 0));
        Assert.Equal((2 * 2472.0, 2 * 540.0), d.MacInput.Moves[0]);
        // The confirming read 2 s later: HDMI 1 is the Mac's, so this PC still isn't shown.
        await Task.Delay(2300);
        Assert.True(d.PcDdc.Reads >= 2);
        Assert.Equal(Mac, Shared(d.Pc)!.Shows);

        // The Mac learns its own input (its picker), then Ctrl+Alt+Shift+M on the PC's keyboard switches back: both write VGA 1
        // (at most once per 500 ms each) and the cursor comes home to the centre of the monitor.
        d.Mac.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)!.Copy(Mac)!.Input == MonitorInputs.Hdmi1));
        d.PcInput.Raise(RoamInput.Hot(RoamHotkey.MonitorSwitch));
        Assert.Equal(Pc, Shared(d.Pc)!.Shows);
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.Mode == RoamMode.Home && d.Mac.Core.Roam.ControlledById is null));
        Assert.Equal((960.0, 540.0), d.PcInput.Unparked);
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 3));
        var writes = d.Wire.Writes;
        Assert.Contains(writes.Skip(1), w => w.Who == "pc" && w.Value == MonitorInputs.Vga1);
        Assert.Contains(writes.Skip(1), w => w.Who == "mac" && w.Value == MonitorInputs.Vga1);
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Mac)?.Shows == Pc));
        Assert.Equal(MonitorInputs.Vga1, d.Wire.Input);
    }

    [Fact]
    public async Task A_read_before_the_other_computer_said_its_input_doesn_t_take_that_input_for_this_pc_s()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        // The monitor is on the Mac's input already, and this PC reads it before the Mac has said which input it uses.
        d.Wire.Input = MonitorInputs.Hdmi1;
        d.Pc.Core.Roam.RefreshMonitors();
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.MonitorState(Key).Input == MonitorInputs.Hdmi1));
        d.Mac.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.MonitorState(Key).Input == MonitorInputs.Vga1));
        // So it still finds its way back to this PC.
        d.Mac.Core.Roam.SwitchMonitor(Key, Mac);
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Mac));
        d.Pc.Core.Roam.SwitchMonitor(Key, Pc);
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Input == MonitorInputs.Vga1));
    }

    [Fact]
    public async Task The_pc_s_mouse_and_keyboard_go_where_the_monitor_shows_and_a_jump_home_switches_it_back()
    {
        await using var d = await SharedDeskAsync();
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Pc && Shared(d.Mac)?.Shows == Pc));
        // The user switches it on the Mac (its own input chosen there): both write HDMI 1; the PC's only screen is dark now.
        d.Mac.Core.Roam.SetMonitorInput(Key, Mac, MonitorInputs.Hdmi1);
        d.Mac.Core.Roam.SwitchMonitor(Key, Mac);
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Pc)?.Shows == Mac));
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Count == 2));
        Assert.All(d.Wire.Writes, w => Assert.Equal(MonitorInputs.Hdmi1, w.Value));
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.StatusFor(Mac)!.Status.StartsWith("The monitor shows")));
        Assert.Null(d.Pc.Core.Roam.ActiveRoom.Find(Pc, PcDell.Id)); // left out of the portals
        Assert.Equal(RoamMode.Home, d.Pc.Core.Roam.Mode);

        // This PC's own mouse moves: it crosses at once onto the Mac, at the same point of the Dell (1512 + 480, 270 points × 2).
        d.PcInput.Raise(RoamInput.Pointer(480, 270, false));
        Assert.Equal(RoamMode.Away, d.Pc.Core.Roam.Mode);
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Core.Roam.ControlledById == Pc && d.MacInput.Moves.Count > 0));
        Assert.Equal((2 * 1992.0, 2 * 270.0), d.MacInput.Moves[0]);
        // The Mac's own mouse takes it back; then this PC's keyboard is used — it crosses again (every screen here is dark).
        d.MacInput.Raise(RoamInput.Physical());
        Assert.True(await Eventually.TrueAsync(() => d.Pc.Core.Roam.Mode == RoamMode.Home));
        d.PcInput.Raise(RoamInput.Physical());
        Assert.Equal(RoamMode.Away, d.Pc.Core.Roam.Mode);

        // A jump home (Ctrl+Alt+Shift+→ towards the PC's group) arrives on a computer with no screen shown: the monitor follows.
        Assert.True(await Eventually.TrueAsync(() => d.Mac.Core.Roam.ControlledById == Pc));
        d.PcInput.Raise(RoamInput.Hot(RoamHotkey.JumpRight));
        Assert.Equal(RoamMode.Home, d.Pc.Core.Roam.Mode);
        Assert.Equal(Pc, Shared(d.Pc)!.Shows);
        Assert.True(await Eventually.TrueAsync(() => d.Wire.Writes.Any(w => w.Value == MonitorInputs.Vga1)));
        Assert.True(await Eventually.TrueAsync(() => Shared(d.Mac)?.Shows == Pc));

        // Off: a jump to the dark computer no longer switches it.
        d.Pc.Core.Roam.SetMonitorFollows(false);
        Assert.False(d.Pc.Core.Roam.Options.MonitorFollows);
    }

    [Fact]
    public void A_flagged_input_reads_as_the_standard_one()
    {
        // A Lenovo L24e on the user's desk reads 0x41 while it shows VGA 1 (real hardware, 2026-12-21).
        Assert.Equal(0x01, MonitorInputs.Low(0x41));
        Assert.Equal(0x11, MonitorInputs.Low(0x51));
        Assert.Equal(0x11, MonitorInputs.Low(0x11));
        Assert.Equal(0x11, MonitorInputs.Low(0x0111));
        Assert.Equal(0x90, MonitorInputs.Low(0x90));
        Assert.Equal(0x60, MonitorInputs.Low(0x60));
    }
}
