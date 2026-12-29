# Opens a built Atrio folder on a separate desktop, off screen and without network, and checks that the lib\ layout
# works: the desktop program with every add-on loaded, the fullscreen program, the Atrio browser and an offscreen
# store view (the browser of Windows) each on a local page, and a third-party add-on that uses the program's own Newtonsoft.Json,
# AngleSharp and Magick.NET. It works on a copy, so the folder under test is not touched.
#
#   open_layout.ps1 -App output\Bench
#
# Exit code 0 when everything was seen, 1 with what failed. The folder must be a bench build (build.ps1 -Bench):
# the checks are driven through the test bench commands (ATRIO_CAPTURA).
param(
    [Parameter(Mandatory = $true)][string]$App,
    [switch]$KeepWork
)

$ErrorActionPreference = 'Continue'
$failures = New-Object System.Collections.Generic.List[string]

function Fail([string]$what) {
    $script:failures.Add($what)
    Write-Output "FAIL: $what"
}

function Pass([string]$what) { Write-Output "OK: $what" }

$scriptDir = Split-Path $MyInvocation.MyCommand.Path
$root = (Resolve-Path (Join-Path $scriptDir '..\..\..')).Path
$startHidden = Join-Path $root 'atrio\tests\start_hidden.ps1'
$App = (Resolve-Path $App).Path
$exe = Join-Path $App 'Atrio.exe'

if (-not (Test-Path $exe)) { Fail "no Atrio.exe in $App"; exit 1 }
if (-not (Test-Path (Join-Path $App 'lib\Newtonsoft.Json.dll'))) { Fail "no lib\Newtonsoft.Json.dll in $App (not the lib\ layout?)"; exit 1 }
if (-not (Test-Path $startHidden)) { Fail "no start_hidden.ps1 at $startHidden"; exit 1 }

