using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Frameboise.Native;

namespace Frameboise.App
{
    /// <summary>The app's one window: custom chrome around a <see cref="ShellView"/>. Closing it hides it, unless the app is leaving.</summary>
    internal sealed class MainWindow : Window
    {
        private const int RoundCorners = 2;
        private const double ResizeEdge = 6;
        private const double MaximizedOverhang = 4; // what WindowChrome adds to the frame Windows reports

        private readonly HostSettings _settings;
        private ShellView _view;

        public MainWindow(HostSettings settings)
        {
            _settings = settings;
            Title = "Frameboise";
            Width = 940;
            Height = 780;
            MinWidth = 640;
            MinHeight = 480;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Background = (Brush)FindResource("Brush.Canvas");
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = (double)FindResource("Size.TitleBar"),
                ResizeBorderThickness = new Thickness(ResizeEdge),
                GlassFrameThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
            RestorePlacement();
            SourceInitialized += (s, e) => PaintFrame();
            StateChanged += (s, e) => FitState();
            IsVisibleChanged += (s, e) => TellPage();
        }

        /// <summary>Asked when the user closes the window: true keeps the app running.</summary>
        public Func<bool> HideOnClose { get; set; }

        public ShellView View
        {
            get => _view;
            set
            {
                _view?.Home.OnViewHidden();
                _view = value;
                _view.MinimizeRequested += () => WindowState = WindowState.Minimized;
                _view.MaximizeRequested += () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                _view.CloseRequested += Close;
                Content = _view;
                FitState();
                TellPage();
            }
        }

        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Show();
            Activate();
            NativeMethods.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (!bounds.IsEmpty)
            {
                _settings.Update(s => s.Window = new WindowPlacement { Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height, Maximized = WindowState == WindowState.Maximized });
            }
            if (HideOnClose?.Invoke() == true)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }

        /// <summary>The page refreshes its list of recordings only while somebody can see it.</summary>
        private void TellPage()
        {
            if (IsVisible)
            {
                _view?.Home.OnViewShown();
            }
            else
            {
                _view?.Home.OnViewHidden();
            }
        }

        private void PaintFrame()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Color canvas = (Color)FindResource("Color.Canvas");
            int dark = 1, corners = RoundCorners, border = canvas.R | canvas.G << 8 | canvas.B << 16;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }

        /// <summary>A maximized window with custom chrome hangs over the monitor by its resize frame.</summary>
        private void FitState()
        {
            bool maximized = WindowState == WindowState.Maximized;
            Thickness frame = SystemParameters.WindowResizeBorderThickness;
            if (_view != null)
            {
                _view.Margin = maximized ? new Thickness(frame.Left + MaximizedOverhang, frame.Top + MaximizedOverhang, frame.Right + MaximizedOverhang, frame.Bottom + MaximizedOverhang) : new Thickness(0);
                _view.ShowMaximized(maximized);
            }
        }

        private void RestorePlacement()
        {
            WindowPlacement placement = _settings.Current.Window;
            if (placement == null || !(placement.Width >= MinWidth) || !(placement.Height >= MinHeight))
            {
                return;
            }
            // Only where its title bar can still be reached: a monitor may be gone.
            var title = new Rect(placement.Left, placement.Top, placement.Width, (double)FindResource("Size.TitleBar"));
            title.Intersect(new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight));
            if (title.IsEmpty || title.Width < MinWidth / 4 || title.Height < 1)
            {
                return;
            }
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = placement.Left;
            Top = placement.Top;
            Width = placement.Width;
            Height = placement.Height;
            if (placement.Maximized)
            {
                WindowState = WindowState.Maximized;
            }
        }
    }
}
