using System;

namespace Frameboise.Core
{
    /// <summary>Numbers as people read them.</summary>
    public static class Format
    {
        public static string Time(long milliseconds)
        {
            TimeSpan t = TimeSpan.FromMilliseconds(milliseconds);
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        public static string Bytes(long bytes)
        {
            if (bytes < 1000 * 1024)
            {
                return (bytes / 1024.0).ToString("0", Strings.Culture) + " KB";
            }
            double mb = bytes / 1048576.0;
            return mb < 1000 ? mb.ToString(mb < 100 ? "0.0" : "0", Strings.Culture) + " MB" : (mb / 1024).ToString("0.00", Strings.Culture) + " GB";
        }
    }
}
