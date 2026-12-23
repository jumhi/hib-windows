# HIB.exe --check: every page is built and one 3D picture is drawn. 0 everything, 2 everything but 3D (a runner has no graphics card), 3 not sure.
param([string]$Exe, [string]$Out)
. "$PSScriptRoot/common.ps1"
New-Item -ItemType Directory -Force $Out | Out-Null
$answer = Join-Path (Resolve-Path $Out) 'check.txt'
$p = Start-Process (Resolve-Path $Exe) -ArgumentList '--check', "`"$answer`"" -PassThru
if (-not $p.WaitForExit(120000)) { $p.Kill($true); throw 'The check never ended' }
$text = if (Test-Path $answer) { Get-Content $answer -Raw } else { '(no answer)' }
Write-Host "check: $($p.ExitCode) $text"
if ($p.ExitCode -notin 0, 2, 3) { throw "H.I.B says it can't run here: $text" }
