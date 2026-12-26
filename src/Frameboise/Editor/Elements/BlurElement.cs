using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>
    /// A blurred area. The element is only the request: <see cref="BlurCache"/> computes the pixels, because they
    /// depend on what is below it in the stack.
    /// </summary>
    public sealed class BlurElement : Element
    {
        public BlurElement(Rect box, ToolStyle style, int id = 0)
            : base(ToolKind.Blur, style, id)
        {
            Box = box;
        }

        public override Rect Box { get; }

        public override Rect PaintedBounds => Box;

        /// <summary>A blur hides part of the captured area; outside it there is nothing to hide.</summary>
        public override Rect Ink => Rect.Empty;

        /// <summary>The area in whole pixels: a blur never leaves half a pixel of the original at its edge.</summary>
        public PixelRect Pixels => PixelRect.FromEdges((int)Math.Floor(Box.Left), (int)Math.Floor(Box.Top), (int)Math.Ceiling(Box.Right), (int)Math.Ceiling(Box.Bottom));

        public override IReadOnlyList<Handle> Handles => BoxHandles(Box);

        /// <summary>Until the pixels are ready: a veil that hides the content.</summary>
        public override void Draw(DrawingContext dc) => dc.DrawRectangle(Ui.Theme.Brush("Brush.Editor.Veil"), null, Pixels.ToRect());

        public override bool Hit(Point p, double tolerance, bool generous) => Rect.Inflate(Box, tolerance, tolerance).Contains(p);

        public override Element Move(Vector by) => new BlurElement(Rect.Offset(Box, by), Style, Id);

        public override Element WithStyle(ToolStyle style) => new BlurElement(Box, style, Id);

        public override Element Copy() => new BlurElement(Box, Style);

        protected override Element Resize(Rect from, Rect to) => new BlurElement(to, Style, Id);
    }
}
