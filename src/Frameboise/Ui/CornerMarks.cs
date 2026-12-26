using System;
using System.Windows;
using System.Windows.Media;

namespace Frameboise.Ui
{
    /// <summary>The product's frame: four corner brackets around a rectangle.</summary>
    internal static class CornerMarks
    {
        private static Pen _edge;
        private static Pen _corner;

        /// <summary>
        /// The frame of a captured area. Just outside it, so it never covers a pixel that will be captured, unless
        /// the area touches the edge of what is on view.
        /// </summary>
        public static void DrawFrame(DrawingContext dc, Rect area, Rect view)
        {
            if (_edge == null)
            {
                _edge = new Pen(Theme.Brush("Brush.Pick.Edge"), Theme.Number("Pick.Edge"));
                _edge.Freeze();
                _corner = new Pen(Theme.Brush("Brush.Pick.Frame"), Theme.Number("Pick.Corner")) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                _corner.Freeze();
            }
            double outside = Theme.Number("Pick.Corner") / 2;
            if (area.IsEmpty || view.Width <= 2 * outside || view.Height <= 2 * outside)
            {
                return;
            }
            Rect frame = Rect.Intersect(Rect.Inflate(area, outside, outside), Rect.Inflate(view, -outside, -outside));
            if (frame.IsEmpty)
            {
                return;
            }
            dc.DrawRectangle(null, _edge, frame);
            double length = Math.Min(Theme.Number("Pick.CornerLength"), Math.Min(frame.Width, frame.Height) / 3);
            dc.DrawGeometry(null, _corner, Build(frame, length));
        }

        public static Geometry Build(Rect r, double length)
        {
            var geometry = new StreamGeometry();
            using (StreamGeometryContext c = geometry.Open())
            {
                Corner(c, r.TopLeft, length, length);
                Corner(c, r.TopRight, -length, length);
                Corner(c, r.BottomRight, -length, -length);
                Corner(c, r.BottomLeft, length, -length);
            }
            geometry.Freeze();
            return geometry;
        }

        private static void Corner(StreamGeometryContext c, Point p, double dx, double dy)
        {
            c.BeginFigure(new Point(p.X + dx, p.Y), false, false);
            c.LineTo(p, true, true);
            c.LineTo(new Point(p.X, p.Y + dy), true, true);
        }
    }
}
