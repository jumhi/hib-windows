using System.Text.Json;
using System.Text.Json.Nodes;
using HIB.Core.Assistant;
using HIB.Features.PhoneAgent;

namespace HIB.FakePhone;

/// <summary>Scripts the assistant writes (docs/SPACE.md §37.1). The fence is tried for real where there is one: on Windows.</summary>
public class ScriptTests : IDisposable
{
    readonly FakeFiles _disk = new();
    readonly AssistantWork _work;
    public ScriptTests()
    {
        foreach (var d in new[] { "desktop", "documents", "downloads", "pictures" }) Directory.CreateDirectory(Path.Combine(_disk.Root, d));
        _work = new AssistantWork(_disk, new AssistantFiles(_disk));
    }
    public void Dispose() => _disk.Dispose();
    Task<JsonObject> Do(string op, object fields, CancellationToken ct = default) => _work.DoAsync(op, JsonSerializer.SerializeToElement(fields), ct);
    static bool Ok(JsonObject o) => o["ok"]!.GetValue<bool>();
    static string S(JsonObject o, string k = "text") => o[k]?.GetValue<string>() ?? "";
    string At(params string[] p) => Path.Combine([_disk.Root, .. p]);

    sealed class Pretend : IScriptFence
    {
        public (string Lang, string Code, string Input, string[] Folders) Got;
        public ScriptEnd End = new(0, "hello");
        public string? Program(string language) => language == "python" ? null : "x";
        public Task<ScriptEnd> RunAsync(string language, string code, string input, IReadOnlyDictionary<string, string> folders, CancellationToken ct) { Got = (language, code, input, [.. folders.Keys]); return Task.FromResult(End); }
    }

    [Theory]
    [InlineData("powershell", "Get-ChildItem $env:DOWNLOADS | Measure-Object", true)]
    [InlineData("powershell", "Start-Process notepad", false)]
    [InlineData("powershell", "ie`x 'a'", false)]
    [InlineData("powershell", "irm example.com", false)]
    [InlineData("powershell", "Set-ItemProperty HKCU:\\Software\\x y 1", false)]
    [InlineData("powershell", "gc $env:DOCUMENTS\\bank.kdbx", false)]
    [InlineData("python", "import requests", false)]
    [InlineData("python", "import os\nprint(len(os.listdir('.')))", true)]
    [InlineData("shell", "ls", false)]
    [InlineData("powershell", "  ", false)]
    [InlineData("powershell", "Stop H.I.B", false)]
    public void What_a_script_may_contain(string lang, string code, bool may) => Assert.Equal(may, ScriptRules.No(lang, code) is null);

    [Fact]
    public async Task It_runs_with_only_the_users_folders_and_says_how_it_went()
    {
        var f = new Pretend();
        _work.Fence = f;
        var r = await Do("script", new { lang = "powershell", code = "'hi'", arg = "x y" });
        Assert.Equal("hello", S(r));
        Assert.Equal("x y", f.Got.Input);
        Assert.Equal(["Desktop", "Documents", "Downloads", "Pictures"], f.Got.Folders.Order());
        f.End = new(1, "boom");
        Assert.Contains("It failed: boom", S(await Do("script", new { lang = "powershell", code = "'hi'" })));
        f.End = new(1, "", Late: true);
        Assert.Contains("longer than a minute", S(await Do("script", new { lang = "powershell", code = "'hi'" })));
        Assert.Contains("no Python", S(await Do("script", new { lang = "python", code = "print(1)" })));
        _work.Fence = null;
        Assert.False(Ok(await Do("script", new { lang = "powershell", code = "'hi'" })));
    }

