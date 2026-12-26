using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Frameboise.Core;

namespace Frameboise.Editor.Elements
{
    /// <summary>Text at a point. The corners change the font size; lines break only where the user broke them.</summary>
    public sealed class TextElement : Element
    {
        private readonly FormattedText _formatted;

        public TextElement(Point position, string text, ToolStyle style, int id = 0)
            : base(ToolKind.Text, style, id)
        {
            Position = position;
            Text = text;
            _formatted = Format(text, style);
            Box = new Rect(position, new Size(Math.Max(1, _formatted.WidthIncludingTrailingWhitespace), Math.Max(1, _formatted.Height)));
        }

        public Point Position { get; }

        public string Text { get; }

        public override Rect Box { get; }

        /// <summary>Italics and some fonts paint outside their line box.</summary>
        public override Rect PaintedBounds => Rect.Inflate(Box, Style.Size * 0.35, Style.Size * 0.25);

        public override IReadOnlyList<Handle> Handles => BoxHandles(Box, cornersOnly: true);

        public override void Draw(DrawingContext dc) => dc.DrawText(_formatted, Position);

        public override bool Hit(Point p, double tolerance, bool generous) => Rect.Inflate(Box, tolerance, tolerance).Contains(p);

        public override Element Move(Vector by) => new TextElement(Position + by, Text, Style, Id);

        /// <summary>Grows around its left middle, so the wheel does not push the text down.</summary>
        public override Element WithStyle(ToolStyle style)
        {
            var next = new TextElement(Position, Text, style, Id);
            double drop = Math.Abs(style.Size - Style.Size) < 0.01 ? 0 : (Box.Height - next.Box.Height) / 2;
            return drop == 0 ? next : new TextElement(new Point(Position.X, Position.Y + drop), Text, style, Id);
        }

        public TextElement WithText(string text) => new TextElement(Position, text, Style, Id);

        public override Element Copy() => new TextElement(Position, Text, Style);

        public override Element DragHandle(HandleKind handle, Point to, bool keepRatio, bool fromCenter)
        {
            Rect dragged = BoxGeometry.Drag(Box, handle, to, true, fromCenter);
            ToolStyle.Range(ToolKind.Text, out double min, out double max);
            double size = Math.Max(min, Math.Min(max, Math.Round(Style.Size * dragged.Height / Box.Height, 1)));
            var next = new TextElement(Position, Text, Style.WithSize(size), Id);
            double w = next.Box.Width, h = next.Box.Height;
            bool left = handle == HandleKind.TopLeft || handle == HandleKind.BottomLeft, top = handle == HandleKind.TopLeft || handle == HandleKind.TopRight;
            var at = fromCenter
                ? new Point(Box.Left + (Box.Width - w) / 2, Box.Top + (Box.Height - h) / 2)
                : new Point(left ? Box.Right - w : Box.Left, top ? Box.Bottom - h : Box.Top);
            return new TextElement(at, Text, next.Style, Id);
        }

        internal static FormattedText Format(string text, ToolStyle style)
        {
            var typeface = new Typeface(new FontFamily(style.FontFamily), style.Italic ? FontStyles.Italic : FontStyles.Normal,
                style.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
            var formatted = new FormattedText(text ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, style.Size,
                BrushOf(style.Color) ?? Brushes.Transparent, null, TextFormattingMode.Ideal, 1);
            TextDecorationCollection decorations = Decorations(style);
            if (decorations != null)
            {
                formatted.SetTextDecorations(decorations);
            }
            return formatted;
        }

        internal static TextDecorationCollection Decorations(ToolStyle style)
        {
            if (!style.Underline && !style.Strikethrough)
            {
                return null;
            }
            var all = new TextDecorationCollection();
            if (style.Underline)
            {
                all.Add(TextDecorations.Underline);
            }
            if (style.Strikethrough)
            {
                all.Add(TextDecorations.Strikethrough);
            }
            all.Freeze();
            return all;
        }
    }
}
