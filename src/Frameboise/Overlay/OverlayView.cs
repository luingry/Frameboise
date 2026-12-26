using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Overlay
{
    /// <summary>
    /// What the area picker shows on one monitor: the frozen picture, the dimmed surroundings, the frame around
    /// the proposed area, its size and the hints. Geometry arrives in physical pixels.
    /// </summary>
    internal sealed class OverlayView : Grid
    {
        private readonly PictureLayer _picture = new PictureLayer();
        private readonly Border _shade = new Border { Background = Theme.Brush("Brush.Pick.Dim"), IsHitTestVisible = false };
        private readonly VisualHost _marks = new VisualHost();
        private readonly OpenLayer _open;
        private readonly Border _label;
        private readonly TextBlock _labelText;
        private readonly TranslateTransform _labelShift = new TranslateTransform();
        private readonly Border _hint;
        private readonly StackPanel _hintContent;
        private PixelRect _bounds;
        private double _scale = 1;
        private PixelRect _area;
        private bool _hintShown;

        public OverlayView()
        {
            Resources.MergedDictionaries.Add(Theme.Resources);
            Background = Theme.Brush("Brush.Canvas");
            Children.Add(_picture);
            Children.Add(_shade);
            Children.Add(_open = new OpenLayer(_marks.Visual));
            Children.Add(_marks);
            _labelText = new TextBlock { Style = Theme.Get<Style>("Text.BodyStrong") };
            _label = new Border
            {
                Style = Theme.Get<Style>("Fb.Pill"),
                Child = _labelText,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = _labelShift,
                Opacity = 0,
                IsHitTestVisible = false,
            };
            Children.Add(_label);
            _hintContent = new StackPanel { Orientation = Orientation.Horizontal };
            _hint = new Border
            {
                Style = Theme.Get<Style>("Fb.Pill"),
                Padding = new Thickness(16, 10, 16, 10),
                Child = _hintContent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, Theme.Number("Pick.HintMargin")),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            Children.Add(_hint);
        }

        public void Load(FrozenScreen screen, double scale, CaptureKind kind)
        {
            _bounds = screen.Monitor.Bounds;
            _scale = scale;
            _picture.Load(screen.Image, scale);
            _open.Load(screen.Image, _bounds, scale);
            _area = default(PixelRect);
            _hintShown = false;
            _label.BeginAnimation(OpacityProperty, null);
            _label.Opacity = 0;
            _hint.BeginAnimation(OpacityProperty, null);
            _hint.Opacity = 0;
            _shade.BeginAnimation(OpacityProperty, null);
            _shade.Opacity = 0;
            _marks.BeginAnimation(OpacityProperty, null);
            _marks.Opacity = 0;
            BuildHint(kind, text: false);
        }

        /// <summary>The hints say what a click does now.</summary>
        public void WantText(bool text)
        {
            BuildHint(CaptureKind.Screenshot, text);
            Theme.Enter(_hintContent, rise: 0);
        }

        /// <summary>The monitor's DPI is only certain once the window is on it.</summary>
        public void Rescale(double scale)
        {
            if (Math.Abs(scale - _scale) > 0.001)
            {
                _scale = scale;
                _picture.Load(_picture.Image, scale);
                _open.Load(_picture.Image, _bounds, scale);
                PixelRect area = _area;
                _area = default(PixelRect);
                Show(area, glide: false);
            }
        }

        /// <summary>Releases the pixels.</summary>
        public void Unload()
        {
            _picture.Load(null, 1);
            _open.Load(null, _bounds, 1);
        }

        /// <summary>The first frame is on screen: dim the surroundings.</summary>
        public void Reveal()
        {
            Theme.Fade(_shade, 1, "Motion.Fast");
            Theme.Fade(_marks, 1, "Motion.Fast");
        }

        public void Show(PixelRect area, bool glide)
        {
            if (area.Equals(_area))
            {
                return;
            }
            bool first = _area.IsEmpty;
            _area = area;
            _open.Show(area, glide && !first);

            PixelRect here = area.Intersect(_bounds);
            // The size is shown once, on the monitor with the area's lower left corner.
            bool mine = !here.IsEmpty && _bounds.Contains(area.Left < _bounds.Left ? _bounds.Left - 1 : area.Left, Math.Max(area.Top, area.Bottom - 1));
            if (!mine)
            {
                Theme.Fade(_label, 0, "Motion.Fast");
                return;
            }
            _labelText.Text = area.Width + " × " + area.Height;
            _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Point at = PlaceLabel(here, _label.DesiredSize);
            Duration time = glide && !first ? Theme.Duration("Motion.Fast") : new Duration(TimeSpan.Zero);
            Slide(TranslateTransform.XProperty, at.X, time);
            Slide(TranslateTransform.YProperty, at.Y, time);
            Theme.Fade(_label, 1, "Motion.Fast");
        }

        /// <summary>The area is final: only the frame stays, until the editor takes its place.</summary>
        public void Settle(PixelRect area)
        {
            Show(area, glide: false);
            ShowHint(false);
            Theme.Fade(_label, 0, "Motion.Fast");
        }

        public void ShowHint(bool visible)
        {
            if (visible != _hintShown)
            {
                _hintShown = visible;
                Theme.Fade(_hint, visible ? 1 : 0);
            }
        }

        private void Slide(DependencyProperty property, double to, Duration time) =>
            _labelShift.BeginAnimation(property, new DoubleAnimation(to, time) { EasingFunction = Theme.Ease("Ease.Out") });

        /// <summary>Below the area, above it when there is no room, inside it when it fills the screen.</summary>
        private Point PlaceLabel(PixelRect area, Size label)
        {
            double gap = Theme.Number("Pick.LabelGap");
            double left = (area.Left - _bounds.Left) / _scale, top = (area.Top - _bounds.Top) / _scale;
            double bottom = (area.Bottom - _bounds.Top) / _scale;
            double width = _bounds.Width / _scale, height = _bounds.Height / _scale;
            double y = bottom + gap;
            bool inside = false;
            if (y + label.Height > height)
            {
                y = top - gap - label.Height;
                if (y < 0)
                {
                    y = Math.Min(bottom, height) - gap - label.Height;
                    inside = true;
                }
            }
            double x = inside ? left + gap : left;
            return new Point(Math.Max(0, Math.Min(width - label.Width, x)), Math.Max(0, y));
        }

        private void BuildHint(CaptureKind kind, bool text)
        {
            _hintContent.Children.Clear();
            _hintContent.Children.Add(new IconView
            {
                Icon = text ? "Icon.CopyText" : kind == CaptureKind.Video ? "Icon.Video" : kind == CaptureKind.Gif ? "Icon.Gif" : kind == CaptureKind.Scroll ? "Icon.Scroll" : "Icon.Screenshot",
                Foreground = Theme.Brush("Brush.Accent"),
                Margin = new Thickness(0, 0, 14, 0),
            });
            AddHint("Pick.Click", text ? "Pick.Click.Text" : kind == CaptureKind.Screenshot ? "Pick.Click.Shot" : kind == CaptureKind.Scroll ? "Pick.Click.Scroll" : "Pick.Click.Record");
            AddHint("Pick.Drag", "Pick.Drag.Text");
            AddHint("Pick.Wheel", "Pick.Wheel.Text");
            if (kind == CaptureKind.Screenshot)
            {
                AddHint("T", text ? "Pick.Picture" : "Pick.Text");
            }
            AddHint("Enter", "Pick.Enter.Text");
            AddHint("Esc", "Pick.Esc.Text");
        }

        private void AddHint(string action, string text)
        {
            _hintContent.Children.Add(new Border
            {
                Background = Theme.Brush("Brush.Surface4"),
                CornerRadius = Theme.Get<CornerRadius>("Radius.Sm"),
                Padding = new Thickness(7, 2, 7, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = Strings.Get(action), Style = Theme.Get<Style>("Text.Caption"), Foreground = Theme.Brush("Brush.Text.Primary") },
            });
            _hintContent.Children.Add(new TextBlock
            {
                Text = Strings.Get(text),
                Style = Theme.Get<Style>("Text.Caption"),
                Foreground = Theme.Brush("Brush.Text.Secondary"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, action == "Esc" ? 0 : 16, 0),
            });
        }

        /// <summary>The frozen monitor, one image pixel per screen pixel.</summary>
        private sealed class PictureLayer : FrameworkElement
        {
            private double _scale = 1;

            public PictureLayer()
            {
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
                IsHitTestVisible = false;
            }

            public BitmapSource Image { get; private set; }

            public void Load(BitmapSource image, double scale)
            {
                Image = image;
                _scale = scale;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (Image != null)
                {
                    dc.DrawImage(Image, new Rect(0, 0, Image.PixelWidth / _scale, Image.PixelHeight / _scale));
                }
            }
        }

        /// <summary>
        /// The area, not dimmed: the picture again, over the dimmed one, so a movement paints only the area and not the
        /// whole monitor. It glides between targets, and its frame goes along.
        /// </summary>
        private sealed class OpenLayer : FrameworkElement
        {
            private static readonly DependencyProperty HoleProperty = DependencyProperty.Register(
                "Hole", typeof(Rect), typeof(OpenLayer), new FrameworkPropertyMetadata(new Rect(), FrameworkPropertyMetadataOptions.AffectsRender));

            private readonly DrawingVisual _marks;
            private BitmapSource _image;
            private PixelRect _bounds;
            private double _scale = 1;

            /// <param name="marks">Where the frame is drawn: it fades in, the area does not.</param>
            public OpenLayer(DrawingVisual marks)
            {
                _marks = marks;
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
                IsHitTestVisible = false;
            }

            public void Load(BitmapSource image, PixelRect bounds, double scale)
            {
                _image = image;
                _bounds = bounds;
                _scale = scale;
                BeginAnimation(HoleProperty, null);
                SetValue(HoleProperty, new Rect());
                InvalidateVisual();
            }

            public void Show(PixelRect area, bool glide)
            {
                var target = area.IsEmpty ? new Rect() : new Rect(area.Left, area.Top, area.Width, area.Height);
                if (!glide)
                {
                    BeginAnimation(HoleProperty, null);
                    SetValue(HoleProperty, target);
                    return;
                }
                BeginAnimation(HoleProperty, new RectAnimation(target, Theme.Duration("Motion.Fast")) { EasingFunction = Theme.Ease("Ease.Out") });
            }

            protected override void OnRender(DrawingContext dc)
            {
                using (DrawingContext marks = _marks.RenderOpen())
                {
                    var hole = (Rect)GetValue(HoleProperty);
                    if (_image == null || hole.Width <= 0 || hole.Height <= 0)
                    {
                        return;
                    }
                    var all = new Rect(0, 0, _bounds.Width / _scale, _bounds.Height / _scale);
                    var local = new Rect((hole.X - _bounds.Left) / _scale, (hole.Y - _bounds.Top) / _scale, hole.Width / _scale, hole.Height / _scale);
                    Rect open = Rect.Intersect(local, all);
                    if (open.IsEmpty || open.Width <= 0 || open.Height <= 0)
                    {
                        return;
                    }
                    var clip = new RectangleGeometry(open);
                    clip.Freeze();
                    dc.PushClip(clip);
                    dc.DrawImage(_image, all);
                    dc.Pop();
                    CornerMarks.DrawFrame(marks, local, all);
                }
            }
        }

        /// <summary>One visual, as an element that can fade.</summary>
        private sealed class VisualHost : FrameworkElement
        {
            public VisualHost()
            {
                IsHitTestVisible = false;
                AddVisualChild(Visual);
            }

            public DrawingVisual Visual { get; } = new DrawingVisual();

            protected override int VisualChildrenCount => 1;

            protected override Visual GetVisualChild(int index) => Visual;
        }
    }
}
