using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Frameboise.Core;
using Frameboise.Editor.Elements;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>The canvas plus what floats over it: the text being typed and the size next to the pointer.</summary>
    internal sealed class EditorSurface : Grid
    {
        private const double TextBoxPadding = 2; // WPF insets the text of a TextBox by this much on each side

        private readonly EditorController _controller;
        private readonly Canvas _layer = new Canvas { ClipToBounds = true };
        private readonly SizeHud _hud;
        private TextBox _box;
        private TextElement _typing;

        public EditorSurface(EditorController controller, BlurCache blurs)
        {
            _controller = controller;
            Canvas = new EditorCanvas(controller, blurs);
            _hud = new SizeHud();
            Children.Add(Canvas);
            Children.Add(_layer);
            Children.Add(_hud);
            controller.TextRequested += BeginText;
            controller.Changed += OnChanged;
            Canvas.ViewChanged += PlaceText;
            PreviewMouseWheel += OnWheel;
            PreviewMouseDown += OnPreviewMouseDown;
        }

        public EditorCanvas Canvas { get; }

        public bool IsTyping => _box != null;

        /// <summary>Ends the typing and keeps the text. True when there was any typing.</summary>
        public bool CommitText()
        {
            if (_box == null)
            {
                return false;
            }
            TextBox box = _box;
            TextElement typed = _typing;
            _box = null;
            _typing = null;
            _layer.Children.Remove(box);
            Canvas.EditingId = 0;
            _controller.FinishText(typed, box.Text);
            Canvas.Sync();
            Canvas.Focus();
            return true;
        }

        internal void BeginText(TextElement element)
        {
            CommitText();
            _typing = element;
            Canvas.EditingId = element.Id;
            _box = new TextBox
            {
                Style = Theme.Get<Style>("Fb.InlineText"),
                Text = element.Text,
                AcceptsReturn = true,
                RenderTransform = new ScaleTransform(),
            };
            TextOptions.SetTextFormattingMode(_box, TextFormattingMode.Ideal);
            _box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape || (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0))
                {
                    CommitText();
                    e.Handled = true;
                }
            };
            _layer.Children.Add(_box);
            ApplyTextStyle();
            Canvas.Sync();
            _box.CaretIndex = _box.Text.Length;
            _box.SelectAll();
            TextBox box = _box;
            Dispatcher.BeginInvoke(new Action(() => box.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }

        /// <summary>Shows the size the wheel just set.</summary>
        public void ShowSize()
        {
            ToolKind kind = _controller.ActiveKind;
            double size = _controller.ActiveStyle.Size;
            bool ring = kind != ToolKind.Text && kind != ToolKind.Blur;
            _hud.Show(Mouse.GetPosition(_hud), Math.Round(size).ToString(CultureInfo.CurrentCulture) + " px", ring ? size * Canvas.Scale / 2 : 0);
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            ModifierKeys modifiers = Keyboard.Modifiers;
            if ((modifiers & ModifierKeys.Control) != 0)
            {
                Canvas.ZoomBy(e.Delta / (double)WheelSteps.Notch, e.GetPosition(Canvas));
            }
            else if ((modifiers & ModifierKeys.Shift) != 0)
            {
                Canvas.Pan(new Vector(e.Delta / 2.0, 0));
            }
            else if (_controller.Wheel(e.Delta))
            {
                ShowSize();
            }
            else
            {
                Canvas.Pan(new Vector(0, e.Delta / 2.0));
            }
        }

        /// <summary>A click outside the text box only ends the typing.</summary>
        private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_box != null && !_box.IsMouseOver && e.ChangedButton == MouseButton.Left)
            {
                CommitText();
                e.Handled = true;
            }
        }

        private void OnChanged()
        {
            if (_box != null)
            {
                _typing = _controller.State.Find(_typing.Id) as TextElement ?? (TextElement)_typing.WithStyle(_controller.Styles[(int)ToolKind.Text]);
                ApplyTextStyle();
            }
        }

        private void ApplyTextStyle()
        {
            ToolStyle style = _typing.Style;
            _box.FontFamily = new FontFamily(style.FontFamily);
            _box.FontSize = style.Size;
            _box.FontWeight = style.Bold ? FontWeights.Bold : FontWeights.Normal;
            _box.FontStyle = style.Italic ? FontStyles.Italic : FontStyles.Normal;
            _box.TextDecorations = TextElement.Decorations(style);
            ToolStyle.TryParse(style.Color, out Color color);
            _box.Foreground = new SolidColorBrush(color);
            _box.CaretBrush = _box.Foreground;
            PlaceText();
        }

        private void PlaceText()
        {
            if (_box == null)
            {
                return;
            }
            var scale = (ScaleTransform)_box.RenderTransform;
            scale.ScaleX = scale.ScaleY = Canvas.Scale;
            Point at = Canvas.FromImage(_typing.Position);
            System.Windows.Controls.Canvas.SetLeft(_box, at.X - TextBoxPadding * Canvas.Scale);
            System.Windows.Controls.Canvas.SetTop(_box, at.Y);
        }

        /// <summary>A ring at the real size and the value, next to the pointer; fades by itself.</summary>
        private sealed class SizeHud : Canvas
        {
            private readonly TextBlock _text = new TextBlock { Style = Theme.Get<Style>("Text.BodyStrong") };
            private readonly Border _pill;
            private readonly System.Windows.Shapes.Ellipse _outer = new System.Windows.Shapes.Ellipse { Stroke = Theme.Brush("Brush.Editor.HandleShadow"), StrokeThickness = 3 };
            private readonly System.Windows.Shapes.Ellipse _inner = new System.Windows.Shapes.Ellipse { Stroke = Theme.Brush("Brush.Editor.Handle"), StrokeThickness = 1.5 };

            public SizeHud()
            {
                IsHitTestVisible = false;
                Opacity = 0;
                ClipToBounds = true;
                _pill = new Border { Style = Theme.Get<Style>("Fb.Pill"), Child = _text };
                Children.Add(_outer);
                Children.Add(_inner);
                Children.Add(_pill);
            }

            public void Show(Point at, string text, double radius)
            {
                _text.Text = text;
                _outer.Visibility = _inner.Visibility = radius > 0 ? Visibility.Visible : Visibility.Collapsed;
                Ring(_outer, at, radius + 1);
                Ring(_inner, at, radius);
                SetLeft(_pill, at.X + Math.Max(radius, 8) + 14);
                SetTop(_pill, at.Y + 10);
                Theme.Flash(this, "Motion.Hud");
            }

            private static void Ring(System.Windows.Shapes.Ellipse ring, Point at, double radius)
            {
                ring.Width = ring.Height = Math.Max(1, 2 * radius);
                SetLeft(ring, at.X - radius);
                SetTop(ring, at.Y - radius);
            }
        }
    }
}
