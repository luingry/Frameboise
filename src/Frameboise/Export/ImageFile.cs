using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Frameboise.Export
{
    /// <summary>File names and safe writes: a temporary file next to the target, then a rename.</summary>
    internal static class ImageFile
    {
        public const int JpegQuality = 90;

        /// <summary>"Frameboise 2026-12-26 14.03.22", the same in every language so files sort by date.</summary>
        public static string NameFor(DateTime time) => "Frameboise " + time.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);

        /// <summary>Saves as the extension says; anything but .jpg is PNG. The caller already confirmed overwriting.</summary>
        public static Task SaveAsync(BitmapSource image, string path) => Task.Run(() =>
        {
            string extension = Path.GetExtension(path);
            bool jpeg = extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
            byte[] data = jpeg ? Jpeg(image) : PngEncoder.Encode(image);
            string temporary = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, data);
                FileMover.Move(temporary, path);
            }
            catch
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
                throw;
            }
        });

        /// <summary>Saves a PNG under a name that is still free, creating the folder. Returns the path.</summary>
        public static async Task<string> SaveNewAsync(BitmapSource image, string folder, string name)
        {
            string path = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                return Unused(folder, name, ".png");
            });
            await SaveAsync(image, path);
            return path;
        }

        /// <summary>A path that does not exist yet: "name.mp4", "name (2).mp4"...</summary>
        public static string Unused(string folder, string name, string extension)
        {
            string path = Path.Combine(folder, name + extension);
            for (int i = 2; File.Exists(path); i++)
            {
                path = Path.Combine(folder, name + " (" + i + ")" + extension);
            }
            return path;
        }

        private static byte[] Jpeg(BitmapSource image)
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                return stream.ToArray();
            }
        }
    }
}
