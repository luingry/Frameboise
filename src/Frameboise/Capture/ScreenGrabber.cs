using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Capture
{
    /// <summary>
    /// One monitor as it was when the shortcut fired. The pixels live in a file mapping that GDI writes and WPF
    /// reads, so showing them costs no copy.
    /// </summary>
    public sealed class FrozenScreen : IDisposable
    {
        private const uint PageReadWrite = 0x04;
        private IntPtr _section;
        private IntPtr _bitmap;
        private IntPtr _bits;

        private FrozenScreen(MonitorInfo monitor)
        {
            Monitor = monitor;
            Stride = monitor.Bounds.Width * 4;
        }

        public MonitorInfo Monitor { get; }

        public int Stride { get; }

        /// <summary>Frozen, BGR32, 96 DPI: one image pixel per unit.</summary>
        public BitmapSource Image { get; private set; }

        /// <summary>GDI returned only black: usually exclusive full screen or protected content.</summary>
        public bool IsBlack { get; private set; }

        /// <summary>Where the pixels come from. Tests have no screen to read, so they put a picture here.</summary>
        internal static Func<MonitorInfo, FrozenScreen> Source { get; set; } = Read;

        internal static FrozenScreen Grab(MonitorInfo monitor) => Source(monitor);

        private static FrozenScreen Read(MonitorInfo monitor)
        {
            var screen = new FrozenScreen(monitor);
            try
            {
                screen.Allocate();
                IntPtr source = NativeMethods.GetDC(IntPtr.Zero);
                IntPtr target = NativeMethods.CreateCompatibleDC(source);
                IntPtr previous = NativeMethods.SelectObject(target, screen._bitmap);
                bool copied = NativeMethods.BitBlt(target, 0, 0, monitor.Bounds.Width, monitor.Bounds.Height, source, monitor.Bounds.Left, monitor.Bounds.Top, NativeMethods.SRCCOPY);
                int error = Marshal.GetLastWin32Error();
                NativeMethods.GdiFlush();
                NativeMethods.SelectObject(target, previous);
                NativeMethods.DeleteDC(target);
                NativeMethods.ReleaseDC(IntPtr.Zero, source);
                if (!copied)
                {
                    throw new Win32Exception(error, "BitBlt failed on " + monitor.Device);
                }
                screen.Finish();
                return screen;
            }
            catch
            {
                screen.Dispose();
                throw;
            }
        }

        /// <summary>A screen from pixels (BGRA, top-down): the engine's fallback shot, snapshots and tests.</summary>
        internal static FrozenScreen FromPixels(MonitorInfo monitor, byte[] pixels, int stride)
        {
            var screen = new FrozenScreen(monitor);
            screen.Allocate();
            for (int y = 0; y < monitor.Bounds.Height; y++)
            {
                Marshal.Copy(pixels, y * stride, screen._bits + y * screen.Stride, screen.Stride);
            }
            screen.Finish();
            return screen;
        }

        /// <summary>Copies part of the screen (monitor pixels) to the pixels at <paramref name="target"/>.</summary>
        internal unsafe void CopyTo(PixelRect area, IntPtr target, int targetStride, int targetX, int targetY)
        {
            for (int y = 0; y < area.Height; y++)
            {
                int row = area.Width * 4;
                Buffer.MemoryCopy((byte*)_bits + (area.Top + y) * (long)Stride + area.Left * 4, (byte*)target + (targetY + y) * (long)targetStride + targetX * 4, row, row);
            }
        }

        private void Allocate()
        {
            int width = Monitor.Bounds.Width, height = Monitor.Bounds.Height;
            _section = NativeMethods.CreateFileMapping(new IntPtr(-1), IntPtr.Zero, PageReadWrite, 0, (uint)(Stride * height), null);
            if (_section == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            var header = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER)),
                biWidth = width,
                biHeight = -height, // top-down
                biPlanes = 1,
                biBitCount = 32,
            };
            _bitmap = NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out _bits, _section, 0);
            if (_bitmap == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
        }

        private unsafe void Finish()
        {
            var image = Imaging.CreateBitmapSourceFromMemorySection(_section, Monitor.Bounds.Width, Monitor.Bounds.Height, PixelFormats.Bgr32, Stride, 0);
            image.Freeze();
            Image = image;

            // A sparse look is enough: any lit pixel on a 16 px grid means the copy worked.
            bool black = true;
            for (int y = 0; y < Monitor.Bounds.Height && black; y += 16)
            {
                var row = (uint*)(_bits + y * Stride);
                for (int x = 0; x < Monitor.Bounds.Width; x += 16)
                {
                    if ((row[x] & 0x00FFFFFF) != 0)
                    {
                        black = false;
                        break;
                    }
                }
            }
            IsBlack = black;
        }

        public void Dispose()
        {
            // WPF keeps its own view of the mapping for as long as the image is alive.
            Image = null;
            if (_bitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(_bitmap);
                _bitmap = IntPtr.Zero;
                _bits = IntPtr.Zero;
            }
            if (_section != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_section);
                _section = IntPtr.Zero;
            }
        }
    }

    /// <summary>Every monitor at one moment.</summary>
    public sealed class FrozenDesktop : IDisposable
    {
        public FrozenDesktop(IReadOnlyList<FrozenScreen> screens)
        {
            Screens = screens;
            Monitors = screens.Select(s => s.Monitor).ToList();
        }

        public IReadOnlyList<FrozenScreen> Screens { get; }

        public IReadOnlyList<MonitorInfo> Monitors { get; }

        /// <param name="fallback">Tried for a monitor GDI sees as black while a full-screen game runs; may return null.</param>
        public static FrozenDesktop Grab(Func<MonitorInfo, FrozenScreen> fallback = null)
        {
            IReadOnlyList<MonitorInfo> monitors = MonitorInfo.All();
            if (monitors.Count == 0)
            {
                throw new InvalidOperationException("No monitor to capture.");
            }
            var screens = new FrozenScreen[monitors.Count];
            try
            {
                Parallel.For(0, monitors.Count, i => screens[i] = FrozenScreen.Grab(monitors[i]));
                MonitorInfo game = fallback != null && screens.Any(s => s.IsBlack) ? FullscreenState.GameMonitor() : null;
                int black = game == null ? -1 : Array.FindIndex(screens, s => s.IsBlack && s.Monitor.Device == game.Device);
                FrozenScreen better = black < 0 ? null : fallback(screens[black].Monitor);
                if (better != null)
                {
                    screens[black].Dispose();
                    screens[black] = better;
                }
            }
            catch
            {
                foreach (FrozenScreen screen in screens)
                {
                    screen?.Dispose();
                }
                throw;
            }
            return new FrozenDesktop(screens);
        }

        /// <summary>
        /// An area (virtual desktop pixels) that outlives the frozen screens. One whole monitor is its own picture, with no
        /// copy; anything else is copied out. Parts outside every monitor stay black. Safe on any thread.
        /// </summary>
        public BitmapSource Crop(PixelRect area)
        {
            FrozenScreen whole = Screens.FirstOrDefault(s => s.Monitor.Bounds.Equals(area));
            if (whole != null)
            {
                return whole.Image; // holds the mapping by itself
            }
            var image = new WriteableBitmap(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null);
            image.Lock();
            foreach (FrozenScreen screen in Screens)
            {
                PixelRect part = screen.Monitor.Bounds.Intersect(area);
                if (!part.IsEmpty)
                {
                    screen.CopyTo(part.Offset(-screen.Monitor.Bounds.Left, -screen.Monitor.Bounds.Top), image.BackBuffer, image.BackBufferStride, part.Left - area.Left, part.Top - area.Top);
                }
            }
            image.AddDirtyRect(new System.Windows.Int32Rect(0, 0, area.Width, area.Height));
            image.Unlock();
            image.Freeze();
            return image;
        }

        public void Dispose()
        {
            foreach (FrozenScreen screen in Screens)
            {
                screen.Dispose();
            }
        }
    }
}