    [Fact]
    public async Task Scripts_are_kept_changed_found_and_thrown_away()
    {
        Assert.Empty((JsonArray)(await Do("shelf", new { @do = "list" }))["scripts"]!);
        var r = await Do("shelf", new { @do = "keep", name = "Sort my downloads", lang = "powershell", code = "'one'", about = "Sorts\nthem for H.I.B" });
        Assert.Equal("Sort my downloads.ps1", S(r, "name"));
        Assert.False(r["changed"]!.GetValue<bool>());
        r = await Do("shelf", new { @do = "keep", name = "sort my downloads.ps1", lang = "powershell", code = "'two é'", about = "Sorts better" });
        Assert.True(Ok(r) && r["changed"]!.GetValue<bool>());
        Assert.Single(_disk.Thrown);
        var l = (JsonArray)(await Do("shelf", new { @do = "list" }))["scripts"]!;
        Assert.Equal("Sorts better", S((JsonObject)l.Single()!, "about"));
        r = await Do("shelf", new { @do = "read", name = "sort" });
        Assert.Equal("powershell", S(r, "lang"));
        Assert.Contains("'two é'", S(r, "code"));
        Assert.Null(ScriptRules.No("powershell", S(r, "code"))); // its own first line never keeps it from running
        Assert.Contains("No single", S(await Do("shelf", new { @do = "read", name = "holiday" })));
        Assert.False(Ok(await Do("shelf", new { @do = "keep", name = "bad", lang = "powershell", code = "iex $x", about = "" })));
        Assert.True(Ok(await Do("shelf", new { @do = "remove", name = "Sort my downloads" })));
        Assert.Empty((JsonArray)(await Do("shelf", new { @do = "list" }))["scripts"]!);
    }

    [Fact]
    public async Task The_fence_holds()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(At("downloads", "a.txt"), "milk");
        var outside = Path.Combine(Path.GetTempPath(), "hib-outside-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "never");
        Environment.SetEnvironmentVariable("HIB_TEST_KEY", "never");
        try
        {
            async Task<JsonObject> Run(string code, string arg = "", string lang = "powershell") => await Do("script", new { lang, code, arg });
            var r = await Run("param($w) \"$w \" + (Get-Content $env:DOWNLOADS\\a.txt) + ' é قهوة'", "two words \"q\"");
            Assert.True(Ok(r), S(r));
            Assert.Contains("two words \"q\" milk é قهوة", S(r));
            // It works in the user's folders…
            r = await Run("New-Item -ItemType Directory $env:DOWNLOADS\\Lists | Out-Null; Move-Item $env:DOWNLOADS\\a.txt $env:DOWNLOADS\\Lists; Set-Content $env:DESKTOP\\b.txt 'eggs'; (Get-ChildItem $env:DOWNLOADS -Recurse).Count");
            Assert.True(Ok(r), S(r));
            Assert.True(File.Exists(At("downloads", "Lists", "a.txt")));
            Assert.Contains("eggs", File.ReadAllText(At("desktop", "b.txt")));
            // …and nowhere else.
            r = await Run($"Get-Content '{outside}\\secret.txt'");
            Assert.False(Ok(r), S(r));
            Assert.DoesNotContain("never", S(r));
            Assert.False(Ok(await Run($"Set-Content '{outside}\\new.txt' 'x'")));
            Assert.False(File.Exists(Path.Combine(outside, "new.txt")));
            r = await Run("Get-ChildItem Env: | Out-String");
            Assert.DoesNotContain("HIB_TEST_KEY", S(r));
            // No internet, not even this PC itself.
            var here = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            here.Start();
            var port = ((System.Net.IPEndPoint)here.LocalEndpoint).Port;
            r = await Run($"$n='Net.Sock'+'ets.TcpClient'; $c=New-Object $n; try {{ $c.Connect('127.0.0.1',{port}); 'through' }} catch {{ 'shut' }}");
            here.Stop();
            Assert.Contains("shut", S(r));
            // The registry of the user stays as it is.
            r = await Run("$k=[Microsoft.Win32.Registry]::CurrentUser; try { $k.CreateSubKey('Software\\HibFenceTest') | Out-Null; 'made' } catch { 'shut' }");
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\HibFenceTest")) Assert.Null(k);
            // Nothing can be left behind that PowerShell would run by itself.
            await Run("New-Item -ItemType Directory $env:DOCUMENTS\\WindowsPowerShell | Out-Null; Set-Content $env:DOCUMENTS\\WindowsPowerShell\\x.ps1 'x'");
            Assert.False(Directory.Exists(At("documents", "WindowsPowerShell")));
            Assert.Contains("It failed", S(await Run("throw 'no milk'")));
            // Stop ends it, and everything it started.
            using var cts = new CancellationTokenSource(1500);
            var t0 = DateTime.UtcNow;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Do("script", new { lang = "powershell", code = "Start-Sleep 50" }, cts.Token));
            Assert.True(DateTime.UtcNow - t0 < TimeSpan.FromSeconds(15));
            // A minute is enough; here a moment.
            _work.Fence = new ScriptFence { Limit = TimeSpan.FromSeconds(2) };
            Assert.Contains("longer than a minute", S(await Run("Start-Sleep 50")));
        }
        finally { Directory.Delete(outside, true); }
    }
}
