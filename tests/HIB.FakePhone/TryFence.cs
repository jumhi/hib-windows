using System.Diagnostics;
using HIB.Core.Assistant;
namespace HIB.FakePhone;
public class TryFence(ITestOutputHelper o)
{
    const string Ask = """
        function T($n, [scriptblock]$b) { try { $r = & $b; "OK   $n : $($r -join ' | ')" } catch { $e=$_.Exception; $s=@(); while ($e) { $s += $e.GetType().Name + ' ' + $e.HResult.ToString('X') + ' ' + $e.Message; $x=$e; $e=$e.InnerException }; "FAIL $n : $($s -join ' <- ') ## $($_.FullyQualifiedErrorId) ## $(($x.StackTrace -split "`n" | select -First 7 | % { $_.Trim() }) -join ' ; ')" } }
        $d=$env:DOWNLOADS
        "folder $d"
        T 'drives' { Get-PSDrive | % { $_.Name + '=' + $_.Root } }
        T 'location' { (Get-Location).Path }
        T 'mk dir' { New-Item -ItemType Directory $d\Lists | Out-Null }
        T 'acl file' { [IO.File]::GetAccessControl("$d\a1.txt").Sddl }
        T 'acl made' { [IO.Directory]::GetAccessControl("$d\Lists").Sddl }
        T '[File]Move same dir' { [IO.File]::Move("$d\a1.txt","$d\b1.txt") }
        T '[File]Move sub' { [IO.File]::Move("$d\a2.txt","$d\Lists\a2.txt") }
        T '[File]Move old sub' { [IO.File]::Move("$d\a3.txt","$d\Old\a3.txt") }
        T 'FileInfo.MoveTo' { ([IO.FileInfo]"$d\a4.txt").MoveTo("$d\Lists\a4.txt") }
        T 'Move-Item to file' { Move-Item $d\a5.txt $d\Lists\a5.txt }
        T 'Move-Item to dir' { Move-Item $d\a6.txt $d\Lists }
        T 'Move-Item to old dir' { Move-Item $d\a6.txt $d\Old }
        T 'Move-Item literal' { Move-Item -LiteralPath $d\a7.txt -Destination $d\Lists }
        T 'Rename-Item' { Rename-Item $d\a8.txt c8.txt }
        T 'Copy-Item to dir' { Copy-Item $d\a9.txt $d\Lists }
        T 'Copy-Item to file' { Copy-Item $d\a9.txt $d\d9.txt }
        T '[File]Copy' { [IO.File]::Copy("$d\a9.txt","$d\e9.txt") }
        T 'Remove-Item' { Remove-Item $d\a10.txt }
        T '[File]Delete' { [IO.File]::Delete("$d\a11.txt") }
        T 'Remove-Item dir' { Remove-Item $d\Trash -Recurse }
        T 'Out-File' { 'x' | Out-File $d\o1.txt }
        T 'redirect' { 'x' > $d\o2.txt }
        T 'Set-Content' { Set-Content $d\o3.txt 'x' }
        T 'Add-Content' { Add-Content $d\o3.txt 'y' }
        T 'New-Item file' { New-Item $d\o4.txt -Value z | Out-Null }
        T 'mkdir' { mkdir $d\M1\M2 | Out-Null }
        T 'New-Item -Force dir' { New-Item -ItemType Directory -Force $d\M1 | Out-Null }
        T 'own: Move-Item' { Move-Item $d\o1.txt $d\Lists }
        T 'own: Rename-Item' { Rename-Item $d\o2.txt o2b.txt }
        T 'own: Remove-Item' { Remove-Item $d\o3.txt }
        T 'Move dir' { Move-Item $d\Whole $d\Lists }
        T '[Directory]Move' { [IO.Directory]::Move("$d\M1","$d\M9") }
        T 'Rename dir' { Rename-Item $d\Sub Sub2 }
        T 'Copy dir' { Copy-Item $d\Old $d\Old2 -Recurse }
        T 'cd' { Set-Location $d; (Get-Location).Path }
        T 'relative' { Set-Location $d; Copy-Item a9.txt f9.txt; Get-Content f9.txt }
        T 'Push/Pop' { Push-Location $d\Old; Pop-Location }
        T 'Resolve' { (Resolve-Path $d\*.txt).Count }
        T 'Test-Path' { Test-Path $d\a9.txt }
        T 'Join/Split' { Split-Path (Join-Path $d a.txt) -Leaf }
        T 'Get-Item' { (Get-Item $d\a9.txt).Length }
        T 'glob move' { Move-Item $d\*.pdf $d\Old }
        T 'pipe move' { Get-ChildItem $d -Filter *.jpg | Move-Item -Destination $d\Old }
        T 'sort' { Get-ChildItem $d -File | Group-Object Extension | % { $t = Join-Path $d ('T' + $_.Name.Trim('.')); if (!(Test-Path $t)) { New-Item -ItemType Directory $t | Out-Null }; $_.Group | Move-Item -Destination $t } }
        T 'list' { Get-ChildItem $d -Recurse | % { $_.FullName.Substring($d.Length) } }
        """;
    [Fact]
    public async Task Look()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        foreach (var root in new[] { Directory.CreateTempSubdirectory("tryfence").FullName, Path.Combine(mine, "hib-try") })
        {
            var down = Path.Combine(root, "downloads");
            foreach (var d in new[] { "Old", "Trash", "Whole", "Sub" }) { Directory.CreateDirectory(Path.Combine(down, d)); File.WriteAllText(Path.Combine(down, d, "in.txt"), "in"); }
            for (var i = 1; i < 14; i++) File.WriteAllText(Path.Combine(down, $"a{i}.txt"), "milk");
            foreach (var n in new[] { "p.pdf", "q.pdf", "r.jpg", "s.jpg" }) File.WriteAllText(Path.Combine(down, n), n);
            void Say(string s) { foreach (var l in s.Split('\n')) o.WriteLine("## " + l.TrimEnd()); }
            var folders = new Dictionary<string, string> { ["Downloads"] = down };
            Say((await new ScriptFence().RunAsync("powershell", Ask, "", folders, default)).Text);
            var p = Path.Combine(down, "a12.txt");
            foreach (var line in new[] { "move %DOWNLOADS%\\a12.txt %DOWNLOADS%\\Old", "ren %DOWNLOADS%\\a13.txt z13.txt" }) { var r = new ScriptFence().Try(line, folders); Say($"cmd {line}: {r.Exit} {r.Text}"); }
            for (var at = down; at is not null; at = Path.GetDirectoryName(at))
            {
                using var q = Process.Start(new ProcessStartInfo("icacls", [at]) { RedirectStandardOutput = true })!;
                Say(q.StandardOutput.ReadToEnd().Trim());
            }
        }
    }
}
