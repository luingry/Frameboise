using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Recording
{
    /// <summary>One file of the page's list. Everything is read before the UI sees it.</summary>
    public sealed class RecentRecording
    {
        public string Path { get; set; }

        public string Name { get; set; }

        public string Details { get; set; }

        public string Icon { get; set; }

        public BitmapSource Picture { get; set; }
    }

    internal static class RecentRecordings
    {
        private const int Count = 5;
        private const int ThumbWidth = 192;
        private const int ThumbHeight = 108;

        public static Task<IReadOnlyList<RecentRecording>> LoadAsync(string folder) => Task.Run(() => Load(folder));

        /// <summary>Opens the folder, creating it if nothing was recorded yet.</summary>
        public static void OpenFolder(string folder) => Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                Launcher.Open(folder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Diagnostics.Log?.Warn("Recordings folder: " + ex.Message);
            }
        });

        private static IReadOnlyList<RecentRecording> Load(string folder)
        {
            try
            {
                if (!Directory.Exists(folder))
                {
                    return new RecentRecording[0];
                }
                return new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".gif", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(Count)
                    .Select(f => new RecentRecording
                    {
                        Path = f.FullName,
                        Name = f.Name,
                        Details = f.LastWriteTime.ToString("g", Strings.Culture) + "  ·  " + Format.Bytes(f.Length),
                        Icon = f.Extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ? "Icon.Gif" : "Icon.Video",
                        Picture = Shell.Thumbnail(f.FullName, ThumbWidth, ThumbHeight),
                    }).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Diagnostics.Log?.Warn("Recent recordings: " + ex.Message);
                return new RecentRecording[0];
            }
        }
    }
}
