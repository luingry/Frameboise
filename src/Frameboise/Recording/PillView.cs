using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Recording
{
    /// <summary>The recording controls: dot, time, size, Pause, Stop, Discard. A second click confirms Discard.</summary>
    internal sealed class PillView : Border
    {
        private const int PulseFrameRate = 12; // a soft blink needs no more, and a game may be running

        private readonly Ellipse _dot = new Ellipse { Width = 10, Height = 10, Fill = Theme.Brush("Brush.Record"), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _time = new TextBlock { Text = "0:00", Style = Theme.Get<Style>("Text.BodyStrong"), MinWidth = 44, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _note = new TextBlock { Style = Theme.Get<Style>("Text.Caption"), Width = 92, Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly IconView _pauseIcon = new IconView { Icon = "Icon.Pause" };
        private readonly Button _pause;
        private readonly Button _stop;
        private readonly Button _discard;
        private string _size = Strings.Get("Record.Starting");
        private string _hint;
        private bool _paused;
        private bool _confirming;

        public PillView()
        {
            Resources.MergedDictionaries.Add(Theme.Resources);
            Padding = new Thickness(16, 6, 8, 6);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_dot);
            row.Children.Add(_time);
            row.Children.Add(_note);
            row.Children.Add(_pause = Action(_pauseIcon, "Record.Pause", () => PauseRequested?.Invoke()));
            row.Children.Add(_stop = Action(new IconView { Icon = "Icon.Stop", Foreground = Theme.Brush("Brush.Record") }, "Record.Stop", () => StopRequested?.Invoke()));
            row.Children.Add(_discard = Action(new IconView { Icon = "Icon.Trash" }, "Record.Discard", OnDiscard));
            _discard.MouseLeave += (s, e) => _confirming = false;
            Child = row;
            _pause.IsEnabled = false;
            ShowNote();
        }

        public event Action PauseRequested;

        public event Action StopRequested;

        public event Action DiscardRequested;

        public void SetStarted()
        {
            _size = Format.Bytes(0);
            _pause.IsEnabled = true;
            ShowNote();
        }

        /// <summary>Once per second, from the engine. The blink is tied to it: a frozen dot means a frozen recording.</summary>
        public void SetProgress(long milliseconds, long bytes)
        {
            _time.Text = Format.Time(milliseconds);
            _size = Format.Bytes(bytes);
            ShowNote();
            if (!_paused)
            {
                var blink = new DoubleAnimation(1, 0.35, new Duration(TimeSpan.FromTicks(Theme.Get<Duration>("Motion.Pulse").TimeSpan.Ticks / 2))) { AutoReverse = true };
                Timeline.SetDesiredFrameRate(blink, PulseFrameRate);
                _dot.BeginAnimation(OpacityProperty, blink);
            }
        }

        public void SetPaused(bool paused)
        {
            _paused = paused;
            _pauseIcon.Icon = paused ? "Icon.Play" : "Icon.Pause";
            Label(_pause, paused ? "Record.Resume" : "Record.Pause");
            Theme.Fade(_dot, paused ? 0.35 : 1);
            _hint = null;
            ShowNote();
        }

        public void SetStopping()
        {
            _pause.IsEnabled = _stop.IsEnabled = _discard.IsEnabled = false;
            _hint = Strings.Get("Record.Finishing");
            ShowNote();
        }

        private Button Action(IconView icon, string name, Action action)
        {
            var button = new Button { Style = Theme.Get<Style>("Fb.IconButton"), Content = icon };
            Label(button, name);
            // No tooltips: their windows would be in the recording. The text next to the time says it instead.
            button.MouseEnter += (s, e) => Hint(AutomationProperties.GetName(button));
            button.MouseLeave += (s, e) => Hint(null);
            button.Click += (s, e) => action();
            return button;
        }

        private static void Label(Button button, string key) => AutomationProperties.SetName(button, Strings.Get(key));

        private void OnDiscard()
        {
            if (_confirming)
            {
                DiscardRequested?.Invoke();
                return;
            }
            _confirming = true;
            Hint(Strings.Get("Record.Discard.Confirm"));
        }

        private void Hint(string text)
        {
            if (_stop.IsEnabled)
            {
                _hint = text;
                ShowNote();
            }
        }

        private void ShowNote()
        {
            _note.Text = _hint ?? (_paused ? Strings.Get("Record.Paused") : _size);
            _note.Foreground = Theme.Brush(_confirming && _hint != null ? "Brush.Danger" : "Brush.Text.Secondary");
        }
    }
}
