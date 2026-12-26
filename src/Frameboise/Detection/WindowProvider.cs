using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Detection
{
    /// <summary>A visible top-level window at grab time, with its visible child windows.</summary>
    public sealed class WindowEntry
    {
        public WindowEntry(IntPtr handle, PixelRect bounds, IReadOnlyList<PixelRect> children)
        {
            Handle = handle;
            Bounds = bounds;
            Children = children;
        }

        public IntPtr Handle { get; }

        /// <summary>What the user sees: without the invisible resize frame.</summary>
        public PixelRect Bounds { get; }

        public IReadOnlyList<PixelRect> Children { get; }
    }

    /// <summary>The windows on screen, front to back. Fast enough to be ready before the overlay shows.</summary>
    internal static class WindowProvider
    {
        private const int MaxChildren = 400;

        public static IReadOnlyList<WindowEntry> Snapshot(ISet<IntPtr> ignore)
        {
            var windows = new List<WindowEntry>();
            NativeMethods.EnumWindows((hwnd, data) =>
            {
                if (!ignore.Contains(hwnd) && IsOnScreen(hwnd) && TryBounds(hwnd, out PixelRect bounds))
                {
                    windows.Add(new WindowEntry(hwnd, bounds, Children(hwnd, bounds)));
                }
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        private static bool IsOnScreen(IntPtr hwnd)
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
            {
                return false;
            }
            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                return false; // other virtual desktops, suspended Store apps
            }
            // Click-through layers (performance overlays, effects) cover the screen without being a target.
            long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((style & NativeMethods.WS_EX_TRANSPARENT) != 0)
            {
                return false;
            }
            string name = NativeMethods.ClassNameOf(hwnd);
            return name != "Progman" && name != "WorkerW"; // the desktop itself: the monitor stands for it
        }

        private static bool TryBounds(IntPtr hwnd, out PixelRect bounds)
        {
            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out NativeMethods.RECT rect, Marshal.SizeOf(typeof(NativeMethods.RECT))) != 0
                && !NativeMethods.GetWindowRect(hwnd, out rect))
            {
                bounds = default(PixelRect);
                return false;
            }
            bounds = PixelRect.From(rect);
            return !bounds.IsEmpty;
        }

        private static IReadOnlyList<PixelRect> Children(IntPtr parent, PixelRect bounds)
        {
            var children = new List<PixelRect>();
            NativeMethods.EnumChildWindows(parent, (hwnd, data) =>
            {
                if (NativeMethods.IsWindowVisible(hwnd) && NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT rect))
                {
                    PixelRect visible = PixelRect.From(rect).Intersect(bounds);
                    if (!visible.IsEmpty && !visible.Equals(bounds))
                    {
                        children.Add(visible);
                    }
                }
                return children.Count < MaxChildren;
            }, IntPtr.Zero);
            return children;
        }
    }
}
