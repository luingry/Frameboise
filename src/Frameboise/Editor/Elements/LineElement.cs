using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>A straight line between two points: solid, dashed or dotted.</summary>
    public sealed class LineElement : Element
    {
        private readonly Pen _pen;

        public LineElement(Point start, Point end, ToolStyle style, int id = 0)
            : base(ToolKind.Line, style, id)
        {
            Start = start;
            End = end;
            _pen = Outline.Pen(BrushOf(style.Color), style.Size, style.Line, (end - start).Length, closed: false, ends: PenLineCap.Round);
        }

        public Point Start { get; }

        public Point End { get; }

        public override Rect Box => new Rect(Start, End);

        public override Rect PaintedBounds => Rect.Inflate(Box, Style.Size / 2 + 1, Style.Size / 2 + 1);

        public override double Spill => Style.Size / 2;

        public override bool HasBox => false;

        public override IReadOnlyList<Handle> Handles => new[] { new Handle(HandleKind.Start, Start), new Handle(HandleKind.End, End) };

        public override void Draw(DrawingContext dc) => dc.DrawLine(_pen, Start, End);

        /// <summary>The gaps of a dashed line count as the line.</summary>
        public override bool Hit(Point p, double tolerance, bool generous)
        {
            Vector along = End - Start;
            double length = along.LengthSquared;
            double t = length <= 0 ? 0 : Math.Max(0, Math.Min(1, (p - Start) * along / length));
            return (p - (Start + along * t)).Length <= Math.Max(Style.Size, 6) / 2 + tolerance; // a thin one is easy to hit too
        }

        public override Element Move(Vector by) => new LineElement(Start + by, End + by, Style, Id);

        public override Element WithStyle(ToolStyle style) => new LineElement(Start, End, style, Id);

        public override Element Copy() => new LineElement(Start, End, Style);

        public override Element DragHandle(HandleKind handle, Point to, bool keepRatio, bool fromCenter)
        {
            switch (handle)
            {
                case HandleKind.Start:
                    return new LineElement(keepRatio ? ArrowElement.Snap(End, to) : to, End, Style, Id);
                case HandleKind.End:
                    return new LineElement(Start, keepRatio ? ArrowElement.Snap(Start, to) : to, Style, Id);
                default:
                    return this;
            }
        }
    }
}
