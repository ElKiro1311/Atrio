# Checks the add-ons that wait for the window: the achievements page opens on demand, and closing Atrio
# before the add-on starts leaves nothing half done. Works on copies of the app and the data.
#
#   deferred_addon.ps1 -App output\Bench -Data <test data> -Work <empty folder>
#
# The data folder is copied to -Work and its library path is pointed inside the copy. Atrio runs on a
# desktop of its own, without network. Exit code 0 when everything was seen.
param(
    [Parameter(Mandatory = $true)][string]$App,
    [Parameter(Mandatory = $true)][string]$Data,
    [Parameter(Mandatory = $true)][string]$Work
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path $MyInvocation.MyCommand.Path
$root = (Resolve-Path (Join-Path $scriptDir '..\..')).Path
$startHidden = Join-Path $root 'atrio\tests\start_hidden.ps1'
$App = (Resolve-Path $App).Path
$Data = (Resolve-Path $Data).Path
New-Item -ItemType Directory -Force $Work | Out-Null
$Work = (Resolve-Path $Work).Path

$failures = New-Object System.Collections.Generic.List[string]
function Fail([string]$what) { $script:failures.Add($what); Write-Output "FAIL: $what" }
function Pass([string]$what) { Write-Output "OK: $what" }
function Read-Log([string]$path) {
    if (Test-Path $path) { return (Get-Content $path -Raw -ErrorAction SilentlyContinue) }
    return ''
}

$appCopy = Join-Path $Work 'app'
$dataCopy = Join-Path $Work 'data'
$tmp = Join-Path $Work 'tmp'
New-Item -ItemType Directory -Force $appCopy, $dataCopy, $tmp | Out-Null
Write-Output 'copying the app and the data...'
& robocopy.exe $App $appCopy /MIR /MT:2 /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XJ | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy app failed ($LASTEXITCODE)" }
& robocopy.exe $Data $dataCopy /MIR /MT:2 /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XJ | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy data failed ($LASTEXITCODE)" }

# The achievements add-on plays sounds through its helper. The test copy must stay silent: take the helper out of
# the copy only, keeping it in the package (checked here, so the package test still proves it travels).
$helperRelative = 'Extensions\PlayniteAchievements\PlayniteAchievementsHelper.exe'
$helperPackage = Join-Path $App $helperRelative
$helperCopy = Join-Path $appCopy $helperRelative
if (-not (Test-Path $helperPackage)) {
    Fail "the package under test does not carry the achievements sound helper ($helperRelative)"
}
else {
    if (Test-Path $helperCopy) { Remove-Item $helperCopy -Force }
    # With the helper still there nothing is opened: the test must not make a sound.
    if (Test-Path $helperCopy) { Fail "could not take the sound helper out of the test copy: $helperCopy"; exit 1 }
    else { Pass "package carries the achievements sound helper ($helperRelative); taken out of the test copy" }
}

# The data can name its library by a full path outside the copy: point it at the copy's library.
$config = Join-Path $dataCopy 'config.json'
if (Test-Path $config) {
    $text = [IO.File]::ReadAllText($config)
    $found = [regex]::Match($text, '("DatabasePath"\s*:\s*")((?:[^"\\]|\\.)*)(")')
    $library = Join-Path $dataCopy 'library'
    if ($found.Success -and (Test-Path $library)) {
        $text = $text.Substring(0, $found.Groups[2].Index) + $library.Replace('\', '\\') + $text.Substring($found.Groups[2].Index + $found.Groups[2].Length)
        [IO.File]::WriteAllText($config, $text, (New-Object Text.UTF8Encoding $false))
    }
}

$env:TEMP = $tmp
$env:TMP = $tmp
$env:ATRIO_SIN_RED = '1'
$env:ATRIO_SIN_TIENDA = '1'
$env:ATRIO_IMPORTAR = 'no'
$env:ATRIO_CAPTURA_ANCHO = '1720'
$env:ATRIO_CAPTURA_ALTO = '1000'

function Run-Case([string]$name, [string]$script, [int]$seconds) {
    $captures = Join-Path $Work $name
    New-Item -ItemType Directory -Force $captures | Out-Null
    [IO.File]::WriteAllText((Join-Path $captures 'guion.txt'), $script, (New-Object Text.UTF8Encoding $false))
    Remove-Item (Join-Path $dataCopy 'atrio.log') -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $dataCopy 'safestart.flag') -Force -ErrorAction SilentlyContinue
    $env:ATRIO_CAPTURA = $captures
    $log = Join-Path $Work "$name-hidden.log"
    $argLine = "-NoProfile -ExecutionPolicy Bypass -File `"$startHidden`" -Exe `"$appCopy\Atrio.exe`" -Arguments `"--userdatadir `"$dataCopy`" --hidesplashscreen --nolibupdate`" -Seconds $seconds"
    $proc = Start-Process powershell -ArgumentList $argLine -RedirectStandardOutput $log -PassThru -WindowStyle Hidden
    if (-not $proc.WaitForExit(($seconds + 30) * 1000)) {
        $proc.Kill()
        Fail "$name did not finish in time"
    }
    Get-Content $log -ErrorAction SilentlyContinue | Write-Output
    return @{
        Guion = Read-Log (Join-Path $captures 'guion.log')
        Atrio = Read-Log (Join-Path $dataCopy 'atrio.log')
        Captures = $captures
        Hidden = Read-Log $log
    }
}

$pluginLog = Join-Path $dataCopy 'ExtensionsData\e6aad2c9-6e06-4d8d-ac55-ac3b252b5f7b\playniteachievements.log'

# 1. Going to the achievements page before the quiet time starts the add-on right then.
$beforePluginLog = Read-Log $pluginLog
$early = Run-Case 'early-achievements' "barra Logros`r`nespera 2500`r`ncaptura early`r`nsalir`r`n" 30
if ($early.Guion -notmatch 'fin') {
    Fail 'early achievements: the bench script did not finish'
} elseif ($early.Atrio -notmatch 'Deferred plugin started on demand:') {
    Fail 'early achievements: the add-on did not start on demand when the page was opened'
} else {
    Pass 'early achievements: the add-on started on demand when the page was opened'
}
$shot = Join-Path $early.Captures 'early.png'
if ((Test-Path $shot) -and ((Get-Item $shot).Length -gt 1000)) { Pass 'early achievements: the page was drawn' }
else { Fail 'early achievements: no capture of the page' }

# 2. Closing Atrio before the quiet time neither starts the add-on nor leaves an error.
$beforePluginLog = Read-Log $pluginLog
$closing = Run-Case 'close-early' "espera 100`r`nsalir`r`n" 20
$newPluginLog = Read-Log $pluginLog
if ($newPluginLog.Length -gt $beforePluginLog.Length) { $newPluginLog = $newPluginLog.Substring($beforePluginLog.Length) } else { $newPluginLog = '' }
if ($closing.Guion -notmatch 'fin') {
    Fail 'close early: the bench script did not finish'
} elseif ($closing.Atrio -match 'Deferred plugin started|Failed to execute a deferred notice|Failed to dispose plugin') {
    Fail 'close early: the add-on started or failed while closing'
} elseif ($newPluginLog -match '\[Startup\] Playnite Achievements') {
    Fail 'close early: the add-on received its startup notice while closing'
} else {
    Pass 'close early: Atrio closed before the add-on started, with no error'
}

if ($failures.Count -gt 0) {
    Write-Output "FAILED: $($failures.Count) problem(s)"
    exit 1
}
Write-Output 'RIGHT: the add-ons that wait start on demand and close cleanly'
exit 0
