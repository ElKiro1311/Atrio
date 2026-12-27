# Covered-window PrintWindow check for the achievements picture. Run it yourself on the real desktop:
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File atrio\tests\snapshot_printwindow.ps1
#
# WPF does not draw a window that sits completely off screen, so each probe window is placed on screen
# while hidden with DWMWA_CLOAK (13): Windows still draws it, nothing is visible, no activation and no
# taskbar button. Before showing, the handle is cloaked; it is shown off screen (-5000,-5000), checked
# with DWMWA_CLOAKED (14) to confirm it stayed cloaked (otherwise closed and exited), and only then moved
# inside the screen. Exit code 0 = PASS, 2 = FAIL.
param(
    [string]$OutPng = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, WindowsBase, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;

public static class PrintProbe
{
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr w, IntPtr dc, uint f);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out R r);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr w, int a, ref int v, int s);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr w, int a, out int v, int s);
    [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rr, B; }

    public static int Cloak(IntPtr w) { int v = 1; return DwmSetWindowAttribute(w, 13, ref v, 4); }
    public static int Cloaked(IntPtr w) { int v; DwmGetWindowAttribute(w, 14, out v, 4); return v; }

    public static Bitmap Capture(IntPtr w, uint f, out bool ok, out long ms)
    {
        R r;
        if (!GetWindowRect(w, out r) || r.Rr <= r.L || r.B <= r.T) { ok = false; ms = 0; return null; }
        var b = new Bitmap(r.Rr - r.L, r.B - r.T);
        var c = System.Diagnostics.Stopwatch.StartNew();
        using (var g = Graphics.FromImage(b))
        {
            var dc = g.GetHdc();
            ok = PrintWindow(w, dc, f);
            g.ReleaseHdc(dc);
        }
        ms = c.ElapsedMilliseconds;
        return b;
    }
}
'@

function Pump($ms) {
    $m = New-Object System.Windows.Threading.DispatcherFrame
    $t = New-Object System.Windows.Threading.DispatcherTimer
    $t.Interval = [TimeSpan]::FromMilliseconds($ms)
    $t.Add_Tick({ $t.Stop(); $m.Continue = $false }.GetNewClosure())
    $t.Start()
    [System.Windows.Threading.Dispatcher]::PushFrame($m)
}

function New-CloakedWindow($bg, $circle, $x, $y, $w, $h) {
    $v = New-Object System.Windows.Window
    $v.WindowStartupLocation = 'Manual'
    $v.Left = -5000
    $v.Top = -5000
    $v.Width = $w
    $v.Height = $h
    $v.WindowStyle = 'None'
    $v.ShowInTaskbar = $false
    $v.ShowActivated = $false
    $v.ResizeMode = 'NoResize'
    $v.Title = 'PrintWindow probe'
    $g = New-Object System.Windows.Controls.Grid
    $g.Background = $bg
    $e = New-Object System.Windows.Shapes.Ellipse -Property @{ Fill = $circle; Width = 200; Height = 200 }
    [void]$g.Children.Add($e)
    $v.Content = $g
    $handle = (New-Object System.Windows.Interop.WindowInteropHelper $v).EnsureHandle()
    if ([PrintProbe]::Cloak($handle) -ne 0 -or [PrintProbe]::Cloaked($handle) -eq 0) {
        $v.Close()
        Write-Host 'FAIL: could not cloak window with DWMWA_CLOAK before Show.'
        exit 2
    }
    $v.Show()
    if ([PrintProbe]::Cloaked($handle) -eq 0) {
        $v.Close()
        Write-Host 'FAIL: window became uncloaked after Show.'
        exit 2
    }
    $v.Left = $x
    $v.Top = $y
    ,@($v, $handle)
}

