// Reads the runtime's events of an event trace file (garbage collections, methods compiled on the fly, assemblies
// loaded) and adds them up by part of the scenario. C# 5, for Windows PowerShell 5.1.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

public static class RuntimeEvents
{
    public sealed class Row
    {
        /// <summary>UTC, in ticks.</summary>
        public long Time;
        public int Pid, Tid, Id;
        /// <summary>The fields used of each event, see Fill.</summary>
        public string A, B, C, D, E;
    }

    public sealed class Phase
    {
        public string phase;
        public int gc_count, gc_gen2, jit_methods, assemblies, exceptions;
        public double gc_ms, jit_ms;
    }

    public sealed class Module
    {
        public string phase, module;
        public int methods;
        public double ms;
    }

    public sealed class Method
    {
        public string phase, module, method;
        public double ms;
    }

    public sealed class Totals
    {
        public readonly List<Phase> Phases = new List<Phase>();
        public readonly List<Module> Modules = new List<Module>();
        public readonly List<Method> Slowest = new List<Method>();
    }

    public const int GcStart = 1, GcRestartEnd = 3, GcSuspendBegin = 9, Exception = 80, MethodLoad = 143, MethodJitStart = 145, ModuleLoad = 152,
        AssemblyLoad = 154;

    // The event tracing API itself: the event log reader takes many minutes with a trace of a few hundred MB.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void RecordCallback(IntPtr record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logfile);
    [DllImport("advapi32.dll")]
    private static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")]
    private static extern int CloseTrace(ulong handle);

    private static readonly Guid Runtime = new Guid("e13c0d23-ccbc-4e12-931b-d9cc2eee27e4");

    private static string Text(IntPtr data, ref int offset, int length)
    {
        var start = offset;
        while (offset + 1 < length && Marshal.ReadInt16(data, offset) != 0) offset += 2;
        var text = Marshal.PtrToStringUni(IntPtr.Add(data, start), (offset - start) / 2);
        offset += 2;
        return text;
    }

    private static string Number(IntPtr data, int offset, int size, int length)
    {
        if (offset + size > length) return null;
        var value = size == 8 ? unchecked((ulong)Marshal.ReadInt64(data, offset)) : unchecked((uint)Marshal.ReadInt32(data, offset));
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // The fields this file uses of each event, from the layouts in the runtime's manifest.
    private static bool Fill(Row row, IntPtr data, int length)
    {
        switch (row.Id)
        {
            case GcStart: row.A = Number(data, 4, 4, length); return true;          // generation
            case GcSuspendBegin: row.A = Number(data, 0, 4, length); return true;   // reason
            case MethodLoad:                                                         // method and module ids, address, name, size
                if (length < 38) return false;
                row.A = Number(data, 0, 8, length);
                row.B = Number(data, 8, 8, length);
                row.C = Number(data, 16, 8, length);
                row.E = Number(data, 24, 4, length);
                var from = 36;
                var space = Text(data, ref from, length);
                row.D = space + "." + Text(data, ref from, length);
                return true;
            case MethodJitStart:
                if (length < 24) return false;
                row.A = Number(data, 0, 8, length);
                row.B = Number(data, 8, 8, length);
                var offset = 24;
                row.C = Text(data, ref offset, length);
                row.D = Text(data, ref offset, length);
                return true;
            case ModuleLoad:
                if (length < 26) return false;
                row.A = Number(data, 0, 8, length);
                var at = 24;
                row.B = Text(data, ref at, length);
                return true;
            case GcRestartEnd:
            case AssemblyLoad:
            case Exception:
                return true;
            default:
                return false;
        }
    }

    public static List<Row> Read(string path, int[] processIds)
    {
        var wanted = new HashSet<int>(processIds);
        var rows = new List<Row>();
        Exception failure = null;
        RecordCallback callback = record =>
        {
            try
            {
                // EVENT_RECORD of a 64-bit caller.
                var processId = Marshal.ReadInt32(record, 12);
                if (!wanted.Contains(processId)) return;

                var provider = new byte[16];
                Marshal.Copy(IntPtr.Add(record, 24), provider, 0, 16);
                if (new Guid(provider) != Runtime) return;

                var row = new Row
                {
                    Time = DateTime.FromFileTimeUtc(Marshal.ReadInt64(record, 16)).Ticks,
                    Pid = processId,
                    Tid = Marshal.ReadInt32(record, 8),
                    Id = (ushort)Marshal.ReadInt16(record, 40)
                };
                var length = (ushort)Marshal.ReadInt16(record, 86);
                if (Fill(row, Marshal.ReadIntPtr(record, 96), length)) rows.Add(row);
            }
            catch (System.Exception e)
            {
                failure = e;
            }
        };

        // EVENT_TRACE_LOGFILEW of a 64-bit caller: the file name, "give me event records" and the callback.
        var logfile = Marshal.AllocHGlobal(512);
        var name = Marshal.StringToHGlobalUni(path);
        try
        {
            for (var i = 0; i < 512; i += 8) Marshal.WriteInt64(logfile, i, 0);
            Marshal.WriteIntPtr(logfile, 0, name);
            Marshal.WriteInt32(logfile, 28, 0x10000000);
            Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));
            var handle = OpenTraceW(logfile);
            if (handle == ulong.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());

            var status = ProcessTrace(new ulong[] { handle }, 1, IntPtr.Zero, IntPtr.Zero);
            CloseTrace(handle);
            GC.KeepAlive(callback);
            if (status != 0) throw new Win32Exception(status);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(logfile);
        }

