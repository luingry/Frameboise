using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Frameboise.Core;

namespace Frameboise.Native
{
    /// <summary>
    /// One corner mark around the area being recorded: a small window in the shape of an L that the mouse goes
    /// through and captures do not see. Plain Win32, because WPF removes the layered style that lets clicks pass
    /// to other applications; and it costs nothing while a game runs.
    /// </summary>
    internal sealed class CornerWindow : IDisposable
    {
        private const string ClassName = "Frameboise.Corner";
        private const int ErrorClassAlreadyExists = 1410;
        private const uint WsPopup = 0x80000000;
        private const int SwShowNoActivate = 4;
        private const uint LwaAlpha = 2;
        private const int RgnOr = 2;

        private static bool _registered;
        private IntPtr _handle;

        /// <param name="right">The mark is at a right corner: its upright arm is on the right.</param>
        /// <param name="bottom">The mark is at a bottom corner: its flat arm is below.</param>
        public CornerWindow(PixelRect place, int thickness, bool right, bool bottom, System.Windows.Media.Color color)
        {
            Register(color);
            const int Style = NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST;
            _handle = CreateWindowEx(Style, ClassName, "Frameboise", WsPopup, place.Left, place.Top, place.Width, place.Height, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (_handle == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            int w = place.Width, h = place.Height;
            IntPtr flat = CreateRoundRectRgn(0, bottom ? h - thickness : 0, w + 1, (bottom ? h : thickness) + 1, thickness, thickness);
            IntPtr upright = CreateRoundRectRgn(right ? w - thickness : 0, 0, (right ? w : thickness) + 1, h + 1, thickness, thickness);
            CombineRgn(flat, flat, upright, RgnOr);
            NativeMethods.DeleteObject(upright);
            SetWindowRgn(_handle, flat, false); // the window owns the region now
            SetLayeredWindowAttributes(_handle, 0, 255, LwaAlpha);
            IsHiddenFromCapture = NativeMethods.SetWindowDisplayAffinity(_handle, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
        }

        public IntPtr Handle => _handle;

        public bool IsHiddenFromCapture { get; }

        public void Show() => ShowWindow(_handle, SwShowNoActivate);

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                DestroyWindow(_handle);
                _handle = IntPtr.Zero;
            }
        }

        private static void Register(System.Windows.Media.Color color)
        {
            if (_registered)
            {
                return;
            }
            var info = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)),
                // Windows' own procedure: no managed callback for the class to outlive.
                lpfnWndProc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
                hInstance = GetModuleHandle(null),
                hbrBackground = CreateSolidBrush(color.R | color.G << 8 | color.B << 16),
                lpszClassName = ClassName,
            };
            if (RegisterClassEx(ref info) == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
            {
                throw new Win32Exception();
            }
            _registered = true;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public int cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterClassExW")]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

        [DllImport("gdi32.dll")]
        private static extern int CombineRgn(IntPtr target, IntPtr a, IntPtr b, int mode);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int color);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, BestFitMapping = false)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
    }
}
