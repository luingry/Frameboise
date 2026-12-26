using System.Collections.Generic;
using System.Linq;
using Frameboise.Capture;
using Frameboise.Core;

namespace Frameboise.Recording
{
    /// <summary>Where the recording controls go: near the area, never over it.</summary>
    public static class PillPlacement
    {
        /// <summary>
        /// Below the area, else above, else at the bottom of another monitor; inside the area only when captures
        /// cannot see the pill and the area leaves part of the monitor free. Null: no good place, so no pill.
        /// </summary>
        public static PixelRect? Find(PixelRect area, MonitorInfo monitor, IReadOnlyList<MonitorInfo> monitors, int width, int height, int gap, bool invisible)
        {
            PixelRect screen = monitor.Work;
            int left = Clamp(area.Left + (area.Width - width) / 2, screen.Left + gap, screen.Right - gap - width);
            if (area.Bottom + gap + height <= screen.Bottom)
            {
                return new PixelRect(left, area.Bottom + gap, width, height);
            }
            if (area.Top - gap - height >= screen.Top)
            {
                return new PixelRect(left, area.Top - gap - height, width, height);
            }
            MonitorInfo other = monitors.FirstOrDefault(m => m.Device != monitor.Device);
            if (other != null)
            {
                return new PixelRect(other.Work.Left + (other.Work.Width - width) / 2, other.Work.Bottom - gap - height, width, height);
            }
            bool whole = area.Width >= monitor.Bounds.Width && area.Height >= monitor.Bounds.Height;
            return invisible && !whole ? new PixelRect(left, screen.Bottom - gap - height, width, height) : (PixelRect?)null;
        }

        private static int Clamp(int value, int min, int max) => value > max ? (max < min ? min : max) : value < min ? min : value;
    }
}
