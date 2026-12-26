using System;
using System.Windows;

namespace Frameboise.Editor
{
    /// <summary>Where the floating controls go: above the captured area, below it, or over its top edge.</summary>
    public static class ControlsPlacement
    {
        /// <param name="area">The captured area.</param>
        /// <param name="controls">Size of the controls.</param>
        /// <param name="monitor">The monitor that holds most of the area; the controls never leave it.</param>
        public static Point Find(Rect area, Size controls, Rect monitor, double gap, double margin)
        {
            Rect seen = Rect.Intersect(area, monitor);
            if (seen.IsEmpty)
            {
                seen = monitor;
            }
            double x = seen.Left + (seen.Width - controls.Width) / 2;
            double above = seen.Top - gap - controls.Height, below = seen.Bottom + gap;
            double y = above >= monitor.Top + margin ? above
                : below + controls.Height <= monitor.Bottom - margin ? below
                : seen.Top + margin;
            return Keep(new Point(x, y), controls, monitor, margin);
        }

        /// <summary>The nearest place that is all on the monitor.</summary>
        public static Point Keep(Point at, Size controls, Rect monitor, double margin) => new Point(
            Math.Max(monitor.Left + margin, Math.Min(monitor.Right - margin - controls.Width, at.X)),
            Math.Max(monitor.Top + margin, Math.Min(monitor.Bottom - margin - controls.Height, at.Y)));
    }
}
