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
        T 'sort' { Get-ChildItem $d -File | ? Name -notmatch '^(m|a9)' | Group-Object Extension | % { $t = Join-Path $d ('T' + $_.Name.Trim('.')); if (!(Test-Path $t)) { New-Item -ItemType Directory $t | Out-Null }; $_.Group | Move-Item -Destination $t } }
        T 'why: original Move-Item' { Microsoft.PowerShell.Management\Move-Item $d\m1.txt $d\Old }
        try { Microsoft.PowerShell.Management\Move-Item $d\m1.txt $d\Old } catch { 'STACK ' + ($_.Exception.StackTrace -replace '\s+', ' ') }
        T 'why: list root' { [IO.Directory]::GetFileSystemEntries('C:\', 'Users') }
        T 'why: orig qualified' { Microsoft.PowerShell.Management\Move-Item ('FileSystem::' + "$d\m1.txt") $d\Old }
        T 'why: orig both qualified' { Microsoft.PowerShell.Management\Move-Item ('FileSystem::' + "$d\m2.txt") ('FileSystem::' + "$d\Old") }
        T 'home' { $HOME; Test-Path ~\Downloads\hib-try\downloads; (Resolve-Path ~).Path }
        T 'rename block' { Get-ChildItem $d\Ren | Rename-Item -NewName { 'new ' + $_.Name }; (Get-ChildItem $d\Ren).Name }
        T 'rename full' { Rename-Item $d\m3.txt $d\m3b.txt }
        T 'move block' { Get-ChildItem $d\Ren | Move-Item -Destination { Join-Path $d ('T' + 'txt') } }
        T 'cd plain' { cd $d; (Get-Location).Path; "$PWD" }
        try { cd $d } catch { 'STACK ' + ($_.Exception.StackTrace -replace '\s+', ' ') }
        T 'drives now' { Get-PSDrive -PSProvider FileSystem | % { $_.Name + '=' + $_.Root } }
        T 'cd rel' { cd $d\Rel; (Get-Location).Path; Move-Item r1.txt .\In; Rename-Item r2.txt r2b.txt; Remove-Item r3.txt; mv .\r4.txt In\..\In\r4c.txt; (Get-ChildItem . -Recurse -File).Name; Test-Path In\r1.txt; cd ..; (Get-Location).ProviderPath; cd Rel; Pop-Location -ErrorAction SilentlyContinue }
        T 'cd out' { cd C:\; (Get-Location).Path }
        T 'push' { pushd $d\Rel; (Get-ChildItem -File).Count; popd; (Get-Location).Path }
        T 'string pipe' { (Get-ChildItem $d\Str).FullName | Remove-Item; (Get-ChildItem $d\Str).Count }
        T 'array' { Remove-Item $d\m4.txt,$d\m5.txt; Test-Path $d\m4.txt }
        T 'aliases' { mv $d\m6.txt $d\Old; ren $d\Old\m6.txt m6b.txt; rm $d\Old\m6b.txt; del $d\m7.txt }
        T 'missing quiet' { Remove-Item $d\nothing.txt -ErrorAction SilentlyContinue; Remove-Item $d\nothing.txt -ea 0; 'went on' }
        T 'missing' { Remove-Item $d\nothing.txt }
        T 'exists' { Move-Item $d\m8.txt $d\m9.txt }
        T 'exists force' { Move-Item $d\m8.txt $d\m9.txt -Force }
        T 'whatif' { Remove-Item $d\m9.txt -WhatIf; Test-Path $d\m9.txt }
        T 'passthru' { (Move-Item $d\m9.txt $d\Old -PassThru).FullName }
        T 'brackets' { Set-Content -LiteralPath "$d\x [1].txt" 'b'; Move-Item -LiteralPath "$d\x [1].txt" $d\Old; Get-ChildItem $d\Old | ? Name -like 'x*' | Remove-Item; Test-Path -LiteralPath "$d\Old\x [1].txt" }
        T 'variable' { $env:QQ = 1; Remove-Item Env:QQ; Test-Path Env:QQ }
        T 'archive' { Compress-Archive $d\Old $d\old.zip; Expand-Archive $d\old.zip $d\Un; (Get-ChildItem $d\Un -Recurse -File).Count; Compress-Archive $d\Rel\*.txt $d\old.zip -Update; Compress-Archive $d\Rel $d\old.zip -Force }
        T 'csv' { Get-ChildItem $d -File | Select-Object Name,Length | Export-Csv $d\l.csv -NoTypeInformation; (Import-Csv $d\l.csv).Count }
        T 'others' { (Get-FileHash $d\a9.txt).Algorithm; (Select-String milk $d\*.txt).Count; Clear-Content $d\a9.txt; (Get-Item $d\a9.txt).LastWriteTime = '2020-01-01'; Set-ItemProperty $d\a9.txt IsReadOnly $true; Remove-Item $d\a9.txt -Force; Test-Path $d\a9.txt }
        T 'names' { Get-ChildItem $d -Name | select -First 2; Get-ChildItem $d -Recurse -Include *.txt | measure | % Count }
        T 'convert' { Convert-Path $d\Old; Split-Path $d\Old -Parent }
        T 'tidy' { Get-ChildItem $d -Directory | ? { !(Get-ChildItem $_.FullName) } | Remove-Item; Remove-Item $d\Old -Recurse -Force; Test-Path $d\Old }
        T 'outside' { Remove-Item "$env:USERPROFILE\hib-keep.txt" }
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
