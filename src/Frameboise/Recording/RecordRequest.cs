using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Frameboise.Capture;
using Frameboise.Core;

namespace Frameboise.Recording
{
    /// <summary>What to record, and its translation to the engine's command line.</summary>
    public sealed class RecordRequest
    {
        public const int GifMaxWidth = 960;

        public CaptureKind Kind { get; set; }

        public MonitorInfo Monitor { get; set; }

        /// <summary>Virtual desktop pixels, inside <see cref="Monitor"/>.</summary>
        public PixelRect Area { get; set; }

        public string Path { get; set; }

        public string Arguments(FrameboiseSettings settings)
        {
            bool gif = Kind == CaptureKind.Gif;
            PixelRect local = Area.Offset(-Monitor.Bounds.Left, -Monitor.Bounds.Top);
            var words = new List<string>
            {
                "record",
                "--kind", gif ? "gif" : "mp4",
                "--out", Path,
                "--monitor", Monitor.Device,
                "--rect", string.Join(",", new[] { local.Left, local.Top, local.Width, local.Height }.Select(n => n.ToString(CultureInfo.InvariantCulture))),
                "--fps", (gif ? settings.GifRate : settings.VideoRate).ToString(CultureInfo.InvariantCulture),
                "--quality", settings.Quality == RecordingQuality.High ? "high" : "balanced",
                "--codec", settings.Hevc && !gif ? "hevc" : "h264",
                "--cursor", settings.ShowPointer ? "1" : "0",
                "--audio", gif ? "none" : settings.SystemSound ? (settings.Microphone ? "both" : "system") : settings.Microphone ? "mic" : "none",
            };
            if (gif)
            {
                if (!settings.GifOriginalSize)
                {
                    words.Add("--max-width");
                    words.Add(GifMaxWidth.ToString(CultureInfo.InvariantCulture));
                }
                words.Add("--dither");
                words.Add(settings.GifDithering ? "1" : "0");
            }
            return string.Join(" ", words.Select(Quote));
        }

        /// <summary>The quoting that CommandLineToArgvW undoes.</summary>
        internal static string Quote(string word)
        {
            if (word.Length > 0 && word.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            {
                return word;
            }
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in word)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
