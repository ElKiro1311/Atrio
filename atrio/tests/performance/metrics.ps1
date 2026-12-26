# The sums of measure.ps1: from the raw samples of each run to the figures, their medians and the comparison of two
# measurements. Nothing here opens Atrio, so -SelfTest checks all of it against a saved sample.
# Windows PowerShell 5.1.

# The parts of the scenario, in order. Each one ends at the mark with its name; it starts where the previous one ended.
$PhaseNames = @('open', 'walk', 'card_first', 'card_next', 'card_back', 'search', 'filter', 'game_view', 'view', 'wheel', 'idle')

# The parts of the tabs scenario (-Scenario tabs), in order: from the library to each tab of the row and back,
# four rounds. The first visit to a tab is its own figure (tab_<tab>_first); the returns to the library are
# tab_lib_<tab>_r<round>. The tab slugs are the short names of Tiendas, Descargas, Deseos, Logros,
# Estadísticas and Temas. After the rounds, two minutes quiet with every page kept: 'idle'.
$TabSlugs = @('tiendas', 'descargas', 'deseos', 'logros', 'estadisticas', 'temas')
$TabPhaseNames = @('open')
foreach ($round in 1..4) {
    foreach ($slug in $TabSlugs) {
        $TabPhaseNames += $(if ($round -eq 1) { "tab_${slug}_first" } else { "tab_${slug}_r$round" })
        $TabPhaseNames += "tab_lib_${slug}_r$round"
    }
}
$TabPhaseNames += 'idle'

# The marks where memory is reported, and the name it gets.
$MemoryMarks = [ordered]@{ 'open' = 'open'; 'walk' = 'after_walk'; 'idle' = 'after_idle' }

function Get-Median([double[]]$Values) {
    if ($Values.Count -eq 0) { return $null }
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return [double]$sorted[$middle] }
    return ([double]$sorted[$middle - 1] + [double]$sorted[$middle]) / 2
}

# Whole percent. Processor times in 100 ns units don't fit in 32 bits, so both are doubles.
function Get-Percent([double]$Part, [double]$Whole) { return [Math]::Round($Part * 100.0 / [Math]::Max(1.0, $Whole), 0) }

# Processor time of each kind of thread between two marks. A thread that didn't exist at the first one counts whole.
function Get-ThreadMs($Start, $End, [bool]$MainProcess) {
    $before = @{}
    if ($Start) {
        foreach ($process in $Start.procs) {
            foreach ($thread in $process.threads) { $before["$($process.pid)/$($thread.id)/$($thread.start)"] = [double]$thread.ms }
        }
    }

    $kinds = @{}
    foreach ($process in $End.procs) {
        if ([bool]$process.main -ne $MainProcess) { continue }
        foreach ($thread in $process.threads) {
            $key = "$($process.pid)/$($thread.id)/$($thread.start)"
            $spent = [double]$thread.ms
            if ($before.ContainsKey($key)) { $spent -= $before[$key] }
            if (-not $kinds.ContainsKey($thread.kind)) { $kinds[$thread.kind] = 0.0 }
            $kinds[$thread.kind] += $spent
        }
    }

    return $kinds
}

function Add-Memory($Metrics, $Mark, [string]$Name) {
    $private = 0.0; $main = 0.0; $working = 0.0; $managed = 0.0
    foreach ($process in $Mark.procs) {
        $private += [double]$process.private
        $working += [double]$process.working
        $managed += [double]$process.managed
        if ($process.main) { $main += [double]$process.private }
    }

    $mb = 1048576.0
    $Metrics["memory.$Name.private_mb"] = [Math]::Round($private / $mb, 1)
    $Metrics["memory.$Name.managed_mb"] = [Math]::Round($managed / $mb, 1)
    $Metrics["memory.$Name.private_main_process_mb"] = [Math]::Round($main / $mb, 1)
    $Metrics["memory.$Name.private_other_processes_mb"] = [Math]::Round(($private - $main) / $mb, 1)
    $Metrics["memory.$Name.working_set_mb"] = [Math]::Round($working / $mb, 1)
    $Metrics["memory.$Name.processes"] = @($Mark.procs).Count
}