$work = Join-Path (Split-Path $App) ('open-layout-work-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$appCopy = Join-Path $work 'app'
$captures = Join-Path $work 'captures'
$page = Join-Path $work 'page.html'
New-Item -ItemType Directory -Force $captures, (Join-Path $work 'tmp') | Out-Null
Write-Output "work: $work"
Write-Output "copying $App ..."
New-Item -ItemType Directory -Force $appCopy | Out-Null
Copy-Item (Join-Path $App '*') $appCopy -Recurse -Force

# The achievements add-on plays sounds through its helper. The test copy must stay silent: take the helper out of
# the copy only, keeping it in the package (checked here, so the package test still proves it travels).
$helperRelative = 'Extensions\PlayniteAchievements\PlayniteAchievementsHelper.exe'
$helperPackage = Join-Path $App $helperRelative
$helperCopy = Join-Path $appCopy $helperRelative
if (-not (Test-Path $helperPackage)) {
    Fail "the package under test does not carry the achievements sound helper ($helperRelative)"
}
else {
    $helperAside = Join-Path $work 'PlayniteAchievementsHelper.exe.taken-out'
    if (Test-Path $helperCopy) { Move-Item $helperCopy $helperAside -Force }
    # With the helper still there nothing is opened: the test must not make a sound.
    if (Test-Path $helperCopy) { Fail "could not take the sound helper out of the test copy: $helperCopy"; exit 1 }
    else { Pass "package carries the achievements sound helper ($helperRelative); taken out of the test copy" }
}

$env:TEMP = Join-Path $work 'tmp'
$env:TMP = $env:TEMP
$env:ATRIO_SIN_RED = '1'
$env:ATRIO_SIN_TIENDA = '1'
$env:ATRIO_IMPORTAR = 'no'
$env:ATRIO_CAPTURA = $captures
Remove-Item env:ATRIO_RELEASES_URL -ErrorAction SilentlyContinue
# The fullscreen program opens the sound through SDL when it starts, for its music and its navigation sounds. With
# the dummy driver it opens no sound session at all (SDL2 and SDL3 name the variable differently).
$env:SDL_AUDIODRIVER = 'dummy'
$env:SDL_AUDIO_DRIVER = 'dummy'

# Seeded settings: first run is already done, database inside the copy, no wizard on the real screen.
[IO.File]::WriteAllText((Join-Path $appCopy 'config.json'),
    '{"FirstTimeWizardComplete":true,"DatabasePath":"{PlayniteDir}\\library","Language":"es_ES","DisabledPlugins":[]}')
# And its volumes at zero, so that nothing is heard even if a sound session is opened.
[IO.File]::WriteAllText((Join-Path $appCopy 'fullscreenConfig.json'), '{"InterfaceVolume":0,"BackgroundVolume":0}')
[IO.File]::WriteAllText($page, '<html><body><h1>atrio-pagina-local</h1><p>contenido local</p></body></html>')
# The Atrio browser only opens web addresses (http/https) inside the app; a file:// link would go to the system
# browser. Serve the page on loopback instead: local, and no network beyond this machine.
$script:pageServer = $null
$pagePort = 0
try {
    $probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $probe.Start()
    $pagePort = ([System.Net.IPEndPoint]$probe.LocalEndpoint).Port
    $probe.Stop()
}
catch { Fail "cannot find a free loopback port for the local page: $_" }
$python = (Get-Command python -ErrorAction SilentlyContinue)
if ($python -and $pagePort) {
    $script:pageServer = Start-Process $python.Source -ArgumentList "-m http.server $pagePort --bind 127.0.0.1 --directory `"$work`"" -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 1
    $pageUri = "http://127.0.0.1:$pagePort/page.html"
    Write-Output "local page server: $pageUri (pid $($script:pageServer.Id))"
}
else {
    $pageUri = ([Uri]$page).AbsoluteUri
    Fail 'no local page server (python3 or a free loopback port missing)'
}

# The third-party test add-on: it references the program's libraries and must find them at run time through the
# program (probing lib\), not next to itself. Built here from the sources in thirdparty\ unless the folder under
# test already carries a built copy.
$thirdDir = Join-Path $appCopy 'Extensions\ThirdPartyTest'
$prebuilt = Join-Path $App 'Extensions\ThirdPartyTest\ThirdParty.dll'
New-Item -ItemType Directory -Force $thirdDir | Out-Null
if (Test-Path $prebuilt) {
    Copy-Item (Join-Path $App 'Extensions\ThirdPartyTest\*') $thirdDir -Recurse -Force
    Pass 'third-party add-on taken from the folder under test'
}
else {
    $srcDir = Join-Path $scriptDir 'thirdparty'
    $buildDir = Join-Path $work 'thirdparty-build'
    New-Item -ItemType Directory -Force $buildDir | Out-Null
    Copy-Item (Join-Path $srcDir '*') $buildDir -Recurse -Force
    # A dotnet host with no SDK cannot build anything ("Learn about SDK resolution"): a folder copied without
    # .tools\dotnet falls back to the dotnet on PATH, which may be only the host. So accept a candidate only when
    # it lists an SDK, and look where a shared .tools lives too: next to the packages in NUGET_PACKAGES.
    function Find-DotnetWithSdk {
        $candidates = @((Join-Path $root '.tools\dotnet\dotnet.exe'))
        if ($env:NUGET_PACKAGES) {
            $candidates += (Join-Path (Split-Path $env:NUGET_PACKAGES) 'dotnet\dotnet.exe')
        }
        foreach ($dir in ($env:PATH -split ';')) {
            if ($dir) { $candidates += (Join-Path $dir 'dotnet.exe') }
        }
        $command = Get-Command dotnet -ErrorAction SilentlyContinue
        if ($command) { $candidates += $command.Source }
        foreach ($candidate in $candidates) {
            if ($candidate -and (Test-Path $candidate)) {
                $sdks = & $candidate --list-sdks 2>$null
                if ($LASTEXITCODE -eq 0 -and $sdks) { return $candidate }
            }
        }
        return $null
    }
    $dotnet = Find-DotnetWithSdk
    $nuget = Join-Path $root '.tools\nuget'
    if ((Test-Path $nuget) -and -not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = $nuget }
    if (-not $dotnet) {
        Fail 'no dotnet to build the third-party test add-on (and none was found in the folder under test)'
    }
    else {
        & $dotnet build (Join-Path $buildDir 'ThirdParty.csproj') -nologo -c Release -v:q `
            "-p:Platform=x86" "-p:AtrioApp=$appCopy" "-p:OutputPath=$thirdDir\" `
            '-p:DebugType=none' '-p:DebugSymbols=false' '-p:RestoreIgnoreFailedSources=true' 2>&1 | ForEach-Object { Write-Output "build: $_" }
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $thirdDir 'ThirdParty.dll'))) {
            Fail 'building the third-party test add-on failed'
        }
        else {
            Copy-Item (Join-Path $buildDir 'extension.yaml') $thirdDir -Force
            Copy-Item (Join-Path $buildDir 'icon.png') $thirdDir -Force
            Pass 'third-party test add-on built against the program libraries in lib\'
        }
    }
}

