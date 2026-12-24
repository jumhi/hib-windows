# HIB.exe --check: every page is built and one 3D picture is drawn. 0 everything, 2 everything but 3D (a runner has no graphics card), 3 not sure.
param([string]$Exe, [string]$Out)
. "$PSScriptRoot/common.ps1"
New-Item -ItemType Directory -Force $Out | Out-Null
# Another program's formatted text lies on the clipboard: the check reads it, then puts its own there (SPACE.md 26).
powershell.exe -NoProfile -STA -Command {
  Add-Type -AssemblyName System.Windows.Forms
  $html = '<i>from elsewhere</i>'; $page = '<html><body><!--StartFragment-->' + $html + '<!--EndFragment--></body></html>'
  $head = "Version:0.9`r`nStartHTML:{0:D10}`r`nEndHTML:{1:D10}`r`nStartFragment:{2:D10}`r`nEndFragment:{3:D10}`r`n"
  $n = ($head -f 0, 0, 0, 0).Length; $from = $n + $page.IndexOf($html)
  $d = New-Object System.Windows.Forms.DataObject
  $d.SetData('HTML Format', (($head -f $n, ($n + $page.Length), $from, ($from + $html.Length)) + $page)); $d.SetData('UnicodeText', 'from elsewhere')
  [System.Windows.Forms.Clipboard]::SetDataObject($d, $true)
}
$env:HIB_CHECK_CLIPBOARD = 'from elsewhere'
$answer = Join-Path (Resolve-Path $Out) 'check.txt'
$p = Start-Process (Resolve-Path $Exe) -ArgumentList '--check', "`"$answer`"" -PassThru
if (-not $p.WaitForExit(120000)) { $p.Kill($true); throw 'The check never ended' }
$text = if (Test-Path $answer) { Get-Content $answer -Raw } else { '(no answer)' }
Write-Host "check: $($p.ExitCode) $text"
if ($p.ExitCode -notin 0, 2, 3) { throw "H.I.B says it can't run here: $text" }