        if (failure != null) throw new InvalidOperationException("Reading the events failed: " + failure.Message);
        return rows;
    }

    /// <summary>A part goes from the end of the previous one (or the start) to its own end, in UTC ticks.</summary>
    public static Totals Summarize(IEnumerable<Row> rows, string[] phases, long[] ends, int slowest)
    {
        var totals = new Totals();
        foreach (var name in phases) totals.Phases.Add(new Phase { phase = name });

        var sorted = new List<Row>(rows);
        // Events of different processors can be out of order in the file.
        sorted.Sort((a, b) => a.Time.CompareTo(b.Time));
        var modules = new Dictionary<string, string>();
        foreach (var row in sorted)
        {
            if (row.Id != ModuleLoad) continue;
            var path = row.B ?? string.Empty;
            var name = path.Substring(path.LastIndexOf('\\') + 1);
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 4);
            }

            modules[row.Pid + "/" + row.A] = name.Length == 0 ? "(made at run time)" : name;
        }

        var compiling = new Dictionary<string, Row>();
        var suspended = new Dictionary<int, long>();
        var byModule = new Dictionary<string, Module>();
        var methods = new List<Method>();
        foreach (var row in sorted)
        {
            var index = 0;
            while (index < ends.Length && row.Time > ends[index]) index++;
            if (index >= phases.Length) continue;

            var phase = totals.Phases[index];
            if (row.Id == GcSuspendBegin)
            {
                // Only the pauses asked by the collector: 1 for a collection, 6 to prepare a background one.
                if (row.A == "1" || row.A == "6") suspended[row.Pid] = row.Time;
            }
            else if (row.Id == GcRestartEnd)
            {
                long start;
                if (suspended.TryGetValue(row.Pid, out start))
                {
                    suspended.Remove(row.Pid);
                    phase.gc_ms += (row.Time - start) / 10000.0;
                }
            }
            else if (row.Id == GcStart)
            {
                phase.gc_count++;
                if (row.A == "2") phase.gc_gen2++;
            }
            else if (row.Id == MethodJitStart)
            {
                compiling[row.Pid + "/" + row.Tid + "/" + row.A] = row;
            }
            else if (row.Id == MethodLoad)
            {
                var key = row.Pid + "/" + row.Tid + "/" + row.A;
                Row started;
                if (!compiling.TryGetValue(key, out started)) continue;

                compiling.Remove(key);
                var ms = (row.Time - started.Time) / 10000.0;
                string module;
                if (!modules.TryGetValue(row.Pid + "/" + started.B, out module)) module = "(unknown)";
                phase.jit_methods++;
                phase.jit_ms += ms;
                Module sum;
                if (!byModule.TryGetValue(phase.phase + "/" + module, out sum))
                {
                    sum = new Module { phase = phase.phase, module = module };
                    byModule[phase.phase + "/" + module] = sum;
                }

                sum.methods++;
                sum.ms += ms;
                methods.Add(new Method { phase = phase.phase, module = module, method = started.C + "." + started.D, ms = ms });
            }
            else if (row.Id == AssemblyLoad)
            {
                phase.assemblies++;
            }
            else if (row.Id == Exception)
            {
                phase.exceptions++;
            }
        }

        totals.Modules.AddRange(byModule.Values);
        totals.Modules.Sort((a, b) => b.ms.CompareTo(a.ms));
        methods.Sort((a, b) => b.ms.CompareTo(a.ms));
        totals.Slowest.AddRange(methods.GetRange(0, Math.Min(slowest, methods.Count)));
        return totals;
    }
}
