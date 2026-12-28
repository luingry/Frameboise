using System;
using System.Diagnostics;
using SwissTechKnife.Sdk;

namespace Frameboise.Core
{
    /// <summary>Module-wide access to the log (null in unit tests), and the opt-in timing trace.</summary>
    internal static class Diagnostics
    {
        public static IModuleLog Log { get; set; }

        /// <summary>A line for the module's own log file only.</summary>
        public static void Detail(string message) => (Log as LogFile)?.Detail(message);

        /// <summary>The module's own log file; null when there is none.</summary>
        public static string LogPath => (Log as LogFile)?.Path;

        /// <summary><c>FRAMEBOISE_TRACE=1</c> logs how long each step of a capture takes. Off, it costs one comparison.</summary>
        public static bool Tracing { get; } = Environment.GetEnvironmentVariable("FRAMEBOISE_TRACE") == "1";

        public static long Now() => Tracing ? Stopwatch.GetTimestamp() : 0;

        public static void Trace(string step, long since)
        {
            if (Tracing)
            {
                double ms = (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency;
                Log?.Info("trace " + step + ": " + ms.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
            }
        }
    }
}
