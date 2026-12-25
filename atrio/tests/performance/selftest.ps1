# measure.ps1 -SelfTest: checks the sums against the saved sample in sample\. It doesn't open Atrio.
# Dot-sourced by measure.ps1, whose functions it uses.
function Invoke-SelfTest {
    $checks = @{ passed = 0; failed = 0 }
    function Assert-Equal([string]$What, $Got, $Expected) {
        $same = $null -ne $Got
        if ($same -and ($Expected -is [string])) { $same = "$Got" -ceq $Expected }
        elseif ($same) { $same = [Math]::Abs([double]$Got - [double]$Expected) -lt 0.001 }
        if ($same) { $checks.passed++ }
        else {
            $checks.failed++
            Write-Host "FAIL $What : got '$Got', expected '$Expected'"
        }
    }

    $sample = Join-Path $PSScriptRoot 'sample'
    $expected = Read-Json (Join-Path $sample 'expected.json')

    Assert-Equal 'median of three' (Get-Median @(9, 1, 5)) 5
    Assert-Equal 'median of four' (Get-Median @(8, 2, 4, 6)) 5
    Assert-Equal 'median of one' (Get-Median @(7)) 7

    $runs = Read-Json (Join-Path $sample 'runs.json')
    $metrics = @(foreach ($run in $runs) { Get-RunMetrics $run })
    foreach ($property in $expected.firstRun.PSObject.Properties) {
        Assert-Equal "run 1 $($property.Name)" $metrics[0][$property.Name] $property.Value
    }

    $summary = Get-Summary $metrics
    foreach ($property in $expected.summary.PSObject.Properties) {
        $got = $summary[$property.Name]
        Assert-Equal "median of $($property.Name)" $got.median $property.Value[0]
        Assert-Equal "lowest of $($property.Name)" $got.min $property.Value[1]
        Assert-Equal "highest of $($property.Name)" $got.max $property.Value[2]
    }

    Assert-Equal 'runs with events' $summary['open.gc_count'].runs 1

    # What -Resume reads back adds up like what was measured.
    $back = ConvertTo-Table ('{"open.files_opened":10,"open.open_calls":40}' | ConvertFrom-Json)
    Assert-Equal 'figures read back' (Get-Summary @($back, ([ordered]@{ 'open.files_opened' = 20 })))['open.files_opened'].median 15

    # A thread number used again by a new thread, and the time of the process with the ended threads in it.
    function New-Mark($Name, $Cpu, $Start, $Ms) {
        $thread = [pscustomobject]@{ id = 5; start = $Start; ms = $Ms; kind = 'other' }
        $process = [pscustomobject]@{ pid = 1; main = $true; cpu = $Cpu; private = 0; working = 0; managed = 0; threads = @($thread) }
        return [pscustomobject]@{ name = $Name; cpu100ns = 0; readBytes = 0; processes = 1; procs = @($process) }
    }

    $reused = Get-RunMetrics ([pscustomobject]@{ marks = @((New-Mark 'open' 900 1 800), (New-Mark 'walk' 1400 2 300)) })
    Assert-Equal 'new thread with an old number' $reused['walk.cpu_thread_other_ms'] 300
    Assert-Equal 'main process as a whole' $reused['walk.cpu_main_process_ms'] 500

    Assert-Equal 'percent of long times' (Get-Percent 9090000000 18180000000) 50
    Assert-Equal 'percent of nothing' (Get-Percent 0 0) 0
    $sessions = 'Data Collector Set  Type  Status', 'atrio-measure-11  Trace  Running', 'atrio-measure-22  Trace  Running', 'other-33  Trace  Running'
    Assert-Equal 'traces left behind' ((@(Get-LeftoverTraces $sessions @(22))) -join ' ') 'atrio-measure-11'

    # The load of the PC over some hours of processor, in 100 ns units (more than fits in 32 bits). Atrio's part is what
    # its job took by the last mark.
    $loaded = (Read-Json (Join-Path $sample 'runs.json'))[0]
    $own = [double]$loaded.marks[@($loaded.marks).Count - 1].cpu100ns
    $loaded | Add-Member load ([pscustomobject]@{ busy100ns = $own + 20000000000; total100ns = [long]100000000000 })
    $of = Get-RunMetrics $loaded
    Assert-Equal 'PC busy' $of['pc.busy_percent'] 20
    Assert-Equal 'PC busy with others' $of['pc.others_percent'] 20
    Assert-Equal 'the load is never flagged' (Get-Floor 'pc.others_percent') ([double]::MaxValue)

    $five = @(100, 104, 96, 101, 140 | ForEach-Object { [ordered]@{ 'open.cpu_ms' = $_; 'walk.cpu_ms' = 10 } })
    Assert-Equal 'run far from the rest' ((@(Get-Outliers $five)) -join ' ') '4'
    Assert-Equal 'no run far from the rest' @(Get-Outliers $five[0..3]).Count 0
    Assert-Equal 'too few runs to say' @(Get-Outliers $five[3..4]).Count 0

    $rows = @(Compare-Summaries $expected.compare.before $expected.compare.after 10)
    Assert-Equal 'figures compared' $rows.Count 6
    Assert-Equal 'figures that differ' ((@($rows | Where-Object { $_.differs } | ForEach-Object { $_.name })) -join ' ') (@($expected.compare.differs) -join ' ')
    Assert-Equal 'change in percent' ($rows | Where-Object { $_.name -eq 'a.cpu_ms' }).percent 20

    # The comparison as it is typed, from another PowerShell, with the files apart and joined by a comma.
    $before = Join-Path $sample 'compare-before.json'
    $after = Join-Path $sample 'compare-after.json'
    $script = Join-Path $PSScriptRoot 'measure.ps1'
    $line = "$(@($rows | Where-Object { $_.differs }).Count) of $($rows.Count) figures differ by more than 10 %."
    foreach ($files in @($before, $after), @("$before,$after")) {
        $printed = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Compare $files)
        Assert-Equal "compare typed with $($files.Count) argument(s)" $printed[-1] $line
    }

    Assert-Equal 'library of the app' (Get-FileGroup 'C:\w\app\LiteDB.dll' 'C:\w\app' 'C:\w\data') 'app_libraries'
    Assert-Equal 'add-on of the app' (Get-FileGroup 'C:\w\app\Extensions\x\y.dll' 'C:\w\app' 'C:\w\data') 'app_addons'
    Assert-Equal 'cover' (Get-FileGroup 'C:\w\data\library\files\a\b.jpg' 'C:\w\app' 'C:\w\data') 'data_images'
    Assert-Equal 'database' (Get-FileGroup 'C:\w\data\library\games.db' 'C:\w\app' 'C:\w\data') 'data_database'
    Assert-Equal 'outside' (Get-FileGroup 'C:\Windows\win.ini' 'C:\w\app' 'C:\w\data') 'windows_and_other'

    # Every mark of the scenario is a part that gets added up, in the same order.
    $IdleSeconds = 1
    foreach ($kind in 'full', 'warmup') {
        $marks = @(Get-Scenario $kind | Where-Object { $_.mark } | ForEach-Object { $_.mark })
        Assert-Equal "marks of the $kind scenario" ($marks -join ' ') ($PhaseNames -join ' ')
    }

    Assert-Equal 'the start is the third line' (@(Get-Scenario 'start')[2].mark) 'open'

    # The tabs scenario: every change carries a mark, in the order of $TabPhaseNames, and the first visit to each
    # tab is counted apart from the follows (rounds 2 to 4). The warm-up does one round only.
    $tabMarks = @(Get-Scenario 'tabs' | Where-Object { $_.mark } | ForEach-Object { $_.mark })
    Assert-Equal 'marks of the tabs scenario' ($tabMarks -join ' ') ($TabPhaseNames -join ' ')
    Assert-Equal 'first visits counted apart' @($tabMarks | Where-Object { $_ -like '*_first' }).Count 6
    Assert-Equal 'changes in four rounds' @(Get-Scenario 'tabs' | Where-Object { $_.command -like 'barra *' }).Count 48
    Assert-Equal 'changes in the tabs warm-up' @(Get-Scenario 'tabs-warmup' | Where-Object { $_.command -like 'barra *' }).Count 12
    Assert-Equal 'the usual scenario is unchanged' @(Get-Scenario 'full' | Where-Object { $_.command -like 'barra *' }).Count 0

    function New-TabMark($Name, $CpuMs) {
        $thread = [pscustomobject]@{ id = 5; start = 1; ms = $CpuMs; kind = 'ui' }
        $process = [pscustomobject]@{ pid = 1; main = $true; cpu = $CpuMs; private = 0; working = 0; managed = 0; threads = @($thread) }
        return [pscustomobject]@{ name = $Name; cpu100ns = $CpuMs * 10000; readBytes = 0; processes = 1; procs = @($process) }
    }

    # The titles asked for are the ones on the row, accents included, however PowerShell reads this folder.
    $asked = @(Get-Scenario 'tabs-warmup' | Where-Object { $_.command -like 'barra *' } | ForEach-Object { $_.command.Substring(6) })
    $titles = 'Tiendas', 'Descargas', 'Deseos', 'Logros', "Estad$([char]0x00ED)sticas", 'Temas'
    Assert-Equal 'tabs asked for, each with the way back' ($asked -join '|') (($titles | ForEach-Object { $_; 'Biblioteca' }) -join '|')

    $tabRun = [pscustomobject]@{ marks = @((New-TabMark 'open' 1000), (New-TabMark 'tab_tiendas_first' 1700), (New-TabMark 'tab_lib_tiendas_r1' 2000)) }
    $tabMetrics = Get-RunMetrics $tabRun $TabPhaseNames
    Assert-Equal 'first visit of a tab' $tabMetrics['tab_tiendas_first.cpu_ms'] 700
    Assert-Equal 'back to the library' $tabMetrics['tab_lib_tiendas_r1.cpu_ms'] 300
    Assert-Equal 'back to the library on the drawing thread' $tabMetrics['tab_lib_tiendas_r1.cpu_thread_ui_ms'] 300

    $scrolls = @(Get-Scrolls @(
            '10:00:01 deslizar baja (nuevo): 0 -> 43777 px, 174 fps, hueco mediana 4.1; fotogramas con movimiento 1168, salto mediano 19 px',
            '10:00:02 deslizar sube (visto): 43777 -> 0 px, 188 fps, hueco mediana 4.1; fotogramas con movimiento 1270, salto mediano 19 px',
            '10:00:03 recolecciones: 1/0/0'))
    Assert-Equal 'turns of the wheel found' $scrolls.Count 2
    Assert-Equal 'how far down' $scrolls[0].to 43777
    Assert-Equal 'frames moved up' $scrolls[1].frames 1270
    Assert-Equal 'frames per second' $scrolls[1].fps 188

    # Compiling the sources must not leave TEMP/TMP/TMPDIR pointing at its own (deleted) folder.
    $tempBefore = "$env:TEMP|$env:TMP|$env:TMPDIR"
    Add-Sources
    Assert-Equal 'temp variables restored after compiling sources' "$env:TEMP|$env:TMP|$env:TMPDIR" $tempBefore

    $events = New-Object 'System.Collections.Generic.List[RuntimeEvents+Row]'
    foreach ($line in Import-Csv (Join-Path $sample 'events.csv')) {
        $row = New-Object 'RuntimeEvents+Row'
        $row.Time = [long]$line.ms * 10000
        $row.Pid = [int]$line.pid
        $row.Tid = [int]$line.tid
        $row.Id = [int]$line.id
        $row.A = $line.a
        $row.B = $line.b
        $row.C = $line.c
        $row.D = $line.d
        $events.Add($row)
    }

    $totals = [RuntimeEvents]::Summarize($events, [string[]]@('open', 'walk'), [long[]]@(10000000, 20000000), 10)
    foreach ($phase in $totals.Phases) {
        foreach ($property in $expected.events.($phase.phase).PSObject.Properties) {
            Assert-Equal "events $($phase.phase) $($property.Name)" $phase.($property.Name) $property.Value
        }
    }

    for ($i = 0; $i -lt $expected.events.modules.Count; $i++) {
        $want = $expected.events.modules[$i]
        Assert-Equal "compiled module $i" $totals.Modules[$i].module $want.module
        Assert-Equal "methods of $($want.module)" $totals.Modules[$i].methods $want.methods
        Assert-Equal "time of $($want.module)" $totals.Modules[$i].ms $want.ms
    }

    Assert-Equal 'slowest method' $totals.Slowest[0].method $expected.events.slowest

    $libraries = New-Object 'System.Collections.Generic.HashSet[string]'
    [void]$libraries.Add('clr')
    [void]$libraries.Add('WindowsCodecs')
    $none = [string[]]@()
    Assert-Equal 'kind: decoding' ([Profile]::Kind($libraries, $none, 'clr', $false, $false)) 'images'
    Assert-Equal 'kind: collecting comes first' ([Profile]::Kind($libraries, $none, 'clr', $false, $true)) 'garbage collection'
    Assert-Equal 'kind: compiling' ([Profile]::Kind($libraries, $none, 'clr', $true, $false)) 'compiling (JIT)'
    [void]$libraries.Remove('WindowsCodecs')
    Assert-Equal 'kind: runtime' ([Profile]::Kind($libraries, $none, 'clr', $false, $false)) 'runtime (memory, types, loading)'
    Assert-Equal 'kind: loader' ([Profile]::Kind($libraries, [string[]]@('LdrLoadDll'), 'clr', $false, $false)) 'loading libraries'
    Assert-Equal 'kind: our own code' ([Profile]::Kind($libraries, $none, [Profile]::OwnCode, $false, $false)) "Atrio's own C#"

    # Samples with names: an add-on's function, a compilation and a collection.
    $sampled = New-Object 'System.Collections.Generic.List[Sampler+Sample]'
    foreach ($item in @(@(1000, 7, 300, 0x5005), @(1500, 7, 100, 0x6005), @(3150000, 9, 200, 0x6005))) {
        $one = New-Object 'Sampler+Sample'
        $one.Time = $item[0]; $one.Tid = $item[1]; $one.Cycles = $item[2]; $one.Frames = [uint32[]]@($item[3])
        $sampled.Add($one)
    }

    function New-Row($Time, $Id, $A, $B, $C, $D, $E) {
        $row = New-Object 'RuntimeEvents+Row'
        $row.Time = $Time; $row.Pid = 10; $row.Tid = 7; $row.Id = $Id; $row.A = $A; $row.B = $B; $row.C = $C; $row.D = $D; $row.E = $E
        return $row
    }

    $rows = New-Object 'System.Collections.Generic.List[RuntimeEvents+Row]'
    $rows.Add((New-Row 100 152 'm1' 'C:\app\Extensions\Steam\SteamLibrary.dll'))
    $rows.Add((New-Row 110 152 'm2' 'C:\app\Playnite.dll'))
    $rows.Add((New-Row 120 143 'f1' 'm1' '20480' 'Steam.Client.Load' '256'))
    $rows.Add((New-Row 1400 145 'f2' 'm2' 'Playnite' 'Open'))
    $rows.Add((New-Row 1600 143 'f2' 'm2' '24576' 'Playnite.Open' '256'))
    $rows.Add((New-Row 3100000 9 '1'))
    $rows.Add((New-Row 3200000 3))
    $exports = New-Object 'System.Collections.Generic.List[Profile+Method]'
    $costs = [Profile]::Add($sampled, [Native+Module[]]@(), $rows, 10, 'C:\app', $exports, [string[]]@('open'), [long[]]@(10000000))
    Assert-Equal 'sampled costs' $costs.Count 3
    Assert-Equal 'dearest first' $costs[0].function 'Steam.Client.Load'
    Assert-Equal 'its owner' $costs[0].owner 'add-on Steam'
    Assert-Equal 'its kind' $costs[0].kind "add-ons' own C#"
    Assert-Equal 'its cycles' $costs[0].cycles 300
    Assert-Equal 'sample while collecting' $costs[1].kind 'garbage collection'
    Assert-Equal 'its function' $costs[1].function 'Playnite.Open'
    Assert-Equal 'sample while compiling' $costs[2].kind 'compiling (JIT)'
    Assert-Equal 'what it compiles' $costs[2].function 'compiling Playnite'

    $one = [pscustomobject]@{ phase = 'open'; kind = 'images'; owner = 'Atrio'; function = 'A'; ms = 10 }
    $two = [pscustomobject]@{ phase = 'open'; kind = 'images'; owner = 'Atrio'; function = 'A'; ms = 30 }
    $rare = [pscustomobject]@{ phase = 'open'; kind = 'disk'; owner = 'Atrio'; function = 'B'; ms = 90 }
    $merged = @(Merge-Profiles @(@($one), @($two, $rare), @($two)))
    Assert-Equal 'merged costs' $merged.Count 1
    Assert-Equal 'median cost' $merged[0].ms 30
    Assert-Equal 'breakdown table' (@(Format-Profile @([pscustomobject]@{ phase = 'open'; kind = 'images'; owner = 'Atrio'; function = 'A'; ms = 500 })) -contains '| images | 500 |') 1

    Write-Host "$($checks.passed) checks passed, $($checks.failed) failed"
    if ($checks.failed -gt 0 -or $checks.passed -eq 0) { return 1 }
    return 0
}