# The figures of one run, from its raw samples. $Phases are the marks of the scenario that ran, in order.
function Get-RunMetrics($Run, [string[]]$Phases = $PhaseNames) {
    $metrics = [ordered]@{}
    $marks = @{}
    foreach ($mark in $Run.marks) { $marks[$mark.name] = $mark }

    $previous = $null
    foreach ($phase in $Phases) {
        if (-not $marks.ContainsKey($phase)) { continue }
        $mark = $marks[$phase]
        $cpu = [double]$mark.cpu100ns
        $read = [double]$mark.readBytes
        $started = [double]$mark.processes
        if ($previous) {
            $cpu -= [double]$previous.cpu100ns
            $read -= [double]$previous.readBytes
            $started -= [double]$previous.processes
        }

        $metrics["$phase.cpu_ms"] = [Math]::Round($cpu / 10000.0, 0)
        $metrics["$phase.read_mb"] = [Math]::Round($read / 1048576.0, 1)
        if ($phase -eq 'open') { $metrics["open.processes_started"] = $started }

        # Of the main process as a whole, which keeps the time of the threads that ended (the ones by kind don't).
        $whole = @($mark.procs | Where-Object { $_.main })
        if ($whole.Count -eq 1 -and $null -ne $whole[0].cpu) {
            $spent = [double]$whole[0].cpu
            if ($previous) { $spent -= [double](@($previous.procs | Where-Object { $_.main })[0].cpu) }
            $metrics["$phase.cpu_main_process_ms"] = [Math]::Round($spent, 0)
        }

        $main = Get-ThreadMs $previous $mark $true
        foreach ($kind in 'ui', 'render', 'runtime', 'other') {
            $value = 0.0
            if ($main.ContainsKey($kind)) { $value = $main[$kind] }
            $metrics["$phase.cpu_thread_${kind}_ms"] = [Math]::Round($value, 0)
        }

        $others = 0.0
        foreach ($value in (Get-ThreadMs $previous $mark $false).Values) { $others += $value }
        $metrics["$phase.cpu_other_processes_ms"] = [Math]::Round($others, 0)
        $previous = $mark
    }

    foreach ($name in $MemoryMarks.Keys) {
        if ($marks.ContainsKey($name)) { Add-Memory $metrics $marks[$name] $MemoryMarks[$name] }
    }

    if ($Run.ready) {
        $metrics['open.ready_cpu_ms'] = [Math]::Round([double]$Run.ready.cpu100ns / 10000.0, 0)
        $metrics['open.ready_seconds'] = [Math]::Round([double]$Run.ready.ms / 1000.0, 2)
    }

    if ($null -ne $Run.listed) { $metrics['open.games_listed'] = [double]$Run.listed }
    # The walk is the first two turns of the wheel (down and up) and the short wheel, the third. With frames drawn at
    # the pace of the screen, a busy PC draws fewer: these say how many there were.
    $scrolls = @($Run.scrolls)
    if ($scrolls.Count -ge 2 -and $scrolls[0]) {
        $metrics['walk.pixels'] = [double]$scrolls[0].to
        $metrics['walk.frames'] = [double]$scrolls[0].frames + [double]$scrolls[1].frames
        $metrics['walk.fps'] = [double]$scrolls[0].fps
    }

    if ($scrolls.Count -ge 3) {
        $metrics['wheel.frames'] = [double]$scrolls[2].frames
        $metrics['wheel.fps'] = [double]$scrolls[2].fps
    }

    # How busy the whole PC was during the run, and how much of that wasn't Atrio: context, not a figure of Atrio.
    if ($Run.load -and [double]$Run.load.total100ns -gt 0) {
        $own = [double]$Run.marks[@($Run.marks).Count - 1].cpu100ns
        $metrics['pc.busy_percent'] = Get-Percent $Run.load.busy100ns $Run.load.total100ns
        $metrics['pc.others_percent'] = Get-Percent ([Math]::Max(0.0, [double]$Run.load.busy100ns - $own)) $Run.load.total100ns
    }

    # What the runtime's events say (absent when the user may not open an event session).
    if ($Run.events) {
        foreach ($phase in $Phases) {
            $data = $Run.events | Where-Object { $_.phase -eq $phase } | Select-Object -First 1
            if (-not $data) { continue }
            foreach ($name in 'gc_count', 'gc_gen2', 'gc_ms', 'jit_methods', 'jit_ms', 'assemblies', 'exceptions') {
                $metrics["$phase.$name"] = [Math]::Round([double]$data.$name, 1)
            }
        }
    }

    return $metrics
}

