using System;
using System.Windows.Input;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Native;
using Frameboise.Ui;

namespace Frameboise.Overlay
{
    /// <summary>
    /// One monitor's picker window. Created once while idle and reused, because the first show of a WPF window is
    /// what costs time.
    /// </summary>
    internal sealed class OverlayWindow : ScreenWindow
    {
        public OverlayWindow()
            : base(inTaskbar: false)
        {
            Topmost = true;
            Cursor = Cursors.Cross;
            Content = View = new OverlayView();
            NativeMethods.MakeToolWindow(Handle, noActivate: false);
        }

        public OverlayView View { get; }

        /// <param name="painted">Called once the first frame reached the screen.</param>
        public void Open(FrozenScreen screen, CaptureKind kind, Action painted)
        {
            View.Load(screen, screen.Monitor.Scale, kind);
            Cover(screen.Monitor.Bounds, painted);
        }

        public void Retire()
        {
            Uncover();
            View.Unload();
            // A hidden window keeps its surface: a pixel-sized one keeps almost nothing.
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, Bounds.Left, Bounds.Top, 1, 1, NativeMethods.SWP_NOACTIVATE);
        }

        protected override void OnScale(double scale) => View.Rescale(scale);

        protected override void OnPainted() => View.Reveal();
    }
}
