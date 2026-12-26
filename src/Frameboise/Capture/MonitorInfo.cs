using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Capture
{
    /// <summary>One display: its place on the virtual desktop in physical pixels, and its DPI scale.</summary>
    public sealed class MonitorInfo
    {
        public MonitorInfo(string device, PixelRect bounds, PixelRect work, double scale, bool primary)
        {
            Device = device;
            Bounds = bounds;
            Work = work;
            Scale = scale;
            IsPrimary = primary;
        }

        /// <summary>GDI device name (\\.\DISPLAY1), which the engine uses too.</summary>
        public string Device { get; }

        public PixelRect Bounds { get; }

        public PixelRect Work { get; }

        public double Scale { get; }

        public bool IsPrimary { get; }

        public static IReadOnlyList<MonitorInfo> All()
        {
            var monitors = new List<MonitorInfo>();
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data) =>
            {
                var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX)) };
                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    double scale = 1;
                    if (NativeMethods.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0)
                    {
                        scale = dpi / 96.0;
                    }
                    monitors.Add(new MonitorInfo(info.szDevice, PixelRect.From(info.rcMonitor), PixelRect.From(info.rcWork), scale, (info.dwFlags & 1) != 0));
                }
                return true;
            }, IntPtr.Zero);
            return monitors;
        }

        /// <summary>The monitor under a point, or the closest one.</summary>
        public static MonitorInfo At(IReadOnlyList<MonitorInfo> monitors, int x, int y) =>
            monitors.OrderBy(m => Distance(m.Bounds, x, y)).FirstOrDefault();

        /// <summary>The monitor holding most of an area. Recordings are clamped to it.</summary>
        public static MonitorInfo Holding(IReadOnlyList<MonitorInfo> monitors, PixelRect area) =>
            monitors.OrderByDescending(m => m.Bounds.Intersect(area).Area).FirstOrDefault();

        public static MonitorInfo AtCursor()
        {
            NativeMethods.GetCursorPos(out NativeMethods.POINT p);
            return At(All(), p.X, p.Y);
        }

        private static long Distance(PixelRect r, int x, int y)
        {
            long dx = x < r.Left ? r.Left - x : x >= r.Right ? x - r.Right + 1 : 0;
            long dy = y < r.Top ? r.Top - y : y >= r.Bottom ? y - r.Bottom + 1 : 0;
            return dx * dx + dy * dy;
        }
    }
}
