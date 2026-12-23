using System.Runtime.InteropServices;
using Avalonia.Headless.XUnit;
using HIB.Desk;
using HIB.Views.Desk;

namespace HIB.FakePhone;

/// <summary>When the desk gives up 3D: a software renderer, slow pictures, an error of the driver, resets; and that it doesn't try over and over.</summary>
public class DeskHealthTests
{
    [Theory]
    [InlineData("ANGLE (NVIDIA, NVIDIA GeForce RTX 4080 (0x00002704) Direct3D11 vs_5_0 ps_5_0, D3D11)", false, "NVIDIA GeForce RTX 4080 (0x00002704) Direct3D11 vs_5_0 ps_5_0")]
    [InlineData("ANGLE (Intel, Intel(R) UHD Graphics 770 Direct3D11 vs_5_0 ps_5_0, D3D11-31.0)", false, "Intel(R) UHD Graphics 770 Direct3D11 vs_5_0 ps_5_0")]
    [InlineData("ANGLE (Microsoft, Microsoft Basic Render Driver Direct3D11 vs_5_0 ps_5_0, D3D11)", true, "Microsoft Basic Render Driver Direct3D11 vs_5_0 ps_5_0")]
    [InlineData("Google SwiftShader", true, "Google SwiftShader")]
    [InlineData("llvmpipe (LLVM 17, 256 bits)", true, "llvmpipe (LLVM 17, 256 bits)")]
    [InlineData("Apple M4 Pro", false, "Apple M4 Pro")]
    public void Knows_a_renderer_without_a_graphics_card(string name, bool software, string card)
    {
        Assert.Equal(software, DeskHealth.IsSoftware(name));
        Assert.Equal(card, DeskHealth.Card(name));
    }

    [Fact]
    public void Five_slow_pictures_in_a_row_are_enough_and_a_quick_one_starts_over()
    {
        var s = new SlowFrames();
        for (var i = 0; i < SlowFrames.WarmUp; i++) Assert.False(s.Add(900)); // loading
        for (var i = 0; i < 4; i++) Assert.False(s.Add(41));
        Assert.False(s.Add(12));
        for (var i = 0; i < 4; i++) Assert.False(s.Add(41));
        Assert.True(s.Add(41));
    }

    [Fact]
    public void It_looks_at_every_picture_at_first_then_now_and_then_and_closely_once_one_was_slow()
    {
        var s = new SlowFrames();
        var measured = 0;
        for (var i = 0; i < 660; i++) { var m = s.Measures; if (m) measured++; Assert.False(s.Add(m ? 5 : null)); }
        Assert.Equal(60 + 20, measured);
        while (!s.Measures) s.Add(null);
        var more = 0;
        while (!s.Add(s.Measures ? 60 : null)) more++;
        Assert.Equal(SlowFrames.InARow - 1, more);
    }

    [Fact]
    public void A_reset_is_forgiven_once_in_ten_minutes()
    {
        var t = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        var r = new Resets();
        Assert.True(r.Again(t));
        Assert.False(r.Again(t.AddMinutes(3)));
        Assert.True(r.Again(t.AddMinutes(20)));
    }

    static int _error;
    [UnmanagedCallersOnly] static int Error() { var e = _error; _error = 0; return e; }
    [UnmanagedCallersOnly] static void NothingDrawn(int mode, int count, int type, nint from) => _error = 0x502;
    [UnmanagedCallersOnly] static void ResetWhileDrawing(int mode, int count, int type, nint from) => _error = 0x507;

    [AvaloniaFact]
    public unsafe void An_error_of_the_driver_is_noticed_after_the_picture()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var things = DeskSceneTests.Things(2);
        var scene = new DeskScene();
        scene.Room(new(400, 300), new(10, 10, 380, 280));
        scene.Set(things);
        for (var i = 0; i < 120; i++) scene.Step(1 / 60.0);
        (DeskGlException E, string Card) Draw(nint elements)
        {
            using var p = new MacPainter(n => n switch { "glGetError" => (nint)(delegate* unmanaged<int>)&Error, "glDrawElements" => elements, _ => 0 });
            _error = 0;
            return (Assert.Throws<DeskGlException>(() => p.Draw(scene.Frame(), 400, 300)), p.Card);
        }
        var broken = Draw((nint)(delegate* unmanaged<int, int, int, nint, void>)&NothingDrawn);
        Assert.False(broken.E.Lost);
        Assert.Equal("OpenGL error 0x502", broken.E.Message);
        Assert.NotEmpty(broken.Card);
        Assert.True(Draw((nint)(delegate* unmanaged<int, int, int, nint, void>)&ResetWhileDrawing).E.Lost);
    }

    [AvaloniaFact]
    public async Task Once_given_up_3D_is_not_tried_again_until_the_user_wants_it()
    {
        var made = 0;
        await using var h = await DeskHarness.StartAsync(phone: false, others: false, features: false);
        var was = DeskSurfaces.Override!;
        try
        {
            DeskSurfaces.Override = () => { made++; return was(); };
            ((PaintedSurface)h.Desk.Surface!).Break("the graphics card was reset twice");
            h.Settle(4);
            Assert.IsType<StillDesk>(h.Desk.Surface);
            Assert.Contains(h.Host.Core.LogLines, l => l.EndsWith("[desk] still pictures from here on: the graphics card was reset twice"));
            for (var i = 0; i < 3; i++) { h.Window.Hide(); h.Settle(2); Assert.Null(h.Desk.Surface); h.Window.Show(); h.Settle(2); Assert.IsType<StillDesk>(h.Desk.Surface); }
            Assert.Equal(0, made);
            var row = (HIB.ViewModels.SwitchRow)h.Main.Catalog.Rows(HIB.ViewModels.AreaId.General).SelectMany(g => g.Rows).First(r => r.Id == "flat");
            Assert.False(row.Get());
            Assert.StartsWith("This PC's graphics can't", row.Says!());
            row.Set(true);
            h.Settle(4);
            Assert.True(row.Get());
            Assert.IsType<PaintedSurface>(h.Desk.Surface);
            Assert.Equal(1, made);
        }
        finally { DeskSurfaces.TryAgain(); }
    }
}
