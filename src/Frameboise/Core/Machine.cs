using System;
using System.Security;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace Frameboise.Core
{
    /// <summary>What the log says about the PC. The engine adds the graphics cards, monitors and encoders.</summary>
    internal static class Machine
    {
        private static int _logged;

        /// <summary>Once per run of the module, before the first recording. Reads the registry: not on the UI thread.</summary>
        public static void LogOnce()
        {
            if (Interlocked.Exchange(ref _logged, 1) == 0)
            {
                Diagnostics.Detail(Describe());
            }
        }

        internal static string Describe()
        {
            string windows = Environment.OSVersion.VersionString;
            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        // The edition matters: the N ones come without the video encoders.
                        windows = $"Windows {key.GetValue("EditionID")} {key.GetValue("DisplayVersion")} build {key.GetValue("CurrentBuildNumber")}.{key.GetValue("UBR")}";
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException || ex is UnauthorizedAccessException || ex is System.IO.IOException)
            {
                // The version above is enough.
            }
            return $"{windows}, {(Environment.Is64BitOperatingSystem ? 64 : 32)}-bit, {Environment.ProcessorCount} processors, remote session: {SystemParameters.IsRemoteSession}";
        }
    }
}
