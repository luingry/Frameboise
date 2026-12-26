using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Media.Imaging;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Scrolling;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    /// <summary>The scrolling screenshot against simulated pages, in simulated time: no wheel is ever turned here.</summary>
    internal static class ScrollTests
    {
        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["Scroll: a page that jumps joins pixel by pixel"] = () => Whole(new Page(900, 700, 6000) { Glide = 0 }),
            ["Scroll: a page that glides joins pixel by pixel"] = () => Whole(new Page(900, 700, 6000)),
            ["Scroll: a page longer than a few turns, wide"] = () => Whole(new Page(1900, 1000, 14000)),
            ["Scroll: a small area where one notch is a lot"] = () => Whole(new Page(420, 260, 3000) { PerNotch = 200 }),
            ["Scroll: an area shorter than one notch"] = () => Whole(new Page(420, 150, 2000) { PerNotch = 160 }),
            ["Scroll: uneven notches, as accelerated wheels give"] = () => Whole(new Page(900, 700, 9000) { Uneven = true }),
            ["Scroll: a fixed header and footer appear once"] = FixedBars,
            ["Scroll: a floating button does not repeat"] = FloatingButton,
            ["Scroll: a side panel and a video do not confuse it"] = PanelAndVideo,
            ["Scroll: a list that is a small part of a window"] = SmallPart,
            ["Scroll: a video playing at the end does not hold it for long"] = VideoAtTheEnd,
            ["Scroll: identical rows keep the usual step"] = IdenticalRows,
            ["Scroll: a page that does not scroll is one frame"] = Still,
            ["Scroll: more content loaded at the end is included"] = () => Whole(new Page(900, 700, 6000) { LoadsAt = 3000, LoadMs = 450 }),
            ["Scroll: the pointer away pauses, and nothing is turned"] = Away,
            ["Scroll: stops at the largest size and when asked"] = Limits,
            ["Scroll: scrolling up by hand adds nothing twice"] = Up,
            ["Scroll: a page that changes completely ends with what it had"] = Replaced,
            ["Scroll: comparing two large frames is quick"] = Speed,
            ["Scroll: the preview is the page, only smaller"] = Small,
            ["Scroll: the preview goes beside the area"] = Places,
        };

        private static ScrollEnd Run(Page page, out int[] result, int maxHeight = 30000, Action<ScrollLoop, Stitcher> watch = null)
        {
            var stitcher = new Stitcher(page.Width, page.Height, maxHeight);
            var loop = new ScrollLoop(page, page, stitcher);
            watch?.Invoke(loop, stitcher);
            ScrollEnd end = loop.Run();
            BitmapSource picture = stitcher.Finish();
            Equal(page.Width, picture.PixelWidth, "width");
            result = new int[picture.PixelWidth * picture.PixelHeight];
            picture.CopyPixels(result, picture.PixelWidth * 4, 0);
            Console.WriteLine($"        {page.Width}x{picture.PixelHeight}, {page.Turns} turns, {page.Milliseconds} ms of page time, fixed {stitcher.Header}+{stitcher.Footer}");
            return end;
        }

        private static void Whole(Page page)
        {
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Same(page.Content, result, page.Width);
        }

        private static void Same(int[] expected, int[] actual, int width)
        {
            Equal(expected.Length / width, actual.Length / width, "height");
            for (int i = 0; i < expected.Length; i++)
            {
                if ((expected[i] & 0xFFFFFF) != (actual[i] & 0xFFFFFF))
                {
                    throw new Exception($"differs at {i % width},{i / width}");
                }
            }
        }

        private static void FixedBars()
        {
            var page = new Page(900, 700, 6000) { Header = 64, Footer = 48 };
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Equal(6000, result.Length / 900, "height");
            Equal(0, page.Count(result, Page.HeaderColor, 65, 6000), "header again");
            Equal(0, page.Count(result, Page.FooterColor, 0, 6000 - 48), "footer before the end");
            Check(page.Count(result, Page.HeaderColor, 0, 64) > 0 && page.Count(result, Page.FooterColor, 6000 - 48, 6000) > 0, "each one once");
            for (int i = 64 * 900; i < (6000 - 48) * 900; i++)
            {
                Check((page.Content[i] & 0xFFFFFF) == (result[i] & 0xFFFFFF), "content at row " + i / 900);
            }
        }

        private static void FloatingButton()
        {
            var page = new Page(900, 700, 6000) { Button = true };
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Equal(6000, result.Length / 900, "height");
            Equal(0, page.Count(result, Page.ButtonColor, 0, 5900), "button in the middle of the page");
        }

        private static void PanelAndVideo()
        {
            var page = new Page(1200, 800, 7000) { Panel = 260, Video = true };
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Equal(7000, result.Length / 1200, "height");
            for (int y = 0; y < 7000; y++)
            {
                for (int x = 260; x < 1200; x += 7)
                {
                    bool video = y >= Page.VideoTop && y < Page.VideoTop + Page.VideoHeight && x >= 400 && x < 900;
                    Check(video || (page.Content[y * 1200 + x] & 0xFFFFFF) == (result[y * 1200 + x] & 0xFFFFFF), $"content at {x},{y}");
                }
            }
        }

        private static void SmallPart()
        {
            var page = new Page(1200, 800, 4000) { Panel = 1000 };
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Equal(4000, result.Length / 1200, "height");
            for (int i = 0; i < result.Length; i += 1200)
            {
                Check((page.Content[i + 1100] & 0xFFFFFF) == (result[i + 1100] & 0xFFFFFF), "content at row " + i / 1200);
            }
        }

        private static void VideoAtTheEnd()
        {
            var page = new Page(1000, 700, 2900) { Video = true };
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Equal(2900, result.Length / 1000, "height");
            Check(page.Milliseconds < 8000, "too long");
            page = new Page(1000, 700, 700) { Video = true, VideoAt = 200 };
            Equal(ScrollEnd.Nothing, Run(page, out result), "nothing scrolls");
            Equal(700, result.Length / 1000, "height");
        }

        private static void IdenticalRows()
        {
            var page = new Page(600, 600, 4000) { Glide = 0 };
            page.Repeat(from: 900, to: 3200, period: 32);
            Equal(ScrollEnd.Bottom, Run(page, out int[] result), "end");
            Same(page.Content, result, 600);
        }

        private static void Still()
        {
            var page = new Page(600, 500, 500);
            Equal(ScrollEnd.Nothing, Run(page, out int[] result), "end");
            Same(page.Content, result, 600);
            Check(page.Milliseconds < 1500, "gives up soon");
        }

        private static void Away()
        {
            var page = new Page(600, 500, 3000) { AwayFrom = 600, AwayTo = 1600 };
            var paused = new List<bool>();
            Equal(ScrollEnd.Bottom, Run(page, out int[] result, watch: (loop, s) => loop.PausedChanged += paused.Add), "end");
            Same(page.Content, result, 600);
            Equal("True,False", string.Join(",", paused), "told once each way");
            Equal(0, page.TurnsAway, "turns while the pointer is away");
        }

        private static void Limits()
        {
            var page = new Page(600, 500, 9000);
            Equal(ScrollEnd.Full, Run(page, out int[] result, maxHeight: 2000), "end");
            Equal(2000, result.Length / 600, "height");
            page = new Page(600, 500, 9000) { StopAt = 900 };
            Equal(ScrollEnd.Stopped, Run(page, out result), "end");
            Check(result.Length / 600 > 700 && result.Length / 600 < 9000, "what there was until then");
            for (int i = 0; i < result.Length; i++)
            {
                Check((page.Content[i] & 0xFFFFFF) == (result[i] & 0xFFFFFF), "content at row " + i / 600);
            }
        }

        private static void Up()
        {
            var page = new Page(600, 500, 4000) { UpAt = 5 };
            Whole(page);
        }

        private static void Replaced()
        {
            var page = new Page(600, 500, 9000) { ReplacedAt = 900 };
            ScrollEnd end = Run(page, out int[] result);
            Check(end == ScrollEnd.Lost || end == ScrollEnd.Bottom, "end: " + end);
            Check(result.Length / 600 >= 500, "keeps what it had");
        }

        private static void Speed()
        {
            var page = new Page(1920, 1040, 3000) { Glide = 0 };
            var a = new int[1920 * 1040];
            var b = new int[a.Length];
            page.Grab(a);
            page.Turn(-480);
            page.Wait(100);
            page.Grab(b);
            FrameSignature before = new FrameSignature(1920, 1040), after = new FrameSignature(1920, 1040);
            before.Read(a);
            var watch = Stopwatch.StartNew();
            const int Times = 20;
            int distance = 0;
            for (int i = 0; i < Times; i++)
            {
                after.Read(b);
                distance = ScrollMatch.Find(before, after, 0, 0, 0).Distance;
            }
            Console.WriteLine($"        {watch.Elapsed.TotalMilliseconds / Times:F1} ms each");
            Equal(400, distance, "distance");
            Check(watch.ElapsedMilliseconds / Times < 80, "too slow");
        }

        private static void Small()
        {
            const int Width = 1000, Height = 5000;
            var pixels = new int[Width * Height];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = (i / Width / 1000 * 40 + 20) * 0x010101;
            }
            var thumbnail = new Thumbnail(Width, 184);
            int rows = 0;
            foreach (int count in new[] { 700, 3, 1, 1296, 3000 })
            {
                var part = new int[count * Width];
                Array.Copy(pixels, (rows == 0 ? 0 : _from) * Width, part, 0, part.Length);
                _from = (rows == 0 ? 0 : _from) + count;
                BitmapSource piece = thumbnail.Add(part);
                if (piece == null)
                {
                    continue;
                }
                rows += piece.PixelHeight;
                var last = new int[184];
                piece.CopyPixels(new System.Windows.Int32Rect(0, piece.PixelHeight - 1, 184, 1), last, 184 * 4, 0);
                Equal(pixels[(_from - 3) * Width], last[90] & 0xFFFFFF, "color at row " + _from);
            }
            Equal(Height * 184 / Width, rows, "rows");
        }

        private static int _from;

        private static void Places()
        {
            var screen = new PixelRect(0, 0, 1920, 1080);
            var main = new MonitorInfo("1", screen, new PixelRect(0, 0, 1920, 1040), 1, true);
            var second = new MonitorInfo("2", new PixelRect(1920, 0, 1920, 1080), new PixelRect(1920, 0, 1920, 1040), 1, false);
            PixelRect? At(PixelRect area, bool invisible, params MonitorInfo[] monitors) => PanelPlacement.Find(area, main, monitors, 208, 460, 14, invisible);
            Equal(new PixelRect(1214, 100, 208, 460), At(new PixelRect(200, 100, 1000, 800), false, main).Value, "on the right");
            Equal(new PixelRect(678, 566, 208, 460), At(new PixelRect(900, 700, 1020, 300), false, main).Value, "on the left, all on the screen");
            Check(second.Bounds.Contains(At(screen, false, main, second).Value), "on the other monitor");
            Check(At(screen, false, main) == null, "nowhere, if captures would see it");
            PixelRect inside = At(screen, true, main).Value;
            PixelRect pointer = PanelPlacement.Pointer(screen);
            Check(main.Work.Contains(inside) && !inside.Contains(pointer.Left, pointer.Top), "in the corner, away from the pointer");
        }

        /// <summary>A page in a window: text-like content, optional bars, and a wheel that takes time to arrive.</summary>
        internal sealed class Page : IScrollTarget, IPace
        {
            public const int HeaderColor = 0x2040A0, FooterColor = 0xA04020, ButtonColor = 0x10C060;
            public const int VideoTop = 2500, VideoHeight = 300;
            private const int GlideMs = 150, LatencyMs = 20, GrabMs = 8;

            private readonly int _full;
            private readonly Random _random = new Random(7);
            private double _from, _to;
            private long _turnedAt = -10000, _endSeen = -1;
            private long _now;

            public Page(int width, int height, int full)
            {
                Width = width;
                Height = height;
                _full = full;
                Glide = GlideMs;
                Content = Draw(width, full, 3);
            }

            /// <summary>Real time in place of the simulated one.</summary>
            public Stopwatch Clock { get; set; }

            public int[] Content { get; private set; }

            public int Width { get; }

            public int Height { get; }

            public int Glide { get; set; }

            public int PerNotch { get; set; } = 100;

            public bool Uneven { get; set; }

            public int Header { get; set; }

            public int Footer { get; set; }

            public bool Button { get; set; }

            public int Panel { get; set; }

            public bool Video { get; set; }

            public int VideoAt { get; set; } = VideoTop;

            /// <summary>The page ends here until its end was on view for <see cref="LoadMs"/>.</summary>
            public int LoadsAt { get; set; }

            public int LoadMs { get; set; }

            public long AwayFrom { get; set; } = long.MaxValue;

            public long AwayTo { get; set; }

            public long StopAt { get; set; } = long.MaxValue;

            public long ReplacedAt { get; set; } = long.MaxValue;

            /// <summary>At this turn, the user turns the wheel up in place of the program going down.</summary>
            public int UpAt { get; set; }

            public int Turns { get; private set; }

            public int TurnsAway { get; private set; }

            public bool IsReady => _now < AwayFrom || _now >= AwayTo;

            public long Milliseconds => Clock?.ElapsedMilliseconds ?? _now;

            public bool Wait(int milliseconds)
            {
                _now += milliseconds;
                return _now < StopAt;
            }

            public void Turn(int delta)
            {
                Turns++;
                TurnsAway += IsReady ? 0 : 1;
                _now = Milliseconds;
                double distance = -delta / 120.0 * PerNotch * (Uneven ? 0.6 + _random.NextDouble() * 0.9 : 1);
                _from = Position;
                _to = Math.Max(0, Math.Min(End - Height, _to + (Turns == UpAt ? -distance : distance)));
                _turnedAt = Milliseconds;
            }

            public void Grab(int[] pixels)
            {
                _now = Clock?.ElapsedMilliseconds ?? _now + GrabMs;
                int top = (int)Math.Round(Position);
                if (LoadsAt > 0 && top + Height >= LoadsAt && _endSeen < 0)
                {
                    _endSeen = _now;
                }
                if (_now >= ReplacedAt)
                {
                    ReplacedAt = long.MaxValue;
                    Content = Draw(Width, _full, 1000);
                }
                Array.Copy(Content, top * Width, pixels, 0, pixels.Length);
                if (Video)
                {
                    int phase = (int)(_now / 16);
                    Fill(pixels, 400, VideoAt - top, 500, VideoHeight, (x, y) => (((x / 9 + phase) * 7919 ^ (y / 7 + phase * 3) * 104729) & 0xFF) * 0x010101);
                }
                Fill(pixels, 0, 0, Panel, Height, (x, y) => y % 26 < 12 && x % 9 < 5 && x > 20 && x < 60 + y * 37 % 160 ? 0x404040 : 0xF0F0F0);
                Fill(pixels, 0, 0, Width, Header, (x, y) => y > 20 && y < 44 && x % 11 < 6 ? 0xFFFFFF : HeaderColor);
                Fill(pixels, 0, Height - Footer, Width, Footer, (x, y) => y > 18 && y < 32 && x % 13 < 6 ? 0xFFFFFF : FooterColor);
                if (Button)
                {
                    Fill(pixels, Width - 80, Height - 80, 56, 56, (x, y) => Math.Abs(x - 28) + Math.Abs(y - 28) < 12 ? 0xFFFFFF : ButtonColor);
                }
            }

            public int Count(int[] picture, int color, int from, int to)
            {
                int count = 0;
                for (int i = from * Width; i < to * Width; i++)
                {
                    count += (picture[i] & 0xFFFFFF) == color ? 1 : 0;
                }
                return count;
            }

            public void Repeat(int from, int to, int period)
            {
                for (int y = from + period; y < to; y++)
                {
                    Array.Copy(Content, (y - period) * Width, Content, y * Width, Width);
                }
            }

            private int End => LoadsAt > 0 && (_endSeen < 0 || _now < _endSeen + LoadMs) ? LoadsAt : _full;

            private double Position
            {
                get
                {
                    double t = Glide == 0 ? (_now >= _turnedAt + LatencyMs ? 1 : 0) : Math.Max(0, Math.Min(1, (_now - _turnedAt - LatencyMs) / (double)Glide));
                    return _from + (_to - _from) * (1 - (1 - t) * (1 - t));
                }
            }

            private void Fill(int[] pixels, int left, int top, int width, int height, Func<int, int, int> color)
            {
                for (int y = Math.Max(0, -top); y < height && top + y < Height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        pixels[(top + y) * Width + left + x] = color(x, y);
                    }
                }
            }

            /// <summary>Paragraphs, blank stretches and pictures.</summary>
            private static int[] Draw(int width, int height, int seed)
            {
                var random = new Random(seed);
                var pixels = new int[width * height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = 0xFFFFFF;
                }
                for (int y = 20; y < height - 20;)
                {
                    int kind = random.Next(10);
                    if (kind == 0)
                    {
                        y += random.Next(40, 160);
                    }
                    else if (kind == 1)
                    {
                        int h = Math.Min(random.Next(80, 260), height - y), a = random.Next(256), b = random.Next(1, 5);
                        for (int py = 0; py < h; py++)
                        {
                            for (int x = 20; x < width - 20; x++)
                            {
                                pixels[(y + py) * width + x] = ((a + py / b + x / 6) & 0xFF) << 16 | ((py * b + x / 9) & 0xFF) << 8 | ((a + x / 3) & 0xFF);
                            }
                        }
                        y += h + 14;
                    }
                    else
                    {
                        for (int line = random.Next(1, 6); line > 0 && y < height - 20; line--, y += 22)
                        {
                            int end = random.Next(width / 3, width - 20);
                            for (int x = 20; x < end; x += 9)
                            {
                                int glyph = random.Next(1 << 15);
                                for (int bit = 0; bit < 15 && random.Next(6) != 0; bit++)
                                {
                                    if ((glyph >> bit & 1) != 0)
                                    {
                                        int px = x + bit % 3 * 2, py = y + bit / 3 * 2;
                                        pixels[py * width + px] = pixels[py * width + px + 1] = pixels[(py + 1) * width + px] = 0x202020;
                                    }
                                }
                            }
                        }
                        y += 12;
                    }
                }
                return pixels;
            }
        }
    }
}
