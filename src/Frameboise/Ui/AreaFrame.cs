using System;
using System.Collections.Generic;
using System.Linq;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Ui
{
    /// <summary>Four corner marks around an area while it is being captured, never in the picture.</summary>
    internal sealed class AreaFrame : IDisposable
    {
        private readonly List<CornerWindow> _corners = new List<CornerWindow>();

        public AreaFrame(PixelRect area, MonitorInfo monitor)
        {
            int thickness = Math.Max(2, (int)Math.Round(Theme.Number("Record.Corner") * monitor.Scale));
            int length = (int)Math.Round(Theme.Number("Record.CornerLength") * monitor.Scale);
            // Outside the area; inside only where the monitor ends.
            PixelRect outer = area.Inflate(thickness).Intersect(monitor.Bounds);
            foreach (bool bottom in new[] { false, true })
            {
                foreach (bool right in new[] { false, true })
                {
                    var place = new PixelRect(right ? outer.Right - length : outer.Left, bottom ? outer.Bottom - length : outer.Top, length, length);
                    var corner = new CornerWindow(place, thickness, right, bottom, Theme.Color("Color.Danger"));
                    _corners.Add(corner);
                    bool covers = !place.Intersect(area).IsEmpty && !area.Inflate(thickness).Equals(outer);
                    if (corner.IsHiddenFromCapture || !covers)
                    {
                        corner.Show();
                    }
                }
            }
        }

        public IEnumerable<IntPtr> Handles => _corners.Select(c => c.Handle);

        public void Dispose()
        {
            foreach (CornerWindow corner in _corners)
            {
                corner.Dispose();
            }
            _corners.Clear();
        }
    }
}