# The runs (their positions) with a main figure further than $Percent from the median of all of them.
function Get-Outliers($RunMetrics, [double]$Percent = 25, [string[]]$Names = @('open.cpu_ms', 'walk.cpu_ms', 'memory.open.private_mb')) {
    $all = @($RunMetrics)
    $far = @()
    if ($all.Count -lt 3) { return $far }
    foreach ($name in $Names) {
        $median = Get-Median ([double[]]@($all | ForEach-Object { if ($_.Contains($name)) { $_[$name] } }))
        if (-not $median) { continue }
        for ($i = 0; $i -lt $all.Count; $i++) {
            if ($all[$i].Contains($name) -and [Math]::Abs($all[$i][$name] - $median) * 100.0 / $median -gt $Percent) { $far += $i }
        }
    }

    return @($far | Sort-Object -Unique)
}

# Figures read back from JSON, as the table they were.
function ConvertTo-Table($Figures) {
    $table = [ordered]@{}
    foreach ($property in $Figures.PSObject.Properties) { $table[$property.Name] = $property.Value }
    return $table
}

# Median, lowest and highest of every figure over the runs.
function Get-Summary($RunMetrics) {
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($run in $RunMetrics) {
        foreach ($name in $run.Keys) { if (-not $names.Contains($name)) { $names.Add($name) } }
    }

    $summary = [ordered]@{}
    foreach ($name in $names) {
        $values = New-Object System.Collections.Generic.List[double]
        foreach ($run in $RunMetrics) { if ($run.Contains($name)) { $values.Add([double]$run[$name]) } }
        $array = $values.ToArray()
        $sorted = @($array | Sort-Object)
        $summary[$name] = [ordered]@{
            median = [Math]::Round((Get-Median $array), 2)
            min = $sorted[0]
            max = $sorted[$sorted.Count - 1]
            runs = $sorted.Count
        }
    }

    return $summary
}

# Below this absolute difference a change is noise, whatever the percentage.
function Get-Floor([string]$Name) {
    if ($Name -match 'seconds$|^pc\.') { return [double]::MaxValue }
    if ($Name -match 'read_mb$') { return 5.0 }
    if ($Name -match '_mb$') { return 10.0 }
    if ($Name -match 'gc_ms$|jit_ms$') { return 50.0 }
    if ($Name -match '_ms$') { return 100.0 }
    if ($Name -match 'fps$') { return [double]::MaxValue }
    if ($Name -match 'files|open_calls|jit_methods|pixels|frames') { return 20.0 }
    return 2.0
}

# Two measurements side by side. "differs" marks what is more than the tolerance apart and above the noise floor.
# Seconds are never marked: the clock only gives an idea.
function Compare-Summaries($Before, $After, [double]$Tolerance = 10) {
    $rows = @()
    foreach ($property in $Before.PSObject.Properties) {
        $name = $property.Name
        $other = $After.PSObject.Properties[$name]
        if (-not $other) { continue }
        $a = [double]$property.Value.median
        $b = [double]$other.Value.median
        $percent = $null
        if ($a -ne 0) { $percent = [Math]::Round(($b - $a) * 100.0 / [Math]::Abs($a), 1) }
        $far = [Math]::Abs($b - $a) -gt (Get-Floor $name)
        if ($null -ne $percent) { $far = $far -and [Math]::Abs($percent) -gt $Tolerance }
        $rows += [pscustomobject]@{ name = $name; before = $a; after = $b; percent = $percent; differs = $far }
    }

    return $rows
}

function Format-Number($Value) {
    if ($null -eq $Value) { return '-' }
    return ([double]$Value).ToString('0.##', [Globalization.CultureInfo]::InvariantCulture)
}

function Format-SummaryTable($Summary) {
    $lines = @('| figure | median | lowest | highest |', '|---|---:|---:|---:|')
    foreach ($property in $Summary.PSObject.Properties) {
        $v = $property.Value
        $lines += "| $($property.Name) | $(Format-Number $v.median) | $(Format-Number $v.min) | $(Format-Number $v.max) |"
    }

    return $lines
}

