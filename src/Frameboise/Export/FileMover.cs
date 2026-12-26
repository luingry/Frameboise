using System;
using System.IO;
using System.Threading;

namespace Frameboise.Export
{
    internal static class FileMover
    {
        private const int Attempts = 6;
        private const int PauseMs = 50;

        /// <summary>
        /// Moves a file; the user already agreed to replace the target. On the same volume it is a rename. Across
        /// volumes the target only changes once the whole copy is there, and only then does the original go.
        /// </summary>
        public static void Move(string from, string to)
        {
            if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            bool sameVolume = string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase);
            if (sameVolume)
            {
                Place(from, to);
                return;
            }
            string temporary = to + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                File.Copy(from, temporary);
                Place(temporary, to);
            }
            catch
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
                throw;
            }
            File.Delete(from);
        }

        /// <summary>
        /// Renames over the target, on the same volume. An antivirus often holds a file that was just written, so a
        /// sharing error is tried again for a moment. Waits: not for the UI thread.
        /// </summary>
        /// <param name="backup">Where the replaced file goes; null to drop it.</param>
        public static void Place(string from, string to, string backup = null)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(to))
                    {
                        File.Replace(from, to, backup, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(from, to);
                    }
                    return;
                }
                catch (IOException) when (attempt < Attempts && File.Exists(from))
                {
                    Thread.Sleep(PauseMs);
                }
            }
        }
    }
}
