# H.I.B Guard on this throw-away machine: set up, tried, tried as a normal user, removed, and nothing left behind.
param([string]$Exe, [string]$Out)
. "$PSScriptRoot/common.ps1"
New-Item -ItemType Directory -Force $Out | Out-Null
$check = 'C:\hib-check'
dotnet publish tests/HIB.GuardCheck -c Release -r win-x64 --self-contained -o $check
if ($LASTEXITCODE) { throw 'the check could not be built' }

# A password this script knows, for the user who is signed in; the machine is thrown away afterwards.
# 14 letters: net user asks a question about longer ones.
$password = 'Hb-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + 'aA1'
Write-Host "::add-mask::$password"
net user $env:USERNAME $password | Out-Null
if ($LASTEXITCODE) { Write-Host '::warning::the password could not be set: no try at the lock screen' } else { $env:HIB_CHECK_PASSWORD = $password }
$env:HIB_CHECK_SCRIPTS = $PSScriptRoot
$wrong = @()
try {
    & "$check\HIB.GuardCheck.exe" try (Resolve-Path $Exe) $Out
    if ($LASTEXITCODE) { $wrong += 'the guard' }

    # The same as somebody without rights.
    net user hibnormal $password /add | Out-Null
    if ($LASTEXITCODE) { throw 'the normal user could not be made' }
    $who = [pscredential]::new("$env:COMPUTERNAME\hibnormal", (ConvertTo-SecureString $password -AsPlainText -Force))
    $file = 'C:\hib-check\deny.txt'
    icacls $check /grant 'Users:(OI)(CI)RX' | Out-Null
    $p = Start-Process "$check\HIB.GuardCheck.exe" -ArgumentList 'deny' -Credential $who -WorkingDirectory $check -PassThru -RedirectStandardOutput $file
    if (-not $p.WaitForExit(60000)) { $p.Kill(); $wrong += 'the normal user (no end)' }
    Get-Content $file | Write-Host
    if (-not (Select-String -Path $file -Pattern 'Everything as it should be' -Quiet)) { $wrong += 'the normal user' }
}
catch { $wrong += "$_" } # removing it is tried all the same
finally {
    if (Test-Path "$env:ProgramFiles\H.I.B\Guard\log\guard.log") { Copy-Item "$env:ProgramFiles\H.I.B\Guard\log\guard.log" "$Out\guard.log" }
}
& "$check\HIB.GuardCheck.exe" remove
if ($LASTEXITCODE) { $wrong += 'removing it' }
if (Test-Path "$env:ProgramFiles\H.I.B") { $wrong += 'its folder is still there' }
if (Get-Service HIBGuard -ErrorAction SilentlyContinue) { $wrong += 'its service is still there' }
if (Get-NetFirewallRule -DisplayName 'H.I.B Guard' -ErrorAction SilentlyContinue) { $wrong += 'its firewall rule is still there' }
if (Get-Process 'HIB-Guard' -ErrorAction SilentlyContinue) { $wrong += 'it still runs' }

# The same again the way a person does it: H.I.B's own window sets it up, and the uninstaller has the guard's own copy take itself away.
$pipe = [System.IO.Pipes.NamedPipeServerStream]::new('HIB-GuardSetup-CI', 'InOut', 1, 'Byte', 'Asynchronous', 4096, 4096)
$window = Start-Process (Resolve-Path $Exe) -ArgumentList '--guard-setup', 'HIB-GuardSetup-CI' -PassThru
for ($i = 0; $i -lt 60 -and -not (Get-Service HIBGuard -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running'); $i++) { Start-Sleep 1 }
Start-Sleep 8
$window.Refresh()
if ($window.HasExited) { $wrong += 'the setup window closed by itself' }
else {
    $colours = Save-Screen "$Out\guard-window.png" $window.MainWindowHandle
    Write-Host "The setup window: '$($window.MainWindowTitle)', $colours colours"
    if ($colours -ge 0 -and $colours -lt 30) { $wrong += 'the setup window is empty' }
    $window.Kill(); $window.WaitForExit()
}
$pipe.Dispose()
if (-not (Get-Service HIBGuard -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running')) { $wrong += 'the window did not set it up' }
else {
    $own = Start-Process "$env:ProgramFiles\H.I.B\Guard\HIB-Guard.exe" -ArgumentList '--guard-remove' -WorkingDirectory $env:SystemRoot -PassThru
    if (-not $own.WaitForExit(60000)) { $own.Kill(); $wrong += 'removing itself (no end)' } elseif ($own.ExitCode) { $wrong += 'removing itself' }
    for ($i = 0; $i -lt 40 -and (Test-Path "$env:ProgramFiles\H.I.B\Guard"); $i++) { Start-Sleep 1 }
    if (Test-Path "$env:ProgramFiles\H.I.B\Guard") { $wrong += 'its folder stayed after it removed itself' }
    if (Get-Service HIBGuard -ErrorAction SilentlyContinue) { $wrong += 'its service stayed after it removed itself' }
}

if ($wrong) { throw ('Wrong: ' + ($wrong -join '; ')) }
Write-Host 'Set up, tried and removed.'