# Runs one program of the copy on its own desktop through start_hidden.ps1 and waits for it. Returns its output.
$script:hiddenPid = $null
function Start-Hidden([string]$exe, [string]$arguments, [int]$seconds, [string]$logName) {
    $log = Join-Path $work $logName
    $script:hiddenPid = $null
    $argLine = "-NoProfile -ExecutionPolicy Bypass -File `"$startHidden`" -Exe `"$exe`" -Arguments `"$arguments`" -Seconds $seconds"
    $proc = Start-Process powershell -ArgumentList $argLine -RedirectStandardOutput $log -PassThru -WindowStyle Hidden
    return @{ Process = $proc; Log = $log }
}

function Wait-Hidden($run, [int]$deadlineSeconds) {
    $deadline = (Get-Date).AddSeconds($deadlineSeconds)
    while (-not $run.Process.HasExited -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        $run.Process.Refresh()
    }
    if (-not $run.Process.HasExited) {
        # Still open past the deadline: close only the Atrio process that start_hidden.ps1 reported.
        $text = if (Test-Path $run.Log) { Get-Content $run.Log -Raw } else { '' }
        if ($text -match 'process (\d+)') {
            Stop-Process -Id $Matches[1] -Force -ErrorAction SilentlyContinue
            Write-Output "closing by force the process $($Matches[1]) started by this test"
        }
        try { $run.Process.WaitForExit(20000) | Out-Null } catch { }
    }
    if (Test-Path $run.Log) { Get-Content $run.Log }
    if ((Test-Path $run.Log) -and (Get-Content $run.Log -Raw) -match 'process (\d+) on the desktop') {
        Wait-Gone ([int]$Matches[1])
    }
}

# A closed program can take minutes to be gone on a busy computer: Windows has already given it its exit code
# (Wait-Process returns at once) and still lists it. Until it is off the list, the next Atrio of the copy can not read
# its folder, takes it for another instance of itself and shuts down. So what this test opened is waited for.
function Wait-Gone([int[]]$ids) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $left = @(Get-Process -Id $ids -ErrorAction SilentlyContinue |
            Where-Object { $_.ProcessName -eq 'Atrio' -or $_.ProcessName -eq 'Atrio.Fullscreen' })
        if ($left.Count -gt 0) { Start-Sleep -Seconds 1 }
    } while ($left.Count -gt 0 -and $watch.Elapsed.TotalSeconds -lt 180)
    if ($watch.Elapsed.TotalSeconds -ge 1) {
        Write-Output ('waited {0:N0} s for process {1} to be gone; still listed: {2}' -f $watch.Elapsed.TotalSeconds, ($ids -join ', '), $left.Count)
    }
}

function Read-Log([string]$path) {
    if (Test-Path $path) { return (Get-Content $path -Raw -ErrorAction SilentlyContinue) }
    return ''
}

function Find-AtrioLog {
    $found = Get-ChildItem $appCopy -Recurse -File -Filter 'atrio.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($found) { return $found.FullName }
    return Join-Path $appCopy 'atrio.log'
}

function Stop-MyProcesses {
    $closed = @()
    Get-Process Atrio* -ErrorAction SilentlyContinue | ForEach-Object {
        $path = $null
        try { $path = $_.Path } catch { }
        if ($path -and $path.StartsWith($appCopy, [StringComparison]::OrdinalIgnoreCase)) {
            Write-Output "closing leftover process $($_.Id) ($path)"
            Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
            $closed += $_.Id
        }
    }
    if ($closed.Count -gt 0) { Wait-Gone $closed }
}

