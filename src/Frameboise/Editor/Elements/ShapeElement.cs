using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>A rectangle or an ellipse, with outline, background, or both.</summary>
    public sealed class ShapeElement : Element
    {
        private readonly Brush _fill;
        private readonly Pen _pen;
        private readonly double _radius; // of the corners, as far as the box allows

        public ShapeElement(ToolKind kind, Rect box, ToolStyle style, int id = 0)
            : base(kind, style, id)
        {
            Box = box;
            _fill = BrushOf(style.Fill);
            _radius = IsEllipse ? 0 : Math.Min(style.Radius, Math.Min(box.Width, box.Height) / 2);
            Brush outline = BrushOf(style.Color);
            if (outline != null)
            {
                double a = box.Width / 2, b = box.Height / 2;
                double length = IsEllipse
                    ? Math.PI * (3 * (a + b) - Math.Sqrt((3 * a + b) * (a + 3 * b))) // Ramanujan
                    : 2 * (box.Width + box.Height) - (8 - 2 * Math.PI) * _radius;
                _pen = Outline.Pen(outline, style.Size, style.Line, length, closed: true);
            }
        }

        public bool IsEllipse => Kind == ToolKind.Ellipse;

        public override Rect Box { get; }

        public override Rect PaintedBounds => _pen == null ? Box : Rect.Inflate(Box, Style.Size / 2 + 1, Style.Size / 2 + 1);

        public override double Spill => _pen == null ? 0 : Style.Size / 2;

        public override IReadOnlyList<Handle> Handles => BoxHandles(Box);

        public override void Draw(DrawingContext dc)
        {
            if (IsEllipse)
            {
                dc.DrawEllipse(_fill, _pen, new Point(Box.Left + Box.Width / 2, Box.Top + Box.Height / 2), Box.Width / 2, Box.Height / 2);
            }
            else
            {
                dc.DrawRoundedRectangle(_fill, _pen, Box, _radius, _radius);
            }
        }

        public override bool Hit(Point p, double tolerance, bool generous)
        {
            double reach = (_pen == null ? 0 : Style.Size / 2) + tolerance;
            bool insideOuter = Contains(Rect.Inflate(Box, reach, reach), _radius > 0 ? _radius + reach : 0, p);
            if (!insideOuter || _fill != null || generous)
            {
                return insideOuter;
            }
            double inner = Style.Size / 2 + tolerance;
            return Box.Width <= 2 * inner || Box.Height <= 2 * inner || !Contains(Rect.Inflate(Box, -inner, -inner), Math.Max(0, _radius - inner), p);
        }

        public override Element Move(Vector by) => new ShapeElement(Kind, Rect.Offset(Box, by), Style, Id);

        public override Element WithStyle(ToolStyle style) => new ShapeElement(Kind, Box, style, Id);

        public override Element Copy() => new ShapeElement(Kind, Box, Style);

        protected override Element Resize(Rect from, Rect to) => new ShapeElement(Kind, to, Style, Id);

        private bool Contains(Rect box, double radius, Point p)
        {
            if (!IsEllipse)
            {
                if (radius <= 0 || !box.Contains(p))
                {
                    return box.Contains(p);
                }
                // Distance to the box without its rounded border: only past a corner is it more than the radius.
                double dx = Math.Max(0, Math.Max(box.Left + radius - p.X, p.X - box.Right + radius));
                double dy = Math.Max(0, Math.Max(box.Top + radius - p.Y, p.Y - box.Bottom + radius));
                return dx * dx + dy * dy <= radius * radius;
            }
            double a = box.Width / 2, b = box.Height / 2;
            double x = (p.X - box.Left - a) / a, y = (p.Y - box.Top - b) / b;
            return a > 0 && b > 0 && x * x + y * y <= 1;
        }
    }
}
