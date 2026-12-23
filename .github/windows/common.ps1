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
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(int what, int i, out Rect r, int f);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int what, out Rect r, int size);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct Mode {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public short Spec, Driver, Size, Extra; public int Fields, X, Y, Turned, Fixed;
        public short Colour, Duplex, YRes, TT, Collate; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public short LogPixels; public int Bits, W, H, Flags, Hz, A, B, C, D, E, F, G, I; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string device, int n, ref Mode m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettings(ref Mode m, int flags);
    public static bool Set(int w, int h) {
        var m = new Mode(); m.Size = (short)Marshal.SizeOf(typeof(Mode));
        if (!EnumDisplaySettings(null, -1, ref m)) return false;
        m.W = w; m.H = h; m.Fields = 0x180000; // width and height
        return ChangeDisplaySettings(ref m, 0) == 0;
    }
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

# Nothing of the window may be outside the part of the screen programs have. Empty when it's whole.
function Window-Outside($Handle) {
    $w = [Screen0+Rect]::new(); $r = [Screen0+Rect]::new()
    [void][Screen0]::SystemParametersInfo(0x30, 0, [ref]$w, 0)
    [void][Screen0]::DwmGetWindowAttribute($Handle, 9, [ref]$r, 16) # what is seen of it, without the invisible frame
    Write-Host "window $($r.L),$($r.T) to $($r.R),$($r.B) in $($w.L),$($w.T) to $($w.R),$($w.B)"
    if ($r.L -lt $w.L - 1 -or $r.T -lt $w.T - 1 -or $r.R -gt $w.R + 1 -or $r.B -gt $w.B + 1) { "The window ($($r.L),$($r.T) to $($r.R),$($r.B)) reaches out of the screen's room ($($w.L),$($w.T) to $($w.R),$($w.B))" }
}

function Log-Path { Join-Path $env:LOCALAPPDATA 'H.I.B\logs\hib.log' }

# Lines the crash handler wrote. "[error]" is only ever written by it.
function Crash-Lines { if (Test-Path (Log-Path)) { @(Select-String -Path (Log-Path) -Pattern '^\S+ \S+ \[error\]' | ForEach-Object Line) } else { @() } }
