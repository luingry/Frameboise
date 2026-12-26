using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>The color picker: swatches, recent colors, a custom color (field, hue, hex) and, when allowed, none.</summary>
    internal sealed class ColorPanel : Border
    {
        private readonly WrapPanel _swatches = new WrapPanel();
        private readonly WrapPanel _recent = new WrapPanel();
        private readonly TextBlock _recentLabel;
        private readonly Button _none;
        private readonly ColorField _field = new ColorField();
        private readonly HueBar _hue = new HueBar();
        private readonly TextBox _hex;
        private bool _loading;

        public ColorPanel()
        {
            Style = Theme.Get<Style>("Fb.Card");
            Width = 272;
            var stack = new StackPanel();
            stack.Children.Add(_swatches);
            foreach (string color in Theme.Get<string[]>("Editor.Swatches"))
            {
                _swatches.Children.Add(Swatch(color));
            }
            _none = new Button
            {
                Style = Theme.Get<Style>("Button.Secondary"),
                Margin = new Thickness(0, 10, 0, 0),
                Content = Row("Icon.None", Strings.Get("Color.None")),
                Focusable = false,
            };
            _none.Click += (s, e) => Picked?.Invoke(null, true);
            stack.Children.Add(_none);
            _recentLabel = new TextBlock { Text = Strings.Get("Color.Recent"), Style = Theme.Get<Style>("Text.Overline"), Margin = new Thickness(0, 14, 0, 6) };
            stack.Children.Add(_recentLabel);
            stack.Children.Add(_recent);
            stack.Children.Add(new TextBlock { Text = Strings.Get("Color.Custom"), Style = Theme.Get<Style>("Text.Overline"), Margin = new Thickness(0, 14, 0, 8) });
            _field.Height = 132;
            stack.Children.Add(_field);
            _hue.Height = 14;
            _hue.Margin = new Thickness(0, 12, 0, 12);
            stack.Children.Add(_hue);
            _hex = new TextBox { MaxLength = 9 };
            System.Windows.Automation.AutomationProperties.SetName(_hex, Strings.Get("Color.Hex"));
            stack.Children.Add(_hex);
            Child = stack;

            _field.Changed += final => FromField(final);
            _hue.Changed += final =>
            {
                _field.Hue = _hue.Hue;
                FromField(final);
            };
            _hex.TextChanged += (s, e) =>
            {
                if (!_loading && _hex.Text.Trim().TrimStart('#').Length >= 6 && ToolStyle.TryParse(_hex.Text, out Color color))
                {
                    Load(color, keepHex: true);
                    Picked?.Invoke(ToolStyle.ToHex(color), false);
                }
            };
            _hex.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && ToolStyle.TryParse(_hex.Text, out Color color))
                {
                    Picked?.Invoke(ToolStyle.ToHex(color), true);
                    e.Handled = true;
                }
            };
        }

        /// <summary>A color as #AARRGGBB, or null for none. The flag is false while a drag or typing goes on.</summary>
        public event Action<string, bool> Picked;

        public void Open(string current, IEnumerable<string> recent, bool allowNone)
        {
            _none.Visibility = allowNone ? Visibility.Visible : Visibility.Collapsed;
            _recent.Children.Clear();
            foreach (string color in recent)
            {
                _recent.Children.Add(Swatch(color));
            }
            _recentLabel.Visibility = _recent.Visibility = _recent.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!ToolStyle.TryParse(current, out Color start))
            {
                ToolStyle.TryParse(ToolStyle.DefaultColor, out start);
            }
            Load(start, keepHex: false);
        }

        internal static StackPanel Row(string icon, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new IconView { Icon = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        private Button Swatch(string hex)
        {
            ToolStyle.TryParse(hex, out Color color);
            var button = new Button { Style = Theme.Get<Style>("Fb.Swatch"), Background = new SolidColorBrush(color) };
            System.Windows.Automation.AutomationProperties.SetName(button, "#" + hex.Substring(3));
            button.Click += (s, e) => Picked?.Invoke(hex, true);
            return button;
        }

        private void Load(Color color, bool keepHex)
        {
            _loading = true;
            Hsv.From(color, out double h, out double s, out double v);
            if (s > 0 && v > 0)
            {
                _hue.Hue = h; // grays have no hue: keep the one in use
            }
            _field.Hue = _hue.Hue;
            _field.Set(s, v);
            if (!keepHex)
            {
                _hex.Text = color.A == 255 ? "#" + ToolStyle.ToHex(color).Substring(3) : ToolStyle.ToHex(color);
            }
            _loading = false;
        }

        private void FromField(bool final)
        {
            Color color = Hsv.ToColor(_hue.Hue, _field.Saturation, _field.Value);
            _loading = true;
            _hex.Text = "#" + ToolStyle.ToHex(color).Substring(3);
            _loading = false;
            Picked?.Invoke(ToolStyle.ToHex(color), final);
        }

        /// <summary>Saturation to the right, brightness upwards, for one hue.</summary>
        private sealed class ColorField : DragSurface
        {
            private double _hue;

            public double Saturation { get; private set; }

            public double Value { get; private set; }

            public double Hue
            {
                get => _hue;
                set
                {
                    _hue = value;
                    InvalidateVisual();
                }
            }

            public void Set(double saturation, double value)
            {
                Saturation = saturation;
                Value = value;
                InvalidateVisual();
            }

            protected override void Drag(double x, double y) => Set(x, 1 - y);

            protected override void OnRender(DrawingContext dc)
            {
                var area = new Rect(RenderSize);
                double radius = Theme.Get<CornerRadius>("Radius.Sm").TopLeft;
                dc.DrawRoundedRectangle(new LinearGradientBrush(Colors.White, Hsv.ToColor(_hue, 1, 1), 0), null, area, radius, radius);
                dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90), null, area, radius, radius);
                Knob(dc, new Point(Saturation * ActualWidth, (1 - Value) * ActualHeight), Hsv.ToColor(_hue, Saturation, Value));
            }
        }

        private sealed class HueBar : DragSurface
        {
            private double _hue;

            /// <summary>Degrees.</summary>
            public double Hue
            {
                get => _hue;
                set
                {
                    _hue = value;
                    InvalidateVisual();
                }
            }

            protected override void Drag(double x, double y) => Hue = Math.Min(359.9, x * 360);

            protected override void OnRender(DrawingContext dc)
            {
                var stops = new GradientStopCollection(Enumerable.Range(0, 7).Select(i => new GradientStop(Hsv.ToColor(i * 60 % 360, 1, 1), i / 6.0)));
                double radius = ActualHeight / 2;
                dc.DrawRoundedRectangle(new LinearGradientBrush(stops, 0), null, new Rect(RenderSize), radius, radius);
                double x = radius + _hue / 360 * (ActualWidth - ActualHeight);
                Knob(dc, new Point(x, radius), Hsv.ToColor(_hue, 1, 1));
            }
        }

        private abstract class DragSurface : FrameworkElement
        {
            protected DragSurface()
            {
                Cursor = Cursors.Cross;
            }

            /// <summary>True when the drag ended.</summary>
            public event Action<bool> Changed;

            protected abstract void Drag(double x, double y);

            protected static void Knob(DrawingContext dc, Point at, Color color)
            {
                double r = Theme.Number("Editor.Handle") * 0.7;
                dc.DrawEllipse(Theme.Brush("Brush.Editor.HandleShadow"), null, new Point(at.X, at.Y + 1), r + 1.5, r + 1.5);
                dc.DrawEllipse(new SolidColorBrush(color), new Pen(Theme.Brush("Brush.Editor.Handle"), 2), at, r, r);
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                CaptureMouse();
                Follow(e, final: false);
                e.Handled = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (IsMouseCaptured)
                {
                    Follow(e, final: false);
                }
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                if (IsMouseCaptured)
                {
                    ReleaseMouseCapture();
                    Follow(e, final: true);
                    e.Handled = true;
                }
            }

            private void Follow(MouseEventArgs e, bool final)
            {
                Point p = e.GetPosition(this);
                Drag(Math.Max(0, Math.Min(1, p.X / ActualWidth)), Math.Max(0, Math.Min(1, p.Y / ActualHeight)));
                Changed?.Invoke(final);
            }
        }
    }

    internal static class Hsv
    {
        public static Color ToColor(double hue, double saturation, double value)
        {
            double sector = hue / 60, chroma = value * saturation;
            double x = chroma * (1 - Math.Abs(sector % 2 - 1)), m = value - chroma;
            double r = 0, g = 0, b = 0;
            switch ((int)sector)
            {
                case 0: r = chroma; g = x; break;
                case 1: r = x; g = chroma; break;
                case 2: g = chroma; b = x; break;
                case 3: g = x; b = chroma; break;
                case 4: r = x; b = chroma; break;
                default: r = chroma; b = x; break;
            }
            return Color.FromRgb(Channel(r + m), Channel(g + m), Channel(b + m));
        }

        public static void From(Color c, out double hue, out double saturation, out double value)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
            value = max;
            saturation = max <= 0 ? 0 : delta / max;
            hue = delta <= 0 ? 0 : max == r ? 60 * ((g - b) / delta) : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
            if (hue < 0)
            {
                hue += 360;
            }
        }

        private static byte Channel(double v) => (byte)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
    }
}