function Format-ComparisonTable($Rows) {
    $lines = @('| figure | before | after | change % | |', '|---|---:|---:|---:|---|')
    foreach ($row in $Rows) {
        $flag = ''
        if ($row.differs) { $flag = 'differs' }
        $lines += "| $($row.name) | $(Format-Number $row.before) | $(Format-Number $row.after) | $(Format-Number $row.percent) | $flag |"
    }

    return $lines
}

# The median of every cost over the profile runs; a run where it doesn't appear counts as zero.
function Merge-Profiles($Profiles) {
    $all = @($Profiles)
    $values = [ordered]@{}
    $first = @{}
    for ($i = 0; $i -lt $all.Count; $i++) {
        foreach ($cost in $all[$i]) {
            $key = "$($cost.phase)|$($cost.kind)|$($cost.owner)|$($cost.function)"
            if (-not $values.Contains($key)) {
                $values[$key] = New-Object double[] $all.Count
                $first[$key] = $cost
            }

            $values[$key][$i] += [double]$cost.ms
        }
    }

    foreach ($key in $values.Keys) {
        $cost = $first[$key]
        $ms = [Math]::Round((Get-Median $values[$key]), 1)
        if ($ms -gt 0) { [pscustomobject]@{ phase = $cost.phase; kind = $cost.kind; owner = $cost.owner; function = $cost.function; ms = $ms } }
    }
}

function Add-Group($Costs, [string]$Property, [string]$Title) {
    $lines = @('', "| $Title | ms |", '|---|---:|')
    foreach ($group in $Costs | Group-Object $Property | Sort-Object { -($_.Group | Measure-Object ms -Sum).Sum }) {
        $sum = ($group.Group | Measure-Object ms -Sum).Sum
        if ($sum -ge 20) { $lines += "| $($group.Name) | $(Format-Number ([Math]::Round($sum))) |" }
    }

    return $lines
}

# The sampled processor time of the main process: by kind of work and by owner for each part, then the dearest functions.
function Format-Profile($Costs) {
    $lines = @()
    # The phases of whichever scenario ran, in the order the costs carry them.
    foreach ($phase in @($Costs | ForEach-Object { $_.phase } | Select-Object -Unique)) {
        $mine = @($Costs | Where-Object { $_.phase -eq $phase })
        if ($mine.Count -eq 0) { continue }
        $total = ($mine | Measure-Object ms -Sum).Sum
        if ($total -lt 200) { continue }
        $lines += @('', "## $phase`: $(Format-Number ([Math]::Round($total))) ms sampled in the main process")
        $lines += Add-Group $mine 'kind' 'kind of work'
        $lines += Add-Group $mine 'owner' 'whose'

        $lines += @('', '| kind of work | whose | function (or code) | ms |', '|---|---|---|---:|')
        foreach ($cost in $mine | Sort-Object { -$_.ms } | Select-Object -First 25) {
            $lines += "| $($cost.kind) | $($cost.owner) | $($cost.function) | $(Format-Number $cost.ms) |"
        }
    }

    return $lines
}

# Files opened by one run, by place. $Paths are the distinct files that exist, $App and $Data the folders of that run.
function Get-FileGroup([string]$Path, [string]$App, [string]$Data) {
    $inApp = $Path.StartsWith($App + '\', [StringComparison]::OrdinalIgnoreCase)
    if ($inApp) {
        $rest = $Path.Substring($App.Length + 1)
        if ($rest -match '^Extensions\\') { return 'app_addons' }
        if ($rest -match '^Themes\\') { return 'app_themes' }
        if ($rest -match '^Localization\\') { return 'app_texts' }
        if ($rest -match '\.(dll|exe|winmd)$') { return 'app_libraries' }
        return 'app_other'
    }

    if ($Path.StartsWith($Data + '\', [StringComparison]::OrdinalIgnoreCase)) {
        $rest = $Path.Substring($Data.Length + 1)
        if ($rest -match '^library\\files\\') { return 'data_images' }
        if ($rest -match '^library\\') { return 'data_database' }
        if ($rest -match '^ExtensionsData\\') { return 'data_addons' }
        if ($rest -match '^(browsercache|browser|cache)\\') { return 'data_caches' }
        return 'data_other'
    }

    return 'windows_and_other'
}
