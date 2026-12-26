using System;
using System.Threading.Tasks;

namespace Frameboise.Editor
{
    /// <summary>
    /// A blur that hides: the area is averaged down first, so detail is gone rather than smeared, then smoothed
    /// with three box passes (close to a Gaussian) and scaled back. 32-bit pixels, edges clamped. Any thread.
    /// </summary>
    internal static class BlurFilter
    {
        /// <summary>
        /// Never weaker than what the area needs: at a low setting, blurred text could be read or restored.
        /// </summary>
        public static double EffectiveRadius(double intensity, int width, int height) =>
            Math.Max(Math.Max(6, intensity), 0.9 * Math.Sqrt(Math.Min(width, height)));

        public static byte[] Apply(byte[] source, int width, int height, double intensity)
        {
            double radius = EffectiveRadius(intensity, width, height);
            int factor = Math.Max(1, Math.Min(8, (int)(radius / 3)));
            int w = Math.Max(1, (width + factor - 1) / factor), h = Math.Max(1, (height + factor - 1) / factor);
            float[] small = Shrink(source, width, height, factor, w, h);
            int box = Math.Max(1, (int)Math.Round(radius / factor));
            var other = new float[small.Length];
            for (int pass = 0; pass < 3; pass++)
            {
                Rows(small, other, w, h, box);
                Columns(other, small, w, h, box);
            }
            return Enlarge(small, w, h, factor, width, height);
        }

        private static float[] Shrink(byte[] source, int width, int height, int factor, int w, int h)
        {
            var small = new float[w * h * 3];
            Parallel.For(0, h, y =>
            {
                int top = y * factor, bottom = Math.Min(height, top + factor);
                for (int x = 0; x < w; x++)
                {
                    int left = x * factor, right = Math.Min(width, left + factor);
                    int b = 0, g = 0, r = 0;
                    for (int sy = top; sy < bottom; sy++)
                    {
                        int i = (sy * width + left) * 4;
                        for (int sx = left; sx < right; sx++, i += 4)
                        {
                            b += source[i];
                            g += source[i + 1];
                            r += source[i + 2];
                        }
                    }
                    float n = (bottom - top) * (right - left);
                    int o = (y * w + x) * 3;
                    small[o] = b / n;
                    small[o + 1] = g / n;
                    small[o + 2] = r / n;
                }
            });
            return small;
        }

        private static void Rows(float[] from, float[] to, int w, int h, int radius) =>
            Parallel.For(0, h, y => Slide(from, to, y * w * 3, 3, w, radius));

        private static void Columns(float[] from, float[] to, int w, int h, int radius) =>
            Parallel.For(0, w, x => Slide(from, to, x * 3, w * 3, h, radius));

        /// <summary>A running average along one line.</summary>
        private static void Slide(float[] from, float[] to, int start, int stride, int count, int radius)
        {
            float scale = 1f / (2 * radius + 1);
            for (int channel = 0; channel < 3; channel++)
            {
                int first = start + channel;
                float edge = from[first], last = from[first + (count - 1) * stride];
                double sum = edge * (radius + 1.0);
                for (int i = 1; i <= radius; i++)
                {
                    sum += i < count ? from[first + i * stride] : last;
                }
                for (int i = 0; i < count; i++)
                {
                    to[first + i * stride] = (float)(sum * scale);
                    int enter = i + radius + 1, leave = i - radius;
                    sum += (enter < count ? from[first + enter * stride] : last) - (leave > 0 ? from[first + leave * stride] : edge);
                }
            }
        }

        private static byte[] Enlarge(float[] small, int w, int h, int factor, int width, int height)
        {
            var result = new byte[width * height * 4];
            Parallel.For(0, height, y =>
            {
                float fy = Math.Max(0, Math.Min(h - 1, (y + 0.5f) / factor - 0.5f));
                int y0 = (int)fy, y1 = Math.Min(h - 1, y0 + 1);
                float ty = fy - y0;
                int o = y * width * 4;
                for (int x = 0; x < width; x++, o += 4)
                {
                    float fx = Math.Max(0, Math.Min(w - 1, (x + 0.5f) / factor - 0.5f));
                    int x0 = (int)fx, x1 = Math.Min(w - 1, x0 + 1);
                    float tx = fx - x0;
                    int a = (y0 * w + x0) * 3, b = (y0 * w + x1) * 3, c = (y1 * w + x0) * 3, d = (y1 * w + x1) * 3;
                    for (int k = 0; k < 3; k++)
                    {
                        float upper = small[a + k] + (small[b + k] - small[a + k]) * tx;
                        float lower = small[c + k] + (small[d + k] - small[c + k]) * tx;
                        result[o + k] = (byte)(upper + (lower - upper) * ty + 0.5f);
                    }
                    result[o + 3] = 255;
                }
            });
            return result;
        }
    }
}
