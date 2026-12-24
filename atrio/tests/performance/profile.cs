// Where the processor time of a 32-bit process goes, seen from outside: every few milliseconds it reads the stack of
// each thread that has used processor since the last look, and weighs the sample by the cycles used. The runtime's
// events give names to the compiled code, and say when it was compiling or collecting. C# 5; 64-bit caller.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

public sealed class Sampler
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint Wow64SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Wow64GetThreadContext(IntPtr thread, byte[] context);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern void GetSystemTimePreciseAsFileTime(out long time);
    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint milliseconds);

    public sealed class Sample
    {
        /// <summary>UTC, in ticks.</summary>
        public long Time;
        public int Tid;
        public ulong Cycles;
        /// <summary>Addresses, the innermost first.</summary>
        public uint[] Frames;
    }

    public readonly List<Sample> Samples = new List<Sample>();
    public readonly Dictionary<long, Native.Module> Modules = new Dictionary<long, Native.Module>();

    private readonly int processId;
    private readonly Thread thread;
    private volatile bool stop;

    public Sampler(int processId)
    {
        this.processId = processId;
        thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public void Stop()
    {
        stop = true;
        thread.Join();
    }

    private void Loop()
    {
        var process = OpenProcess(0x400 | 0x10, false, processId);
        var handles = new Dictionary<int, IntPtr>();
        var used = new Dictionary<int, ulong>();
        var clock = Stopwatch.StartNew();
        var threadsAt = -1000L;
        var modulesAt = -1000L;
        var stack = new byte[256 * 1024];
        var page = new byte[4096];
        var context = new byte[716];
        timeBeginPeriod(1);
        try
        {
            while (!stop)
            {
                if (clock.ElapsedMilliseconds - modulesAt > 500)
                {
                    modulesAt = clock.ElapsedMilliseconds;
                    foreach (var module in Native.Modules(processId)) Modules[module.Base] = module;
                }

                if (clock.ElapsedMilliseconds - threadsAt > 50)
                {
                    threadsAt = clock.ElapsedMilliseconds;
                    try
                    {
                        foreach (ProcessThread item in Process.GetProcessById(processId).Threads)
                        {
                            // Suspend, read the context and query.
                            if (!handles.ContainsKey(item.Id)) handles[item.Id] = OpenThread(0x0002 | 0x0008 | 0x0040, false, item.Id);
                        }
                    }
                    catch (ArgumentException)
                    {
                        break;
                    }
                }

                foreach (var pair in handles)
                {
                    ulong cycles;
                    if (pair.Value == IntPtr.Zero || !QueryThreadCycleTime(pair.Value, out cycles)) continue;
                    ulong before;
                    used.TryGetValue(pair.Key, out before);
                    // Less than some tens of microseconds: it hasn't really run.
                    if (cycles - before < 100000) continue;

                    used[pair.Key] = cycles;
                    if (Wow64SuspendThread(pair.Value) == uint.MaxValue) continue;
                    uint[] frames = null;
                    long time;
                    GetSystemTimePreciseAsFileTime(out time);
                    try
                    {
                        // CONTEXT_i386 | control registers.
                        Array.Copy(BitConverter.GetBytes(0x00010001), context, 4);
                        if (Wow64GetThreadContext(pair.Value, context)) frames = Walk(process, context, stack, page);
                    }
                    finally
                    {
                        ResumeThread(pair.Value);
                    }

                    if (frames != null)
                    {
                        Samples.Add(new Sample { Time = DateTime.FromFileTimeUtc(time).Ticks, Tid = pair.Key, Cycles = cycles - before, Frames = frames });
                    }
                }

                Thread.Sleep(4);
            }
        }
        finally
        {
            timeEndPeriod(1);
            foreach (var handle in handles.Values) if (handle != IntPtr.Zero) CloseHandle(handle);
            CloseHandle(process);
        }
    }

    // Follows the frame pointers, which 32-bit Windows and .NET code keep.
    private static uint[] Walk(IntPtr process, byte[] context, byte[] stack, byte[] page)
    {
        var frameBase = BitConverter.ToUInt32(context, 180);
        var instruction = BitConverter.ToUInt32(context, 184);
        var top = BitConverter.ToUInt32(context, 196);
        var frames = new List<uint> { instruction };

        var length = 0;
        IntPtr read;
        var address = (long)top;
        while (length < stack.Length)
        {
            var size = (int)(4096 - (address & 4095));
            size = Math.Min(size, stack.Length - length);
            if (!ReadProcessMemory(process, new IntPtr(address), page, new IntPtr(size), out read)) break;
            Array.Copy(page, 0, stack, length, size);
            length += size;
            address += size;
            // Most stacks end within a few pages; the frame pointers say where to go on.
            if (length >= 64 * 1024 && frameBase < address) break;
        }

        // Inside a system call or a function without a frame, the first thing on the stack is usually the return address.
        if (length >= 4) frames.Add(BitConverter.ToUInt32(stack, 0));

        var current = frameBase;
        while (frames.Count < 96 && current >= top && (long)current - top + 8 <= length)
        {
            var offset = (int)(current - top);
            var next = BitConverter.ToUInt32(stack, offset);
            var back = BitConverter.ToUInt32(stack, offset + 4);
            if (back > 0x10000) frames.Add(back);
            if (next <= current) break;
            current = next;
        }

        return frames.ToArray();
    }
}

