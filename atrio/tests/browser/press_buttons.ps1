# Presses things in a running Atrio through UI Automation, the way a screen reader does: it never calls the program.
# It must run on the same desktop as that Atrio (test_browser_buttons.py starts it there).
#
#   press_buttons.ps1 -AtrioId <process> -Folder <folder>
# It waits for <folder>\<n>.request and answers each one in <folder>\<n>.reply, until a request says "quit" or Atrio ends.
#   state           the buttons of the Browser tab (true, false, or null when not found) and whether its loading bar shows
#   back, forward, reload
#   link <name>     a link of the page
#   shot <file>     a picture of the window
param(
    [Parameter(Mandatory = $true)][int]$AtrioId,
    [Parameter(Mandatory = $true)][string]$Folder
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;

public static class WindowPicture
{
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }

    public static void Save(IntPtr window, string file)
    {
        Rect rect;
        if (!GetWindowRect(window, out rect)) { throw new System.ComponentModel.Win32Exception(); }
        using (var bitmap = new Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top))
        {
            using (var graphics = Graphics.FromImage(bitmap))
            {
                var dc = graphics.GetHdc();
                PrintWindow(window, dc, 2); // PW_RENDERFULLCONTENT: the page of Edge too.
                graphics.ReleaseHdc(dc);
            }

            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
    }
}
'@

$auto = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]

# The buttons of the bar are told apart by the glyph they show.
$glyphs = @{ back = [string][char]0xE72B; forward = [string][char]0xE72A; reload = [string][char]0xE72C }

function Find-Window {
    $mine = New-Object System.Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $AtrioId)
    $auto::RootElement.FindAll($scope::Children, $mine) |
        Sort-Object { $_.Current.BoundingRectangle.Width * $_.Current.BoundingRectangle.Height } -Descending |
        Select-Object -First 1
}

function Find-All($window, $type) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($auto::ControlTypeProperty, $type)
    $window.FindAll($scope::Descendants, $condition)
}

function Find-Named($window, $type, $name) {
    Find-All $window $type | Where-Object { $_.Current.Name -eq $name -and -not $_.Current.IsOffscreen } | Select-Object -First 1
}

function Invoke-Element($element) {
    if (-not $element) { return 'missing' }
    if (-not $element.Current.IsEnabled) { return 'disabled' }
    $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    'pressed'
}

function Answer($request) {
    $verb, $rest = $request -split ' ', 2
    $window = Find-Window
    if (-not $window) { return 'no window' }
    switch ($verb) {
        'state' {
            $state = @{}
            foreach ($name in $glyphs.Keys) {
                $button = Find-Named $window ([System.Windows.Automation.ControlType]::Button) $glyphs[$name]
                $state[$name] = if ($button) { [bool]$button.Current.IsEnabled } else { $null }
            }

            # The loading bar is the thin one right under the address: two units high and as wide as the page.
            $state['bar'] = [bool](Find-All $window ([System.Windows.Automation.ControlType]::ProgressBar) |
                Where-Object { $box = $_.Current.BoundingRectangle
                    -not $_.Current.IsOffscreen -and $box.Height -le 6 -and $box.Width -gt 600 })

            # With no button in sight, what the window does show is left next to the requests, to tell why.
            if ($null -eq $state['back'] -and -not (Test-Path (Join-Path $Folder 'tree.txt'))) {
                $window.FindAll($scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
                    ForEach-Object { '{0} [{1}] offscreen={2} {3}' -f $_.Current.ControlType.ProgrammaticName,
                        $_.Current.Name, $_.Current.IsOffscreen, $_.Current.BoundingRectangle } |
                    Set-Content (Join-Path $Folder 'tree.txt') -Encoding UTF8
            }
            return ($state | ConvertTo-Json -Compress)
        }
        { $glyphs.ContainsKey($_) } { return Invoke-Element (Find-Named $window ([System.Windows.Automation.ControlType]::Button) $glyphs[$verb]) }
        'link' { return Invoke-Element (Find-Named $window ([System.Windows.Automation.ControlType]::Hyperlink) $rest) }
        'shot' {
            [WindowPicture]::Save([IntPtr]$window.Current.NativeWindowHandle, $rest)
            return 'saved'
        }
        default { return "unknown request $request" }
    }
}

# The antivirus can hold a file that was just written for a moment: tried again instead of giving up.
function Invoke-Patiently($action) {
    for ($i = 1; ; $i++) {
        try { return (& $action) } catch {
            if ($i -ge 50) { throw }
            Start-Sleep -Milliseconds 100
        }
    }
}

$next = 1
while (Get-Process -Id $AtrioId -ErrorAction SilentlyContinue) {
    $file = Join-Path $Folder "$next.request"
    if (-not (Test-Path $file)) {
        Start-Sleep -Milliseconds 100
        continue
    }

    $request = Invoke-Patiently { [IO.File]::ReadAllText($file) }
    if ($request -eq 'quit') { break }
    try { $reply = Answer $request } catch { $reply = "error: $_" }
    # Written whole under another name first, so the test never reads half an answer.
    Invoke-Patiently { [IO.File]::WriteAllText("$file.partial", [string]$reply) }
    Invoke-Patiently { Move-Item "$file.partial" (Join-Path $Folder "$next.reply") }
    $next++
}
