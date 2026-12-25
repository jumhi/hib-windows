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
    [InlineData("javascript", "const d = process.env.DOWNLOADS; console.log(require('fs').readdirSync(d).length)", true)] // where it finds the folders
    [InlineData("javascript", "require('fs').readFileSync(process.env.DOCUMENTS + '/site/.env', 'utf8')", false)]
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

    const string Shut = "never";
    Dictionary<string, string> Folders => new() { ["Desktop"] = At("desktop"), ["Documents"] = At("documents"), ["Downloads"] = At("downloads") };
    /// <summary>A folder of the user's that no script was given, with something in it.</summary>
    static string Outside()
    {
        var at = Path.Combine(Path.GetTempPath(), "hib-outside-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(at);
        File.WriteAllText(Path.Combine(at, "secret.txt"), Shut);
        return at;
    }

    /// <summary>The wall itself, with the plain command line: files, the internet, the registry, H.I.B's surroundings, time and Stop.</summary>
    [Fact]
    public void The_wall_holds()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The fence is Windows' own");
        if (!OperatingSystem.IsWindows()) return;
        var fence = new ScriptFence { Limit = TimeSpan.FromSeconds(20) };
        var outside = Outside();
        File.WriteAllText(At("downloads", "a.txt"), "milk");
        Environment.SetEnvironmentVariable("HIB_TEST_KEY", Shut);
        var here = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        here.Start();
        try
        {
            #pragma warning disable CA1416 // only reached on Windows
            ScriptEnd Go(string line) => fence.Try(line, Folders);
#pragma warning restore CA1416
            // In the user's folders it reads, finds, writes and changes, also what was there before… (The old copy, move and del look through
            // every folder above first, and those are shut; PowerShell and Python don't.)
            var r = Go("type %DOWNLOADS%\\a.txt & echo more>>%DOWNLOADS%\\a.txt & md %DOWNLOADS%\\Lists & echo eggs>%DOWNLOADS%\\Lists\\b.txt & findstr /m milk %DOWNLOADS%\\*.txt");
            Assert.True(r.Exit == 0 && r.Text.Contains("milk") && r.Text.Contains("a.txt"), $"0x{r.Exit:X} {r.Text}");
            Assert.Contains("more", File.ReadAllText(At("downloads", "a.txt")));
            Assert.Contains("eggs", File.ReadAllText(At("downloads", "Lists", "b.txt")));
            // …and nowhere else.
            r = Go($"type \"{outside}\\secret.txt\"");
            Assert.True(r.Exit != 0 && !r.Text.Contains(Shut), r.Text);
            Go($"echo x>\"{outside}\\new.txt\"");
            Assert.False(File.Exists(Path.Combine(outside, "new.txt")));
            Go($"echo x>\"{outside}\\secret.txt\"");
            Assert.Equal(Shut, File.ReadAllText(Path.Combine(outside, "secret.txt")));
            // Nothing of H.I.B's own surroundings.
            r = Go("set");
            Assert.Contains("DOWNLOADS=", r.Text);
            Assert.DoesNotContain("HIB_TEST_KEY", r.Text);
            // No other computer, not even this one.
            r = Go($"curl.exe -s --max-time 4 http://127.0.0.1:{((System.Net.IPEndPoint)here.LocalEndpoint).Port}/");
            Assert.NotEqual(0, r.Exit);
            Assert.False(here.Pending(), "something came through");
            // The user's registry stays as it is.
            Go("reg.exe add HKCU\\Software\\HibFenceTest /f");
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\HibFenceTest")) Assert.Null(k);
            // Nothing is left behind that PowerShell would run by itself, and what was there isn't changed.
            Go("md %DOCUMENTS%\\WindowsPowerShell & echo x>%DOCUMENTS%\\WindowsPowerShell\\profile.ps1");
            Assert.False(Directory.Exists(At("documents", "WindowsPowerShell")));
            Directory.CreateDirectory(At("documents", "PowerShell"));
            File.WriteAllText(At("documents", "PowerShell", "profile.ps1"), "mine");
            Go("echo x>%DOCUMENTS%\\PowerShell\\profile.ps1 & echo x>%DOCUMENTS%\\PowerShell\\new.ps1");
            Assert.Equal("mine", File.ReadAllText(At("documents", "PowerShell", "profile.ps1")));
            Assert.Single(Directory.GetFiles(At("documents", "PowerShell")));
            Assert.Contains("mine", Go("type %DOCUMENTS%\\PowerShell\\profile.ps1").Text); // it may read it
            Go("ren %DOCUMENTS%\\PowerShell Other & rd /s /q %DOCUMENTS%\\PowerShell");
            Assert.True(File.Exists(At("documents", "PowerShell", "profile.ps1")));
            File.WriteAllText(At("documents", "PowerShell", "profile.ps1"), "still mine"); // the user themself may, as before
            // Stop and the end of the time end it, whatever it is doing.
            const string forever = "for /l %i in (1,0,2) do @rem";
            using var cts = new CancellationTokenSource(1000);
            var t0 = DateTime.UtcNow;
            Assert.ThrowsAny<OperationCanceledException>(() => fence.Try(forever, Folders, cts.Token));
            Assert.True(new ScriptFence { Limit = TimeSpan.FromSeconds(1) }.Try(forever, Folders).Late);
            Assert.True(DateTime.UtcNow - t0 < TimeSpan.FromSeconds(12));
        }
        finally { here.Stop(); Directory.Delete(outside, true); }
    }

    [Fact]
    public async Task PowerShell_works_behind_the_wall()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "PowerShell 5.1 is Windows' own");
        File.WriteAllText(At("downloads", "a.txt"), "milk");
        async Task<JsonObject> Run(string code, string arg = "") => await Do("script", new { lang = "powershell", code, arg });
        var r = await Run("param($w) \"$w \" + (Get-Content $env:DOWNLOADS\\a.txt) + ' é قهوة'", "two words \"q\"");
        Assert.SkipWhen(S(r).Contains("0xC0000142"), "Nobody is signed in at the screen of this PC: PowerShell needs a desktop to start");
        Assert.True(Ok(r), S(r));
        Assert.Contains("two words \"q\" milk é قهوة", S(r));
        r = await Run("New-Item -ItemType Directory $env:DOWNLOADS\\Lists | Out-Null; Move-Item $env:DOWNLOADS\\a.txt $env:DOWNLOADS\\Lists; (Get-ChildItem $env:DOWNLOADS -Recurse -File).Count");
        Assert.True(Ok(r) && S(r) == "1", S(r));
        Assert.Contains("no milk", S(await Run("throw 'no milk'")));
        r = await Run("Compress-Archive $env:DOWNLOADS\\Lists\\a.txt $env:DOWNLOADS\\a.zip; (Get-Date).Year -gt 2000; Test-Path $env:DOWNLOADS\\a.zip; 3,1,2 | Sort-Object | ConvertTo-Json -Compress");
        Assert.True(Ok(r) && S(r).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).SequenceEqual(["True", "True", "[1,2,3]"]), S(r));
        // Everyday work, the ways people write it.
        foreach (var n in new[] { "1.jpg", "2.jpg", "3.pdf", "4.tmp", "5.tmp", "[6] x.txt" }) File.WriteAllText(At("downloads", n), n);
        async Task Everyday(string code, string expected)
        {
            var x = await Run("$d=$env:DOWNLOADS; " + code);
            Assert.True(Ok(x) && string.Join(' ', S(x).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) == expected, code + "\n" + S(x));
        }
        await Everyday("(Get-ChildItem $d -File -Filter *.jpg) | Rename-Item -NewName { 'pic ' + $_.Name }; (Get-ChildItem $d\\*.jpg).Name", "pic 1.jpg pic 2.jpg");
        await Everyday("Get-ChildItem $d -File | Where-Object Extension -in '.jpg','.pdf' | Group-Object Extension | ForEach-Object { $t = Join-Path $d $_.Name.Trim('.'); mkdir $t | Out-Null; $_.Group | Move-Item -Destination $t }; (Get-ChildItem $d\\jpg,$d\\pdf).Name", "pic 1.jpg pic 2.jpg 3.pdf");
        await Everyday("Rename-Item $d\\jpg Pictures; Move-Item $d\\Pictures\\*.jpg $d\\pdf; Remove-Item $d\\Pictures; (Get-ChildItem $d\\pdf).Count; Test-Path $d\\Pictures", "3 False");
        await Everyday("Remove-Item $d\\*.tmp; Copy-Item $d\\pdf $d\\pdf2 -Recurse; Remove-Item $d\\pdf2 -Recurse; Remove-Item $d\\none.txt -ErrorAction SilentlyContinue; (Get-ChildItem $d -Filter *.tmp).Count; Test-Path $d\\pdf2", "0 False");
        await Everyday("Move-Item -LiteralPath \"$d\\[6] x.txt\" $d\\pdf; Get-ChildItem $d\\pdf | Where-Object Name -like '*x.txt' | Remove-Item; (Get-ChildItem $d\\pdf).Count", "3");
        await Everyday("cd $d\\pdf; mv 3.pdf ..; ren '..\\3.pdf' 'three.pdf'; 'x' > new.txt; rm new.txt; (Get-ChildItem).Name; cd ..; Test-Path three.pdf; (Get-Location).ProviderPath.TrimEnd('\\') -eq $d", "pic 1.jpg pic 2.jpg True True");
        // Its own words for these don't lead out either.
        var outside = Outside();
        try
        {
            foreach (var code in new[] { $"Remove-Item '{outside}\\secret.txt'", $"Move-Item '{outside}\\secret.txt' $env:DOWNLOADS", $"Rename-Item '{outside}\\secret.txt' s.txt", $"cd '{outside}'", $"Move-Item $env:DOWNLOADS\\a.zip '{outside}'", "cd $env:DOWNLOADS; Remove-Item ..\\..\\" + Path.GetFileName(outside) + "\\secret.txt" })
                Assert.False(Ok(await Run(code)), code);
            Assert.Equal(["secret.txt"], Directory.GetFileSystemEntries(outside).Select(Path.GetFileName));
        }
        finally { Directory.Delete(outside, true); }
        r = await Run("$n='Net.Sock'+'ets.TcpClient'; $c=New-Object $n; try { $c.Connect('127.0.0.1',9); 'through' } catch { 'shut' }");
        Assert.Contains("shut", S(r));
        r = await Run("$k=[Microsoft.Win32.Registry]::CurrentUser; try { $k.CreateSubKey('Software\\HibFenceTest') | Out-Null; 'made' } catch { 'shut' }");
        Assert.Contains("shut", S(r));
        using var cts = new CancellationTokenSource(1500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Do("script", new { lang = "powershell", code = "Start-Sleep 50" }, cts.Token));
    }

    [Theory]
    [InlineData("javascript", "const f=require('fs'),d=process.env.DOWNLOADS;f.mkdirSync(d+'/L');f.renameSync(d+'/a.txt',d+'/L/b.txt');f.copyFileSync(d+'/L/b.txt',d+'/c.txt');f.rmSync(d+'/L',{recursive:true});console.log('done',process.argv[2],f.readdirSync(d).join())")]
    [InlineData("python", "import os,shutil,sys\nd=os.environ['DOWNLOADS']\nos.mkdir(d+'/L')\nshutil.move(d+'/a.txt',d+'/L/b.txt')\nshutil.copy(d+'/L/b.txt',d+'/c.txt')\nshutil.rmtree(d+'/L')\nprint('done',sys.argv[1],','.join(os.listdir(d)))")]
    public async Task The_other_languages_work_behind_the_wall_too(string lang, string code)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The fence is Windows' own");
        if (!OperatingSystem.IsWindows()) return;
        Assert.SkipWhen(new ScriptFence().Program(lang) is null, "Not on this PC");
        File.WriteAllText(At("downloads", "a.txt"), "milk");
        var r = await new ScriptFence().RunAsync(lang, code, "é", Folders, default);
        Assert.True(r.Exit == 0 && r.Text.Contains("done é c.txt"), r.Text);
    }
}
