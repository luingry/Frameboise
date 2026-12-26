using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Ui
{
    /// <summary>
    /// A small panel over other applications that never takes the focus: recording controls, countdown, result card.
    /// Opaque with corners rounded by Windows, because a per-pixel transparent window cannot be left out of captures
    /// on every version and costs more to compose over a game.
    /// </summary>
    internal sealed class FloatWindow : Window
    {
        private const int RoundCorners = 2;
        private const int NoBorderColor = unchecked((int)0xFFFFFFFE);

        public FloatWindow(FrameworkElement content, bool hideFromCapture)
        {
            Title = "Frameboise";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            UseLayoutRounding = true;
            Background = Theme.Brush("Brush.Surface2");
            Content = content;
            Handle = new WindowInteropHelper(this).EnsureHandle();
            NativeMethods.MakeToolWindow(Handle);
            NativeMethods.SetDwm(Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, RoundCorners);
            NativeMethods.SetDwm(Handle, NativeMethods.DWMWA_BORDER_COLOR, NoBorderColor);
            IsHiddenFromCapture = hideFromCapture && NativeMethods.SetWindowDisplayAffinity(Handle, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
        }

        public IntPtr Handle { get; }

        public bool IsHiddenFromCapture { get; }

        /// <summary>The size the content wants on a monitor, in its pixels.</summary>
        public static Size SizeOn(FrameworkElement content, MonitorInfo monitor)
        {
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return new Size(Math.Ceiling(content.DesiredSize.Width * monitor.Scale), Math.Ceiling(content.DesiredSize.Height * monitor.Scale));
        }

        public void ShowAt(PixelRect place)
        {
            Move(place);
            Show();
            Move(place); // entering a monitor of another DPI resizes the window once
            Theme.Enter((FrameworkElement)Content);
        }

        /// <summary>Fades the content, then closes.</summary>
        public void Leave()
        {
            IsHitTestVisible = false;
            Theme.Fade((UIElement)Content, 0, "Motion.Fast", Close);
        }

        private void Move(PixelRect place) =>
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, place.Left, place.Top, place.Width, place.Height, NativeMethods.SWP_NOACTIVATE);
    }
}
