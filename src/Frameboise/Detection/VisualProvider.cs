using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Core;

namespace Frameboise.Detection
{
    /// <summary>
    /// Rectangles seen in the picture itself, for games, canvases and applications that describe nothing.
    /// Built once per monitor on a background thread (half resolution edge maps with running sums), then each
    /// question looks for long horizontal and vertical edges around the point that close a rectangle.
    /// </summary>
    internal sealed class VisualProvider
    {
        private const int Scale = 2;
        private const int EdgeThreshold = 9;   // luminance step between neighbours that counts as an edge
        private const int MinSide = 14;        // half-resolution pixels: 28 on screen
        private const int MaxLines = 14;       // edges considered in each direction
        private const double MinCoverage = 0.86; // rounded corners and small overlaps still pass

        private readonly int _width;
        private readonly int _height;
        private readonly ushort[] _rows;    // running sums of horizontal edges along each row
        private readonly ushort[] _columns; // running sums of vertical edges along each column

        private VisualProvider(int width, int height, ushort[] rows, ushort[] columns)
        {
            _width = width;
            _height = height;
            _rows = rows;
            _columns = columns;
        }

        public static VisualProvider Build(BitmapSource image)
        {
            int width = image.PixelWidth / Scale, height = image.PixelHeight / Scale;
            byte[] gray = Luminance(image, width, height);
            var rows = new ushort[(width + 1) * height];
            var columns = new ushort[width * (height + 1)];
            for (int y = 0; y < height; y++)
            {
                int sum = 0;
                for (int x = 0; x < width; x++)
                {
                    // An edge may fall on either side of the half-resolution pixel, so both neighbours count.
                    int here = gray[y * width + x];
                    bool horizontal = y > 0 && Math.Abs(here - gray[(y - 1) * width + x]) >= EdgeThreshold;
                    bool vertical = x > 0 && Math.Abs(here - gray[y * width + x - 1]) >= EdgeThreshold;
                    if (horizontal)
                    {
                        sum++;
                    }
                    rows[y * (width + 1) + x + 1] = (ushort)sum;
                    columns[(y + 1) * width + x] = (ushort)(columns[y * width + x] + (vertical ? 1 : 0));
                }
            }
            return new VisualProvider(width, height, rows, columns);
        }

        /// <summary>Up to <paramref name="limit"/> rectangles around the point (image pixels), smallest first.</summary>
        public IReadOnlyList<PixelRect> Around(int px, int py, int limit = 3)
        {
            int x = px / Scale, y = py / Scale;
            if (x < 1 || y < 1 || x >= _width - 1 || y >= _height - 1)
            {
                return Array.Empty<PixelRect>();
            }
            List<int> tops = HorizontalLines(x, y, -1), bottoms = HorizontalLines(x, y, +1);
            List<int> lefts = VerticalLines(x, y, -1), rights = VerticalLines(x, y, +1);
            var found = new List<PixelRect>();
            foreach (int top in tops)
            {
                foreach (int bottom in bottoms)
                {
                    if (bottom - top < MinSide)
                    {
                        continue;
                    }
                    foreach (int left in lefts)
                    {
                        if (ColumnCoverage(left, top, bottom) < MinCoverage)
                        {
                            continue;
                        }
                        foreach (int right in rights)
                        {
                            if (right - left >= MinSide
                                && ColumnCoverage(right, top, bottom) >= MinCoverage
                                && RowCoverage(top, left, right) >= MinCoverage
                                && RowCoverage(bottom, left, right) >= MinCoverage)
                            {
                                found.Add(PixelRect.FromEdges(left * Scale, top * Scale, right * Scale, bottom * Scale));
                            }
                        }
                    }
                }
            }
            // Antialiased and double borders give near twins: keep one of each.
            var distinct = new List<PixelRect>();
            foreach (PixelRect rect in found.OrderBy(r => r.Area))
            {
                if (!distinct.Any(d => Math.Abs(d.Left - rect.Left) <= 8 && Math.Abs(d.Top - rect.Top) <= 8 && Math.Abs(d.Right - rect.Right) <= 8 && Math.Abs(d.Bottom - rect.Bottom) <= 8))
                {
                    distinct.Add(rect);
                    if (distinct.Count == limit)
                    {
                        break;
                    }
                }
            }
            return distinct;
        }

        /// <summary>Rows above or below the point with an unbroken edge at least MinSide long passing over it.</summary>
        private List<int> HorizontalLines(int x, int y, int direction)
        {
            var lines = new List<int>();
            int from = Math.Max(0, x - MinSide / 2), to = Math.Min(_width, x + MinSide / 2);
            for (int row = direction < 0 ? y : y + 1; row > 0 && row < _height && lines.Count < MaxLines; row += direction)
            {
                if (RowSum(row, from, to) >= (to - from) * 0.9)
                {
                    lines.Add(row);
                }
            }
            return lines;
        }

        private List<int> VerticalLines(int x, int y, int direction)
        {
            var lines = new List<int>();
            int from = Math.Max(0, y - MinSide / 3), to = Math.Min(_height, y + MinSide / 3);
            for (int column = direction < 0 ? x : x + 1; column > 0 && column < _width && lines.Count < MaxLines; column += direction)
            {
                if (ColumnSum(column, from, to) >= (to - from) * 0.9)
                {
                    lines.Add(column);
                }
            }
            return lines;
        }

        private int RowSum(int row, int from, int to) => _rows[row * (_width + 1) + to] - _rows[row * (_width + 1) + from];

        private int ColumnSum(int column, int from, int to) => _columns[to * _width + column] - _columns[from * _width + column];

        private double RowCoverage(int row, int from, int to) => RowSum(row, from, to) / (double)(to - from);

        private double ColumnCoverage(int column, int from, int to) => ColumnSum(column, from, to) / (double)(to - from);

        private static byte[] Luminance(BitmapSource image, int width, int height)
        {
            BitmapSource source = image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Pbgra32
                ? image
                : new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            int stride = image.PixelWidth * 4;
            var row = new byte[stride];
            var gray = new byte[width * height];
            for (int y = 0; y < height; y++)
            {
                // Point sampling keeps one-pixel lines at full contrast half of the time and costs a quarter of
                // the work; the second row picks up the lines the first one misses.
                source.CopyPixels(new System.Windows.Int32Rect(0, y * Scale, image.PixelWidth, 1), row, stride, 0);
                for (int x = 0; x < width; x++)
                {
                    int i = x * Scale * 4;
                    gray[y * width + x] = (byte)((row[i] * 29 + row[i + 1] * 150 + row[i + 2] * 77) >> 8);
                }
            }
            return gray;
        }
    }
}
