# Measures where Atrio spends processor time and memory, the same way every time. See README.md.
#
#   measure.ps1 -App <bench build folder> -Data <test data folder> -Work <scratch folder> [-Label name] [-Resume]
#   measure.ps1 -App <bench build folder> -Data <test data folder> -Work <scratch folder> -Scenario tabs [...]
#   measure.ps1 -Compare before.json after.json
#   measure.ps1 -SelfTest
#
# Atrio runs on a desktop of its own, without network and on copies of the app and the data, made inside -Work.
# It needs a build with the test bench (atrio\tools\build.ps1 -Bench). Windows PowerShell 5.1, 64-bit.
param(
    [string]$App = '',
    [string]$Data = '',
    [string]$Work = '',
    [string]$Label = 'measure',
    [int]$Runs = 5,
    # Runs that only count the files opened while starting (Atrio runs under a debugger, so nothing else is taken).
    [int]$FileRuns = 5,
    # Runs that say in which functions the processor time goes (their figures aren't counted: looking slows Atrio down).
    [int]$ProfileRuns = 5,
    [int]$IdleSeconds = 120,
    [int]$Width = 3440,
    [int]$Height = 1390,
    # Wheel notches to go through the whole library, and milliseconds between them.
    [int]$Notches = 340,
    [int]$NotchPause = 30,
    [string]$StoreToFilter = 'Steam',
    # Which tour the bench follows: 'full' (the usual one) or 'tabs' (the row of tabs, four rounds).
    [string]$Scenario = 'full',
    # Lets Atrio reach the network: its settings get a proxy that goes nowhere otherwise.
    [switch]$Online,
    # Logical processors Atrio and the script may use: the same number gives comparable figures.
    [int]$Processors = 8,
    [string[]]$Compare,
    [double]$Tolerance = 10,
    # Goes on with a measurement that was cut off: the passes already finished under -Label are kept.
    [switch]$Resume,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'metrics.ps1')

function Read-Json([string]$Path) { return [IO.File]::ReadAllText($Path) | ConvertFrom-Json }

function Save-Text([string]$Path, $Content) {
    [IO.File]::WriteAllText($Path, ($Content -join "`r`n") + "`r`n", (New-Object Text.UTF8Encoding $false))
}

