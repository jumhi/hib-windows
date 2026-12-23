# Starts H.I.B like a person does, leaves it on, takes a picture of its window, and closes it. It must still be there, show something and have
# nothing in its log that the crash handler wrote.
param([string]$Exe, [string]$Out, [string]$Name, [int]$Seconds = 60)
. "$PSScriptRoot/common.ps1"
$before = @(Crash-Lines).Count
$p = Start-Process (Resolve-Path $Exe) -PassThru
$until = (Get-Date).AddSeconds($Seconds)
$wrong = @()
try {
    while ((Get-Date) -lt $until) {
        if ($p.HasExited) { $wrong += "It ended by itself with $($p.ExitCode)"; break }
        Start-Sleep 2
    }
    $p.Refresh()
    if (-not $p.HasExited) {
        $window = $p.MainWindowHandle
        if ($window -eq 0) { $wrong += 'It has no window' } else { [void][Screen0]::SetForegroundWindow($window); Start-Sleep 1 }
        $colours = Save-Screen "$Out/$Name.png" $window
        $a = [Screen0+Rect]::new(); [void][Screen0]::SystemParametersInfo(0x1042, 0, [ref]$a, 0)
        Write-Host "Windows' animation effects: $(if ($a.L) { 'on' } else { 'off' })"
        Write-Host "window '$($p.MainWindowTitle)', $colours colours, $([int]($p.WorkingSet64 / 1MB)) MB"
        if ($window -ne 0 -and ($outside = Window-Outside $window)) { $wrong += $outside }
        if ($colours -ge 0 -and $colours -lt 50) { $wrong += "Its window looks empty ($colours colours)" }
        if (-not (Get-NetTCPConnection -LocalPort 6996 -State Listen -ErrorAction SilentlyContinue)) { $wrong += 'It does not listen on 6996' }
    } else { [void](Save-Screen "$Out/$Name.png") }
}
finally {
    if (-not $p.HasExited) { $p.Kill($true); $p.WaitForExit(10000) | Out-Null }
    if (Test-Path (Log-Path)) { Copy-Item (Log-Path) "$Out/$Name.log" }
}
$crash = @(Crash-Lines | Select-Object -Skip $before)
if ($crash) { $crash | ForEach-Object { Write-Host "  $_" }; $wrong += "$($crash.Count) error(s) in the log" }
if ($wrong) { throw ($wrong -join '; ') }
Write-Host "It stayed on for $Seconds s without an error."
