using System;
using System.Windows;
using Frameboise.Native;

namespace Frameboise.Core
{
    /// <summary>
    /// A rectangle in physical pixels, right and bottom exclusive. Screen geometry stays in this type; it becomes
    /// a WPF <see cref="Rect"/> only when something is drawn.
    /// </summary>
    public struct PixelRect : IEquatable<PixelRect>
    {
        public PixelRect(int left, int top, int width, int height)
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
        }

        public int Left { get; }

        public int Top { get; }

        public int Width { get; }

        public int Height { get; }

        public int Right => Left + Width;

        public int Bottom => Top + Height;

        public bool IsEmpty => Width <= 0 || Height <= 0;

        public long Area => IsEmpty ? 0 : (long)Width * Height;

        public static PixelRect FromEdges(int left, int top, int right, int bottom) => new PixelRect(left, top, right - left, bottom - top);

        internal static PixelRect From(NativeMethods.RECT r) => FromEdges(r.Left, r.Top, r.Right, r.Bottom);

        public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

        public bool Contains(PixelRect other) => other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;

        public PixelRect Intersect(PixelRect other)
        {
            int left = Math.Max(Left, other.Left), top = Math.Max(Top, other.Top);
            int right = Math.Min(Right, other.Right), bottom = Math.Min(Bottom, other.Bottom);
            return right <= left || bottom <= top ? default(PixelRect) : FromEdges(left, top, right, bottom);
        }

        public PixelRect Union(PixelRect other)
        {
            if (IsEmpty)
            {
                return other;
            }
            if (other.IsEmpty)
            {
                return this;
            }
            return FromEdges(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
        }

        public PixelRect Offset(int dx, int dy) => new PixelRect(Left + dx, Top + dy, Width, Height);

        public PixelRect Inflate(int by) => new PixelRect(Left - by, Top - by, Width + 2 * by, Height + 2 * by);

        public Rect ToRect() => IsEmpty ? Rect.Empty : new Rect(Left, Top, Width, Height);

        public bool Equals(PixelRect other) => Left == other.Left && Top == other.Top && Width == other.Width && Height == other.Height;

        public override bool Equals(object obj) => obj is PixelRect other && Equals(other);

        public override int GetHashCode() => unchecked((((Left * 397) ^ Top) * 397 ^ Width) * 397 ^ Height);

        public override string ToString() => $"{Left},{Top} {Width}x{Height}";
    }
}
