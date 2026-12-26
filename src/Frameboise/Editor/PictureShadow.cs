using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>
    /// The soft shadow around the picture. The blur of a rectangle is the product of two curves, so the corners and one line
    /// of each edge are computed once and then only copied: an effect would blur the whole screen again on every movement.
    /// Drawn only around the picture, since its inside can still be see-through.
    /// </summary>
    internal sealed class PictureShadow
    {
        private readonly double _reach = Theme.Number("Editor.ShadowReach");
        private readonly double _drop = Theme.Number("Editor.ShadowDrop");
        private readonly double _opacity = Theme.Number("Editor.ShadowOpacity");
        private readonly BitmapSource[] _pieces = new BitmapSource[9];
        private int _width;
        private int _height;
        private Size _size;

        public void Draw(DrawingContext dc, Rect picture)
        {
            if (picture.Width <= 0 || picture.Height <= 0)
            {
                return;
            }
            // Up to this size the two sides of the blur meet, and the tiles are made for this very size.
            double most = 2 * _reach;
            var size = new Size(Math.Min(most, Math.Round(picture.Width)), Math.Min(most, Math.Round(picture.Height)));
            if (size != _size)
            {
                _size = size;
                Build(size);
            }
            Rect shadow = Rect.Offset(Rect.Inflate(picture, _reach, _reach), 0, _drop);
            var above = new Rect(shadow.X, shadow.Y, shadow.Width, Math.Max(0, picture.Y - shadow.Y));
            var below = new Rect(shadow.X, picture.Bottom, shadow.Width, Math.Max(0, shadow.Bottom - picture.Bottom));
            Part(dc, shadow, above);
            Part(dc, shadow, below);
            Part(dc, shadow, new Rect(shadow.X, picture.Y, _reach, picture.Height));
            Part(dc, shadow, new Rect(picture.Right, picture.Y, _reach, picture.Height));
        }

        /// <summary>The nine pieces, as far as they show in <paramref name="part"/>.</summary>
        private void Part(DrawingContext dc, Rect shadow, Rect part)
        {
            var clip = new RectangleGeometry(part);
            clip.Freeze();
            dc.PushClip(clip);
            int w = _width, h = _height, cw = w / 2, ch = h / 2;
            double[] xs = { shadow.X, shadow.X + cw, shadow.Right - (w - cw - 1), shadow.Right };
            double[] ys = { shadow.Y, shadow.Y + ch, shadow.Bottom - (h - ch - 1), shadow.Bottom };
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 3; column++)
                {
                    if (xs[column + 1] <= xs[column] || ys[row + 1] <= ys[row])
                    {
                        continue;
                    }
                    var to = new Rect(new Point(xs[column], ys[row]), new Point(xs[column + 1], ys[row + 1]));
                    if (to.IntersectsWith(part))
                    {
                        dc.DrawImage(_pieces[row * 3 + column], to);
                    }
                }
            }
            dc.Pop();
        }

        private void Build(Size inner)
        {
            double[] across = Curve(inner.Width), down = Curve(inner.Height);
            int w = across.Length, h = down.Length;
            var pixels = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    pixels[y * w + x] = (int)Math.Round(255 * _opacity * across[x] * down[y]) << 24; // black, premultiplied
                }
            }
            _width = w;
            _height = h;
            int cw = w / 2, ch = h / 2;
            int[] sx = { 0, cw, cw + 1, w }, sy = { 0, ch, ch + 1, h };
            for (int i = 0; i < 9; i++)
            {
                int column = i % 3, row = i / 3;
                var area = new Int32Rect(sx[column], sy[row], sx[column + 1] - sx[column], sy[row + 1] - sy[row]);
                var part = new int[area.Width * area.Height];
                for (int y = 0; y < area.Height; y++)
                {
                    Array.Copy(pixels, (area.Y + y) * w + area.X, part, y * area.Width, area.Width);
                }
                BitmapSource piece = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Pbgra32, null, part, area.Width * 4);
                piece.Freeze();
                _pieces[i] = piece;
            }
        }

        /// <summary>How dark a blurred bar of this length is, from <c>reach</c> before it to <c>reach</c> after it.</summary>
        private double[] Curve(double length)
        {
            int count = Math.Max(3, (int)Math.Round(length + 2 * _reach));
            double sigma = _reach / 3;
            var curve = new double[count];
            for (int i = 0; i < count; i++)
            {
                double at = i + 0.5 - _reach;
                curve[i] = Below(at / sigma) - Below((at - length) / sigma);
            }
            return curve;
        }

        /// <summary>The normal distribution's share below a value (logistic approximation, within 1%).</summary>
        private static double Below(double z) => 1 / (1 + Math.Exp(-0.07056 * z * z * z - 1.5976 * z));
    }
}
