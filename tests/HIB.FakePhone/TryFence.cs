using System.Diagnostics;
using HIB.Core.Assistant;
namespace HIB.FakePhone;
public class TryFence(ITestOutputHelper o)
{
    const string Ask = """
        function T($n, [scriptblock]$b) { try { $r = & $b; "OK   $n : $($r -join ' | ')" } catch { $e=$_.Exception; $s=@(); while ($e) { $s += $e.GetType().Name + ' ' + $e.HResult.ToString('X') + ' ' + $e.Message; $x=$e; $e=$e.InnerException }; "FAIL $n : $($s -join ' <- ') ## $($_.FullyQualifiedErrorId) ## $(($x.StackTrace -split "`n" | select -First 7 | % { $_.Trim() }) -join ' ; ')" } }
        T 'home' { $HOME }
        T 'home path' { Test-Path ~\Downloads\hib-try\downloads; (Get-ChildItem ~\Downloads\hib-try\downloads).Count }
        T 'home remove' { Remove-Item ~\Downloads\hib-try\downloads\a1.txt; cd ~\Downloads\hib-try\downloads; (Get-Location).Path }
        """;
    [Fact]
    public async Task Look()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        foreach (var root in new[] { Directory.CreateTempSubdirectory("tryfence").FullName, Path.Combine(mine, "hib-try") })
        {
            var down = Path.Combine(root, "downloads");
            foreach (var d in new[] { "Old", "Trash", "Whole", "Sub", "Ren", "Rel", "Rel/In", "Str" }) { Directory.CreateDirectory(Path.Combine(down, d)); File.WriteAllText(Path.Combine(down, d, "in.txt"), "in"); }
            for (var i = 1; i < 14; i++) File.WriteAllText(Path.Combine(down, $"a{i}.txt"), "milk");
            for (var i = 1; i < 10; i++) File.WriteAllText(Path.Combine(down, $"m{i}.txt.m"[..^2]), "m");
            for (var i = 1; i < 5; i++) { File.WriteAllText(Path.Combine(down, "Rel", $"r{i}.txt"), "m"); File.WriteAllText(Path.Combine(down, "Str", $"s{i}.txt"), "m"); }
            foreach (var n in new[] { "p.pdf", "q.pdf", "r.jpg", "s.jpg" }) File.WriteAllText(Path.Combine(down, n), n);
            void Say(string s) { foreach (var l in s.Split('\n')) o.WriteLine("## " + l.TrimEnd()); }
            var folders = new Dictionary<string, string> { ["Downloads"] = down };
            Say((await new ScriptFence().RunAsync("powershell", Ask, "", folders, default)).Text);
            var p = Path.Combine(down, "a12.txt");
            foreach (var line in new[] { "move %DOWNLOADS%\\a12.txt %DOWNLOADS%\\Old", "ren %DOWNLOADS%\\a13.txt z13.txt" }) { var r = new ScriptFence().Try(line, folders); Say($"cmd {line}: {r.Exit} {r.Text}"); }
            var js = new ScriptFence();
            Say("node " + js.Program("javascript") + " python " + js.Program("python"));
            Say("PY " + (js.Program("python") is null ? "none" : (await js.RunAsync("python", "import os,shutil,pathlib\np=os.environ['DOWNLOADS']\npathlib.Path(p,'y.txt').write_text('x')\nos.makedirs(p+'/Y')\nshutil.move(p+'/y.txt',p+'/Y')\nos.rename(p+'/Y/y.txt',p+'/Y/z.txt')\nshutil.copy(p+'/Y/z.txt',p)\nshutil.rmtree(p+'/Y')\nprint('fine',len(os.listdir(p)))", "", folders, default)).Text));
            if (js.Program("javascript") is not null) Say("JS " + (await js.RunAsync("javascript", "const fs=require('fs'),p=process.env.DOWNLOADS;fs.writeFileSync(p+'/j.txt','x');fs.mkdirSync(p+'/J');fs.renameSync(p+'/j.txt',p+'/J/k.txt');fs.copyFileSync(p+'/J/k.txt',p+'/l.txt');fs.rmSync(p+'/J',{recursive:true});console.log(fs.readdirSync(p).length)", "", folders, default)).Text);
        }
    }
}
