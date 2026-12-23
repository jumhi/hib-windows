# H.I.B-Setup.exe without a window (--quiet): what it puts where, the installed H.I.B started, then removed the way Settings > Apps does it.
param([string]$Setup, [string]$Out)
. "$PSScriptRoot/common.ps1"
function Run([string]$File, [string[]]$Arguments, [int]$Seconds) {
    $p = Start-Process $File -ArgumentList $Arguments -PassThru
    if (-not $p.WaitForExit($Seconds * 1000)) { $p.Kill($true); throw "$File $Arguments didn't end" }
    if ($p.ExitCode -ne 0) { if (Test-Path (Log-Path)) { Get-Content (Log-Path) -Tail 20 }; throw "$File $Arguments ended with $($p.ExitCode)" }
}
$dir = Join-Path $env:LOCALAPPDATA 'Programs\H.I.B'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\H.I.B'
$start = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\H.I.B.lnk'

Run (Resolve-Path $Setup) @('--quiet') 240
foreach ($f in "$dir\HIB.exe", "$dir\tools\adb.exe", "$dir\tools\scrcpy.exe", $start, $key) { if (-not (Test-Path $f)) { throw "Setup didn't make $f" } }
$version = ([xml](Get-Content "$PSScriptRoot/../../src/HIB/HIB.csproj")).SelectSingleNode('//Version').InnerText
$listed = (Get-ItemProperty $key).DisplayVersion
if ($listed -ne $version) { throw "Settings > Apps says $listed, this is $version" }
Write-Host "Installed $listed"

& "$PSScriptRoot/start.ps1" -Exe "$dir\HIB.exe" -Out $Out -Name installed -Seconds 20

# Once more over itself, as an update does.
Run (Resolve-Path $Setup) @('--quiet') 240

Run "$dir\HIB.exe" @('--uninstall', '--quiet') 120
$until = (Get-Date).AddSeconds(45)
while ((Test-Path $dir) -and (Get-Date) -lt $until) { Start-Sleep 1 }
foreach ($f in $dir, $start, $key) { if (Test-Path $f) { throw "Left behind: $f" } }
Write-Host 'Installed, started, installed again and removed.'
