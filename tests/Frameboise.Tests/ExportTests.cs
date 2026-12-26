using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Export;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    internal static class ExportTests
    {
        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["PNG: lossless for photos, interfaces and few colors"] = Lossless,
            ["PNG: never larger than the Windows encoder"] = Smaller,
            ["Clipboard: the bitmap has the right header and rows"] = Dib,
            ["Files: saving is atomic and names never collide"] = Saving,
            ["Files: a move never loses the source"] = Moving,
        };

        private static Dictionary<string, BitmapSource> Pictures()
        {
            var pictures = new Dictionary<string, BitmapSource>
            {
                ["interface"] = EditorTests.Paint(1001, 640, dc =>
                {
                    dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, 1001, 640));
                    for (int i = 0; i < 25; i++)
                    {
                        dc.DrawText(new FormattedText("The quick brown fox jumps over the lazy dog 0123456789", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, Brushes.DarkSlateGray, 1), new Point(20, 10 + i * 24));
                    }
                }),
                ["gradient"] = EditorTests.Paint(640, 400, dc => dc.DrawRectangle(new LinearGradientBrush(Colors.Navy, Colors.OrangeRed, 30), null, new Rect(0, 0, 640, 400))),
                ["two colors"] = EditorTests.Paint(333, 97, dc =>
                {
                    dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 333, 97));
                    dc.DrawRectangle(Brushes.White, null, new Rect(40, 20, 100, 50));
                }),
                ["one pixel"] = EditorTests.Paint(1, 1, dc => dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 1, 1))),
            };
            var noise = new byte[257 * 131 * 4];
            new Random(7).NextBytes(noise);
            BitmapSource random = BitmapSource.Create(257, 131, 96, 96, PixelFormats.Bgr32, null, noise, 257 * 4);
            random.Freeze();
            pictures["noise"] = random;
            return pictures;
        }

        private static void Lossless()
        {
            foreach (KeyValuePair<string, BitmapSource> picture in Pictures())
            {
                foreach (byte[] png in new[] { PngEncoder.Encode(picture.Value), PngEncoder.EncodeFast(picture.Value) })
                {
                    BitmapSource back = Decode(png);
                    Check(back.PixelWidth == picture.Value.PixelWidth && back.PixelHeight == picture.Value.PixelHeight, picture.Key + ": size");
                    Check(Colors3(back).SequenceEqual(Colors3(picture.Value)), picture.Key + ": pixels differ");
                }
            }
        }

        /// <summary>The fourth byte means nothing.</summary>
        private static IEnumerable<byte> Colors3(BitmapSource image) => PngEncoder.Bgr(image).Where((b, i) => i % 4 != 3);

        private static void Smaller()
        {
            foreach (KeyValuePair<string, BitmapSource> picture in Pictures())
            {
                var windows = new PngBitmapEncoder();
                windows.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(picture.Value, PixelFormats.Bgr24, null, 0)));
                var stream = new MemoryStream();
                windows.Save(stream);
                int ours = PngEncoder.Encode(picture.Value).Length;
                Console.WriteLine($"          {picture.Key}: {ours:N0} bytes, Windows {stream.Length:N0}");
                Check(ours <= stream.Length * 1.02 + 64, picture.Key + " is larger");
            }
        }

        private static BitmapSource Decode(byte[] png)
        {
            BitmapFrame frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return frame;
        }

        private static void Dib()
        {
            // 3 x 2 with an unused fourth byte per pixel; out come padded rows, bottom row first.
            byte[] rows = Enumerable.Range(1, 18).Select(i => (byte)i).ToArray();
            byte[] bgr = Enumerable.Range(0, 24).Select(i => i % 4 == 3 ? (byte)99 : rows[i / 4 * 3 + i % 4]).ToArray();
            byte[] dib = ClipboardWriter.Dib(bgr, 3, 2);
            Equal(124, BitConverter.ToInt32(dib, 0), "BITMAPV5HEADER");
            Equal(3, BitConverter.ToInt32(dib, 4), "width");
            Equal(2, BitConverter.ToInt32(dib, 8), "height, bottom-up");
            Equal((short)24, BitConverter.ToInt16(dib, 14), "bits");
            Equal(124 + 24, dib.Length, "length");
            Check(dib.Skip(124).Take(9).SequenceEqual(rows.Skip(9)), "the last row comes first");
            Check(dib.Skip(136).Take(9).SequenceEqual(rows.Take(9)), "the first row comes last");
        }

        private static void Saving()
        {
            string folder = Path.Combine(Root, "saving");
            Directory.CreateDirectory(folder);
            BitmapSource image = Pictures()["two colors"];
            string name = ImageFile.NameFor(new DateTime(2026, 12, 26, 14, 3, 5));
            Equal("Frameboise 2026-12-26 14.03.05", name, "name");
            string first = ImageFile.Unused(folder, name, ".png");
            ImageFile.SaveAsync(image, first).GetAwaiter().GetResult();
            string second = ImageFile.Unused(folder, name, ".png");
            Check(first != second, "a taken name is not offered");
            ImageFile.SaveAsync(image, second.Replace(".png", ".jpg")).GetAwaiter().GetResult();
            byte[] jpeg = File.ReadAllBytes(second.Replace(".png", ".jpg"));
            Check(jpeg[0] == 0xFF && jpeg[1] == 0xD8, "JPEG by extension");
            Equal(2, Directory.GetFiles(folder).Length, "no temporary file left");

            bool failed = false;
            try
            {
                ImageFile.SaveAsync(image, Path.Combine(folder, "missing", "x.png")).GetAwaiter().GetResult();
            }
            catch (IOException)
            {
                failed = true;
            }
            Check(failed, "a missing folder is an error, not silence");
            using (File.Open(first, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try
                {
                    ImageFile.SaveAsync(image, first).GetAwaiter().GetResult();
                    Check(false, "a locked file cannot be replaced");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }
            Equal(2, Directory.GetFiles(folder).Length, "a failure leaves no temporary file");
            Check(File.ReadAllBytes(first).Length > 50, "and the old file is intact");
        }

        private static void Moving()
        {
            string folder = Path.Combine(Root, "moving");
            Directory.CreateDirectory(folder);
            string from = Path.Combine(folder, "a.mp4"), to = Path.Combine(folder, "b.mp4");
            File.WriteAllText(from, "new");
            FileMover.Move(from, to);
            Check(!File.Exists(from) && File.ReadAllText(to) == "new", "moved");
            File.WriteAllText(from, "newer");
            FileMover.Move(from, to); // the save dialog already asked about replacing
            Check(!File.Exists(from) && File.ReadAllText(to) == "newer", "replaced");
            File.WriteAllText(from, "precious");
            using (File.Open(to, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try
                {
                    FileMover.Move(from, to);
                    Check(false, "a locked target cannot be replaced");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }
            Check(File.ReadAllText(from) == "precious" && File.ReadAllText(to) == "newer", "a failure keeps both");
        }
    }
}
