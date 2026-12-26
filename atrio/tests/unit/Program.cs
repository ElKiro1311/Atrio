using NUnit.Framework;
using System;
using System.IO;
using System.Threading;

namespace AtrioTests
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            // Two runs of these tests share the same TEMP, and TempDirectory.Create() names its folder after the
            // class and the test, so both runs used "%TEMP%\Atrio\<Class>_<Method>" and one deleted or locked the
            // files of the other. Each run gets a folder of its own under the TEMP it was given, and removes it at
            // the end. It is set before NUnit starts, because PlaynitePaths.TempPath is computed only once, the
            // first time something touches PlaynitePaths.
            var given = Path.GetTempPath();
            var own = Path.Combine(given, "atrio-test-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(own);
            Environment.SetEnvironmentVariable("TEMP", own);
            Environment.SetEnvironmentVariable("TMP", own);
            try
            {
                return new NUnitLite.AutoRun(typeof(Program).Assembly).Execute(args);
            }
            finally
            {
                DeleteOwn(own);
            }
        }

        private static void DeleteOwn(string path)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, true);
                    }

                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // A file of the tests may be held for a moment (a store closing, the antivirus).
                    Thread.Sleep(100);
                }
            }

            if (Directory.Exists(path))
            {
                Console.Error.WriteLine("The folder of this run could not be removed: " + path);
            }
        }
    }
}
