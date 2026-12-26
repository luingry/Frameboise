using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Native;
using Frameboise.Ui;

namespace Frameboise.Scrolling
{
    /// <summary>
    /// One scrolling screenshot from the user's side: corner marks, live preview, and the thread that scrolls and joins.
    /// UI thread. The thread exists only between <see cref="RunAsync"/> and its result.
    /// </summary>
    internal sealed class ScrollShot
    {
        private const int MaxHeight = 30000;
        private const long MaxPixels = 60_000_000; // 240 MB
        private const int GapMs = 90; // the picker leaves the screen, the window below comes forward

        private readonly MonitorInfo _monitor;
        private readonly PixelRect _area;
        private readonly Pace _pace = new Pace();
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly Func<PixelRect, IScrollTarget> _target;
        private AreaFrame _frame;
        private ScrollPanel _panel;
        private FloatWindow _window;
        private bool _canceled;

        /// <param name="target">What to scroll, for tests; the screen by default.</param>
        public ScrollShot(MonitorInfo monitor, PixelRect area, Func<PixelRect, IScrollTarget> target = null)
        {
            _monitor = monitor;
            _area = area;
            _target = target ?? FromScreen;
        }

        public IEnumerable<IntPtr> Windows => (_frame?.Handles ?? Enumerable.Empty<IntPtr>()).Concat(_window == null ? Enumerable.Empty<IntPtr>() : new[] { _window.Handle });

        /// <summary>How it ended.</summary>
        public ScrollEnd End { get; private set; }

        /// <summary>The tallest picture for an area of this width.</summary>
        public static int LimitFor(int width) => (int)Math.Min(MaxHeight, MaxPixels / width);

        /// <summary>The picture, or null when canceled.</summary>
        public async Task<BitmapSource> RunAsync()
        {
            IScrollTarget target = _target(_area);
            try
            {
                _frame = new AreaFrame(_area, _monitor);
                ShowPanel();
                var done = new TaskCompletionSource<BitmapSource>();
                var thread = new Thread(() =>
                {
                    try
                    {
                        done.SetResult(Work(target));
                    }
                    catch (Exception ex)
                    {
                        done.SetException(ex);
                    }
                })
                { IsBackground = true, Name = "Frameboise scrolling" };
                thread.Start();
                return await done.Task;
            }
            finally
            {
                _frame?.Dispose();
                _window?.Leave();
                (target as IDisposable)?.Dispose();
                _pace.Dispose();
            }
        }

        /// <summary>Ends with what there is so far.</summary>
        public void Finish()
        {
            _panel?.SetFinishing();
            _pace.Stop();
        }

        /// <summary>Ends with nothing.</summary>
        public void Cancel()
        {
            _canceled = true;
            Finish();
        }

        /// <summary>The window below the area, in front and with the pointer over it.</summary>
        private static IScrollTarget FromScreen(PixelRect area)
        {
            PixelRect at = PanelPlacement.Pointer(area);
            IntPtr window = NativeMethods.RootAt(new NativeMethods.POINT(at.Left, at.Top));
            NativeMethods.SetForegroundWindow(window);
            NativeMethods.SetCursorPos(at.Left, at.Top);
            return new ScreenArea(area, window);
        }

        private BitmapSource Work(IScrollTarget target)
        {
            long start = Diagnostics.Now();
            int small = (int)Math.Round(ScrollPanel.PictureWidth * _monitor.Scale);
            var stitcher = new Stitcher(target.Width, target.Height, LimitFor(target.Width));
            var loop = new ScrollLoop(target, _pace, stitcher);
            Thumbnail strip = null;
            loop.Began += frame =>
            {
                BitmapSource first = new Thumbnail(target.Width, small).Add(frame);
                Tell(panel => panel.Restart(first, target.Height));
            };
            loop.PausedChanged += paused => Tell(panel => panel.SetPaused(paused));
            stitcher.Joined += rows =>
            {
                // Only now is it known what is fixed at the bottom of the first frame: the preview begins again without it.
                bool again = strip == null;
                strip = strip ?? new Thumbnail(target.Width, small);
                BitmapSource piece = strip.Add(rows);
                int height = stitcher.Height;
                Tell(panel =>
                {
                    if (again)
                    {
                        panel.Restart(piece, height);
                    }
                    else
                    {
                        panel.Add(piece, height);
                    }
                });
            };
            _pace.Wait(GapMs);
            End = loop.Run();
            if (_canceled)
            {
                return null;
            }
            Tell(panel => panel.SetFinishing());
            BitmapSource picture = stitcher.Finish();
            Diagnostics.Trace($"scrolled {picture.PixelWidth}x{picture.PixelHeight}, {End}, fixed {stitcher.Header}+{stitcher.Footer}", start);
            return picture;
        }

        private void Tell(Action<ScrollPanel> action) => _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_panel != null)
            {
                action(_panel);
            }
        }));

        private void ShowPanel()
        {
            _panel = new ScrollPanel();
            _panel.FinishRequested += Finish;
            _panel.CancelRequested += Cancel;
            _window = new FloatWindow(_panel, hideFromCapture: true);
            IReadOnlyList<MonitorInfo> monitors = MonitorInfo.All();
            PixelRect? place = null;
            // On another monitor of a different DPI the size changes with it.
            foreach (MonitorInfo target in new[] { _monitor }.Concat(monitors.Where(m => m.Device != _monitor.Device)))
            {
                Size size = FloatWindow.SizeOn(_panel, target);
                place = PanelPlacement.Find(_area, _monitor, monitors, (int)size.Width, (int)size.Height, (int)(Theme.Number("Record.PillGap") * target.Scale), _window.IsHiddenFromCapture);
                if (place == null || target.Bounds.Contains(place.Value))
                {
                    break;
                }
            }
            if (place == null)
            {
                _window.Close(); // the shortcut finishes it, Esc cancels it
                _window = null;
                _panel = null;
                return;
            }
            _window.ShowAt(place.Value);
        }
    }
}
