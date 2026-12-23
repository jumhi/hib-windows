# Shared by the scripts beside it: a picture of the screen, a window's place, and what the log says.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Screen0 {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[void][Screen0]::SetProcessDPIAware()

function Save-Screen([string]$File, $Handle = 0) {
    $w = [Screen0]::GetSystemMetrics(0); $h = [Screen0]::GetSystemMetrics(1)
    $b = [System.Drawing.Bitmap]::new($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($b)
    try { $g.CopyFromScreen(0, 0, 0, 0, $b.Size) } catch { Write-Host "::warning::no picture of the screen: $_"; return -1 }
    New-Item -ItemType Directory -Force (Split-Path $File) | Out-Null
    $b.Save((Join-Path (Resolve-Path (Split-Path $File)) (Split-Path $File -Leaf)), [System.Drawing.Imaging.ImageFormat]::Png)
    # How many different colours the window (or the screen) shows: an empty window has a handful.
    $r = [Screen0+Rect]::new(); $r.R = $w; $r.B = $h
    if ($Handle -ne 0) { [void][Screen0]::GetWindowRect($Handle, [ref]$r) }
    $seen = [System.Collections.Generic.HashSet[int]]::new()
    for ($y = [Math]::Max(0, $r.T); $y -lt [Math]::Min($h, $r.B); $y += 5) { for ($x = [Math]::Max(0, $r.L); $x -lt [Math]::Min($w, $r.R); $x += 5) { [void]$seen.Add($b.GetPixel($x, $y).ToArgb()) } }
    $seen.Count
}

function Log-Path { Join-Path $env:LOCALAPPDATA 'H.I.B\logs\hib.log' }

# Lines the crash handler wrote. "[error]" is only ever written by it.
function Crash-Lines { if (Test-Path (Log-Path)) { @(Select-String -Path (Log-Path) -Pattern '^\S+ \S+ \[error\]' | ForEach-Object Line) } else { @() } }
