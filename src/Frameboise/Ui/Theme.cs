using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Frameboise.Ui
{
    /// <summary>The module's resource layer (Theme/Frameboise.xaml), parsed once. Code reads tokens through here.</summary>
    public static class Theme
    {
        private static ResourceDictionary _resources;

        public static ResourceDictionary Resources =>
            _resources ?? (_resources = new ResourceDictionary { Source = new Uri("/Frameboise.Module;component/Theme/Frameboise.xaml", UriKind.Relative) });

        public static T Get<T>(string key) => (T)Resources[key];

        public static double Number(string key) => Get<double>(key);

        public static Brush Brush(string key) => Get<Brush>(key);

        public static Color Color(string key) => Get<Color>(key);

        /// <summary>Whether Windows animates. Tests answer for it, to see both.</summary>
        internal static Func<bool> Animates { get; set; } = () => SystemParameters.ClientAreaAnimation;

        /// <summary>Token duration, or zero when Windows animations are turned off (accessibility).</summary>
        public static Duration Duration(string key) =>
            Animates() ? Get<Duration>(key) : new Duration(TimeSpan.Zero);

        public static IEasingFunction Ease(string key) => Get<IEasingFunction>(key);

        /// <summary>Fades to a value from wherever the opacity is now.</summary>
        public static void Fade(UIElement element, double to, string duration = "Motion.Normal", Action then = null)
        {
            Duration time = Duration(duration);
            if (time.TimeSpan == TimeSpan.Zero)
            {
                // No clock: WPF does not always report the end of one that takes no time, and something may wait for it.
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = to;
                if (then != null)
                {
                    element.Dispatcher.BeginInvoke(then);
                }
                return;
            }
            var fade = new DoubleAnimation(to, time) { EasingFunction = Ease("Ease.Out") };
            if (then != null)
            {
                fade.Completed += (s, e) => then();
            }
            element.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        }

        /// <summary>Moves a position to a value from wherever it is now.</summary>
        public static void Glide(UIElement element, DependencyProperty property, double to) =>
            element.BeginAnimation(property, new DoubleAnimation(to, Duration("Motion.Normal")) { EasingFunction = Ease("Ease.Out") }, HandoffBehavior.SnapshotAndReplace);

        /// <summary>A message that shows at once, stays and fades: one animation, no timer.</summary>
        public static void Flash(UIElement element, string duration, Action then = null)
        {
            // Not shortened with animations off: this is how long the message can be read.
            TimeSpan total = Get<Duration>(duration).TimeSpan;
            TimeSpan fade = Duration("Motion.Normal").TimeSpan;
            var keys = new DoubleAnimationUsingKeyFrames { Duration = total + fade };
            keys.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(Duration("Motion.Fast").TimeSpan)));
            keys.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(total)));
            keys.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(total + fade)));
            if (then != null)
            {
                keys.Completed += (s, e) => then();
            }
            element.BeginAnimation(UIElement.OpacityProperty, keys, HandoffBehavior.SnapshotAndReplace);
        }

        /// <summary>Fades in while rising a few pixels: cards, pills and popups arriving.</summary>
        public static void Enter(FrameworkElement element, double rise = 8)
        {
            var shift = new TranslateTransform(0, rise);
            element.RenderTransform = shift;
            element.Opacity = 0;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Duration("Motion.Normal")) { EasingFunction = Ease("Ease.Out") });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, Duration("Motion.Slow")) { EasingFunction = Ease("Ease.Emphasized") });
        }
    }
}
