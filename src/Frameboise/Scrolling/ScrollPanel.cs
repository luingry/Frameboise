using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Scrolling
{
    /// <summary>The live preview of a scrolling screenshot: the picture growing, its height, Finish and Cancel.</summary>
    internal sealed class ScrollPanel : Border
    {
        private const double Inset = 12;

        private readonly StackPanel _strip = new StackPanel();
        private readonly Border _view;
        private readonly TextBlock _height = new TextBlock { Style = Theme.Get<Style>("Text.BodyStrong") };
        private readonly TextBlock _note = new TextBlock { Style = Theme.Get<Style>("Text.Caption"), TextWrapping = TextWrapping.Wrap };
        private readonly Button _finish;
        private readonly Button _cancel;
        private double _length;

        public ScrollPanel()
        {
            Resources.MergedDictionaries.Add(Theme.Resources);
            Padding = new Thickness(Inset);
            Width = Theme.Number("Scroll.Width");
            var canvas = new Canvas();
            double radius = Theme.Get<CornerRadius>("Radius.Sm").TopLeft;
            _strip.Width = Width - Padding.Left - Padding.Right;
            Canvas.SetTop(_strip, 0);
            canvas.Children.Add(_strip);
            _view = new Border
            {
                Height = Theme.Number("Scroll.ViewHeight"),
                Background = Theme.Brush("Brush.Surface3"),
                ClipToBounds = true,
                Child = canvas,
                Clip = new RectangleGeometry(new Rect(0, 0, _strip.Width, Theme.Number("Scroll.ViewHeight")), radius, radius),
            };
            _height.Margin = new Thickness(0, 10, 0, 0);
            _note.Height = Theme.Number("Scroll.NoteHeight");
            _note.Margin = new Thickness(0, 2, 0, 8);
            _finish = new Button { Style = Theme.Get<Style>("Button.Primary"), Content = Strings.Get("Scroll.Finish"), Focusable = false };
            _finish.Click += (s, e) => FinishRequested?.Invoke();
            // No tooltips: their windows would be in the picture.
            _cancel = new Button { Style = Theme.Get<Style>("Fb.IconButton"), Content = new IconView { Icon = "Icon.Close" }, Focusable = false, Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(_cancel, Strings.Get("Scroll.Cancel"));
            _cancel.Click += (s, e) => CancelRequested?.Invoke();
            var buttons = new DockPanel();
            DockPanel.SetDock(_cancel, Dock.Right);
            buttons.Children.Add(_cancel);
            buttons.Children.Add(_finish);
            var stack = new StackPanel();
            stack.Children.Add(_view);
            stack.Children.Add(_height);
            stack.Children.Add(_note);
            stack.Children.Add(buttons);
            Child = stack;
            SetPaused(false);
        }

        public event Action FinishRequested;

        public event Action CancelRequested;

        /// <summary>Width of the preview, before the scale of the monitor.</summary>
        public static double PictureWidth => Theme.Number("Scroll.Width") - 2 * Inset;

        /// <summary>Begins again with this picture.</summary>
        public void Restart(BitmapSource picture, int height)
        {
            _strip.Children.Clear();
            _length = 0;
            Add(picture, height, fade: false);
        }

        /// <summary>The next piece, below the others. The end of the picture stays in view.</summary>
        /// <param name="height">Of the whole picture so far, in pixels.</param>
        public void Add(BitmapSource piece, int height, bool fade = true)
        {
            _height.Text = height.ToString("N0", Strings.Culture) + " px";
            if (piece == null)
            {
                return;
            }
            double length = piece.PixelHeight * _strip.Width / piece.PixelWidth;
            var image = new Image { Source = piece, Width = _strip.Width, Height = length, Stretch = Stretch.Fill };
            _strip.Children.Add(image);
            _length += length;
            if (fade)
            {
                image.Opacity = 0;
                Theme.Fade(image, 1);
            }
            Theme.Glide(_strip, Canvas.TopProperty, Math.Min(0, _view.Height - _length));
        }

        public void SetPaused(bool paused)
        {
            _note.Text = Strings.Get(paused ? "Scroll.Paused" : "Scroll.Running");
            _note.Foreground = Theme.Brush(paused ? "Brush.Warning" : "Brush.Text.Secondary");
            Theme.Fade(_strip, paused ? 0.5 : 1);
        }

        public void SetFinishing()
        {
            _finish.IsEnabled = _cancel.IsEnabled = false;
            _note.Text = Strings.Get("Scroll.Finishing");
            _note.Foreground = Theme.Brush("Brush.Text.Secondary");
        }
    }
}
