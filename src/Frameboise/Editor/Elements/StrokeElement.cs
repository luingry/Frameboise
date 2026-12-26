using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>A pencil line: raw points while drawing, simplified and smoothed on release.</summary>
    public sealed class StrokeElement : Element
    {
        public const double SimplifyTolerance = 0.75;

        private readonly Point[] _points;
        private readonly Geometry _geometry;
        private readonly Pen _pen;

        public StrokeElement(IReadOnlyList<Point> points, ToolStyle style, int id = 0)
            : base(ToolKind.Pencil, style, id)
        {
            _points = points.ToArray();
            _geometry = Curve(_points);
            _pen = new Pen(BrushOf(style.Color), style.Size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            _pen.Freeze();
            Box = _geometry.Bounds.IsEmpty ? new Rect(_points[0], _points[_points.Length - 1]) : _geometry.Bounds;
        }

        public IReadOnlyList<Point> Points => _points;

        public override Rect Box { get; }

        public override Rect PaintedBounds => Rect.Inflate(Box, Style.Size / 2 + 1, Style.Size / 2 + 1);

        public override IReadOnlyList<Handle> Handles => BoxHandles(Box);

        /// <summary>What the finished drag becomes.</summary>
        public StrokeElement Simplified() => new StrokeElement(Simplify(_points, SimplifyTolerance), Style, Id);

        public override void Draw(DrawingContext dc) => dc.DrawGeometry(null, _pen, _geometry);

        public override bool Hit(Point p, double tolerance, bool generous)
        {
            if (!Rect.Inflate(PaintedBounds, tolerance, tolerance).Contains(p))
            {
                return false;
            }
            var reach = new Pen(Brushes.Black, Style.Size + 2 * tolerance) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            return _geometry.StrokeContains(reach, p);
        }

        public override Element Move(Vector by) => new StrokeElement(_points.Select(p => p + by).ToArray(), Style, Id);

        public override Element WithStyle(ToolStyle style) => new StrokeElement(_points, style, Id);

        public override Element Copy() => new StrokeElement(_points, Style);

        protected override Element Resize(Rect from, Rect to) => new StrokeElement(_points.Select(p => BoxGeometry.Map(p, from, to)).ToArray(), Style, Id);

        /// <summary>Catmull-Rom through every point, written as Bezier segments.</summary>
        private static Geometry Curve(Point[] p)
        {
            var geometry = new StreamGeometry();
            using (StreamGeometryContext c = geometry.Open())
            {
                c.BeginFigure(p[0], false, false);
                if (p.Length == 1)
                {
                    c.LineTo(p[0], true, true);
                }
                else if (p.Length == 2)
                {
                    c.LineTo(p[1], true, true);
                }
                else
                {
                    for (int i = 0; i < p.Length - 1; i++)
                    {
                        Point before = p[Math.Max(0, i - 1)], from = p[i], to = p[i + 1], after = p[Math.Min(p.Length - 1, i + 2)];
                        c.BezierTo(from + (to - before) / 6, to - (after - from) / 6, to, true, true);
                    }
                }
            }
            geometry.Freeze();
            return geometry;
        }

        /// <summary>Ramer-Douglas-Peucker, without recursion: long strokes have thousands of points.</summary>
        internal static IReadOnlyList<Point> Simplify(IReadOnlyList<Point> points, double tolerance)
        {
            if (points.Count < 3)
            {
                return points;
            }
            var keep = new bool[points.Count];
            keep[0] = keep[points.Count - 1] = true;
            var ranges = new Stack<KeyValuePair<int, int>>();
            ranges.Push(new KeyValuePair<int, int>(0, points.Count - 1));
            while (ranges.Count > 0)
            {
                KeyValuePair<int, int> range = ranges.Pop();
                double farthest = 0;
                int index = -1;
                for (int i = range.Key + 1; i < range.Value; i++)
                {
                    double distance = SegmentDistance(points[i], points[range.Key], points[range.Value]);
                    if (distance > farthest)
                    {
                        farthest = distance;
                        index = i;
                    }
                }
                if (farthest > tolerance)
                {
                    keep[index] = true;
                    ranges.Push(new KeyValuePair<int, int>(range.Key, index));
                    ranges.Push(new KeyValuePair<int, int>(index, range.Value));
                }
            }
            return points.Where((p, i) => keep[i]).ToArray();
        }

        internal static double SegmentDistance(Point p, Point a, Point b)
        {
            Vector ab = b - a;
            double length = ab.LengthSquared;
            double t = length <= 0 ? 0 : Math.Max(0, Math.Min(1, (p - a) * ab / length));
            return (p - (a + ab * t)).Length;
        }
    }
}
