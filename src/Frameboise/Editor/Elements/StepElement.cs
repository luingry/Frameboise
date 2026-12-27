using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>A numbered circle, with an optional tapered tip that points at something.</summary>
    public sealed class StepElement : Element
    {
        private readonly Brush _brush;
        private readonly Geometry _shape;
        private readonly FormattedText _digits;

        public StepElement(Point center, int number, Point? tip, ToolStyle style, int id = 0)
            : base(ToolKind.Step, style, id)
        {
            Center = center;
            Number = number;
            // Inside the circle there is no tip: that is also how dragging it back removes it.
            Tip = tip.HasValue && (tip.Value - center).Length > Radius * 1.15 ? tip : null;
            _brush = BrushOf(style.Color);
            _shape = Shape();
            string text = number.ToString(CultureInfo.InvariantCulture);
            double size = style.Size * (text.Length < 2 ? 0.58 : text.Length == 2 ? 0.5 : 0.38);
            _digits = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, DigitBrush(style.Color), 1);
        }

        public Point Center { get; }

        public int Number { get; }

        public Point? Tip { get; }

        public double Radius => Style.Size / 2;

        public override Rect Box => new Rect(Center.X - Radius, Center.Y - Radius, Style.Size, Style.Size);

        public override Rect PaintedBounds => Rect.Inflate(_shape.Bounds, 1, 1);

        public override bool HasBox => false;

        /// <summary>The tip's own handle; without a tip, the handle to pull one out sits on the circle's edge.</summary>
        public override IReadOnlyList<Handle> Handles => new[]
        {
            new Handle(HandleKind.Tip, Tip ?? Center + new Vector(Radius * 0.71, Radius * 0.71)),
        };

        public override void Draw(DrawingContext dc)
        {
            dc.DrawGeometry(_brush, null, _shape);
            // Center the ink, not the line box: digits have no descender and would sit high.
            Rect ink = _digits.BuildGeometry(new Point(0, 0)).Bounds;
            dc.DrawText(_digits, new Point(Center.X - ink.Left - ink.Width / 2, Center.Y - ink.Top - ink.Height / 2));
        }

        public override bool Hit(Point p, double tolerance, bool generous) =>
            (p - Center).Length <= Radius + tolerance || (Tip.HasValue && _shape.FillContains(p, Math.Max(tolerance, 0.01), ToleranceType.Absolute));

        public override Element Move(Vector by) => new StepElement(Center + by, Number, Tip + by, Style, Id);

        /// <summary>By the circle, what the tip points at stays; by the tip, all of it moves.</summary>
        public override Element DragBody(Point from, Vector by, double tolerance) =>
            Tip.HasValue && IsCircle(from, tolerance) ? new StepElement(Center + by, Number, Tip, Style, Id) : Move(by);

        private bool IsCircle(Point p, double tolerance)
        {
            double distance = (p - Center).Length;
            return distance <= Radius || (distance <= Radius + tolerance && !_shape.FillContains(p));
        }

        public override Element WithStyle(ToolStyle style) => new StepElement(Center, Number, Tip, style, Id);

        public StepElement WithNumber(int number) => new StepElement(Center, number, Tip, Style, Id);

        public override Element Copy() => new StepElement(Center, Number, Tip, Style);

        public override Element DragHandle(HandleKind handle, Point to, bool keepRatio, bool fromCenter) =>
            new StepElement(Center, Number, keepRatio ? ArrowElement.Snap(Center, to) : to, Style, Id);

        /// <summary>Black or white, whichever reads better on the circle.</summary>
        internal static Brush DigitBrush(string color)
        {
            ToolStyle.TryParse(color, out Color c);
            double luminance = 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
            // Contrast is equal at 0.179; white is preferred a little longer because it looks better on vivid colors.
            return luminance > 0.36 ? Brushes.Black : Brushes.White;
        }

        private static double Linear(byte channel)
        {
            double v = channel / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        private Geometry Shape()
        {
            Geometry shape;
            if (!Tip.HasValue)
            {
                shape = new EllipseGeometry(Center, Radius, Radius);
            }
            else
            {
                // The two tangents from the tip to the circle, and the far side of the circle: the tip begins as wide
                // as the circle, with no shoulder where they meet.
                Vector d = Tip.Value - Center;
                double distance = d.Length, r = Radius;
                d.Normalize();
                var n = new Vector(-d.Y, d.X);
                double along = r * r / distance, across = r * Math.Sqrt(Math.Max(0, 1 - r * r / (distance * distance)));
                Point one = Center + d * along + n * across, other = Center + d * along - n * across;
                var drop = new StreamGeometry();
                using (StreamGeometryContext c = drop.Open())
                {
                    c.BeginFigure(one, true, true);
                    c.LineTo(Tip.Value, true, true);
                    c.LineTo(other, true, true);
                    c.ArcTo(one, new Size(r, r), 0, true, SweepDirection.Counterclockwise, true, true);
                }
                shape = drop;
            }
            shape.Freeze();
            return shape;
        }
    }
}
