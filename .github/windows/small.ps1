# The same start on the smallest usual laptop screen, 1280 x 720: the whole window has to be in it. Back to the old size afterwards.
param([string]$Exe, [string]$Out)
. "$PSScriptRoot/common.ps1"
$w = [Screen0]::GetSystemMetrics(0); $h = [Screen0]::GetSystemMetrics(1)
if (-not [Screen0]::Set(1280, 720)) { Write-Host "::warning::this screen can't be 1280 x 720, so that size wasn't tried"; return }
Start-Sleep 3
try { & "$PSScriptRoot/start.ps1" -Exe $Exe -Out $Out -Name small -Seconds 20 }
finally { [void][Screen0]::Set($w, $h) }
