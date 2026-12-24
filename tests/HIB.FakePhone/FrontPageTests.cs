using System.Diagnostics;
using HIB.Core.Assistant.Windows;

namespace HIB.FakePhone;

/// <summary>§27 on a real Windows with a real browser. Only on the build machine: nobody's own browser is opened by a test.</summary>
public class FrontPageTests
{
    [Fact]
    public async Task The_page_of_a_real_browser_is_read_from_its_address_bar()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null) return;
        const string edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        Assert.True(File.Exists(edge));
        var profile = Path.Combine(Path.GetTempPath(), "hib-edge-" + Guid.NewGuid().ToString("N")[..8]);
        var page = Path.Combine(profile, "page.html");
        Directory.CreateDirectory(profile);
        // A page with a box of its own to type in: the address must win.
        await File.WriteAllTextAsync(page, "<title>H.I.B test</title><input autofocus value='not.this.one'>", TestContext.Current.CancellationToken);
        foreach (var secret in new[] { false, true })
        {
            var dir = Path.Combine(profile, secret ? "b" : "a");
            using var p = Process.Start(new ProcessStartInfo(edge, $"--user-data-dir=\"{dir}\" --no-first-run --no-default-browser-check {(secret ? "--inprivate " : "")}--new-window \"{new Uri(page).AbsoluteUri}\"") { UseShellExecute = false })!;
            try
            {
                (string Title, string Address)? seen = null;
                Assert.True(await Eventually.TrueAsync(() =>
                {
                    p.Refresh();
                    if (p.MainWindowHandle != 0) seen = FrontPage.LookAsync(p.MainWindowHandle).GetAwaiter().GetResult();
                    return seen?.Address.Contains("page.html") == true;
                }, TimeSpan.FromSeconds(60)), $"saw {seen}");
                Assert.Equal(secret, HIB.Core.Everyday.HandoffRules.IsPrivate(seen!.Value.Title));
            }
            finally { p.Kill(true); }
        }
    }
}
