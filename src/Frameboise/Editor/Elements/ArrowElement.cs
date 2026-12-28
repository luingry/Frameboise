using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>
    /// An arrow. The Frameboise style is one closed, filled shape: a trail that grows out of a point along a bowed
    /// line and ends in a rounded head. The others are a shaft with a plain triangular head.
    /// </summary>
    public sealed class ArrowElement : Element
    {
        /// <summary>How far a new Frameboise arrow bows to one side, as a share of its length.</summary>
        public const double DefaultBow = 0.08;

        private const int TrailSteps = 24;
        private readonly Brush _brush;
        private readonly Geometry _body;  // filled, ready to draw
        private readonly Geometry _shaft; // stroked, plain styles only
        private readonly Pen _shaftPen;

        /// <param name="bow">Distance of the middle of the curve from the straight line, as a share of the length; the sign is the side.</param>
        public ArrowElement(Point start, Point end, double bow, ToolStyle style, int id = 0)
            : base(ToolKind.Arrow, style, id)
        {
            Start = start;
            End = end;
            Bow = bow;
            _brush = BrushOf(style.Color);
            if (style.Arrow == ArrowStyle.Frameboise)
            {
                _body = Trail();
            }
            else
            {
                _body = PlainHead(out Point neck, out double length);
                var shaft = new StreamGeometry();
                using (StreamGeometryContext c = shaft.Open())
                {
                    c.BeginFigure(Start, false, false);
                    c.QuadraticBezierTo(Start + (Control - Start) * length, neck, true, true);
                }
                shaft.Freeze();
                _shaft = shaft;
                LineStyle line = style.Arrow == ArrowStyle.Dashed ? LineStyle.Dashed : style.Arrow == ArrowStyle.Dotted ? LineStyle.Dotted : LineStyle.Solid;
                _shaftPen = Outline.Pen(_brush, style.Size, line, (neck - Start).Length, closed: false);
            }
            Rect painted = _shaft == null ? _body.Bounds : Rect.Union(_body.Bounds, _shaft.GetRenderBounds(_shaftPen));
            PaintedBounds = painted.IsEmpty ? new Rect(Start, End) : Rect.Inflate(painted, 1, 1);
        }

        public Point Start { get; }

        public Point End { get; }

        public double Bow { get; }

        public double Length => (End - Start).Length;

        /// <summary>Where the middle handle sits: on the curve.</summary>
        public Point Middle => Start + (End - Start) / 2 + Normal * (Bow * Length);

        public override Rect Box => new Rect(Start, End);

        public override Rect PaintedBounds { get; }

        public override double Spill => Style.Size / 2;

        public override bool HasBox => false;

        public override IReadOnlyList<Handle> Handles => new[]
        {
            new Handle(HandleKind.Curve, Middle),
            new Handle(HandleKind.Start, Start),
            new Handle(HandleKind.End, End),
        };

        /// <summary>A quadratic Bezier passes halfway between its chord and its control point.</summary>
        private Point Control => Start + (End - Start) / 2 + Normal * (2 * Bow * Length);

        private Vector Normal
        {
            get
            {
                Vector d = End - Start;
                double length = d.Length;
                return length <= 0 ? new Vector() : new Vector(d.Y / length, -d.X / length);
            }
        }

        /// <summary>The bow of a new arrow: straight for the plain styles; upwards, like a thrown line, for ours.</summary>
        public static double BowFor(ArrowStyle style, Point start, Point end) =>
            style != ArrowStyle.Frameboise ? 0 : end.X < start.X ? -DefaultBow : DefaultBow;

        public override void Draw(DrawingContext dc)
        {
            if (_shaft != null)
            {
                dc.DrawGeometry(null, _shaftPen, _shaft);
            }
            dc.DrawGeometry(_brush, null, _body);
        }

        public override bool Hit(Point p, double tolerance, bool generous)
        {
            if (!Rect.Inflate(PaintedBounds, tolerance, tolerance).Contains(p))
            {
                return false;
            }
            double reach = Math.Max(Style.Size, 6) + 2 * tolerance;
            var pen = new Pen(Brushes.Black, reach) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            return _body.FillContains(p) || _body.StrokeContains(new Pen(Brushes.Black, 2 * tolerance), p) || (_shaft != null && _shaft.StrokeContains(pen, p));
        }

        public override Element Move(Vector by) => new ArrowElement(Start + by, End + by, Bow, Style, Id);

        public override Element WithStyle(ToolStyle style)
        {
            // Changing between ours and the plain ones also changes the default bend; a bend set by hand stays.
            double bow = Bow;
            if (style.Arrow != Style.Arrow && Math.Abs(bow - BowFor(Style.Arrow, Start, End)) < 0.001)
            {
                bow = BowFor(style.Arrow, Start, End);
            }
            return new ArrowElement(Start, End, bow, style, Id);
        }

        public override Element Copy() => new ArrowElement(Start, End, Bow, Style);

        public override Element DragHandle(HandleKind handle, Point to, bool keepRatio, bool fromCenter)
        {
            switch (handle)
            {
                case HandleKind.Start:
                    return new ArrowElement(keepRatio ? Snap(End, to) : to, End, Bow, Style, Id);
                case HandleKind.End:
                    return new ArrowElement(Start, keepRatio ? Snap(Start, to) : to, Bow, Style, Id);
                case HandleKind.Curve:
                    double length = Length;
                    if (length <= 0)
                    {
                        return this;
                    }
                    double bow = (to - (Start + (End - Start) / 2)) * Normal / length;
                    bow = Math.Abs(bow) < 0.015 ? 0 : Math.Max(-1, Math.Min(1, bow)); // straight is easy to hit again
                    return new ArrowElement(Start, End, bow, Style, Id);
                default:
                    return this;
            }
        }

        /// <summary>Shift: the direction snaps to steps of 15 degrees.</summary>
        public static Point Snap(Point origin, Point to)
        {
            Vector d = to - origin;
            double step = Math.PI / 12, angle = Math.Round(Math.Atan2(d.Y, d.X) / step) * step;
            return origin + new Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
        }

        private Point Along(double t)
        {
            double u = 1 - t;
            Point c = Control;
            return new Point(u * u * Start.X + 2 * u * t * c.X + t * t * End.X, u * u * Start.Y + 2 * u * t * c.Y + t * t * End.Y);
        }

        private Vector Direction(double t)
        {
            Point c = Control;
            Vector d = (c - Start) * (1 - t) + (End - c) * t;
            if (d.LengthSquared < 1e-9)
            {
                d = End - Start;
            }
            if (d.LengthSquared < 1e-9)
            {
                d = new Vector(1, 0);
            }
            d.Normalize();
            return d;
        }

        /// <summary>Where the curve is this far from the tip. A bent curve does not advance evenly, so it is searched.</summary>
        private double Before(double distance)
        {
            double near = 1, far = 1;
            while (far > 0 && (End - Along(far)).Length < distance)
            {
                near = far;
                far = Math.Max(0, far - 0.05);
            }
            for (int i = 0; i < 20; i++)
            {
                double middle = (near + far) / 2;
                if ((End - Along(middle)).Length < distance)
                {
                    near = middle;
                }
                else
                {
                    far = middle;
                }
            }
            return far;
        }

        /// <summary>
        /// The plan's outline (4.3): a trail of width W·t^0.75, a head 3.6 W long and 1.9 W to each side, back edges
        /// swept in by 25%. Only the head is widened with a round join, so the tail stays a true point.
        /// </summary>
        private Geometry Trail()
        {
            double length = Math.Max(Length, 0.1);
            double head = Math.Min(3.6 * Style.Size, 0.45 * length);
            double w = head / 3.6; // a short arrow keeps its proportions
            double radius = 0.35 * w;

            // The head's axis is the chord of its own length, so it follows the bend without looking bent itself.
            Vector axis = End - Along(Before(head));
            axis = axis.LengthSquared < 1e-9 ? Direction(1) : axis / axis.Length;
            var side = new Vector(-axis.Y, axis.X);
            double reach = Math.Max(0, 1.9 * w - radius);
            Point barbs = End - axis * (head - radius);
            Point notch = End - axis * (head * 0.75);
            var point = new StreamGeometry();
            using (StreamGeometryContext c = point.Open())
            {
                // The round join adds the radius back; at the sharp tip it adds about twice as much.
                c.BeginFigure(End - axis * (radius * 1.25), true, true);
                c.LineTo(barbs - side * reach, true, true);
                c.LineTo(notch, true, true);
                c.LineTo(barbs + side * reach, true, true);
            }
            var rounding = new Pen(Brushes.Black, 2 * radius) { LineJoin = PenLineJoin.Round };

            // Runs a little into the head, so the two shapes always overlap.
            double neckAt = Before(head * 0.6);
            var left = new List<Point>(TrailSteps);
            var right = new List<Point>(TrailSteps);
            for (int i = 1; i <= TrailSteps; i++)
            {
                double t = i / (double)TrailSteps;
                Point p = Along(t * neckAt);
                Vector d = Direction(t * neckAt);
                Vector n = new Vector(-d.Y, d.X) * (w / 2 * Math.Pow(t, 0.75));
                left.Add(p - n);
                right.Add(p + n);
            }
            right.Reverse();
            var trail = new StreamGeometry();
            using (StreamGeometryContext c = trail.Open())
            {
                c.BeginFigure(Start, true, true);
                c.PolyLineTo(left, true, true);
                c.PolyLineTo(right, true, true);
            }
            const double Fine = 0.02; // stays smooth at 1600%
            Geometry body = Geometry.Combine(point, point.GetWidenedPathGeometry(rounding, Fine, ToleranceType.Absolute), GeometryCombineMode.Union, null, Fine, ToleranceType.Absolute);
            body = Geometry.Combine(body, trail, GeometryCombineMode.Union, null, Fine, ToleranceType.Absolute);
            body.Freeze();
            return body;
        }

        private Geometry PlainHead(out Point neck, out double shaftShare)
        {
            double w = Style.Size, length = Math.Max(Length, 0.1);
            double head = Math.Min(w * 2.6 + 6, 0.6 * length), half = head * 0.55;
            Vector axis = End - Along(Before(head));
            if (axis.LengthSquared < 1e-9)
            {
                axis = Direction(1);
            }
            axis.Normalize();
            var side = new Vector(-axis.Y, axis.X);
            Point back = End - axis * head;
            neck = End - axis * (head * 0.9); // slightly inside the head: no seam
            shaftShare = Before(head * 0.9);
            var geometry = new StreamGeometry();
            using (StreamGeometryContext c = geometry.Open())
            {
                c.BeginFigure(End, true, true);
                c.LineTo(back - side * half, true, true);
                c.LineTo(back + side * half, true, true);
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
