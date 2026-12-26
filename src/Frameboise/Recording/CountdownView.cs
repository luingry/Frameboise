using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Recording
{
    /// <summary>3, 2, 1 in the middle of the area. A click cancels. Its timer exists only while it counts.</summary>
    internal sealed class CountdownView : Grid
    {
        private const int From = 3;

        private readonly TextBlock _number = new TextBlock { Style = Theme.Get<Style>("Text.Display"), FontSize = 56, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5) };
        private readonly DispatcherTimer _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromSeconds(1) };
        private int _left = From;

        public CountdownView()
        {
            Width = 148;
            Height = 132;
            Background = Theme.Brush("Brush.Surface2");
            Cursor = System.Windows.Input.Cursors.Hand;
            _number.Margin = new Thickness(0, 0, 0, 18);
            Children.Add(_number);
            Children.Add(new TextBlock { Text = Strings.Get("Record.Countdown.Cancel"), Style = Theme.Get<Style>("Text.Caption"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 14) });
            _timer.Tick += (s, e) => Tick();
            MouseLeftButtonUp += (s, e) => End(false);
            ShowNumber();
        }

        /// <summary>True when it reached zero, false when canceled. Once.</summary>
        public event Action<bool> Ended;

        public void Begin() => _timer.Start();

        public void Cancel() => End(false);

        private void Tick()
        {
            if (--_left == 0)
            {
                End(true);
                return;
            }
            ShowNumber();
        }

        private void ShowNumber()
        {
            _number.Text = _left.ToString(Strings.Culture);
            _number.Opacity = 0;
            Theme.Fade(_number, 1);
        }

        private void End(bool finished)
        {
            _timer.Stop();
            Action<bool> ended = Ended;
            Ended = null;
            ended?.Invoke(finished);
        }
    }
}