function Inspect($name, $handle, $points) {
    [bool]$ok = $false
    [long]$ms = 0
    $b = [PrintProbe]::Capture($handle, 2, [ref]$ok, [ref]$ms)
    if ($null -eq $b) {
        Write-Host "FAIL: ${name}: PrintWindow returned null."
        exit 2
    }
    $t = foreach ($q in $points) {
        $c = $b.GetPixel($q[0], $q[1])
        "($($q[0]),$($q[1]))=$($c.R),$($c.G),$($c.B)"
    }
    Write-Host "${name}: $ok, $ms ms, $($b.Width)x$($b.Height)  $($t -join '  ')"
    ,@($ok, $b)
}

$red = [System.Windows.Media.Brushes]::DarkRed
$gold = [System.Windows.Media.Brushes]::Gold
$blue = [System.Windows.Media.Brushes]::Blue
$white = [System.Windows.Media.Brushes]::White
$windows = @()
$failed = $false

try {
    $back = New-CloakedWindow $red $gold 300 300 800 600; $windows += $back[0]
    $cover = New-CloakedWindow $blue $white 500 400 400 300; $windows += $cover[0]
    Pump 700

    $res = Inspect 'covered by another' $back[1] @(@(50,50),@(400,310),@(300,200),@(560,350))
    $ok = $res[0]
    $printed = $res[1]
    if (-not $ok) {
        Write-Host 'FAIL: PrintWindow returned false for covered window.'
        $failed = $true
    }

    # Crop the covered region: cover is at (500,400) 400x300, back is at (300,300) 800x600.
    $crop = $printed.Clone([System.Drawing.Rectangle]::new(200, 100, 400, 300), $printed.PixelFormat)
    $corner = $printed.GetPixel(50, 50)
    $printed.Dispose()

    $bluePixels = 0
    $blackPixels = 0
    $whitePixels = 0
    $sampled = 0
    for ($y = 0; $y -lt $crop.Height; $y += 10) {
        for ($x = 0; $x -lt $crop.Width; $x += 10) {
            $pixel = $crop.GetPixel($x, $y)
            $sampled++
            if ($pixel.B -gt 120 -and $pixel.R -lt 80) { $bluePixels++ }
            if ($pixel.R -lt 16 -and $pixel.G -lt 16 -and $pixel.B -lt 16) { $blackPixels++ }
            if ($pixel.R -gt 245 -and $pixel.G -gt 245 -and $pixel.B -gt 245) { $whitePixels++ }
        }
    }

    if ($OutPng) {
        $crop.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    $crop.Dispose()

    Write-Host ("Sampled {0}: blue (cover) {1}, black {2}, white {3}, corner R{4} G{5} B{6}." -f `
        $sampled, $bluePixels, $blackPixels, $whitePixels, $corner.R, $corner.G, $corner.B)

    if ($bluePixels -gt 0) {
        Write-Host 'FAIL: the covering window is in the picture.'
        $failed = $true
    }
    if ($blackPixels -eq $sampled -or $whitePixels -eq $sampled) {
        Write-Host 'FAIL: the covered crop came out all one colour (blank).'
        $failed = $true
    }
    if ($corner.R -lt 100 -or $corner.B -gt 60) {
        Write-Host 'FAIL: corner is not the red window drawing.'
        $failed = $true
    }

    $half = New-CloakedWindow $red $gold -400 300 800 600; $windows += $half[0]
    Pump 700
    $resHalf = Inspect 'half off left' $half[1] @(@(100,300),@(390,300),@(410,300),@(700,300))
    if (-not $resHalf[0]) { $failed = $true }
    $resHalf[1].Dispose()

    $large = New-CloakedWindow $red $gold 0 0 3440 1440; $windows += $large[0]
    Pump 900
    1..3 | ForEach-Object {
        $resLarge = Inspect "full 3440x1440 #$_" $large[1] @(@(50,50),@(1720,730),@(3400,1400))
        if (-not $resLarge[0]) { $failed = $true }
        $resLarge[1].Dispose()
    }

    if ($failed) {
        exit 2
    }

    Write-Host 'PASS: covered middle is the window own drawing, with nothing of the window over it.'
    exit 0
}
finally {
    $windows | ForEach-Object { $_.Close() }
}
