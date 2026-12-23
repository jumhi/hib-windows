using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using HIB.Core;
using HIB.Core.Pairing;
using HIB.Features;
using HIB.Services;

namespace HIB.FakePhone;

/// <summary>A settings file that can't be read must not cost the user the phone: the key is never made anew without asking.</summary>
public class SettingsKeptTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hib-tests", "kept-" + Guid.NewGuid().ToString("N")[..8]);
    readonly TimeSpan _was = SafeFile.Patience;
    string File_ => Path.Combine(_dir, "hib-desktop.json");
    string Copy => Path.Combine(_dir, "hib-desktop.last.json");

    public SettingsKeptTests() { Directory.CreateDirectory(_dir); SafeFile.Patience = TimeSpan.FromMilliseconds(150); }
    public void Dispose() { SafeFile.Patience = _was; try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData("")]                                  // a power cut
    [InlineData("\0\0\0\0")]
    [InlineData("{\"EncryptionKey\":\"abc")]          // half of it
    [InlineData("{\"EncryptionKey\":\"not a key\"}")]
    [InlineData("{}")]
    [InlineData(null)]                                // gone
    public void A_broken_file_is_mended_from_its_last_good_copy(string? broken)
    {
        var a = AppSettings.Load(_dir);
        a.ToastSeconds = 9;
        a.Save();
        if (broken is null) File.Delete(File_); else File.WriteAllText(File_, broken);
        var b = AppSettings.Load(_dir);
        Assert.Equal((a.EncryptionKey, a.StableId, 9, true, false), (b.EncryptionKey, b.StableId, b.ToastSeconds, b.FromCopy, b.Lost));
        if (broken is not null) Assert.Equal(broken, File.ReadAllText(File_ + ".bak"));
        var c = AppSettings.Load(_dir); // and it's whole again
        Assert.Equal((a.EncryptionKey, false), (c.EncryptionKey, c.FromCopy));
    }

    [Fact]
    public void Without_a_copy_nothing_is_written_until_the_user_decides()
    {
        File.WriteAllText(File_, "{\"EncryptionKey\":\"abc");
        var a = AppSettings.Load(_dir);
        Assert.True(a.Lost);
        a.ToastSeconds = 9;
        a.Save();
        Assert.Equal("{\"EncryptionKey\":\"abc", File.ReadAllText(File_));
        Assert.False(File.Exists(Copy));
        Assert.NotEqual(a.EncryptionKey, AppSettings.Load(_dir).EncryptionKey); // only made up

        // What Setup kept before the last update helps too.
        var kept = Path.Combine(_dir, "before.json");
        var old = AppSettings.Load(Path.Combine(_dir, "old"));
        File.Copy(old.FilePath, kept);
        Assert.Equal((old.EncryptionKey, false), (AppSettings.Load(_dir, kept) is var k ? k.EncryptionKey : null, k.Lost));

        File.WriteAllText(File_, "broken");
        File.Delete(Copy);
        var b = AppSettings.Load(_dir);
        Assert.True(b.Lost);
        b.ResetKey(); // "Start over"
        Assert.Equal((b.EncryptionKey, false), (AppSettings.Load(_dir) is var n ? n.EncryptionKey : null, n.Lost));
        Assert.Equal("broken", File.ReadAllText(File_ + ".bak"));
    }

    [Fact]
    public void A_file_somebody_has_open_is_waited_for_and_never_written_over()
    {
        if (OperatingSystem.IsWindows()) return; // there it's a sharing lock; here the rights stand for it
        var a = AppSettings.Load(_dir);
        void Lock(bool on) => File.SetUnixFileMode(File_, on ? UnixFileMode.None : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        SafeFile.Patience = TimeSpan.FromSeconds(10);
        Lock(true);
        using (new Timer(_ => Lock(false), null, 400, Timeout.Infinite))
            Assert.Equal((a.EncryptionKey, false), (AppSettings.Load(_dir) is var w ? w.EncryptionKey : null, w.FromCopy));

        SafeFile.Patience = TimeSpan.FromMilliseconds(150);
        Lock(true);
        var b = AppSettings.Load(_dir);
        Assert.Equal((a.EncryptionKey, true, false), (b.EncryptionKey, b.FromCopy, b.Lost));
        File.Delete(Copy);
        // An older one from before the update isn't put in the place of one that's only busy.
        var older = Path.Combine(_dir, "older.json");
        File.Copy(AppSettings.Load(Path.Combine(_dir, "old")).FilePath, older);
        Assert.True(AppSettings.Load(_dir, older).Lost);
        Lock(false);
        Assert.Equal((a.EncryptionKey, false), (AppSettings.Load(_dir) is var c ? c.EncryptionKey : null, c.Lost));
    }

    [Fact]
    public void The_other_settings_file_is_kept_the_same_way()
    {
        var path = Path.Combine(_dir, "features.json");
        new HIB.Features.Abstractions.JsonFileSettingsStore(path).Set("a", 5);
        Assert.Equal(5, new HIB.Features.Abstractions.JsonFileSettingsStore(path).Get<int>("a"));
        File.WriteAllText(path, "");
        Assert.Equal(5, new HIB.Features.Abstractions.JsonFileSettingsStore(path).Get<int>("a"));
    }

    [AvaloniaFact]
    public async Task Lost_settings_are_said_and_nothing_connects()
    {
        await using var h = await DeskHarness.StartAsync(phone: false, others: false, features: false, before: dir => File.WriteAllText(Path.Combine(dir, "hib-desktop.json"), "broken"));
        Assert.True(h.Host.Core.Settings.Lost);
        Assert.Contains(h.Host.Core.LogLines, l => l.Contains("nothing is connected and nothing is saved"));
        h.Main.Say("Something else");
        Assert.Equal(("Your settings can't be read, so nothing is connected", "What now?"), (h.Main.News, h.Main.NewsButton));
        var w = new LostSettingsWindow(h.Host.Core);
        w.Show();
        h.Settle(2);
        var buttons = w.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(["Try again", "Start over", "Later"], buttons.Select(b => b.Content as string));
        if (Environment.GetEnvironmentVariable("HIB_SCREENSHOT_DIR") is { } shots) Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)!.Save(Path.Combine(shots, "lost-settings.png"));
        buttons[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(w.IsVisible);
        Assert.True(h.Host.Core.Settings.Lost);
    }
}
