# Proves that the add-ons show the same texts in two built folders, in every language Atrio offers. It loads them with
# the program's own loader (Playnite.Localization.LoadAddonLocalization) out of each folder's Playnite.dll; no window
# opens and nothing is written in either folder. The files an add-on loads by itself are compared too.
#
#   powershell -ExecutionPolicy Bypass -File compare_strings.ps1 -Before <built folder> -After <built folder>
param(
    [string]$Before,
    [string]$After,
    # Internal: writes what one folder loads to a file.
    [string]$Dump,
    [string]$Out
)
$ErrorActionPreference = 'Stop'

function Get-Languages([string]$app) {
    'english'
    Get-ChildItem (Join-Path $app 'Localization') -Filter '*.xaml' | Where-Object { $_.BaseName -match '[a-zA-Z]+_[a-zA-Z]+' } |
        ForEach-Object BaseName | Sort-Object
}

if ($Dump) {
    # One process for each folder: both Playnite.dll are the same assembly to .NET.
    Add-Type -AssemblyName PresentationFramework, WindowsBase
    [void][Reflection.Assembly]::LoadFrom((Join-Path $Dump 'Playnite.SDK.dll'))
    $localization = [Reflection.Assembly]::LoadFrom((Join-Path $Dump 'Playnite.dll')).GetType('Playnite.Localization')
    $window = New-Object System.Windows.Application
    $addons = Get-ChildItem (Join-Path $Dump 'Extensions') -Directory | Sort-Object Name
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($language in Get-Languages $Dump) {
        $window.Resources.MergedDictionaries.Clear()
        # The program's own files aren't found from here; what matters is that it remembers the language.
        $localization.GetMethod('SetLanguage').Invoke($null, [object[]]@([string]$language))
        foreach ($addon in $addons) {
            $localization.GetMethod('LoadAddonLocalization').Invoke($null, [object[]]@([string]$addon.FullName))
        }
        # What the window would find: the last dictionary that has a key wins.
        $strings = New-Object 'System.Collections.Generic.SortedDictionary[string,string]' ([StringComparer]::Ordinal)
        foreach ($dictionary in $window.Resources.MergedDictionaries) {
            foreach ($key in @($dictionary.Keys)) { $strings[[string]$key] = [string]$dictionary[$key] }
        }
        foreach ($pair in $strings.GetEnumerator()) {
            $lines.Add("$language`t$($pair.Key)`t$($pair.Value -replace "`r?`n", '\n')")
        }
    }
    [IO.File]::WriteAllLines($Out, $lines)
    return
}

if (-not $Before -or -not $After) { throw 'Give -Before and -After' }
$Before = (Resolve-Path $Before).Path
$After = (Resolve-Path $After).Path
# Playnite.dll is 32-bit.
$shell = Join-Path $env:SystemRoot 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path $shell)) { $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe' }
$files = @{}
$processes = foreach ($side in 'Before', 'After') {
    $folder = if ($side -eq 'Before') { $Before } else { $After }
    $files[$side] = [IO.Path]::GetTempFileName()
    Start-Process $shell -PassThru -NoNewWindow -ArgumentList ('-NoProfile -STA -ExecutionPolicy Bypass -File "{0}" -Dump "{1}" -Out "{2}"' -f
        $PSCommandPath, $folder, $files[$side])
}
$processes | ForEach-Object { $_.WaitForExit() }
$old = [IO.File]::ReadAllLines($files.Before)
$new = [IO.File]::ReadAllLines($files.After)
$files.Values | ForEach-Object { Remove-Item $_ }

$problems = 0
$languages = @(Get-Languages $Before)
if ((@(Get-Languages $After) -join ' ') -ne ($languages -join ' ')) { Write-Output 'The languages offered differ'; $problems++ }
if (-not $old.Count) { Write-Output 'Nothing was loaded'; $problems++ }
$difference = @(Compare-Object $old $new -CaseSensitive)
foreach ($line in $difference | Select-Object -First 20) { Write-Output "$($line.SideIndicator) $($line.InputObject)" }
$problems += $difference.Count

# Indiegala loads Localization\Common\<language>.xaml on its own, with no English underneath.
foreach ($common in Get-ChildItem (Join-Path $Before 'Extensions\*\Localization\*\*.xaml')) {
    if ($languages -notcontains $common.BaseName) { continue }
    $twin = Join-Path $After $common.FullName.Substring($Before.Length + 1)
    if (-not (Test-Path $twin) -or (Get-FileHash $twin).Hash -ne (Get-FileHash $common.FullName).Hash) {
        Write-Output "Loaded by its add-on and not the same: $($common.FullName.Substring($Before.Length + 1))"
        $problems++
    }
}

# PlayniteAchievements reads all its files to know the tags it created: no text of any of them may disappear.
function Get-AllTexts([string]$app) {
    $texts = New-Object 'System.Collections.Generic.SortedSet[string]' ([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem (Join-Path $app 'Extensions\PlayniteAchievements\Localization\*.xaml')) {
        foreach ($node in ([xml][IO.File]::ReadAllText($file.FullName)).DocumentElement.ChildNodes) {
            if ($node.LocalName -eq 'String' -and $node.InnerText.Trim()) { [void]$texts.Add("$($node.Key)`t$($node.InnerText)") }
        }
    }
    $texts
}
$kept = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
foreach ($text in Get-AllTexts $After) { [void]$kept.Add($text) }
$lost = @(Get-AllTexts $Before | Where-Object { -not $kept.Contains($_) } | Select-Object -First 1)

Write-Output "languages: $($languages.Count), strings loaded: $($old.Count) before, $($new.Count) after"
if ($lost.Count) { Write-Output "PlayniteAchievements lost a text: $lost"; $problems++ }
if ($problems) { Write-Output "FAILED: $problems differences"; exit 1 }
Write-Output 'RIGHT: the same texts'
