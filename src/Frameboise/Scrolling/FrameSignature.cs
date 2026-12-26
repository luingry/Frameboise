using System;
using System.Threading.Tasks;

namespace Frameboise.Scrolling
{
    /// <summary>
    /// A frame reduced to two numbers for each row of each vertical strip: its light, and how the light is spread
    /// inside the strip. Two frames are compared through these, so a comparison costs thousands of steps, not millions.
    /// </summary>
    internal sealed class FrameSignature
    {
        private const int StripWidth = 48;
        private const int MinStrips = 6;
        private const int MaxStrips = 40;
        private const int Tolerance = 32; // one level of light: rounding, never another text
        private const int Edge = 48;
        private const int Bands = 4;
        private static readonly int[] Spread = { -3, 1, 3, -1 }; // adds up to zero: plain colors have none

        private readonly int _width;
        private readonly int[] _edges;
        private readonly short[] _light;
        private readonly short[] _spread;
        private readonly bool[] _telling;

        public FrameSignature(int width, int height)
        {
            _width = width;
            Rows = height;
            Strips = Math.Min(Math.Max(1, width / 4), Math.Max(MinStrips, Math.Min(MaxStrips, width / StripWidth)));
            _edges = new int[Strips + 1];
            for (int i = 0; i <= Strips; i++)
            {
                _edges[i] = (int)((long)width * i / Strips);
            }
            _light = new short[Rows * Strips];
            _spread = new short[Rows * Strips];
            _telling = new bool[Rows * Strips];
        }

        public int Rows { get; }

        public int Strips { get; }

        /// <summary>The cell differs from the one above it: only those say where the content is.</summary>
        public bool IsTelling(int cell) => _telling[cell];

        /// <summary>How far apart two cells are, or -1 when they do not show the same.</summary>
        public static int Difference(FrameSignature a, int cellA, FrameSignature b, int cellB)
        {
            int light = Math.Abs(a._light[cellA] - b._light[cellB]);
            int spread = Math.Abs(a._spread[cellA] - b._spread[cellB]);
            return light > Tolerance || spread > Tolerance ? -1 : light + spread;
        }

        public static bool Same(FrameSignature a, int cellA, FrameSignature b, int cellB) => Difference(a, cellA, b, cellB) >= 0;

        /// <param name="pixels">BGR32, top-down, no padding.</param>
        public void Read(int[] pixels)
        {
            Parallel.For(0, Bands, band => ReadRows(pixels, Rows * band / Bands, Rows * (band + 1) / Bands));
            for (int cell = Strips; cell < _telling.Length; cell++)
            {
                _telling[cell] = Math.Abs(_light[cell] - _light[cell - Strips]) > Edge || Math.Abs(_spread[cell] - _spread[cell - Strips]) > Edge;
            }
        }

        private unsafe void ReadRows(int[] pixels, int from, int to)
        {
            fixed (int* first = pixels)
            {
                for (int y = from; y < to; y++)
                {
                    int* row = first + (long)y * _width;
                    for (int strip = 0; strip < Strips; strip++)
                    {
                        int start = _edges[strip], end = _edges[strip + 1];
                        int light = 0, spread = 0;
                        for (int x = start; x < end; x++)
                        {
                            int p = row[x];
                            int value = (p & 0xFF) + ((p >> 7) & 0x1FE) + ((p >> 16) & 0xFF); // blue + 2 green + red
                            light += value;
                            spread += value * Spread[(x - start) & 3];
                        }
                        int cell = y * Strips + strip, count = end - start;
                        _light[cell] = (short)(light * 8 / count);
                        _spread[cell] = (short)(spread * 2 / count);
                    }
                }
            }
        }
    }
}
