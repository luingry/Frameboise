using System;
using System.Linq;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Capture
{
    /// <summary>Is a full-screen game in front? Windows answers; nothing looks into the game.</summary>
    internal static class FullscreenState
    {
        /// <summary>
        /// Windows reports Direct3D only for exclusive full screen. A borderless game, as most are today, is "busy":
        /// a full-screen application of any kind.
        /// </summary>
        internal static bool IsFullScreen(int state) => state == NativeMethods.QUNS_RUNNING_D3D_FULL_SCREEN || state == NativeMethods.QUNS_BUSY;

        /// <summary>The monitor a full-screen game covers, or null. The module's own editor also covers one.</summary>
        public static MonitorInfo GameMonitor()
        {
            if (NativeMethods.SHQueryUserNotificationState(out int state) != 0 || !IsFullScreen(state))
            {
                return null;
            }
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero || NativeMethods.IsOwn(foreground) || !NativeMethods.GetWindowRect(foreground, out NativeMethods.RECT rect))
            {
                return null;
            }
            PixelRect window = PixelRect.From(rect);
            return MonitorInfo.All().FirstOrDefault(m => window.Contains(m.Bounds));
        }
    }
}
