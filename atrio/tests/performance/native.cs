// What measure.ps1 needs from Windows: a process on a hidden desktop inside a job object (so that the processor time,
// the bytes read and the memory of every process it starts can be added up, and nothing is left running), and a count
// of the files a process opens, taken from outside with two breakpoints. C# 5, for Windows PowerShell 5.1.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
        public IO_COUNTERS IoInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX
    {
        public uint cb, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr attributes);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr job, int kind, out JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION info, int length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr job, int kind, IntPtr info, int length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out PROCESS_MEMORY_COUNTERS_EX counters, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationThread(IntPtr thread, int kind, out IntPtr value, int length, IntPtr returned);

    /// <summary>A program running on its own desktop, with everything it starts in one job.</summary>
    public sealed class Run : IDisposable
    {
        public int ProcessId;
        private IntPtr desktop, job, process, thread;

        /// <param name="debug">Start it as debugged (only the program itself), for FileCounter.</param>
        public static Run Start(string exe, string arguments, bool debug)
        {
            var run = new Run();
            var name = "AtrioMeasure" + Guid.NewGuid().ToString("N").Substring(0, 8);
            run.desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
            if (run.desktop == IntPtr.Zero) throw new Win32Exception();

            run.job = CreateJobObject(IntPtr.Zero, null);
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            // Kill on close, and end on an unhandled exception without showing anything.
            limits.BasicLimitInformation.LimitFlags = 0x2000 | 0x400;
            if (!SetInformationJobObject(run.job, 9, ref limits, Marshal.SizeOf(limits))) throw new Win32Exception();

            // Inherited by the child: no error boxes on anyone's screen.
            SetErrorMode(0x0001 | 0x0002 | 0x8000);
            var startup = new STARTUPINFO();
            startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            startup.lpDesktop = name;
            PROCESS_INFORMATION information;
            var line = new StringBuilder("\"" + exe + "\" " + arguments);
            var flags = 0x4u | (debug ? 0x2u : 0u);
            if (!CreateProcess(null, line, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, Path.GetDirectoryName(exe), ref startup, out information))
                throw new Win32Exception();

            run.process = information.hProcess;
            run.thread = information.hThread;
            run.ProcessId = information.dwProcessId;
            if (!AssignProcessToJobObject(run.job, run.process))
            {
                var error = Marshal.GetLastWin32Error();
                TerminateProcess(run.process, 1);
                throw new Win32Exception(error);
            }

            ResumeThread(run.thread);
            return run;
        }

        public bool HasExited { get { return WaitForSingleObject(process, 0) == 0; } }

        /// <summary>Processor time (100 ns), read operations and bytes, and processes ever started, of the whole job.</summary>
        public long[] Totals()
        {
            JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION info;
            if (!QueryInformationJobObject(job, 8, out info, Marshal.SizeOf(typeof(JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION)), IntPtr.Zero))
                throw new Win32Exception();
            return new long[] { info.TotalUserTime, info.TotalKernelTime, (long)info.IoInfo.ReadOperationCount, (long)info.IoInfo.ReadTransferCount,
                (long)info.TotalProcesses, (long)info.IoInfo.WriteTransferCount };
        }

        public int[] ProcessIds()
        {
            var size = 8 + 1024 * IntPtr.Size;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryInformationJobObject(job, 3, buffer, size, IntPtr.Zero)) throw new Win32Exception();
                var count = Marshal.ReadInt32(buffer, 4);
                var ids = new int[count];
                for (var i = 0; i < count; i++) ids[i] = (int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size);
                return ids;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>Ends everything in the job at once.</summary>
        public void Kill() { TerminateJobObject(job, 1); }

        public void Dispose()
        {
            if (job != IntPtr.Zero)
            {
                TerminateJobObject(job, 1);
                WaitForSingleObject(process, 10000);
                CloseHandle(job);
                CloseHandle(process);
                CloseHandle(thread);
                job = IntPtr.Zero;
            }

            if (desktop != IntPtr.Zero)
            {
                CloseDesktop(desktop);
                desktop = IntPtr.Zero;
            }
        }
    }

    /// <summary>Processor time of the whole PC since it started, over all its processors: busy and total.</summary>
    public static long[] SystemTimes()
    {
        long idle, kernel, user;
        if (!GetSystemTimes(out idle, out kernel, out user)) return new long[] { 0, 0 };
        // The kernel time includes the idle time.
        return new long[] { kernel + user - idle, kernel + user };
    }

    /// <summary>Private bytes and working set of a process, or null if it's gone.</summary>
    public static long[] Memory(int processId)
    {
        var handle = OpenProcess(0x1000 | 0x10, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            PROCESS_MEMORY_COUNTERS_EX counters;
            if (!GetProcessMemoryInfo(handle, out counters, Marshal.SizeOf(typeof(PROCESS_MEMORY_COUNTERS_EX)))) return null;
            return new long[] { (long)counters.PrivateUsage.ToUInt64(), (long)counters.WorkingSetSize.ToUInt64() };
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MODULEINFO
    {
        public IntPtr Base;
        public uint Size;
        public IntPtr EntryPoint;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EnumProcessModulesEx(IntPtr process, [Out] IntPtr[] modules, int size, out int needed, uint filter);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetModuleFileNameEx(IntPtr process, IntPtr module, StringBuilder path, int size);
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetModuleInformation(IntPtr process, IntPtr module, out MODULEINFO info, int size);

    public sealed class Module
    {
        public long Base, Size;
        public string Path;
    }

    /// <summary>The libraries a process has loaded, of both kinds in a 32-bit one.</summary>
    public static List<Module> Modules(int processId)
    {
        var result = new List<Module>();
        var handle = OpenProcess(0x400 | 0x10, false, processId);
        if (handle == IntPtr.Zero) return result;
        try
        {
            var list = new IntPtr[2048];
            int needed;
            if (!EnumProcessModulesEx(handle, list, list.Length * IntPtr.Size, out needed, 3)) return result;
            var count = Math.Min(list.Length, needed / IntPtr.Size);
            for (var i = 0; i < count; i++)
            {
                var path = new StringBuilder(520);
                MODULEINFO info;
                GetModuleFileNameEx(handle, list[i], path, path.Capacity);
                if (GetModuleInformation(handle, list[i], out info, Marshal.SizeOf(typeof(MODULEINFO))))
                {
                    result.Add(new Module { Base = info.Base.ToInt64(), Size = info.Size, Path = path.ToString() });
                }
            }

            return result;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Where a thread started, which tells what it is (the drawing thread, the runtime, the browser).</summary>
    public static long ThreadStartAddress(int threadId)
    {
        var handle = OpenThread(0x40, false, threadId);
        if (handle == IntPtr.Zero) return 0;
        try
        {
            IntPtr address;
            return NtQueryInformationThread(handle, 9, out address, IntPtr.Size, IntPtr.Zero) == 0 ? address.ToInt64() : 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}

/// <summary>
/// Counts the files a 32-bit process opens: it debugs it (no administrator needed), puts a breakpoint at the start of
/// NtCreateFile and NtOpenFile of its ntdll, and reads the name from the arguments. The first instruction of each is
/// moved aside so that the breakpoint never has to be taken out, and no thread can slip past it.
/// Must run on the thread that started the process. 64-bit caller.
/// </summary>
public static class FileCounter
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WaitForDebugEvent(IntPtr debugEvent, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ContinueDebugEvent(int processId, int threadId, uint status);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, IntPtr size, uint type, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(IntPtr process, IntPtr address, IntPtr size, uint protection, out uint old);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Wow64GetThreadContext(IntPtr thread, byte[] context);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Wow64SetThreadContext(IntPtr thread, byte[] context);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(IntPtr file, StringBuilder path, int size, uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint Continue = 0x00010002, NotHandled = 0x80010001;
    // Offsets inside the 32-bit CONTEXT.
    private const int ContextSize = 716, EipOffset = 184, EspOffset = 196;

    public sealed class Result
    {
        public readonly Dictionary<string, int> Opens = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public int Calls;
        public bool Armed;
    }

    /// <summary>
    /// Attends the debugger's events until the process ends. Once "done" says so it is ended with "end", and still attended:
    /// a debugged process doesn't finish dying, nor let go of what it holds, until its debugger has seen it exit.
    /// </summary>
    public static Result Watch(Func<bool> done, Action end, int timeoutSeconds)
    {
        var result = new Result();
        var buffer = Marshal.AllocHGlobal(512);
        var process = IntPtr.Zero;
        var threads = new Dictionary<int, IntPtr>();
        var breakpoints = new Dictionary<long, long>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lastCheck = 0L;
        var ending = false;
        try
        {
            while (clock.Elapsed.TotalSeconds < timeoutSeconds)
            {
                if (clock.ElapsedMilliseconds - lastCheck > 250)
                {
                    lastCheck = clock.ElapsedMilliseconds;
                    if (!ending && done())
                    {
                        ending = true;
                        end();
                    }
                }

                if (!WaitForDebugEvent(buffer, 100)) continue;

                var code = Marshal.ReadInt32(buffer, 0);
                var processId = Marshal.ReadInt32(buffer, 4);
                var threadId = Marshal.ReadInt32(buffer, 8);
                // The union starts at offset 16 in a 64-bit caller.
                var status = Continue;
                if (code == 3)
                {
                    var file = Marshal.ReadIntPtr(buffer, 16);
                    process = Marshal.ReadIntPtr(buffer, 24);
                    if (file != IntPtr.Zero) CloseHandle(file);
                }
                else if (code == 6)
                {
                    var file = Marshal.ReadIntPtr(buffer, 16);
                    var imageBase = Marshal.ReadInt64(buffer, 24);
                    if (file != IntPtr.Zero)
                    {
                        var path = new StringBuilder(520);
                        GetFinalPathNameByHandle(file, path, path.Capacity, 0);
                        if (!result.Armed && path.ToString().EndsWith(@"\SysWOW64\ntdll.dll", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Armed = Arm(process, imageBase, breakpoints);
                        }

                        CloseHandle(file);
                    }
                }
                else if (code == 1)
                {
                    var exception = unchecked((uint)Marshal.ReadInt32(buffer, 16));
                    var address = Marshal.ReadInt64(buffer, 32);
                    long trampoline;
                    // STATUS_WX86_BREAKPOINT: ours, or the loader's first one.
                    if (!ending && (exception == 0x4000001F || exception == 0x80000003) && breakpoints.TryGetValue(address, out trampoline))
                    {
                        Hit(process, threadId, threads, trampoline, result);
                    }
                    else if (exception != 0x4000001F && exception != 0x80000003)
                    {
                        status = NotHandled;
                    }
                }
                else if (code == 5)
                {
                    ContinueDebugEvent(processId, threadId, status);
                    return result;
                }

                ContinueDebugEvent(processId, threadId, status);
            }

            return result;
        }
        finally
        {
            foreach (var handle in threads.Values) CloseHandle(handle);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static byte[] Read(IntPtr process, long address, int size)
    {
        var data = new byte[size];
        IntPtr read;
        return ReadProcessMemory(process, new IntPtr(address), data, new IntPtr(size), out read) ? data : null;
    }

    private static bool Arm(IntPtr process, long imageBase, Dictionary<long, long> breakpoints)
    {
        var header = BitConverter.ToInt32(Read(process, imageBase + 0x3C, 4), 0);
        var exports = BitConverter.ToUInt32(Read(process, imageBase + header + 0x78, 4), 0);
        var table = Read(process, imageBase + exports, 40);
        var names = BitConverter.ToInt32(table, 24);
        var functions = BitConverter.ToUInt32(table, 28);
        var namePointers = BitConverter.ToUInt32(table, 32);
        var ordinals = BitConverter.ToUInt32(table, 36);
        var nameList = Read(process, imageBase + namePointers, names * 4);
        var trampolines = VirtualAllocEx(process, IntPtr.Zero, new IntPtr(4096), 0x3000, 0x40).ToInt64();
        var next = trampolines;
        for (var i = 0; i < names && breakpoints.Count < 2; i++)
        {
            var text = Encoding.ASCII.GetString(Read(process, imageBase + BitConverter.ToUInt32(nameList, i * 4), 14));
            var end = text.IndexOf('\0');
            if (end >= 0) text = text.Substring(0, end);
            if (text != "NtCreateFile" && text != "NtOpenFile") continue;

            var ordinal = BitConverter.ToUInt16(Read(process, imageBase + ordinals + i * 2, 2), 0);
            var address = imageBase + BitConverter.ToUInt32(Read(process, imageBase + functions + ordinal * 4, 4), 0);
            var first = Read(process, address, 5);
            // "mov eax, number": five bytes that work the same anywhere. Anything else, leave it alone.
            if (first[0] != 0xB8) continue;

            var code = new byte[10];
            Array.Copy(first, code, 5);
            code[5] = 0xE9;
            Array.Copy(BitConverter.GetBytes(unchecked((int)(address + 5 - (next + 10)))), 0, code, 6, 4);
            IntPtr written;
            uint old;
            WriteProcessMemory(process, new IntPtr(next), code, new IntPtr(10), out written);
            VirtualProtectEx(process, new IntPtr(address), new IntPtr(1), 0x40, out old);
            WriteProcessMemory(process, new IntPtr(address), new byte[] { 0xCC }, new IntPtr(1), out written);
            VirtualProtectEx(process, new IntPtr(address), new IntPtr(1), old, out old);
            FlushInstructionCache(process, new IntPtr(address), new IntPtr(5));
            breakpoints[address] = next;
            next += 16;
        }

        return breakpoints.Count == 2;
    }

    private static void Hit(IntPtr process, int threadId, Dictionary<int, IntPtr> threads, long trampoline, Result result)
    {
        IntPtr thread;
        if (!threads.TryGetValue(threadId, out thread))
        {
            thread = OpenThread(0x1F03FF, false, threadId);
            threads[threadId] = thread;
        }

        var context = new byte[ContextSize];
        // CONTEXT_i386 | control registers.
        Array.Copy(BitConverter.GetBytes(0x00010001), context, 4);
        if (!Wow64GetThreadContext(thread, context)) throw new Win32Exception();

        result.Calls++;
        var stack = BitConverter.ToUInt32(context, EspOffset);
        // Arguments: handle, access, object attributes.
        var argument = Read(process, stack + 12, 4);
        if (argument != null)
        {
            var attributes = Read(process, BitConverter.ToUInt32(argument, 0), 12);
            if (attributes != null)
            {
                var unicode = Read(process, BitConverter.ToUInt32(attributes, 8), 8);
                if (unicode != null)
                {
                    var length = BitConverter.ToUInt16(unicode, 0);
                    var name = length > 0 ? Read(process, BitConverter.ToUInt32(unicode, 4), length) : null;
                    if (name != null)
                    {
                        var path = Encoding.Unicode.GetString(name);
                        int count;
                        result.Opens.TryGetValue(path, out count);
                        result.Opens[path] = count + 1;
                    }
                }
            }
        }

        Array.Copy(BitConverter.GetBytes(unchecked((uint)trampoline)), 0, context, EipOffset, 4);
        if (!Wow64SetThreadContext(thread, context)) throw new Win32Exception();
    }
}
