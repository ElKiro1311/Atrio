using System;
using System.Diagnostics;

namespace Playnite.Atrio
{
    /// <summary>
    /// The memory of the graphics card a process holds, as Windows counts it for the Task Manager (the counters of
    /// "GPU Process Memory"). Asking takes a few tenths of a second: never on the thread of the interface.
    /// </summary>
    public static class VideoMemory
    {
        public class Usage
        {
            /// <summary>On the card itself: what a game misses when Atrio holds it.</summary>
            public long Dedicated { get; set; }

            /// <summary>In the memory of the PC that the card uses.</summary>
            public long Shared { get; set; }

            public override string ToString()
            {
                return $"{Dedicated / 1048576} MB on the card, {Shared / 1048576} MB shared";
            }
        }

        /// <summary>Null when Windows doesn't have those counters (before Windows 10 1709) or can't read them.</summary>
        public static Usage Read()
        {
            using (var process = Process.GetCurrentProcess())
            {
                return Read(process.Id);
            }
        }

        public static Usage Read(int processId)
        {
            try
            {
                var category = new PerformanceCounterCategory("GPU Process Memory");
                var data = category.ReadCategory();
                var dedicated = data["dedicated usage"];
                var shared = data["shared usage"];
                if (dedicated == null)
                {
                    return null;
                }

                // One instance for each graphics card and part of it: pid_1234_luid_0x00000000_0x0000D3B5_phys_0.
                var prefix = $"pid_{processId}_";
                var usage = new Usage();
                foreach (InstanceData instance in dedicated.Values)
                {
                    if (instance.InstanceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        usage.Dedicated += instance.RawValue;
                    }
                }

                if (shared != null)
                {
                    foreach (InstanceData instance in shared.Values)
                    {
                        if (instance.InstanceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            usage.Shared += instance.RawValue;
                        }
                    }
                }

                return usage;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