function Add-Sources {
    if ('Native' -as [type]) { return }
    $sources = @('native.cs', 'events.cs', 'profile.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ })
    try {
        Add-Type -Path $sources -ReferencedAssemblies 'System.Core'
    }
    catch {
        # Add-Type compiles in the temp folder: if that one is not writable, use a folder of our own and retry.
        # The folder goes away afterwards, so the temp variables have to go back to what they were.
        $fallback = Join-Path $PSScriptRoot ('.tmp-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force $fallback | Out-Null
        $savedTemp = @($env:TEMP, $env:TMP, $env:TMPDIR)
        $env:TEMP = $fallback; $env:TMP = $fallback; $env:TMPDIR = $fallback
        try { Add-Type -Path $sources -ReferencedAssemblies 'System.Core' }
        finally {
            $env:TEMP = $savedTemp[0]; $env:TMP = $savedTemp[1]; $env:TMPDIR = $savedTemp[2]
            Remove-Item $fallback -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

# Copies a folder so that both are the same. Only ever into a folder this script made.
function Copy-Folder([string]$From, [string]$To) {
    $mark = "$To.made-by-measure"
    if ((Test-Path $To) -and -not (Test-Path $mark)) { throw "$To exists and measure.ps1 didn't make it: not touching it" }
    New-Item -ItemType Directory -Force (Split-Path $To) | Out-Null
    Set-Content $mark 'measure.ps1 mirrors a folder here; anything inside can be replaced.'
    & robocopy.exe $From $To /MIR /MT:2 /R:2 /W:1 /NFL /NDL /NJH /NJS /NP /XJ | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE): $From -> $To" }
}

# A data folder can name its library with a full path, which would lead back out of the copy: point it at the copy.
function Set-LibraryPath([string]$Folder) {
    $config = Join-Path $Folder 'config.json'
    if (-not (Test-Path $config)) { return }
    $text = [IO.File]::ReadAllText($config)
    $found = [regex]::Match($text, '("DatabasePath"\s*:\s*")((?:[^"\\]|\\.)*)(")')
    if (-not $found.Success) { return }
    $value = $found.Groups[2].Value.Replace('\\', '\')
    if ($value -notmatch '^([A-Za-z]:|\\\\)' -or $value.StartsWith($Folder + '\', [StringComparison]::OrdinalIgnoreCase)) { return }
    $library = Join-Path $Folder 'library'
    if (-not (Test-Path $library)) { throw "The data folder keeps its library outside itself ($value) and has no library folder" }
    $start = $found.Groups[2].Index
    $text = $text.Substring(0, $start) + $library.Replace('\', '\\') + $text.Substring($start + $found.Groups[2].Length)
    [IO.File]::WriteAllText($config, $text, (New-Object Text.UTF8Encoding $false))
}

function Disable-Network([string]$Folder) {
    foreach ($name in 'Atrio.exe.config', 'Atrio.Fullscreen.exe.config') {
        $path = Join-Path $Folder $name
        if (-not (Test-Path $path)) { continue }
        $text = [IO.File]::ReadAllText($path)
        if ($text.Contains('<system.net>')) { continue }
        $proxy = '<system.net><defaultProxy enabled="true"><proxy usesystemdefault="false" proxyaddress="http://127.0.0.1:9" bypassonlocal="true" /></defaultProxy></system.net>'
        [IO.File]::WriteAllText($path, $text.Replace('</configuration>', "$proxy</configuration>"))
    }
}

# The script the test bench follows. The lines with a name are the marks where a sample is taken.
# Kinds: 'full' is what gets measured; 'start' is only the start; 'warmup' clears any filter the data was saved with
# and then does everything once, so that every counted run finds Atrio as the run before left it.
function Get-Scenario([string]$Kind, [int]$Idle = $IdleSeconds) {
    $steps = New-Object System.Collections.Generic.List[object]
    function Add-Step([string]$Command, [string]$Mark = '') { $steps.Add([pscustomobject]@{ command = $Command; mark = $Mark }) }

    Add-Step 'medir panel todos'
    if ($Kind -eq 'warmup') { foreach ($command in 'filtro', 'tienda Todas', 'instalados no') { Add-Step $command } }
    Add-Step 'espera 6000'
    Add-Step 'espera 3000' 'open'
    if ($Kind -in 'tabs', 'tabs-warmup') {
        # From the library to each tab of the row and back, waiting for the page to settle after every change.
        # Four rounds are counted; the warm-up does one round, so the counted rounds find everything already seen once.
        # The accent is written by its code: Windows PowerShell reads a script without BOM as ANSI.
        $tabs = @(@('Tiendas', 'tiendas'), @('Descargas', 'descargas'), @('Deseos', 'deseos'),
            @('Logros', 'logros'), @("Estad$([char]0x00ED)sticas", 'estadisticas'), @('Temas', 'temas'))
        $rounds = if ($Kind -eq 'tabs') { 4 } else { 1 }
        for ($round = 1; $round -le $rounds; $round++) {
            foreach ($tab in $tabs) {
                $visit = if ($round -eq 1) { "tab_$($tab[1])_first" } else { "tab_$($tab[1])_r$round" }
                Add-Step "barra $($tab[0])"
                Add-Step 'espera 900'
                Add-Step 'espera 600' $visit
                Add-Step 'barra Biblioteca'
                Add-Step 'espera 900'
                Add-Step 'espera 600' "tab_lib_$($tab[1])_r$round"
            }
        }
        # Quiet, with every page seen once and kept: what still works when nobody touches anything.
        Add-Step "espera $($Idle * 1000)"
        Add-Step 'espera 2000' 'idle'
    }
    elseif ($Kind -ne 'start') {
        # Writes down how many games are listed.
        Add-Step 'estado'
        Add-Step "deslizar $Notches $NotchPause 2"
        Add-Step 'espera 4000'
        Add-Step 'espera 3000' 'walk'
        Add-Step 'recorrer 1 3000'
        Add-Step 'espera 2000' 'card_first'
        Add-Step 'recorrer 9 1500'
        Add-Step 'espera 2000' 'card_next'
        Add-Step 'panel todos'
        Add-Step 'espera 3000' 'card_back'
        foreach ($text in 's', 'st', 'sta', 'star') { Add-Step "filtro $text"; Add-Step 'espera 700' }
        Add-Step 'filtro'
        Add-Step 'espera 2000'
        Add-Step 'espera 3000' 'search'
        foreach ($command in 'instalados si', 'instalados no', "tienda $StoreToFilter") { Add-Step $command; Add-Step 'espera 2500' }
        # Writes down how many games the store filter left.
        Add-Step 'estado'
        Add-Step 'tienda Todas'
        Add-Step 'espera 2500'
        Add-Step 'espera 3000' 'filter'
        # The view (details, list, grid) is that of the library pane, which only shows with a game open: the all-games
        # pane is always a grid of covers.
        Add-Step 'recorrer 1 3000'
        Add-Step 'espera 3000' 'game_view'
        foreach ($view in 'List', 'Grid', 'Details') { Add-Step "vista $view"; Add-Step 'espera 3000' }
        Add-Step 'estado'
        Add-Step 'panel todos'
        Add-Step 'espera 3000' 'view'
        Add-Step 'deslizar 40 60 1'
        Add-Step 'espera 2000'
        Add-Step 'espera 3000' 'wheel'
        Add-Step "espera $($Idle * 1000)"
        Add-Step 'espera 2000' 'idle'
    }

    Add-Step 'salir'
    return $steps.ToArray()
}

function Read-Log([string]$Path) {
    if (-not (Test-Path $Path)) { return @() }
    $stream = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]'ReadWrite, Delete'))
    try { return @((New-Object IO.StreamReader($stream)).ReadToEnd() -split "`r?`n" | Where-Object { $_ }) }
    finally { $stream.Dispose() }
}

# What the bench says about each turn of the wheel, in order: how far it got, frames per second and frames that moved.
function Get-Scrolls($Lines) {
    $result = @()
    foreach ($line in $Lines) {
        if ($line -match 'deslizar [^:]+: (\d+) -> (\d+) px, (\d+) fps') {
            $scroll = [ordered]@{ from = [int]$Matches[1]; to = [int]$Matches[2]; fps = [int]$Matches[3]; frames = 0 }
            if ($line -match 'fotogramas con movimiento (\d+)') { $scroll.frames = [int]$Matches[1] }
            $result += $scroll
        }
    }

    return $result
}

function Get-DotNetCounters {
    $result = @{}
    try { $data = (New-Object Diagnostics.PerformanceCounterCategory('.NET CLR Memory')).ReadCategory() } catch { return $result }
    $ids = $data['Process ID']
    $committed = $data['# Total committed Bytes']
    if (-not $ids -or -not $committed) { return $result }
    foreach ($instance in $ids.Keys) {
        $id = [int]$ids[$instance].RawValue
        if ($id -ne 0 -and $instance -ne '_global_') { $result[$id] = [long]$committed[$instance].RawValue }
    }

    return $result
}

$ModuleCache = @{}
function Get-ThreadKind([int]$ProcessId, [long]$Address) {
    if (-not $ModuleCache.ContainsKey($ProcessId)) { $ModuleCache[$ProcessId] = [Native]::Modules($ProcessId) }
    $module = $null
    foreach ($candidate in $ModuleCache[$ProcessId]) {
        if ($Address -ge $candidate.Base -and $Address -lt $candidate.Base + $candidate.Size) { $module = $candidate; break }
    }

    if (-not $module) { return 'other' }
    $name = [IO.Path]::GetFileName($module.Path).ToLowerInvariant()
    if ($name -like 'wpfgfx*') { return 'render' }
    if ($name -in 'clr.dll', 'clrjit.dll', 'mscoreei.dll', 'mscoree.dll') { return 'runtime' }
    return 'other'
}

# Everything taken at a mark: the totals of the job, and the memory and threads of each of its processes.
function Get-Sample($Run, [string]$Name) {
    $totals = $Run.Totals()
    $ModuleCache.Clear()
    $managed = Get-DotNetCounters
    $processes = @()
    foreach ($id in $Run.ProcessIds()) {
        $memory = [Native]::Memory($id)
        if (-not $memory) { continue }
        try { $process = [Diagnostics.Process]::GetProcessById($id); $threads = @($process.Threads) } catch { continue }
        $main = $id -eq $Run.ProcessId
        # The interface thread of the program is the first one it had.
        $first = 0
        if ($main -and $threads.Count -gt 0) {
            $first = ($threads | Sort-Object { try { $_.StartTime.Ticks } catch { [long]::MaxValue } } | Select-Object -First 1).Id
        }

        $list = @(foreach ($thread in $threads) {
                try { $ms = $thread.TotalProcessorTime.TotalMilliseconds } catch { continue }
                # Windows gives the number of a finished thread to a new one: the start time tells them apart.
                try { $started = $thread.StartTime.Ticks } catch { $started = 0 }
                $kind = 'other'
                if ($thread.Id -eq $first) { $kind = 'ui' }
                elseif ($main) { $kind = Get-ThreadKind $id ([Native]::ThreadStartAddress($thread.Id)) }
                [ordered]@{ id = $thread.Id; start = $started; ms = [Math]::Round($ms, 1); kind = $kind }
            })
        $bytes = 0
        if ($managed.ContainsKey($id)) { $bytes = $managed[$id] }
        try { $cpu = [Math]::Round($process.TotalProcessorTime.TotalMilliseconds, 1) } catch { continue }
        $processes += [ordered]@{ pid = $id; name = $process.ProcessName; main = $main; cpu = $cpu; private = $memory[0]; working = $memory[1]; managed = $bytes; threads = $list }
    }

    return [ordered]@{
        name = $Name; utc = [DateTime]::UtcNow.Ticks; cpu100ns = $totals[0] + $totals[1]; readOps = $totals[2]; readBytes = $totals[3]
        processes = $totals[4]; procs = $processes
    }
}

# An event session for the runtime's events. It works for members of "Performance Log Users" and administrators.
function Start-Trace([string]$File) {
    $name = "atrio-measure-$PID"
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    # Keywords: garbage collection, loader, compiler and exceptions. A pass writes a few hundred MB; -max (in MB) is
    # for a session that nobody is left to stop.
    & logman.exe start $name -p Microsoft-Windows-DotNETRuntime 0x8019 5 -o $File -ets -bs 1024 -nb 64 512 -max 1024 2>&1 | Out-Null
    $started = $LASTEXITCODE -eq 0
    $ErrorActionPreference = $old
    if ($started) { return $name }
    return $null
}

function Stop-Trace([string]$Name) {
    if (-not $Name) { return }
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & logman.exe stop $Name -ets 2>&1 | Out-Null
    $ErrorActionPreference = $old
}

# A script that is killed never gets to stop its session, which goes on recording until somebody does. Of the lines
# of "logman query -ets", the sessions of this script whose PowerShell is not among $Running.
function Get-LeftoverTraces($Lines, [int[]]$Running) {
    foreach ($line in $Lines) {
        if ("$line" -match '^(atrio-measure-(\d+))(\s|$)' -and $Running -notcontains [int]$Matches[2]) { $Matches[1] }
    }
}

function Stop-LeftoverTraces {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    # Another measurement may be going on right now: its session stays. This one has none open when it calls.
    $running = @(Get-Process -Name powershell, pwsh -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $PID } | ForEach-Object { $_.Id })
    foreach ($name in @(Get-LeftoverTraces (& logman.exe query -ets 2>&1) $running)) { Stop-Trace $name }
    $ErrorActionPreference = $old
}

function Set-AppEnvironment([string]$Folder) {
    $env:ATRIO_CAPTURA = $Folder
    $env:ATRIO_CAPTURA_ANCHO = "$Width"
    $env:ATRIO_CAPTURA_ALTO = "$Height"
    $env:ATRIO_CAPTURA_EN_PANTALLA = '1'
    $env:ATRIO_SIN_RED = '1'
    $env:ATRIO_SIN_TIENDA = '1'
    $env:ATRIO_IMPORTAR = 'no'
    $env:_NO_DEBUG_HEAP = '1'
    $arguments = '--mute-audio'
    if (-not $Online) { $arguments += ' --proxy-server=127.0.0.1:9' }
    $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = $arguments
}

# One run of the scenario, sampled at its marks.
function Invoke-Run([string]$Folder, [string]$Exe, [string]$DataFolder, $Steps, [bool]$WithEvents, [bool]$WithProfile = $false) {
    New-Item -ItemType Directory -Force $Folder | Out-Null
    foreach ($file in 'guion.log', 'events.etl') {
        $path = Join-Path $Folder $file
        if (Test-Path $path) { Remove-Item $path -Force }
    }

    Save-Text (Join-Path $Folder 'guion.txt') ($Steps | ForEach-Object { $_.command })
    Set-AppEnvironment $Folder
    $log = Join-Path $Folder 'guion.log'
    $trace = $null
    if ($WithEvents) { $trace = Start-Trace (Join-Path $Folder 'events.etl') }
    $run = $null
    $sampler = $null
    $marks = @()
    $ready = $null
    $ids = New-Object System.Collections.Generic.HashSet[int]
    $before = [Native]::SystemTimes()
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $launch = [DateTime]::UtcNow.Ticks
        $run = [Native+Run]::Start($Exe, "--userdatadir `"$DataFolder`" --hidesplashscreen --nolibupdate", $false)
        [void]$ids.Add($run.ProcessId)
        if ($WithProfile) { $sampler = New-Object Sampler($run.ProcessId) }
        $seen = 0
        $length = 0
        $limit = 420 + $IdleSeconds + ($Notches * 2 * ($NotchPause + 40)) / 1000
        while (-not $run.HasExited) {
            if ($clock.Elapsed.TotalSeconds -gt $limit) { throw "Atrio didn't finish in $limit seconds (see $log)" }
            Start-Sleep -Milliseconds 50
            $item = Get-Item $log -ErrorAction SilentlyContinue
            if (-not $item -or $item.Length -eq $length) { continue }
            $length = $item.Length
            $lines = @(Read-Log $log)
            if (-not $ready -and ($lines -match ' tiempo \[panel todos\]')) {
                $totals = $run.Totals()
                $ready = [ordered]@{ ms = $clock.Elapsed.TotalMilliseconds; cpu100ns = $totals[0] + $totals[1]; readBytes = $totals[3] }
            }

            $commands = @($lines -match '^\d\d:\d\d:\d\d > ')
            while ($seen -lt $commands.Count) {
                if ($Steps[$seen].mark) {
                    $sample = Get-Sample $run $Steps[$seen].mark
                    foreach ($process in $sample.procs) { [void]$ids.Add($process.pid) }
                    $marks += $sample
                }

                $seen++
            }
        }
    }
    finally {
        $after = [Native]::SystemTimes()
        if ($sampler) { $sampler.Stop() }
        if ($run) { $run.Dispose() }
        Stop-Trace $trace
    }

    $lines = @(Read-Log $log)
    $errors = @($lines -match ' (ERROR|FATAL) |juego no encontrado|no encontrado$')
    $expected = @($Steps | Where-Object { $_.mark }).Count
    if ($marks.Count -ne $expected) { throw "Only $($marks.Count) of $expected marks were reached (see $log)" }

    $scrolls = Get-Scrolls $lines
    $listed = $null
    foreach ($line in $lines) { if ($line -match ' panel: .*, visibles: (\d+),') { $listed = [int]$Matches[1]; break } }

    $result = [ordered]@{
        launch = $launch; ready = $ready; listed = $listed; scrolls = $scrolls; marks = $marks; errors = $errors; events = $null
        modules = $null; slowest = $null; profile = $null
        log = @($lines -match ' tiempo \[|deslizar |recolecciones|memoria |visibles|ERROR|FATAL')
        load = [ordered]@{ busy100ns = $after[0] - $before[0]; total100ns = $after[1] - $before[1] }
    }

    if ($trace) {
        $names = [string[]]@($marks | ForEach-Object { $_.name })
        $ends = [long[]]@($marks | ForEach-Object { $_.utc })
        $rows = [RuntimeEvents]::Read((Join-Path $Folder 'events.etl'), [int[]]@($ids))
        $totals = [RuntimeEvents]::Summarize($rows, $names, $ends, 60)
        $result.events = @($totals.Phases)
        $result.modules = @($totals.Modules | Where-Object { $_.ms -ge 1 })
        $result.slowest = @($totals.Slowest)
        if ($sampler) { $result.profile = @(Get-Profile $sampler $rows $run.ProcessId (Split-Path $Exe) $names $ends $marks) }
        Remove-Item (Join-Path $Folder 'events.etl') -Force
    }

    return $result
}

# The samples with names, in milliseconds: cycles are turned into time with what the threads of the program took.
function Get-Profile($Sampler, $Rows, [int]$ProcessId, [string]$AppFolder, [string[]]$Names, [long[]]$Ends, $Marks) {
    $ntdll = @($Sampler.Modules.Values | Where-Object { $_.Path -like '*\SysWOW64\ntdll.dll' })
    if ($ntdll.Count -eq 0) { $ntdll = @($Sampler.Modules.Values | Where-Object { $_.Path -like '*\ntdll.dll' } | Sort-Object Base) }
    $path = Join-Path $env:SystemRoot 'SysWOW64\ntdll.dll'
    $exports = [Profile]::Exports($path, $ntdll[0].Base, [string[]]@('Ldr', 'Nt'))
    $costs = [Profile]::Add($Sampler.Samples, [Native+Module[]]@($Sampler.Modules.Values), $Rows, $ProcessId, $AppFolder, $exports, $Names, $Ends)
    $cycles = 0.0
    foreach ($cost in $costs) { $cycles += $cost.cycles }
    $last = $Marks[$Marks.Count - 1]
    $ms = 0.0
    # The whole of the process, with the threads that had already ended.
    foreach ($process in $last.procs) {
        if ($process.main) { $ms += $process.cpu }
    }

    foreach ($cost in $costs) {
        $time = [Math]::Round($cost.cycles * $ms / $cycles, 1)
        if ($time -ge 5) { [ordered]@{ phase = $cost.phase; kind = $cost.kind; owner = $cost.owner; function = $cost.function; ms = $time } }
    }
}

# One start under the debugger, to count the files the program opens.
function Invoke-FileRun([string]$Folder, [string]$Exe, [string]$DataFolder, $Steps) {
    New-Item -ItemType Directory -Force $Folder | Out-Null
    $log = Join-Path $Folder 'guion.log'
    if (Test-Path $log) { Remove-Item $log -Force }
    Save-Text (Join-Path $Folder 'guion.txt') ($Steps | ForEach-Object { $_.command })
    Set-AppEnvironment $Folder
    $run = [Native+Run]::Start($Exe, "--userdatadir `"$DataFolder`" --hidesplashscreen --nolibupdate", $true)
    try {
        # The end of the start is the mark "open": its line is the third command.
        $done = [Func[bool]] { @(@(Read-Log $log) -match '^\d\d:\d\d:\d\d > ').Count -ge 3 }
        $result = [FileCounter]::Watch($done, [Action] { $run.Kill() }, 600)
    }
    finally { $run.Dispose() }

    if (-not $result.Armed) { throw 'The breakpoints for counting files could not be set (is Atrio a 32-bit program?)' }
    if (@(@(Read-Log $log) -match '^\d\d:\d\d:\d\d > ').Count -lt 3) { throw "Atrio didn't finish starting under the debugger (see $log)" }

    $appFolder = Split-Path $Exe
    $files = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
    $missing = 0
    foreach ($name in $result.Opens.Keys) {
        if ($name -notmatch '^\\\?\?\\([A-Za-z]:\\.*)$') { continue }
        $path = $Matches[1]
        if ([IO.File]::Exists($path)) { [void]$files.Add($path) }
        elseif (-not [IO.Directory]::Exists($path)) { $missing++ }
    }

    $groups = @{}
    foreach ($path in $files) {
        $group = Get-FileGroup $path $appFolder $DataFolder
        if (-not $groups.ContainsKey($group)) { $groups[$group] = [ordered]@{ files = 0; mb = 0.0 } }
        $groups[$group].files++
        $groups[$group].mb += (New-Object IO.FileInfo($path)).Length / 1048576.0
    }

    $metrics = [ordered]@{ 'open.files_opened' = $files.Count; 'open.open_calls' = $result.Calls; 'open.paths_not_found' = $missing }
    foreach ($group in $groups.Keys | Sort-Object) { $metrics["open.files.$group"] = $groups[$group].files }
    Save-Text (Join-Path $Folder 'files.txt') ($files | Sort-Object)
    return $metrics
}

# ---------------------------------------------------------------------------------------------------------------- compare

if ($Compare) {
    # From "powershell -File" the two files arrive as one text, or the second one as the next positional argument (-App).
    $files = @($Compare | ForEach-Object { if (Test-Path -LiteralPath $_) { $_ } else { $_ -split ',' } })
    $files += @($App | Where-Object { $_ }) + @($args)
    if ($files.Count -ne 2) { throw 'Usage: measure.ps1 -Compare before.json after.json' }
    $rows = @(Compare-Summaries (Read-Json $files[0]).summary (Read-Json $files[1]).summary $Tolerance)
    Format-ComparisonTable $rows
    $different = @($rows | Where-Object { $_.differs })
    Write-Output ''
    Write-Output "$($different.Count) of $($rows.Count) figures differ by more than $Tolerance %."
    exit 0
}

# ---------------------------------------------------------------------------------------------------------------- self test

if ($SelfTest) {
    . (Join-Path $PSScriptRoot 'selftest.ps1')
    exit (Invoke-SelfTest)
}

# ---------------------------------------------------------------------------------------------------------------- measure

if ($Scenario -notin 'full', 'tabs') { throw "Unknown -Scenario '$Scenario' (it takes 'full' or 'tabs')" }
$scenarioKind = if ($Scenario -eq 'tabs') { 'tabs' } else { 'full' }
$activePhases = if ($Scenario -eq 'tabs') { $TabPhaseNames } else { $PhaseNames }

if (-not $App -or -not $Data -or -not $Work) { throw 'Usage: measure.ps1 -App <bench build> -Data <test data> -Work <scratch folder> (see README.md)' }
if ([IntPtr]::Size -ne 8) { throw 'Run it with the 64-bit PowerShell' }
$App = (Resolve-Path $App).Path.TrimEnd('\')
$Data = (Resolve-Path $Data).Path.TrimEnd('\')
New-Item -ItemType Directory -Force $Work | Out-Null
$Work = (Resolve-Path $Work).Path.TrimEnd('\')
foreach ($source in $App, $Data) {
    if (($Work + '\').StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase) -or ($source + '\').StartsWith($Work + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw '-Work must be apart from -App and -Data'
    }
}

if (-not (Test-Path (Join-Path $App 'Atrio.exe'))) { throw "There is no Atrio.exe in $App" }
# Two at once in the same folder would mirror over each other's copies. Held until this process ends.
try { $lock = [IO.File]::Open((Join-Path $Work 'measure.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
catch { throw "Another measure.ps1 is already using $Work" }
Add-Sources
Stop-LeftoverTraces

# What the script may use, Atrio inherits. Never more than it already had.
$self = Get-Process -Id $PID
$allowed = [long]$self.ProcessorAffinity
$mask = [long]0
$taken = 0
for ($bit = 0; $bit -lt 64 -and $taken -lt $Processors; $bit++) {
    if ($allowed -band ([long]1 -shl $bit)) { $mask = $mask -bor ([long]1 -shl $bit); $taken++ }
}

$self.ProcessorAffinity = [IntPtr]$mask
# Low priority, so as not to get in the way of whoever uses the PC, and the same in every measurement.
$self.PriorityClass = 'BelowNormal'

$appCopy = Join-Path $Work 'app'
$dataCopy = Join-Path $Work 'data'
$results = Join-Path $Work "results\$Label"
New-Item -ItemType Directory -Force $results | Out-Null
# What an earlier measurement with this label left, so that -Resume never picks it up later.
if (-not $Resume) { Get-ChildItem $results -Recurse -File -Include 'raw.json', 'metrics.json', 'profile.json' | Remove-Item -Force }
Write-Output 'copying the app and the data...'
Copy-Folder $App $appCopy
Copy-Folder $Data $dataCopy
Set-LibraryPath $dataCopy
if (-not $Online) { Disable-Network $appCopy }
$exe = Join-Path $appCopy 'Atrio.exe'

$full = Get-Scenario $scenarioKind
$start = Get-Scenario 'start'
# A first time through that isn't counted leaves the caches, the profile and the view as in daily use.
Write-Output 'warming up...'
[void](Invoke-Run (Join-Path $results 'warmup') $exe $dataCopy (Get-Scenario $(if ($Scenario -eq 'tabs') { 'tabs-warmup' } else { 'warmup' }) 5) $false)

$retries = 0
# One counted run. It is done again, once, if the bench logs an error.
function Invoke-Counted([int]$Number, [bool]$Again = $false) {
    $folder = Join-Path $results "run$Number"
    $saved = Join-Path $folder 'raw.json'
    if ($Resume -and -not $Again -and (Test-Path $saved)) {
        Write-Host '  kept from before'
        return (Get-RunMetrics (Read-Json $saved) $activePhases)
    }

    $raw = Invoke-Run $folder $exe $dataCopy $full $true
    if ($raw.errors.Count -gt 0) {
        Write-Host "  the bench logged an error, trying this run again: $($raw.errors[0])"
        $raw = Invoke-Run $folder $exe $dataCopy $full $true
        if ($raw.errors.Count -gt 0) { throw "The scenario doesn't run through: $($raw.errors[0])" }
        $script:retries++
    }

    Save-Text (Join-Path $folder 'raw.json') ($raw | ConvertTo-Json -Depth 8 -Compress)
    # Read back, so that the figures come from the same text the sums can be redone from.
    $metrics = Get-RunMetrics (Read-Json (Join-Path $folder 'raw.json')) $activePhases
    if (-not $raw.events) { Write-Host '  no runtime events (not allowed to open an event session): no collection or compiler figures' }
    Write-Host "  open $($metrics['open.cpu_ms']) ms, walk $($metrics['walk.cpu_ms']) ms, idle $($metrics['idle.cpu_ms']) ms of processor; PC busy $($metrics['pc.busy_percent']) % (not Atrio: $($metrics['pc.others_percent']) %)"
    return $metrics
}

$runMetrics = @()
for ($i = 1; $i -le $Runs; $i++) {
    Write-Output "run $i of $Runs..."
    $runMetrics += Invoke-Counted $i
}

# A run far from the rest (the PC was doing something else) is done again, once.
$discarded = @()
foreach ($index in @(Get-Outliers $runMetrics)) {
    Write-Output "run $($index + 1) is far from the others: doing it again..."
    $discarded += $runMetrics[$index]
    $runMetrics[$index] = Invoke-Counted ($index + 1) $true
}

$fileMetrics = @()
for ($i = 1; $i -le $FileRuns; $i++) {
    Write-Output "counting files, start $i of $FileRuns..."
    $saved = Join-Path $results "files$i\metrics.json"
    if ($Resume -and (Test-Path $saved)) {
        Write-Output '  kept from before'
        $fileMetrics += ConvertTo-Table (Read-Json $saved)
        continue
    }

    $before = [Native]::SystemTimes()
    $one = Invoke-FileRun (Join-Path $results "files$i") $exe $dataCopy $start
    Save-Text $saved ($one | ConvertTo-Json -Compress)
    $fileMetrics += $one
    $after = [Native]::SystemTimes()
    Write-Output "  PC busy $(Get-Percent ($after[0] - $before[0]) ($after[1] - $before[1])) %"
}

$profiles = @()
for ($i = 1; $i -le $ProfileRuns; $i++) {
    Write-Output "looking into functions, run $i of $ProfileRuns..."
    $saved = Join-Path $results "profile$i\profile.json"
    if ($Resume -and (Test-Path $saved)) {
        Write-Output '  kept from before'
        $loaded = Read-Json $saved
        $profiles += , @($loaded | ForEach-Object { $_ })
        continue
    }

    # Less time idle than in the counted runs, but enough to see what runs when nothing is touched.
    $raw = Invoke-Run (Join-Path $results "profile$i") $exe $dataCopy (Get-Scenario $scenarioKind ([Math]::Min(30, $IdleSeconds))) $true $true
    if (-not $raw.profile) { Write-Output '  no runtime events: functions can''t be named'; break }
    Save-Text (Join-Path $results "profile$i\profile.json") (ConvertTo-Json @($raw.profile) -Depth 4 -Compress)
    $profiles += , $raw.profile
    Write-Output "  PC busy $(Get-Percent $raw.load.busy100ns $raw.load.total100ns) %"
}

$costs = @()
if ($profiles.Count -gt 0) {
    $costs = @(Merge-Profiles $profiles)
    Save-Text (Join-Path $results 'profile.json') (ConvertTo-Json $costs -Depth 4 -Compress)
}

$summary = Get-Summary $runMetrics
if ($fileMetrics.Count -gt 0) {
    $files = Get-Summary $fileMetrics
    foreach ($name in $files.Keys) { $summary[$name] = $files[$name] }
}

$info = [ordered]@{
    label = $Label; scenario = $Scenario; date = [DateTime]::Now.ToString('yyyy-MM-dd HH:mm'); runs = $Runs; fileRuns = $FileRuns; idleSeconds = $IdleSeconds
    window = "${Width}x${Height}"; notches = $Notches; runsRepeated = $retries; runsDiscarded = $discarded.Count
    version = (Get-Item $exe).VersionInfo.ProductVersion
    processors = $taken; affinity = [long](Get-Process -Id $PID).ProcessorAffinity; priority = "$((Get-Process -Id $PID).PriorityClass)"
}
$out = Join-Path $Work "results\$Label.json"
Save-Text $out ([ordered]@{ info = $info; summary = $summary; runs = $runMetrics; discarded = $discarded; files = $fileMetrics } | ConvertTo-Json -Depth 8)
$table = @("# $Label ($($info.date), Atrio $($info.version), $Runs runs)", '') + @(Format-SummaryTable (Read-Json $out).summary)
if ($costs.Count -gt 0) { $table += @(Format-Profile $costs) }
Save-Text (Join-Path $Work "results\$Label.md") $table
$table
Write-Output ''
Write-Output "saved: $out"
Stop-LeftoverTraces
exit 0
