using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Scrolling
{
    /// <summary>
    /// An area of the real screen: read with GDI, scrolled with the same wheel input a mouse sends, and only while the
    /// pointer is over the window it began on. Everything on the thread of the loop but the constructor.
    /// </summary>
    internal sealed class ScreenArea : IScrollTarget, IDisposable
    {
        private const int Notch = 120;
        private const int Pressed = 0x8000;
        private static readonly int[] Held = { 0x01, 0x02, 0x04, 0x10, 0x11, 0x12, 0x5B, 0x5C }; // buttons, Shift, Ctrl, Alt, Win

        private readonly PixelRect _area;
        private readonly IntPtr _window;
        private IntPtr _bitmap;
        private IntPtr _bits;

        /// <param name="window">The top-level window to scroll.</param>
        public ScreenArea(PixelRect area, IntPtr window)
        {
            _area = area;
            _window = window;
            var header = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER)),
                biWidth = area.Width,
                biHeight = -area.Height, // top-down
                biPlanes = 1,
                biBitCount = 32,
            };
            _bitmap = NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out _bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
        }

        public int Width => _area.Width;

        public int Height => _area.Height;

        public bool IsReady
        {
            get
            {
                // With Ctrl the wheel zooms, with Shift it goes sideways.
                if (Array.Exists(Held, key => (NativeMethods.GetAsyncKeyState(key) & Pressed) != 0))
                {
                    return false;
                }
                return NativeMethods.GetCursorPos(out NativeMethods.POINT p) && _area.Contains(p.X, p.Y) && NativeMethods.RootAt(p) == _window;
            }
        }

        public void Grab(int[] pixels)
        {
            IntPtr source = NativeMethods.GetDC(IntPtr.Zero);
            IntPtr target = NativeMethods.CreateCompatibleDC(source);
            IntPtr previous = NativeMethods.SelectObject(target, _bitmap);
            bool copied = NativeMethods.BitBlt(target, 0, 0, _area.Width, _area.Height, source, _area.Left, _area.Top, NativeMethods.SRCCOPY);
            int error = Marshal.GetLastWin32Error();
            NativeMethods.GdiFlush();
            NativeMethods.SelectObject(target, previous);
            NativeMethods.DeleteDC(target);
            NativeMethods.ReleaseDC(IntPtr.Zero, source);
            if (!copied)
            {
                throw new Win32Exception(error, "BitBlt failed while scrolling");
            }
            Marshal.Copy(_bits, pixels, 0, pixels.Length);
        }

        public void Turn(int delta)
        {
            int count = Math.Max(1, (Math.Abs(delta) + Notch - 1) / Notch);
            var turns = new int[count];
            for (int i = 0; i < count; i++)
            {
                turns[i] = Math.Sign(delta) * Math.Min(Notch, Math.Abs(delta) - i * Notch);
            }
            NativeMethods.SendWheel(turns);
        }

        public void Dispose()
        {
            if (_bitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(_bitmap);
                _bitmap = IntPtr.Zero;
                _bits = IntPtr.Zero;
            }
        }
    }
}
