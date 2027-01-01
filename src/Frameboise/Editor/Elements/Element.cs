using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    public enum HandleKind
    {
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left,

        /// <summary>Tail of an arrow, or one end of a line.</summary>
        Start,

        /// <summary>Tip of an arrow, or the other end of a line.</summary>
        End,

        /// <summary>How much an arrow bends.</summary>
        Curve,

        /// <summary>Point a step's tip reaches.</summary>
        Tip,
    }

    public struct Handle
    {
        public Handle(HandleKind kind, Point position)
        {
            Kind = kind;
            Position = position;
        }

        public HandleKind Kind { get; }

        public Point Position { get; }
    }

    /// <summary>
    /// One annotation, in image pixels. Immutable: every edit returns a new one with the same <see cref="Id"/>,
    /// which is what makes undo a list of references.
    /// </summary>
    public abstract class Element
    {
        private static int _nextId;
        private Rect? _ink;

        protected Element(ToolKind kind, ToolStyle style, int id = 0)
        {
            Kind = kind;
            Style = style;
            Id = id == 0 ? System.Threading.Interlocked.Increment(ref _nextId) : id;
        }

        public int Id { get; }

        public ToolKind Kind { get; }

        public ToolStyle Style { get; }

        /// <summary>What the selection box wraps and the handles resize.</summary>
        public abstract Rect Box { get; }

        /// <summary>Everything the element paints, thickness included.</summary>
        public abstract Rect PaintedBounds { get; }

        /// <summary>The bounds of what is really painted, to the pixel; empty when nothing is. UI thread.</summary>
        public virtual Rect Ink
        {
            get
            {
                if (!_ink.HasValue)
                {
                    var drawing = new DrawingGroup();
                    using (DrawingContext dc = drawing.Open())
                    {
                        Draw(dc);
                    }
                    _ink = drawing.Bounds;
                }
                return _ink.Value;
            }
        }

        /// <summary>How much of a line that runs exactly along an edge is past it: half its thickness.</summary>
        public virtual double Spill => 0;

        public abstract IReadOnlyList<Handle> Handles { get; }

        /// <summary>Whether the selection shows a box, or only end points.</summary>
        public virtual bool HasBox => true;

        public abstract void Draw(DrawingContext dc);

        /// <param name="generous">Also inside an outline with no background.</param>
        public abstract bool Hit(Point p, double tolerance, bool generous);

        public abstract Element Move(Vector by);

        /// <summary>A drag of the element itself, not of a handle. Always called on it as it was when the drag began.</summary>
        /// <param name="from">Where it was grabbed.</param>
        /// <param name="tolerance">Distance at which it is hit.</param>
        public virtual Element DragBody(Point from, Vector by, double tolerance) => Move(by);

        public abstract Element WithStyle(ToolStyle style);

        /// <summary>The same element with a new identity, for Duplicate.</summary>
        public abstract Element Copy();

        /// <summary>Always called on the element as it was when the drag began.</summary>
        public virtual Element DragHandle(HandleKind handle, Point to, bool keepRatio, bool fromCenter) =>
            Resize(Box, BoxGeometry.Drag(Box, handle, to, keepRatio, fromCenter));

        protected virtual Element Resize(Rect from, Rect to) => this;

        protected static IReadOnlyList<Handle> BoxHandles(Rect r, bool cornersOnly = false)
        {
            var corners = new List<Handle>(8)
            {
                new Handle(HandleKind.TopLeft, r.TopLeft),
                new Handle(HandleKind.TopRight, r.TopRight),
                new Handle(HandleKind.BottomRight, r.BottomRight),
                new Handle(HandleKind.BottomLeft, r.BottomLeft),
            };
            if (!cornersOnly)
            {
                double cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
                corners.Add(new Handle(HandleKind.Top, new Point(cx, r.Top)));
                corners.Add(new Handle(HandleKind.Right, new Point(r.Right, cy)));
                corners.Add(new Handle(HandleKind.Bottom, new Point(cx, r.Bottom)));
                corners.Add(new Handle(HandleKind.Left, new Point(r.Left, cy)));
            }
            return corners;
        }

        protected static Brush BrushOf(string hex)
        {
            if (!ToolStyle.TryParse(hex, out Color color))
            {
                return null;
            }
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>Rectangles under a drag: creation, eight handles, Shift and Alt.</summary>
    public static class BoxGeometry
    {
        /// <summary>The rectangle between two corners; Shift makes it square, Alt grows it from the center.</summary>
        public static Rect FromDrag(Point from, Point to, bool square, bool fromCenter)
        {
            double dx = to.X - from.X, dy = to.Y - from.Y;
            if (square)
            {
                double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                dx = dx < 0 ? -side : side;
                dy = dy < 0 ? -side : side;
            }
            return fromCenter
                ? new Rect(new Point(from.X - dx, from.Y - dy), new Point(from.X + dx, from.Y + dy))
                : new Rect(from, new Point(from.X + dx, from.Y + dy));
        }

        /// <summary>
        /// The box after moving one handle. Dragging past the opposite side flips it, so the result is always a
        /// normal rectangle of at least one pixel.
        /// </summary>
        public static Rect Drag(Rect box, HandleKind handle, Point to, bool keepRatio, bool fromCenter)
        {
            int sx = handle == HandleKind.TopLeft || handle == HandleKind.Left || handle == HandleKind.BottomLeft ? -1
                : handle == HandleKind.TopRight || handle == HandleKind.Right || handle == HandleKind.BottomRight ? 1 : 0;
            int sy = handle == HandleKind.TopLeft || handle == HandleKind.Top || handle == HandleKind.TopRight ? -1
                : handle == HandleKind.BottomLeft || handle == HandleKind.Bottom || handle == HandleKind.BottomRight ? 1 : 0;
            var center = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
            var anchor = fromCenter ? center : new Point(sx < 0 ? box.Right : sx > 0 ? box.Left : center.X, sy < 0 ? box.Bottom : sy > 0 ? box.Top : center.Y);
            // Signed size measured from the anchor, along the handle's own direction.
            double factor = fromCenter ? 2 : 1;
            double width = sx == 0 ? box.Width : (to.X - anchor.X) * sx * factor;
            double height = sy == 0 ? box.Height : (to.Y - anchor.Y) * sy * factor;
            if (keepRatio && box.Width > 0 && box.Height > 0)
            {
                double ratio = sx == 0 ? height / box.Height : sy == 0 ? width / box.Width : Math.Max(width / box.Width, height / box.Height);
                width = box.Width * ratio;
                height = box.Height * ratio;
            }
            width = AtLeastOne(width);
            height = AtLeastOne(height);
            double left = fromCenter || sx == 0 ? center.X - width / 2 : sx > 0 ? anchor.X : anchor.X - width;
            double top = fromCenter || sy == 0 ? center.Y - height / 2 : sy > 0 ? anchor.Y : anchor.Y - height;
            return new Rect(new Point(left, top), new Point(left + width, top + height));
        }

        public static Point Map(Point p, Rect from, Rect to) => new Point(
            from.Width <= 0 ? to.Left : to.Left + (p.X - from.Left) / from.Width * to.Width,
            from.Height <= 0 ? to.Top : to.Top + (p.Y - from.Top) / from.Height * to.Height);

        private static double AtLeastOne(double size) => Math.Abs(size) >= 1 ? size : size < 0 ? -1 : 1;
    }

    /// <summary>Pens for outlines, lines and shafts.</summary>
    internal static class Outline
    {
        /// <param name="length">
        /// Length of the path: the gaps stretch a little so a whole number of dashes fits and a closed outline has
        /// no broken dash where it meets itself.
        /// </param>
        /// <param name="ends">How a solid one ends; the others end as their dashes do.</param>
        public static Pen Pen(Brush brush, double thickness, LineStyle line, double length, bool closed, PenLineCap ends = PenLineCap.Flat)
        {
            var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Miter, StartLineCap = ends, EndLineCap = ends };
            if (line != LineStyle.Solid && length > 0)
            {
                bool dotted = line == LineStyle.Dotted;
                double dash = dotted ? 0 : 3, period = dotted ? 2 : 5;
                double units = length / thickness;
                double count = Math.Max(1, Math.Round(closed ? units / period : (units - dash) / period));
                double fitted = Math.Max(dash + (dotted ? 1.4 : 0.8), closed ? units / count : (units - dash) / count);
                pen.DashStyle = new DashStyle(new[] { dash, fitted - dash }, 0);
                pen.DashCap = dotted ? PenLineCap.Round : PenLineCap.Flat;
                pen.StartLineCap = pen.EndLineCap = pen.DashCap;
            }
            pen.Freeze();
            return pen;
        }
    }
}
