using System;
using System.Collections.Generic;
using System.Windows;
using Frameboise.Core;
using Frameboise.Editor.Elements;

namespace Frameboise.Editor
{
    /// <summary>
    /// The size of the finished image: the captured area, enlarged on the sides where an annotation leaves it. What the
    /// enlargement shows is the captured area itself, blurred; the rest of the screen is never part of it.
    /// </summary>
    public static class Sheet
    {
        /// <summary>Room between an annotation outside the area and the edge of the image, in pixels.</summary>
        public const int Margin = 24;

        /// <param name="area">The captured area.</param>
        /// <param name="whole">Everything that was on the screen. The image can go past it, as the capture can be moved, but not without end.</param>
        public static PixelRect Around(PixelRect area, IEnumerable<Element> elements, PixelRect whole)
        {
            double left = area.Left, top = area.Top, right = area.Right, bottom = area.Bottom;
            // What does not count as outside. Less than a pixel is the soft edge of a line that ends at the border, and half
            // its thickness is a line drawn along the border: nobody placed it outside. At the edge of the screen nobody
            // could have.
            double Slack(Element element, bool edge) => Math.Max(edge ? Margin : 1, element.Spill + 1);
            Rect reach = Rect.Inflate(whole.ToRect(), whole.Width, whole.Height);
            foreach (Element element in elements)
            {
                Rect ink = Rect.Intersect(element.Ink, reach);
                if (!ink.IsEmpty)
                {
                    left = ink.Left > area.Left - Slack(element, area.Left <= whole.Left) ? left : Math.Min(left, ink.Left);
                    top = ink.Top > area.Top - Slack(element, area.Top <= whole.Top) ? top : Math.Min(top, ink.Top);
                    right = ink.Right < area.Right + Slack(element, area.Right >= whole.Right) ? right : Math.Max(right, ink.Right);
                    bottom = ink.Bottom < area.Bottom + Slack(element, area.Bottom >= whole.Bottom) ? bottom : Math.Max(bottom, ink.Bottom);
                }
            }
            return PixelRect.FromEdges(
                left >= area.Left ? area.Left : (int)Math.Floor(left) - Margin,
                top >= area.Top ? area.Top : (int)Math.Floor(top) - Margin,
                right <= area.Right ? area.Right : (int)Math.Ceiling(right) + Margin,
                bottom <= area.Bottom ? area.Bottom : (int)Math.Ceiling(bottom) + Margin);
        }

        /// <summary>Where a picture of this size goes to fill the sheet without distortion, centered.</summary>
        public static Rect Cover(PixelRect sheet, double width, double height)
        {
            double scale = Math.Max((sheet.Width + 2) / width, (sheet.Height + 2) / height); // a pixel to spare: no soft edge
            return new Rect(sheet.Left + (sheet.Width - width * scale) / 2, sheet.Top + (sheet.Height - height * scale) / 2, width * scale, height * scale);
        }
    }
}
