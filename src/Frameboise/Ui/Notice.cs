using System;
using System.Windows;
using System.Windows.Controls;
using Frameboise.Capture;
using Frameboise.Core;

namespace Frameboise.Ui
{
    /// <summary>One line next to an area of the screen, for a result that opens no window. Shows, stays a moment, leaves.</summary>
    internal sealed class Notice
    {
        private readonly FloatWindow _window;

        public Notice(string text, bool ok, PixelRect area, MonitorInfo monitor)
        {
            FrameworkElement view = View(text, ok);
            Size size = FloatWindow.SizeOn(view, monitor);
            _window = new FloatWindow(view, hideFromCapture: false) { IsHitTestVisible = false };
            _window.Closed += (s, e) => Closed?.Invoke(this);
            _window.ShowAt(Place(area, monitor.Work, (int)size.Width, (int)size.Height, (int)(Theme.Number("Pick.LabelGap") * monitor.Scale)));
            Theme.Flash(view, ok ? "Motion.Toast" : "Motion.ToastProblem", _window.Close);
        }

        public event Action<Notice> Closed;

        public void CloseNow() => _window.Close();

        /// <summary>Centered below the area; above it, or inside, where there is no room.</summary>
        internal static PixelRect Place(PixelRect area, PixelRect work, int width, int height, int gap)
        {
            int left = Math.Max(work.Left, Math.Min(work.Right - width, area.Left + (area.Width - width) / 2));
            int top = area.Bottom + gap;
            if (top + height > work.Bottom)
            {
                top = area.Top - gap - height;
            }
            if (top < work.Top)
            {
                top = Math.Min(area.Bottom, work.Bottom) - gap - height;
            }
            return new PixelRect(left, top, width, height);
        }

        internal static FrameworkElement View(string text, bool ok)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 10, 16, 10) };
            row.Children.Add(new IconView
            {
                Icon = ok ? "Icon.Check" : "Icon.Close",
                Width = 18,
                Height = 18,
                Foreground = Theme.Brush(ok ? "Brush.Success" : "Brush.Danger"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock
            {
                Text = text,
                Style = Theme.Get<Style>("Text.BodyStrong"),
                Margin = new Thickness(10, 0, 0, 0),
                MaxWidth = 520,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            });
            return row;
        }
    }
}
