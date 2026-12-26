using System;
using System.Collections.Generic;
using System.Linq;
using Frameboise.Capture;
using Frameboise.Core;

namespace Frameboise.Scrolling
{
    /// <summary>Where the live preview goes, and where the pointer waits. Physical pixels.</summary>
    public static class PanelPlacement
    {
        /// <summary>
        /// Next to the area, on the right or on the left; else on another monitor; else over the area's lower corner, which
        /// needs a panel that captures cannot see. Null: no place, so no panel.
        /// </summary>
        public static PixelRect? Find(PixelRect area, MonitorInfo monitor, IReadOnlyList<MonitorInfo> monitors, int width, int height, int gap, bool invisible)
        {
            PixelRect screen = monitor.Work;
            int top = Math.Max(screen.Top + gap, Math.Min(screen.Bottom - gap - height, area.Top));
            if (area.Right + gap + width <= screen.Right)
            {
                return new PixelRect(area.Right + gap, top, width, height);
            }
            if (area.Left - gap - width >= screen.Left)
            {
                return new PixelRect(area.Left - gap - width, top, width, height);
            }
            MonitorInfo other = monitors.FirstOrDefault(m => m.Device != monitor.Device);
            if (other != null)
            {
                return new PixelRect(other.Work.Right - gap - width, other.Work.Bottom - gap - height, width, height);
            }
            var inside = new PixelRect(Math.Min(area.Right, screen.Right) - gap - width, Math.Min(area.Bottom, screen.Bottom) - gap - height, width, height);
            PixelRect pointer = Pointer(area);
            return invisible && screen.Contains(inside) && !inside.Inflate(gap).Contains(pointer.Left, pointer.Top) ? inside : (PixelRect?)null;
        }

        /// <summary>
        /// Where the pointer waits while the area scrolls: over the content, and above the part the new rows are taken
        /// from, so what lights up below the pointer never gets into the picture.
        /// </summary>
        public static PixelRect Pointer(PixelRect area) => new PixelRect(area.Left + area.Width / 2, area.Top + area.Height / 4, 1, 1);
    }
}
