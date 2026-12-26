using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Frameboise.Export
{
    /// <summary>
    /// Lossless PNG, small. No alpha channel (a screenshot is opaque), a palette when 256 colors are enough, and
    /// every row filter tried in parallel, keeping the smallest file. Any thread.
    /// </summary>
    internal static class PngEncoder
    {
        private const int Adaptive = 5;
        private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly uint[] CrcTable = BuildCrcTable();

        /// <summary>The smallest file, for saving.</summary>
        public static byte[] Encode(BitmapSource image) => Encode(Bgr(image), image.PixelWidth, image.PixelHeight, small: true);

        /// <summary>A larger file, right away, for the clipboard.</summary>
        public static byte[] EncodeFast(BitmapSource image) => Encode(Bgr(image), image.PixelWidth, image.PixelHeight, small: false);

        /// <summary>Pixels as B, G, R, unused.</summary>
        internal static byte[] Bgr(BitmapSource image)
        {
            // Pbgra32 and Bgr32 share the layout; the finished image is opaque, so premultiplication changes nothing.
            BitmapSource source = image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Pbgra32 || image.Format == PixelFormats.Bgra32
                ? image
                : new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
            source.CopyPixels(pixels, image.PixelWidth * 4, 0);
            return pixels;
        }

        internal static byte[] Encode(byte[] bgr, int width, int height, bool small)
        {
            byte[] palette = small ? Palette(bgr, out Dictionary<int, byte> index) : Nothing(out index);
            int depth = 8, channels = 3;
            byte[] raw;
            if (palette != null)
            {
                int colors = palette.Length / 3;
                depth = colors <= 2 ? 1 : colors <= 4 ? 2 : colors <= 16 ? 4 : 8;
                channels = 1;
                raw = Indexed(bgr, width, height, index, depth);
            }
            else
            {
                raw = Rgb(bgr, width, height);
            }
            int stride = (width * channels * depth + 7) / 8;
            int step = Math.Max(1, channels * depth / 8);

            // Packed pixels have no useful neighbors to predict from.
            int[] filters = !small ? new[] { 2 } : depth < 8 ? new[] { 0, 2 } : new[] { 0, 1, 2, 4, Adaptive };
            var candidates = new byte[filters.Length][];
            Parallel.For(0, filters.Length, i =>
                candidates[i] = Zlib(Filter(raw, stride, height, step, filters[i]), small ? CompressionLevel.Optimal : CompressionLevel.Fastest));
            byte[] data = candidates.OrderBy(c => c.Length).First();

            var png = new MemoryStream(data.Length + 1024);
            png.Write(Signature, 0, Signature.Length);
            var header = new byte[13];
            BigEndian(header, 0, (uint)width);
            BigEndian(header, 4, (uint)height);
            header[8] = (byte)depth;
            header[9] = (byte)(palette != null ? 3 : 2);
            Chunk(png, "IHDR", header, header.Length);
            Chunk(png, "sRGB", new byte[] { 0 }, 1);
            if (palette != null)
            {
                Chunk(png, "PLTE", palette, palette.Length);
            }
            Chunk(png, "IDAT", data, data.Length);
            Chunk(png, "IEND", new byte[0], 0);
            return png.ToArray();
        }

        private static byte[] Nothing(out Dictionary<int, byte> index)
        {
            index = null;
            return null;
        }

        /// <summary>RGB entries in order of first use, or null when there are more than 256 colors.</summary>
        private static byte[] Palette(byte[] bgr, out Dictionary<int, byte> index)
        {
            index = new Dictionary<int, byte>(257);
            var entries = new List<byte>(768);
            int previous = -1;
            for (int i = 0; i < bgr.Length; i += 4)
            {
                int color = bgr[i] | bgr[i + 1] << 8 | bgr[i + 2] << 16;
                if (color == previous)
                {
                    continue;
                }
                previous = color;
                if (index.ContainsKey(color))
                {
                    continue;
                }
                if (index.Count == 256)
                {
                    index = null;
                    return null;
                }
                index.Add(color, (byte)index.Count);
                entries.Add(bgr[i + 2]);
                entries.Add(bgr[i + 1]);
                entries.Add(bgr[i]);
            }
            return entries.ToArray();
        }

        private static byte[] Indexed(byte[] bgr, int width, int height, Dictionary<int, byte> index, int depth)
        {
            int stride = (width * depth + 7) / 8;
            var raw = new byte[stride * height];
            Parallel.For(0, height, y =>
            {
                int previous = -1;
                byte entry = 0;
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    int color = bgr[i] | bgr[i + 1] << 8 | bgr[i + 2] << 16;
                    if (color != previous)
                    {
                        entry = index[color];
                        previous = color;
                    }
                    int bit = x * depth;
                    raw[y * stride + (bit >> 3)] |= (byte)(entry << (8 - depth - (bit & 7)));
                }
            });
            return raw;
        }

        private static byte[] Rgb(byte[] bgr, int width, int height)
        {
            var raw = new byte[width * height * 3];
            Parallel.For(0, height, y =>
            {
                int i = y * width * 4, o = y * width * 3;
                for (int x = 0; x < width; x++, i += 4, o += 3)
                {
                    raw[o] = bgr[i + 2];
                    raw[o + 1] = bgr[i + 1];
                    raw[o + 2] = bgr[i];
                }
            });
            return raw;
        }

        private static byte[] Filter(byte[] raw, int stride, int height, int step, int filter)
        {
            var result = new byte[(stride + 1) * height];
            Parallel.For(0, height, () => new[] { new byte[stride], new byte[stride] }, (y, loop, rows) =>
            {
                int at = y * (stride + 1);
                if (filter != Adaptive)
                {
                    result[at] = (byte)filter;
                    Row(raw, y * stride, y == 0 ? -1 : (y - 1) * stride, stride, step, filter, result, at + 1);
                    return rows;
                }
                // The usual heuristic: the filter whose output is closest to zero compresses best.
                long best = long.MaxValue;
                for (int f = 0; f <= 4; f++)
                {
                    Row(raw, y * stride, y == 0 ? -1 : (y - 1) * stride, stride, step, f, rows[0], 0);
                    long sum = 0;
                    for (int i = 0; i < stride && sum < best; i++)
                    {
                        sum += Math.Abs((int)(sbyte)rows[0][i]);
                    }
                    if (sum < best)
                    {
                        best = sum;
                        result[at] = (byte)f;
                        byte[] swap = rows[0];
                        rows[0] = rows[1];
                        rows[1] = swap;
                    }
                }
                Buffer.BlockCopy(rows[1], 0, result, at + 1, stride);
                return rows;
            }, rows => { });
            return result;
        }

        private static void Row(byte[] raw, int row, int above, int stride, int step, int filter, byte[] output, int at)
        {
            for (int i = 0; i < stride; i++)
            {
                int left = i >= step ? raw[row + i - step] : 0;
                int up = above >= 0 ? raw[above + i] : 0;
                int predicted;
                switch (filter)
                {
                    case 1:
                        predicted = left;
                        break;
                    case 2:
                        predicted = up;
                        break;
                    case 3:
                        predicted = (left + up) / 2;
                        break;
                    case 4:
                        int corner = above >= 0 && i >= step ? raw[above + i - step] : 0;
                        int p = left + up - corner;
                        int a = Math.Abs(p - left), b = Math.Abs(p - up), c = Math.Abs(p - corner);
                        predicted = a <= b && a <= c ? left : b <= c ? up : corner;
                        break;
                    default:
                        predicted = 0;
                        break;
                }
                output[at + i] = (byte)(raw[row + i] - predicted);
            }
        }

        private static byte[] Zlib(byte[] data, CompressionLevel level)
        {
            var stream = new MemoryStream(data.Length / 4 + 64);
            stream.WriteByte(0x78);
            stream.WriteByte(0xDA);
            using (var deflate = new DeflateStream(stream, level, leaveOpen: true))
            {
                deflate.Write(data, 0, data.Length);
            }
            uint a = 1, b = 0;
            for (int i = 0; i < data.Length;)
            {
                int end = Math.Min(data.Length, i + 5552); // the largest run before the sums can overflow
                for (; i < end; i++)
                {
                    a += data[i];
                    b += a;
                }
                a %= 65521;
                b %= 65521;
            }
            var sum = new byte[4];
            BigEndian(sum, 0, b << 16 | a);
            stream.Write(sum, 0, 4);
            return stream.ToArray();
        }

        private static void Chunk(Stream png, string type, byte[] data, int length)
        {
            var number = new byte[4];
            BigEndian(number, 0, (uint)length);
            png.Write(number, 0, 4);
            byte[] name = Encoding.ASCII.GetBytes(type);
            png.Write(name, 0, 4);
            png.Write(data, 0, length);
            BigEndian(number, 0, ~Crc(data, length, Crc(name, 4, 0xFFFFFFFF)));
            png.Write(number, 0, 4);
        }

        private static uint Crc(byte[] data, int length, uint crc)
        {
            for (int i = 0; i < length; i++)
            {
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ crc >> 8;
            }
            return crc;
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }

        private static void BigEndian(byte[] target, int at, uint value)
        {
            target[at] = (byte)(value >> 24);
            target[at + 1] = (byte)(value >> 16);
            target[at + 2] = (byte)(value >> 8);
            target[at + 3] = (byte)value;
        }
    }
}
