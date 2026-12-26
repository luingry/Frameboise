using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Frameboise.Ui
{
    /// <summary>Lookup for the icon set (Theme/Icons.xaml).</summary>
    public static class Icons
    {
        private static readonly Dictionary<string, Geometry> Cache = new Dictionary<string, Geometry>(StringComparer.Ordinal);
        private static ResourceDictionary _dictionary;

        public static Geometry Get(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return Geometry.Empty;
            }
            if (Cache.TryGetValue(key, out Geometry cached))
            {
                return cached;
            }
            if (_dictionary == null)
            {
                _dictionary = new ResourceDictionary { Source = new Uri("/Frameboise.Module;component/Theme/Icons.xaml", UriKind.Relative) };
            }
            return Cache[key] = _dictionary[key] as Geometry ?? Geometry.Empty;
        }
    }

    /// <summary>One icon of the set: a 24-grid stroke scaled to the element, in the inherited text color.</summary>
    public sealed class IconView : FrameworkElement
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon), typeof(string), typeof(IconView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        // Shares the text color property, so an icon inside a button follows the button's foreground.
        public static readonly DependencyProperty ForegroundProperty = System.Windows.Documents.TextElement.ForegroundProperty.AddOwner(
            typeof(IconView), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

        public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
            nameof(StrokeThickness), typeof(double), typeof(IconView), new FrameworkPropertyMetadata(1.8, FrameworkPropertyMetadataOptions.AffectsRender));

        public IconView()
        {
            Width = 20;
            Height = 20;
            IsHitTestVisible = false;
        }

        public string Icon
        {
            get => (string)GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public double StrokeThickness
        {
            get => (double)GetValue(StrokeThicknessProperty);
            set => SetValue(StrokeThicknessProperty, value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            Geometry data = Icons.Get(Icon);
            if (data.IsEmpty())
            {
                return;
            }
            var pen = new Pen(Foreground, StrokeThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (Foreground == null || Foreground.IsFrozen)
            {
                pen.Freeze();
            }
            double scale = Math.Min(ActualWidth, ActualHeight) / 24.0;
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(null, pen, data);
            dc.Pop();
        }
    }
}