/// <summary>Puts names to the samples and adds them up.</summary>
public static class Profile
{
    public sealed class Method
    {
        public uint Start, End;
        public string Module, Name;
    }

    public sealed class Cost
    {
        public string phase, kind, owner, function;
        public double cycles;
    }

    private sealed class Interval
    {
        public long Start, End;
        public Method Compiling;
    }

    private static readonly string[] Ours = { "Atrio", "Playnite", "Playnite.SDK", "Atrio.Fullscreen", "PlayniteAchievementsHelper" };

    private static readonly string[] Plumbing = { "ntdll", "kernelbase", "kernel32", "win32u", "msvcrt", "ucrtbase", "wow64", "wow64cpu", "wow64win" };

    public const string OwnCode = "(Atrio's code)", AddOnCode = "(an add-on's code)";

    private static bool IsAddOn(Dictionary<string, string> paths, string module, string app)
    {
        string path;
        return paths.TryGetValue(module, out path) && path.StartsWith(app + "\\Extensions\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string AddOnName(string path, string app)
    {
        var rest = path.Substring(app.Length + "\\Extensions\\".Length);
        return "add-on " + rest.Substring(0, Math.Max(0, rest.IndexOf('\\')));
    }

    private static string FileName(string path)
    {
        var name = path.Substring(path.LastIndexOf('\\') + 1);
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring(0, name.Length - 4);
        }

        return name.Length == 0 ? "(made at run time)" : name;
    }

    private static T Find<T>(List<T> sorted, Func<T, long> start, long value) where T : class
    {
        var low = 0;
        var high = sorted.Count - 1;
        T found = null;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (start(sorted[middle]) <= value)
            {
                found = sorted[middle];
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    /// <summary>The exported functions of a 32-bit library that start with any of the prefixes, with where each ends.</summary>
    public static List<Method> Exports(string path, long imageBase, string[] prefixes)
    {
        var data = File.ReadAllBytes(path);
        var header = BitConverter.ToInt32(data, 0x3C);
        var sections = BitConverter.ToUInt16(data, header + 6);
        var sectionTable = header + 24 + BitConverter.ToUInt16(data, header + 20);
        Func<uint, int> offset = rva =>
        {
            for (var i = 0; i < sections; i++)
            {
                var at = sectionTable + i * 40;
                var start = BitConverter.ToUInt32(data, at + 12);
                var size = BitConverter.ToUInt32(data, at + 16);
                if (rva >= start && rva < start + size) return (int)(rva - start + BitConverter.ToUInt32(data, at + 20));
            }

            return -1;
        };

        var directory = offset(BitConverter.ToUInt32(data, header + 0x78));
        var functions = offset(BitConverter.ToUInt32(data, directory + 28));
        var names = offset(BitConverter.ToUInt32(data, directory + 32));
        var ordinals = offset(BitConverter.ToUInt32(data, directory + 36));
        var all = new List<uint>();
        var functionCount = BitConverter.ToInt32(data, directory + 20);
        for (var i = 0; i < functionCount; i++) all.Add(BitConverter.ToUInt32(data, functions + i * 4));
        all.Sort();

        var result = new List<Method>();
        var nameCount = BitConverter.ToInt32(data, directory + 24);
        for (var i = 0; i < nameCount; i++)
        {
            var at = offset(BitConverter.ToUInt32(data, names + i * 4));
            var end = at;
            while (data[end] != 0) end++;
            var name = System.Text.Encoding.ASCII.GetString(data, at, end - at);
            foreach (var prefix in prefixes)
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var rva = BitConverter.ToUInt32(data, functions + BitConverter.ToUInt16(data, ordinals + i * 2) * 4);
                var next = all.BinarySearch(rva);
                var limit = next >= 0 && next + 1 < all.Count ? all[next + 1] : rva + 512;
                result.Add(new Method { Start = (uint)(imageBase + rva), End = (uint)(imageBase + limit), Module = "ntdll", Name = name });
                break;
            }
        }

        result.Sort((a, b) => a.Start.CompareTo(b.Start));
        return result;
    }

    /// <summary>
    /// One cost for each part, kind of work, owner and function. A part goes from the end of the previous one to its own
    /// end. "modules" are the libraries of the process, "app" its folder, "exports" the system functions to look for.
    /// </summary>
    public static List<Cost> Add(IList<Sampler.Sample> samples, IEnumerable<Native.Module> modules, IEnumerable<RuntimeEvents.Row> events,
        int processId, string app, IList<Method> exports, string[] phases, long[] ends)
    {
        var native = new List<Native.Module>(modules);
        native.Sort((a, b) => a.Base.CompareTo(b.Base));
        var managedModules = new Dictionary<string, string>();
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in native) paths[FileName(module.Path)] = module.Path;
        var rows = new List<RuntimeEvents.Row>();
        foreach (var row in events) if (row.Pid == processId) rows.Add(row);
        rows.Sort((a, b) => a.Time.CompareTo(b.Time));
        foreach (var row in rows)
        {
            if (row.Id != RuntimeEvents.ModuleLoad) continue;
            var path = row.B ?? string.Empty;
            managedModules[row.A] = FileName(path);
            if (path.Length > 0) paths[FileName(path)] = path;
        }

        var methods = new List<Method>();
        var collections = new List<Interval>();
        var compilations = new Dictionary<int, List<Interval>>();
        var compiling = new Dictionary<string, RuntimeEvents.Row>();
        var suspended = 0L;
        foreach (var row in rows)
        {
            if (row.Id == RuntimeEvents.GcSuspendBegin && (row.A == "1" || row.A == "6"))
            {
                suspended = row.Time;
            }
            else if (row.Id == RuntimeEvents.GcRestartEnd && suspended != 0)
            {
                collections.Add(new Interval { Start = suspended, End = row.Time });
                suspended = 0;
            }
            else if (row.Id == RuntimeEvents.MethodJitStart)
            {
                compiling[row.Tid + "/" + row.A] = row;
            }
            else if (row.Id == RuntimeEvents.MethodLoad)
            {
                string module;
                if (row.B == null || !managedModules.TryGetValue(row.B, out module)) module = "(unknown)";
                var start = (uint)ulong.Parse(row.C);
                var method = new Method { Start = start, End = start + uint.Parse(row.E), Module = module, Name = row.D };
                methods.Add(method);
                RuntimeEvents.Row started;
                if (!compiling.TryGetValue(row.Tid + "/" + row.A, out started)) continue;
                compiling.Remove(row.Tid + "/" + row.A);
                List<Interval> list;
                if (!compilations.TryGetValue(row.Tid, out list)) compilations[row.Tid] = list = new List<Interval>();
                list.Add(new Interval { Start = started.Time, End = row.Time, Compiling = method });
            }
        }

        methods.Sort((a, b) => a.Start.CompareTo(b.Start));
        foreach (var list in compilations.Values) list.Sort((a, b) => a.Start.CompareTo(b.Start));

        var totals = new Dictionary<string, Cost>();
        var frames = new List<string>();
        foreach (var sample in samples)
        {
            var index = 0;
            while (index < ends.Length && sample.Time > ends[index]) index++;
            if (index >= phases.Length) continue;

            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var compiled = new List<Method>();
            var system = new List<string>();
            // The innermost code that isn't the plumbing of Windows: it is who is really working.
            string worker = null;
            foreach (var address in sample.Frames)
            {
                var method = Find(methods, m => m.Start, address);
                if (method != null && address < method.End)
                {
                    compiled.Add(method);
                    libraries.Add(method.Module);
                    if (worker == null) worker = method.Module;
                    continue;
                }

                var module = Find(native, m => m.Base, address);
                if (module == null || address >= module.Base + module.Size) continue;

                var name = FileName(module.Path);
                libraries.Add(name);
                var lower = name.ToLowerInvariant();
                if (lower == "ntdll" || lower == "win32u")
                {
                    var export = Find(exports as List<Method> ?? new List<Method>(exports), m => m.Start, address);
                    if (export != null && address < export.End) system.Add(export.Name);
                }

                if (worker == null && Array.IndexOf(Plumbing, lower) < 0) worker = name;
            }

            var working = worker ?? "Windows";
            if (compiled.Count > 0 && working == compiled[0].Module)
            {
                if (IsAddOn(paths, working, app)) working = AddOnCode;
                else if (Array.IndexOf(Ours, working) >= 0) working = OwnCode;
            }

            Interval jit = null;
            List<Interval> mine;
            if (compilations.TryGetValue(sample.Tid, out mine))
            {
                var found = Find(mine, i => i.Start, sample.Time);
                if (found != null && sample.Time <= found.End) jit = found;
            }

            var pause = Find(collections, i => i.Start, sample.Time);
            var kind = Kind(libraries, system, working, jit != null, pause != null && sample.Time <= pause.End);

            // Who asked for it: the innermost function of Atrio or of an add-on on the stack. The function that only
            // runs the message loop says nothing.
            var owner = "(no Atrio code on the stack)";
            var function = worker ?? "Windows";
            foreach (var method in compiled)
            {
                if (method.Name.EndsWith("ProgramEntry.Main", StringComparison.Ordinal)) continue;

                if (IsAddOn(paths, method.Module, app)) owner = AddOnName(paths[method.Module], app);
                else if (Array.IndexOf(Ours, method.Module) >= 0) owner = "Atrio";
                else continue;

                function = method.Name;
                break;
            }

            if (jit != null)
            {
                function = "compiling " + jit.Compiling.Module;
                if (IsAddOn(paths, jit.Compiling.Module, app)) owner = AddOnName(paths[jit.Compiling.Module], app);
            }

            var key = phases[index] + "|" + kind + "|" + owner + "|" + function;
            Cost cost;
            if (!totals.TryGetValue(key, out cost))
            {
                totals[key] = cost = new Cost { phase = phases[index], kind = kind, owner = owner, function = function };
            }

            cost.cycles += sample.Cycles;
        }

        var result = new List<Cost>(totals.Values);
        result.Sort((a, b) => b.cycles.CompareTo(a.cycles));
        return result;
    }

    private static bool Any(HashSet<string> libraries, params string[] prefixes)
    {
        foreach (var library in libraries)
        {
            foreach (var prefix in prefixes)
            {
                if (library.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What kind of work a sample is, from what is on its stack. The first that applies. "worker" is the innermost code
    /// that isn't the plumbing of Windows: OwnCode, AddOnCode or the name of a library.
    /// </summary>
    public static string Kind(HashSet<string> libraries, IList<string> system, string worker, bool compiling, bool collecting)
    {
        if (collecting) return "garbage collection";
        if (compiling || Any(libraries, "clrjit")) return "compiling (JIT)";
        if (Any(libraries, "WindowsCodecs", "Magick", "PhotoSauce")) return "images";
        if (Any(libraries, "wpfgfx", "d3d", "dxgi", "nvd3d", "nvwgf", "atiu", "amdxx", "amdxn", "atid", "igd", "igc")) return "WPF drawing";
        if (Any(libraries, "libcef", "CefSharp", "WebView2", "Microsoft.Web.WebView2", "chrome_elf")) return "browser";
        if (Any(libraries, "LiteDB", "SQLite", "SQLNado", "e_sqlite", "winsqlite")) return "database";
        foreach (var name in system) if (name.StartsWith("Ldr", StringComparison.Ordinal)) return "loading libraries";
        foreach (var name in system) if (name.IndexOf("File", StringComparison.Ordinal) >= 0) return "disk";
        if (worker == OwnCode) return "Atrio's own C#";
        if (worker == AddOnCode) return "add-ons' own C#";
        if (Any(libraries, "System.Xaml")) return "XAML and themes";
        if (Any(libraries, "PresentationFramework", "PresentationCore", "WindowsBase", "DWrite", "PresentationNative")) return "WPF layout, styles and binding";
        if (string.Equals(worker, "clr", StringComparison.OrdinalIgnoreCase)) return "runtime (memory, types, loading)";
        if (worker.StartsWith("mscorlib", StringComparison.OrdinalIgnoreCase) || worker.StartsWith("System", StringComparison.OrdinalIgnoreCase)) return ".NET libraries";
        return "other code";
    }
}
