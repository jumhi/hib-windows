using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using HIB.Services;
using HIB.ViewModels;

namespace HIB.FakePhone;

/// <summary>Is there a newer H.I.B: asked for once a day, loaded only on a press, opened only when it is exactly the released file.</summary>
public sealed class UpdatesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hib-tests", "updates-" + Guid.NewGuid().ToString("N")[..8]);
    public UpdatesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    const string Home = "https://github.com/jumhi/hib-windows/releases/download/";
    static readonly byte[] Setup = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("not a real program ", 40_000)));
    static string Sum(byte[] of) => Convert.ToHexStringLower(SHA256.HashData(of));

    static string Json(string tag, string? setup = null, string? sums = null, bool pre = false) => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft = false, prerelease = pre,
        assets = new[] { new { name = "HIB-Windows.zip", browser_download_url = Home + tag + "/HIB-Windows.zip" }, new { name = "H.I.B-Setup.exe", browser_download_url = setup ?? Home + tag + "/H.I.B-Setup.exe" }, new { name = "SHA256SUMS.txt", browser_download_url = sums ?? Home + tag + "/SHA256SUMS.txt" } },
    });

    /// <summary>GitHub, as far as H.I.B needs it.</summary>
    sealed class GitHub : HttpMessageHandler
    {
        public string Release = Json("v2.0.1");
        public string Sums = $"{Sum([1, 2, 3])}  HIB-Windows.zip\n{Sum(Setup)}  H.I.B-Setup.exe\n";
        public byte[] File = Setup;
        public bool Offline;
        public HttpStatusCode Code = HttpStatusCode.OK;
        public readonly List<HttpRequestMessage> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Asked) Asked.Add(r);
            if (Offline) throw new HttpRequestException("no such host");
            HttpContent what = r.RequestUri!.AbsolutePath.EndsWith(".txt") ? new StringContent(Sums) : r.RequestUri.AbsolutePath.EndsWith(".exe") ? new ByteArrayContent(File) : new StringContent(Release);
            return Task.FromResult(new HttpResponseMessage(Code) { Content = what });
        }
    }

    (Updates U, GitHub Hub, DeskStore Store, List<string> Opened) Make(string current = "2.0.0")
    {
        var hub = new GitHub();
        var store = new DeskStore(_dir);
        var opened = new List<string>();
        var u = new Updates(store, null, hub) { Current = Version.Parse(current), Folder = Path.Combine(_dir, "update") };
        u.Open = p => opened.Add($"{Path.GetFileName(p)} {Sum(File.ReadAllBytes(p))}");
        return (u, hub, store, opened);
    }

    [Theory]
    [InlineData("v2.0.1", "2.0.1")]
    [InlineData("2.1", "2.1.0")]
    [InlineData(" V10.0.0 ", "10.0.0")]
    [InlineData("v2.0.1-beta", null)]
    [InlineData("latest", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_tag_is_three_numbers(string? tag, string? version) => Assert.Equal(version, Release.Read(tag)?.ToString());

    [Theory]
    [InlineData("1.13.0", "v2.0.0", true)]
    [InlineData("2.0.0", "v2.0.0", false)]
    [InlineData("2.0.0", "v2.0.1", true)]
    [InlineData("2.9.0", "v2.10.0", true)] // by number, not by letter
    [InlineData("2.0.1", "v2.0.0", false)]
    [InlineData("2.0.0", "v1.99.99", false)]
    public async Task Only_a_newer_one_counts(string current, string tag, bool ready)
    {
        var (u, hub, _, _) = Make(current);
        hub.Release = Json(tag);
        await u.LookAsync();
        Assert.Equal(ready ? tag[1..] : null, u.Ready);
        Assert.Equal(ready ? $"H.I.B {tag[1..]} is ready" : null, u.News);
    }

    [Fact]
    public void A_release_counts_only_with_both_files_from_our_own_page()
    {
        Assert.NotNull(Release.Parse(Json("v2.0.1")));
        Assert.Null(Release.Parse(Json("v2.0.1", pre: true)));
        Assert.Null(Release.Parse(Json("v2.0.1", setup: "https://github.com/somebody/else/releases/download/v2.0.1/H.I.B-Setup.exe")));
        Assert.Null(Release.Parse(Json("v2.0.1", setup: "http://github.com/jumhi/hib-windows/releases/download/v2.0.1/H.I.B-Setup.exe")));
        Assert.Null(Release.Parse(Json("v2.0.1", sums: "https://github.com.evil.example/jumhi/hib-windows/releases/download/v2.0.1/SHA256SUMS.txt")));
        foreach (var odd in new[] { "", "{}", "[]", "null", """{"message":"Not Found"}""", """{"tag_name":"v3.0.0","assets":[]}""", """{"tag_name":3,"assets":{}}""" }) Assert.Null(Release.Parse(odd));
    }

    [Fact]
    public void The_checksum_of_exactly_this_file()
    {
        string a = new('a', 64), b = new('B', 64);
        Assert.Equal(b.ToLowerInvariant(), Release.SumOf($"{a}  HIB-Windows.zip\r\n{b} *H.I.B-Setup.exe\r\n", "H.I.B-Setup.exe"));
        foreach (var bad in new[] { "", $"{a}  Other-H.I.B-Setup.exe", $"{a[1..]}  H.I.B-Setup.exe", $"{new string('x', 64)}  H.I.B-Setup.exe", $"{a}  H.I.B-Setup.exe\n{b}  H.I.B-Setup.exe" }) Assert.Null(Release.SumOf(bad, "H.I.B-Setup.exe"));
    }

    [Fact]
    public async Task It_asks_once_a_day_says_nothing_about_anybody_and_can_be_switched_off()
    {
        var (u, hub, store, opened) = Make();
        var now = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        u.Clock = () => now;
        await u.LookAsync();
        await u.LookAsync();
        now = now.AddHours(23);
        await u.LookAsync();
        var asked = Assert.Single(hub.Asked);
        Assert.Equal("https://api.github.com/repos/jumhi/hib-windows/releases/latest", asked.RequestUri!.ToString());
        Assert.Equal("Accept: application/vnd.github+json|User-Agent: HIB-Windows", string.Join("|", asked.Headers.Select(h => $"{h.Key}: {string.Join(",", h.Value)}").Order()));
        Assert.Null(asked.Content);
        now = now.AddHours(1);
        await u.LookAsync();
        Assert.Equal(2, hub.Asked.Count);
        Assert.Equal(("2.0.1", "2.0.1"), (u.Ready, new Updates(new DeskStore(_dir)) { Current = new(2, 0, 0) }.Ready)); // known after a restart too
        Assert.Empty(opened); // only told
        u.Daily = false;
        now = now.AddDays(9);
        await u.LookAsync();
        Assert.Equal((2, null), (hub.Asked.Count, u.News));
        await u.LookAsync(asked: true);
        Assert.Equal(3, hub.Asked.Count);
        now = now.AddYears(-3); // a clock set back
        u.Daily = true;
        await u.LookAsync();
        Assert.Equal(4, hub.Asked.Count);
    }

    [Fact]
    public async Task Offline_it_is_quiet_unless_asked()
    {
        var (u, hub, _, _) = Make();
        hub.Offline = true;
        await u.LookAsync();
        Assert.Equal((null, null, null), (u.Says, u.News, u.Ready));
        await u.LookAsync(asked: true);
        Assert.Equal(("Couldn't reach GitHub. Try again later", null), (u.Says, u.News));
        hub.Offline = false;
        await u.LookAsync(); // it hadn't got through: today's look is still to come
        Assert.Equal("2.0.1", u.Ready);
        hub.Release = Json("v2.0.0");
        await u.LookAsync(asked: true);
        Assert.Equal(("You have the newest one", null), (u.Says, u.Ready));
    }

    [Fact]
    public async Task Update_opens_exactly_the_released_file()
    {
        var (u, hub, _, opened) = Make();
        await u.LookAsync();
        var said = new List<string?>();
        u.Changed += () => said.Add(u.News);
        await u.UpdateAsync();
        Assert.Equal([$"H.I.B-Setup.exe {Sum(Setup)}"], opened);
        Assert.Contains("Getting H.I.B 2.0.1, 100%", said);
        Assert.False(u.Busy);
    }

    [Fact]
    public async Task Anything_else_is_thrown_away_and_never_opened()
    {
        var (u, hub, _, opened) = Make();
        await u.LookAsync();
        hub.File = [.. Setup[..^1], 0];
        await u.UpdateAsync();
        Assert.StartsWith("The update arrived damaged", u.News);
        Assert.False(Directory.Exists(u.Folder));
        (hub.File, hub.Sums) = (Setup, "nothing here");
        await u.UpdateAsync();
        Assert.StartsWith("This update has no checksum", u.News);
        hub.Offline = true;
        await u.UpdateAsync();
        Assert.StartsWith("The update couldn't be loaded", u.News);
        Assert.Empty(opened);
        Assert.Equal("2.0.1", u.Ready); // it can be tried again
    }

    [AvaloniaFact]
    public async Task One_line_in_Settings_and_one_on_the_desk()
    {
        await using var h = await DeskHarness.StartAsync(phone: false, others: false, features: false, moving: true); // a desk that can't draw has news of its own
        var (u, _, _, opened) = Make();
        (h.Controller.Updates.Current, h.Controller.Updates.Open) = (new(9, 0, 0), _ => Assert.Fail("opened"));
        PressRow Row() => h.Main.Catalog.Rows(AreaId.General).SelectMany(g => g.Rows).OfType<PressRow>().Single(r => r.Id == "update");
        Assert.Equal(("Check now", "You have " + HIB.Core.Install.InstallLayout.AppVersion), (Row().Label, Row().Hint));
        h.Controller.Updates = u;
        await u.LookAsync();
        h.Go("s.general");
        Assert.Equal(("Update", "H.I.B 2.0.1 is ready"), (Row().Label, Row().Hint));
        Assert.Contains("H.I.B 2.0.1 is ready", h.Texts());
        Assert.False(h.Main.HasNews); // not everywhere
        h.Go("desk");
        Assert.Equal(("H.I.B 2.0.1 is ready", "Update"), (h.Main.News, h.Main.NewsButton));
        h.Shot("update-desk");
        Assert.Empty(opened);
        h.Main.RunNewsCommand.Execute(null);
        await RoamUiTests.PumpUntil(() => opened.Count > 0, 5000);
        Assert.Single(opened);
        ((SwitchRow)h.Main.Catalog.Rows(AreaId.General).SelectMany(g => g.Rows).Single(r => r.Id == "updates")).IsOn = false;
        h.Go("s.general");
        h.Shot("update-settings");
        h.Go("desk");
        Assert.False(h.Main.HasNews);
    }
}
