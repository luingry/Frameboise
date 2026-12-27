using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Ui
{
    /// <summary>
    /// A borderless window over a stretch of the desktop, in physical pixels: the area picker, opaque, and the
    /// editor, transparent where it draws nothing: there the mouse reaches what is behind. It stays cloaked until its first frame is painted, so nothing flashes.
    /// </summary>
    internal abstract class ScreenWindow : Window
    {
        private int _frames;
        private Action _painted;

        protected ScreenWindow(bool inTaskbar, bool transparent = false)
        {
            Title = "Frameboise";
            WindowStyle = WindowStyle.None;
            ResizeMode = inTaskbar ? ResizeMode.CanMinimize : ResizeMode.NoResize;
            ShowInTaskbar = inTaskbar;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            AllowsTransparency = transparent; // before the handle exists
            Background = transparent ? null : Theme.Brush("Brush.Canvas");
            Handle = new WindowInteropHelper(this).EnsureHandle();
            NativeMethods.SetDwm(Handle, NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, 1);
            Cloak(true);
        }

        public IntPtr Handle { get; }

        protected PixelRect Bounds { get; private set; }

        /// <param name="painted">Called once the first frame reached the screen.</param>
        protected void Cover(PixelRect bounds, Action painted)
        {
            Bounds = bounds;
            _painted = painted;
            Cloak(true);
            Place();
            Show();
            Place(); // a move between monitors of different DPI makes WPF resize the window once
            OnScale(VisualTreeHelper.GetDpi(this).DpiScaleX);
            AwaitFrame();
        }

        /// <summary>Shows again what <see cref="Uncover"/> hid, in the same place, without taking the focus.</summary>
        protected void Reappear()
        {
            Cloak(true);
            Show();
            AwaitFrame();
        }

        /// <summary>Disappears at once and drops what was waiting for the first frame.</summary>
        protected void Uncover()
        {
            CompositionTarget.Rendering -= OnRendering;
            _painted = null;
            Cloak(true);
            Hide();
        }

        /// <summary>The scale of the monitor is only certain once the window is on it.</summary>
        protected virtual void OnScale(double scale)
        {
        }

        /// <summary>The first frame is on screen.</summary>
        protected virtual void OnPainted()
        {
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsVisible && WindowState == WindowState.Normal)
                {
                    Place();
                    OnScale(newDpi.DpiScaleX);
                }
            }));
        }

        protected override void OnClosed(EventArgs e)
        {
            CompositionTarget.Rendering -= OnRendering;
            base.OnClosed(e);
        }

        private void Place() =>
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height, NativeMethods.SWP_NOACTIVATE);

        private void Cloak(bool on) => NativeMethods.SetDwm(Handle, NativeMethods.DWMWA_CLOAK, on ? 1 : 0);

        private void AwaitFrame()
        {
            _frames = 0;
            CompositionTarget.Rendering -= OnRendering;
            CompositionTarget.Rendering += OnRendering;
        }

        /// <summary>The second tick means the first frame was handed over.</summary>
        private void OnRendering(object sender, EventArgs e)
        {
            if (++_frames < 2)
            {
                return;
            }
            CompositionTarget.Rendering -= OnRendering;
            Cloak(false);
            OnPainted();
            Action painted = _painted;
            _painted = null;
            painted?.Invoke();
        }
    }
}
