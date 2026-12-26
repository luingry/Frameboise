using System;
using System.Runtime;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Frameboise.Core
{
    /// <summary>
    /// Gives memory back after use. A capture leaves tens of megabytes of dead pixels that the collector, with nothing
    /// else to do, would keep for hours: they go shortly after it. What is only kept to be quick next time goes after two
    /// minutes without use. One timer, which exists only between a use and that moment. UI thread.
    /// </summary>
    internal sealed class MemoryCare : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly Func<bool> _unload;
        private DispatcherTimer _timer;
        private bool _swept;

        /// <param name="unload">Lets go of what is kept ready. False when it is in use: the next use counts again.</param>
        public MemoryCare(Dispatcher dispatcher, Func<bool> unload)
        {
            _dispatcher = dispatcher;
            _unload = unload;
        }

        internal static TimeSpan SweepAfter { get; set; } = TimeSpan.FromSeconds(1.5);

        internal static TimeSpan UnloadAfter { get; set; } = TimeSpan.FromMinutes(2);

        /// <summary>Something was just used, or just closed.</summary>
        public void Used()
        {
            _timer?.Stop();
            _swept = false;
            _timer = new DispatcherTimer(SweepAfter, DispatcherPriority.Background, OnTick, _dispatcher);
        }

        public void Dispose()
        {
            _timer?.Stop();
            _timer = null;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (!_swept)
            {
                _swept = true;
                _timer.Interval = UnloadAfter;
                Sweep();
                return;
            }
            Dispose();
            if (_unload())
            {
                Sweep();
            }
        }

        /// <summary>Off the UI thread. The second round takes what images release in their finalizers.</summary>
        private static void Sweep() => Task.Run(() =>
        {
            long start = Diagnostics.Now();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            Diagnostics.Trace("memory swept", start);
        });
    }
}
