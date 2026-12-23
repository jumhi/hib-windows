# The official scrcpy release (adb is in it), into tools\win-x64. Another file than the known one stops the build.
$ErrorActionPreference = 'Stop'
$url  = 'https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/scrcpy-win64-v5.0.1.zip'
$hash = 'B12A2C4EE8BE317422451FC7DCF8EE20A71B5EA7EF9AD73DDD825A25316227A5'
$zip  = Join-Path $env:RUNNER_TEMP 'scrcpy.zip'
Invoke-WebRequest $url -OutFile $zip
$got = (Get-FileHash $zip -Algorithm SHA256).Hash
if ($got -ne $hash) { throw "scrcpy has another hash than the known one: $got" }
$to = Join-Path $env:RUNNER_TEMP 'scrcpy'
Expand-Archive $zip $to -Force
New-Item -ItemType Directory -Force tools/win-x64 | Out-Null
Copy-Item (Join-Path (Get-ChildItem $to -Directory | Select-Object -First 1).FullName '*') tools/win-x64 -Recurse -Force
if (-not (Test-Path tools/win-x64/adb.exe) -or -not (Test-Path tools/win-x64/scrcpy.exe)) { throw 'adb or scrcpy is missing' }
