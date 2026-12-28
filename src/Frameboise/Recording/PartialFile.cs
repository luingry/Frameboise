using System;
using System.IO;
using System.Text;

namespace Frameboise.Recording
{
    /// <summary>What is left of a recording whose engine is gone.</summary>
    internal static class PartialFile
    {
        /// <summary>Header, color table and repeat block, as the engine writes them before the first image.</summary>
        private const int GifHeader = 800;

        /// <summary>The size of the file if a player can show something of it, else 0. Reads the disk.</summary>
        public static long PlayableBytes(string path)
        {
            try
            {
                // The process that writes it may still be there.
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bool playable = path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? file.Length > GifHeader : HasVideo(file);
                    return playable ? file.Length : 0;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return 0;
            }
        }

        /// <summary>An MP4 with its index, or the start of one, and at least one complete block of data.</summary>
        private static bool HasVideo(Stream file)
        {
            var head = new byte[16];
            bool index = false, data = false;
            for (long at = 0; at + head.Length <= file.Length && !(index && data);)
            {
                file.Position = at;
                if (file.Read(head, 0, head.Length) < head.Length)
                {
                    break;
                }
                long size = Number(head, 0, 4);
                size = size == 1 ? Number(head, 8, 8) : size;
                if (size < 8 || size > file.Length - at)
                {
                    break;
                }
                string name = Encoding.ASCII.GetString(head, 4, 4);
                index |= name == "moov";
                data |= name == "mdat";
                at += size;
            }
            return index && data;
        }

        private static long Number(byte[] bytes, int at, int count)
        {
            long value = 0;
            for (int i = 0; i < count; i++)
            {
                value = (value << 8) | bytes[at + i];
            }
            return value;
        }
    }
}
