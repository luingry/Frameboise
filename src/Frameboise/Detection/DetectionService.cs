using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Frameboise.Capture;
using Frameboise.Core;

namespace Frameboise.Detection
{
    /// <summary>
    /// The recognized areas under a point, smallest first and nested: element, group, window, monitor.
    /// Answers at once from what is already known; slower providers raise <see cref="Updated"/> when they know more.
    /// </summary>
    internal sealed class DetectionService : IDisposable
    {
        public const int MinSide = 24;
        private const int SameEdge = 3; // rectangles closer than this on every edge are one area

        private readonly IReadOnlyList<MonitorInfo> _monitors;
        private readonly IReadOnlyList<WindowEntry> _windows;
        private readonly UiaProvider _elements;
        private readonly VisualProvider[] _pictures;
        private volatile bool _disposed;

        public DetectionService(FrozenDesktop desktop, IReadOnlyList<WindowEntry> windows, bool recognizeElements)
        {
            _monitors = desktop.Monitors;
            _windows = windows;
            _pictures = new VisualProvider[desktop.Screens.Count];
            if (recognizeElements)
            {
                _elements = new UiaProvider(Notify);
            }
            for (int i = 0; i < desktop.Screens.Count; i++)
            {
                int index = i;
                var image = desktop.Screens[i].Image;
                Task.Run(() =>
                {
                    try
                    {
                        long start = Diagnostics.Now();
                        _pictures[index] = VisualProvider.Build(image);
                        Diagnostics.Trace("visual detection ready", start);
                        Notify();
                    }
                    catch (Exception ex)
                    {
                        Diagnostics.Log?.Warn("Visual detection: " + ex.Message);
                    }
                });
            }
        }

        /// <summary>More areas are known. Raised on a worker thread.</summary>
        public event Action Updated;

        public IReadOnlyList<PixelRect> At(int x, int y)
        {
            int screen = 0;
            while (screen < _monitors.Count - 1 && !_monitors[screen].Bounds.Contains(x, y))
            {
                screen++;
            }
            PixelRect monitor = _monitors[screen].Bounds;
            var found = new List<PixelRect>();
            WindowEntry window = _windows.FirstOrDefault(w => w.Bounds.Contains(x, y));
            PixelRect scope = window == null ? monitor : window.Bounds.Intersect(monitor);
            if (window != null)
            {
                found.Add(window.Bounds);
                found.AddRange(window.Children.Where(c => c.Contains(x, y)));
                if (_elements != null && !_elements.Collect(window.Handle, x, y, found))
                {
                    _elements.Ask(window.Handle, x, y);
                }
            }
            // The picture speaks only where nothing else describes the inside of the window.
            long smallest = found.Count == 0 ? long.MaxValue : found.Min(r => r.Area);
            VisualProvider picture = _pictures[screen];
            if (picture != null && smallest > scope.Area / 2)
            {
                foreach (PixelRect seen in picture.Around(x - monitor.Left, y - monitor.Top))
                {
                    found.Add(seen.Offset(monitor.Left, monitor.Top).Intersect(scope));
                }
            }
            return Nest(found, monitor, x, y);
        }

        /// <summary>Keeps a chain where each area contains the previous one, and ends it with the monitor.</summary>
        internal static IReadOnlyList<PixelRect> Nest(IEnumerable<PixelRect> found, PixelRect monitor, int x, int y)
        {
            var chain = new List<PixelRect>();
            IEnumerable<PixelRect> usable = found.Where(r => r.Width >= MinSide && r.Height >= MinSide && r.Contains(x, y)).OrderBy(r => r.Area);
            foreach (PixelRect rect in usable.Concat(new[] { monitor }))
            {
                if (chain.Count == 0)
                {
                    chain.Add(rect);
                    continue;
                }
                PixelRect last = chain[chain.Count - 1];
                bool same = Math.Abs(rect.Left - last.Left) <= SameEdge && Math.Abs(rect.Top - last.Top) <= SameEdge
                            && Math.Abs(rect.Right - last.Right) <= SameEdge && Math.Abs(rect.Bottom - last.Bottom) <= SameEdge;
                if (!same && rect.Inflate(SameEdge).Contains(last.Intersect(monitor)))
                {
                    chain.Add(rect);
                }
            }
            return chain;
        }

        public void Dispose()
        {
            _disposed = true;
            _elements?.Dispose();
        }

        private void Notify()
        {
            if (!_disposed)
            {
                Updated?.Invoke();
            }
        }
    }
}