try {
    # --- Desktop program, add-ons, both browsers. The bench script ends by itself ('fin' then quit). ---
    # Generous waits at both ends: add-ons such as Achievements finish loading and get their
    # OnApplicationStarted notification a while after the window appears, and the script must not
    # quit the program before that line reaches atrio.log.
    $guion = @(
        'espera 8000'
        'estado'
        'complementos'
        'web'
        "enlace $pageUri"
        'mostrarnavegador'
        'esperanavegador 25'
        'textonavegador 500'
        'espera 15000'
        'espera 2000'
    ) -join "`r`n"
    [IO.File]::WriteAllText((Join-Path $captures 'guion.txt'), $guion)
    Write-Output '--- desktop program (bench) ---'
    $run = Start-Hidden (Join-Path $appCopy 'Atrio.exe') '--hidesplashscreen --nolibupdate' 150 'hidden-desktop.log'
    Wait-Hidden $run 165
    Stop-MyProcesses

    $guionLog = Read-Log (Join-Path $captures 'guion.log')
    $atrioLog = Read-Log (Find-AtrioLog)
    Write-Output '--- bench log ---'
    Write-Output ($guionLog -split "`r?`n" | Select-Object -Last 40)

    if ($guionLog -notmatch 'fin') {
        Fail 'the bench script did not finish (is this a bench build? ATRIO_CAPTURA had no effect, or the program hung)'
    }
    if ($atrioLog -match 'Another process instance\(s\) is already running') {
        Fail 'atrio.log says another Atrio instance is already running: a copy in another folder only counts as a different instance when its process folder can be read; with the owner''s Atrio open under another user this test process shuts itself down'
    }

    # Every add-on installed in the copy must be listed and loaded; the five named ones get their own line.
    $expected = @()
    Get-ChildItem (Join-Path $appCopy 'Extensions') -Directory | ForEach-Object {
        $yaml = Join-Path $_.FullName 'extension.yaml'
        if (Test-Path $yaml) {
            $id = (Select-String -Path $yaml -Pattern '^Id:\s*(.+)$').Matches.Groups[1].Value.Trim()
            $name = (Select-String -Path $yaml -Pattern '^Name:\s*(.+)$').Matches.Groups[1].Value.Trim()
            # Atrio names its achievements add-on after its own section, in the language of the program
            # (ExtensionManifest.FromFile), so the log line carries that name and not the manifest's.
            if ($id -eq 'PlayniteAchievements') {
                $locFile = Join-Path $appCopy 'Localization\es_ES.xaml'
                if (Test-Path $locFile) {
                    $hit = Select-String -Path $locFile -Pattern 'x:Key="LOCAtrioAchievements">([^<]+)<'
                    if ($hit) { $name = $hit.Matches[0].Groups[1].Value }
                }
            }
            if ($id) { $expected += @{ Id = $id; Name = $name; Label = $_.Name } }
        }
    }
    if ($expected.Count -eq 0) { Fail 'no add-on manifests found in the copy (the copy failed?)' }
    if (-not $atrioLog) { Fail 'atrio.log is missing or empty after the desktop run' }
    $manifestLine = ($guionLog -split "`r?`n" | Where-Object { $_ -match 'complementos:' } | Select-Object -Last 1)
    $named = @{
        'GogLibrary_Builtin' = 'GOG'
        'OriginLibrary_Builtin' = 'Origin'
        'StoveLibrary_2a62a584-2cc3-4220-8da6-cf4ac588a439' = 'Stove'
        'PlayniteAchievements' = 'PlayniteAchievements'
        'playnite-indiegala-plugin' = 'Indiegala'
    }
    $missingFromList = @($expected | Where-Object { $manifestLine -notlike "*$($_.Id)*" })
    if (-not $manifestLine) { Fail 'no complementos line in the bench log' }
    elseif ($missingFromList.Count -gt 0) { Fail "add-ons not listed by the program: $($missingFromList.Id -join ', ')" }
    else { Pass "program lists $($expected.Count) add-ons (25 + the third-party test one)" }

    $notLoaded = @()
    foreach ($item in $expected) {
        # Loaded at startup, or already notified of the start: both prove this add-on loaded in this run.
        $loaded = ($atrioLog -match "Loaded plugin: $([regex]::Escape($item.Name)),") -or
                  ($atrioLog -match "Notifying OnApplicationStarted to $([regex]::Escape($item.Name))\b")
        if (-not $loaded) { $notLoaded += $item }
        if ($named.ContainsKey($item.Id)) {
            if ($loaded) { Pass "add-on $($named[$item.Id]) loaded ($($item.Id))" }
            else { Fail "add-on $($named[$item.Id]) not loaded ($($item.Id)), no 'Loaded plugin' line for $($item.Name)" }
        }
    }
    if ($notLoaded.Count -gt 0) {
        Fail "add-ons with no load line in atrio.log: $(($notLoaded | ForEach-Object { "$($_.Id)" }) -join ', ')"
    }
    else { Pass 'every add-on has its Loaded plugin line in atrio.log' }

    $patternFails = 0
    foreach ($pattern in @('Failed to load plugin:', 'Plugin dependencices are not compatible',
                          'Cannot load script extension', 'Failed to load script file',
                          "doesn't have plugin ID specified",
                          'Could not load file or assembly')) {
        $hits = @(($atrioLog -split "`r?`n") | Where-Object { $_ -like "*$pattern*" })
        if ($hits.Count -gt 0) {
            $patternFails++
            Fail "'$pattern' appears $($hits.Count) time(s) in atrio.log, first: $($hits[0].Trim())"
        }
    }
    if ($patternFails -eq 0 -and $atrioLog) { Pass 'no add-on load failures in atrio.log' }

    # The offscreen store view (the browser of Windows) on its local data page, and the Atrio browser on the local file.
    if ($guionLog -match 'navegador: navegador-ok') { Pass 'offscreen store view opened its local page' }
    else { Fail 'offscreen store view did not report navegador-ok for its local page' }
    if ($guionLog -match 'pagina .*atrio-pagina-local') { Pass 'Atrio browser opened the local page' }
    else { Fail 'Atrio browser did not show the local page text (atrio-pagina-local)' }
    $engine = [regex]::Match($guionLog, 'navegador listo en [^:]*: .*\(edge (True|False)\)')
    if ($engine.Success) { Write-Output "Atrio browser engine: edge=$($engine.Groups[1].Value)" }

    # The third-party add-on ran inside Atrio and used Newtonsoft.Json, AngleSharp and Magick from the program.
    $result = Read-Log (Join-Path $thirdDir 'thirdparty-result.txt')
    if ($result -match 'json=\{"ok":42\}' -and $result -match 'anglesharp=hola' -and $result -match 'magick=1x1') {
        Pass "third-party add-on used Newtonsoft.Json, AngleSharp and Magick: $result"
    }
    else { Fail "third-party add-on result missing or wrong: '$result'" }

    # --- Fullscreen program: it stays open on its desktop with no new load failures in the log. ---
    Write-Output '--- fullscreen program ---'
    $logPath = Find-AtrioLog
    $before = (Read-Log $logPath).Length
    $fsRun = Start-Hidden (Join-Path $appCopy 'Atrio.Fullscreen.exe') '--hidesplashscreen --nolibupdate' 18 'hidden-fullscreen.log'
    # Still running after 12 seconds is the pass here: the fullscreen program does not quit by itself.
    $fsDeadline = (Get-Date).AddSeconds(12)
    while (-not $fsRun.Process.HasExited -and (Get-Date) -lt $fsDeadline) {
        Start-Sleep -Seconds 1
        $fsRun.Process.Refresh()
    }
    if (-not $fsRun.Process.HasExited) { Pass 'fullscreen program opened and stayed open' }
    else { Fail "fullscreen program ended before being closed: $(Read-Log $fsRun.Log)" }
    Wait-Hidden $fsRun 25
    Stop-MyProcesses
    $after = Read-Log $logPath
    $newPart = if ($after.Length -gt $before) { $after.Substring($before) } else { '' }
    if ($newPart -match 'Could not load file or assembly|Failed to load plugin:') {
        Fail "fullscreen start logged load failures: $(($newPart -split "`r?`n" | Where-Object { $_ -match 'Could not load|Failed to load' } | Select-Object -First 1))"
    }
    elseif ($newPart) { Pass 'fullscreen start logged no assembly or add-on load failures' }
}
catch {
    Fail "exception: $_"
}
finally {
    Stop-MyProcesses
    if ($script:pageServer -and -not $script:pageServer.HasExited) {
        Stop-Process -Id $script:pageServer.Id -Force -ErrorAction SilentlyContinue
    }
}

if ($failures.Count -gt 0) {
    # Keep what explains the failure in the work folder: the program log and the bench script log, beside the
    # captures. The logging folder inside the copy goes away with it.
    $keptAtrio = Join-Path $work 'atrio.log'
    $keptGuion = Join-Path $work 'guion.log'
    $atrioLogPath = Find-AtrioLog
    if (Test-Path $atrioLogPath) {
        Copy-Item $atrioLogPath $keptAtrio -Force -ErrorAction SilentlyContinue
    }
    $guionLogPath = Join-Path $captures 'guion.log'
    if (Test-Path $guionLogPath) {
        Copy-Item $guionLogPath $keptGuion -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $keptAtrio) { Write-Output "atrio.log kept at $keptAtrio" }
    if (Test-Path $keptGuion) { Write-Output "guion.log kept at $keptGuion" }
    Write-Output "FAILED: $($failures.Count) problem(s); work folder kept at $work"
    if (-not $KeepWork) {
        # Keep the evidence folders on failure, drop the big copy of the program.
        Remove-Item $appCopy -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 1
}
Write-Output 'RIGHT: the folder opens, every add-on loads, both browsers and fullscreen work'
if (-not $KeepWork) { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
exit 0
