# Where Atrio spends time and memory

One command, the same scenario every time, on copies of the app and of the data.

```powershell
# A build with the test bench (needs source\Playnite.DesktopApp\Atrio\AtrioCaptura.cs, which isn't published):
atrio\tools\build.ps1 -Bench -Output output\Bench

# Measure it: a warm-up, five runs of the whole scenario, five starts that count files and five runs that say in
# which functions the processor time goes. About an hour.
atrio\tests\performance\measure.ps1 -App output\Bench -Data <test data> -Work <scratch folder> -Label before

# Measure only the row of tabs: from the library to each tab and back, four rounds, with a mark per change.
atrio\tests\performance\measure.ps1 -App output\Bench -Data <test data> -Work <scratch folder> -Label tabs -Scenario tabs -Processors 4

# Compare two measurements (only what differs by more than 10 % and more than the noise floor is flagged):
atrio\tests\performance\measure.ps1 -Compare <scratch>\results\before.json <scratch>\results\after.json

# Check the sums against the saved sample. Atrio isn't opened.
atrio\tests\performance\measure.ps1 -SelfTest
```

If it is cut off, run it again with the same arguments and `-Resume`: the passes already finished are kept.

It leaves `<scratch>\results\<label>.json` and `<label>.md` (median, lowest and highest of every figure), and the raw
samples of each run next to them.

## What it does

Atrio runs on a desktop of its own, so nothing is seen, with `ATRIO_SIN_RED`, `ATRIO_SIN_TIENDA`, `ATRIO_IMPORTAR=no`
and a proxy that goes nowhere. It is closed by closing the job it was started in, so only what the script started ends.

The scenario: start and show the whole library; wheel to the bottom of it and back; open one game, then eight more;
search by typing; filter; open a game again and change between list, grid and details in the library view; a short
wheel over all games; two minutes without touching anything.

With `-Scenario tabs` the tour is only the row of tabs: from the library (`barra`, which the bench already knows)
to Tiendas, Descargas, Deseos, Logros, Estadísticas and Temas, and back to Biblioteca, four rounds, and then the
same quiet wait as the usual scenario (`-IdleSeconds`, marked `idle`): every page has been seen and is kept, so
what still works with nobody touching anything shows there. Every change
carries a mark — `tab_<tab>_first` for the first visit to a tab, `tab_<tab>_r<round>` for rounds two to four, and
`tab_lib_<tab>_r<round>` for each return to the library — so the first visit is counted apart from the ones after.
The warm-up does one round first. The usual scenario doesn't change, and `-SelfTest` checks the marks of both.
On the hidden desktop the frames carry false gaps of up to 100 ms, so for tab changes the figures that count are
processor time (above all `cpu_thread_ui_ms`, the thread that draws) and the order of the marks, not the clock;
the real pace of a 240 Hz screen can't be seen there.

| figure | what it is |
|---|---|
| `<part>.cpu_ms` | processor time of **all** its processes, the browser's included |
| `<part>.cpu_main_process_ms` | processor time of the main process alone |
| `<part>.cpu_thread_*` | of the threads it has at the end of the part: interface, WPF drawing, .NET's own, the rest |
| `<part>.read_mb` | bytes asked from files by those processes (libraries mapped into memory don't count) |
| `open.ready_*` | until the library is shown and the interface is idle |
| `memory.*.private_mb` | private bytes of all processes; `managed_mb`, what .NET has committed inside them |
| `<part>.gc_*`, `jit_*` | collections and their pauses, methods compiled on the fly (the runtime's own events) |
| `open.files_opened` | distinct files the main process opens while starting, and by place (`open.files.*`) |
| `walk.frames`, `walk.fps` | frames that moved: frames follow the screen, so a busy PC draws fewer and spends less |
| `pc.busy_percent`, `pc.others_percent` | how busy the whole PC was during the run, in all and without Atrio |

A run whose processor time to open or to walk, or whose memory at open, is more than 25 % from the median is done again
once; the one left out stays in the JSON (`discarded`).

After the table comes the breakdown of the processor time of the main process, part by part: by kind of work, by owner
(Atrio or each add-on) and by function. It is sampled from outside, without changing the program: every few
milliseconds the stack of each busy thread is read and weighed by the cycles it used. Those runs are not counted in the
figures, because looking slows Atrio down.

`seconds` are only an idea: on a busy PC the clock lies. Compare processor time, memory and counts.

## Limits

- The bench build behaves as the released one except for what it skips under test (see `AtrioInfo.IsTestRun`), and
  nothing is drawn on a real screen: the cost of the graphics card isn't here.
- `gc_*` and `jit_*` need permission to open an event session (the "Performance Log Users" group, or administrator).
  `jit_ms` is the time between the two events of each method, so it grows when the processor is busy.
- Files are counted by running Atrio under a debugger with two breakpoints in `ntdll`; only the main process, and only
  while starting. It needs 64-bit PowerShell and a 32-bit Atrio.
- The breakdown is statistical. The framework is precompiled, so its functions show as their library; Atrio's and the
  add-ons' show by name. A thread sampled while waiting keeps the cycles under what it waits in.
- Atrio and the script are kept to the logical processors named by `-Processors` (8 by default) and to below normal
  priority: compare only with the same number.
- `-Work` is mirrored into (`app` and `data` inside it); give it a folder of its own.
