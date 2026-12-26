using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Frameboise.Scrolling
{
    /// <summary>Shrinks the picture as its rows arrive, each one once: a tall page costs no more than a short one.</summary>
    internal sealed class Thumbnail
    {
        private readonly int _width;
        private readonly int _target;
        private readonly int[] _sums;
        private int _row;      // source rows seen
        private int _done;     // rows produced
        private int _gathered; // source rows in the sums

        /// <param name="target">Width of the small picture; it is never wider than the large one.</param>
        public Thumbnail(int width, int target)
        {
            _width = width;
            _target = Math.Max(1, Math.Min(width, target));
            _sums = new int[_target * 3];
        }

        /// <summary>The small rows that these complete, frozen; null when there are none yet.</summary>
        /// <param name="pixels">Whole rows, BGR32.</param>
        public BitmapSource Add(int[] pixels)
        {
            int rows = pixels.Length / _width;
            int produced = (int)((long)(_row + rows) * _target / _width) - _done;
            var small = new int[Math.Max(0, produced) * _target];
            int at = 0;
            for (int y = 0; y < rows; y++)
            {
                Gather(pixels, y * _width);
                _row++;
                if ((long)_row * _target / _width > _done)
                {
                    Produce(small, at);
                    at += _target;
                    _done++;
                }
            }
            if (at == 0)
            {
                return null;
            }
            BitmapSource image = BitmapSource.Create(_target, at / _target, 96, 96, PixelFormats.Bgr32, null, small, _target * sizeof(int));
            image.Freeze();
            return image;
        }

        private void Gather(int[] pixels, int start)
        {
            for (int i = 0; i < _target; i++)
            {
                int from = start + (int)((long)i * _width / _target), to = start + (int)((long)(i + 1) * _width / _target);
                int b = 0, g = 0, r = 0, count = to - from;
                for (int x = from; x < to; x++)
                {
                    int p = pixels[x];
                    b += p & 0xFF;
                    g += (p >> 8) & 0xFF;
                    r += (p >> 16) & 0xFF;
                }
                _sums[3 * i] += b / count;
                _sums[3 * i + 1] += g / count;
                _sums[3 * i + 2] += r / count;
            }
            _gathered++;
        }

        private void Produce(int[] small, int at)
        {
            for (int i = 0; i < _target; i++)
            {
                small[at + i] = _sums[3 * i] / _gathered | (_sums[3 * i + 1] / _gathered) << 8 | (_sums[3 * i + 2] / _gathered) << 16;
            }
            Array.Clear(_sums, 0, _sums.Length);
            _gathered = 0;
        }
    }
}
