using Microsoft.Win32;
using System;

namespace Atrio.Updater
{
    /// <summary>
    /// Whether this Windows can run the version that is about to be installed. The new Atrio needs .NET Framework
    /// 4.7.2 or newer and will not even start without it, so the updater says so and touches nothing instead of
    /// leaving an installed copy that opens nothing. This updater itself stays on 4.6.2, which a Windows that
    /// only reaches 4.6.2 does have.
    /// </summary>
    public static class FrameworkCheck
    {
        /// <summary>The Release value .NET Framework 4.7.2 leaves in the registry. Higher is newer (4.8 is 528040).</summary>
        public const int MinimumRelease472 = 461808;

        public static bool HasMinimumFramework()
        {
            return HasMinimum(ReadRelease(), MinimumRelease472);
        }

        /// <summary>What a Release value means, said plainly so it can be told apart from reading the registry.</summary>
        public static bool HasMinimum(int? release, int minimum)
        {
            return release.HasValue && release.Value >= minimum;
        }

        private static int? ReadRelease()
        {
            // Read both registry views: this program is 32-bit, and on a 64-bit Windows the setup of the framework
            // is written in the 64-bit view.
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    {
                        if (key?.GetValue("Release") is int release)
                        {
                            return release;
                        }
                    }
                }
                catch (Exception e) when (e is UnauthorizedAccessException || e is System.Security.SecurityException)
                {
                    // Try the other view.
                }
            }

            return null;
        }
    }
}
