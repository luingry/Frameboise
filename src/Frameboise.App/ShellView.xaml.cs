using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Frameboise.Core;
using Frameboise.Ui;
using Frameboise.Views;
using SdkUi = SwissTechKnife.Sdk.Ui;

namespace Frameboise.App
{
    /// <summary>The options that belong to the app and not to the module.</summary>
    internal interface IShellOptions
    {
        /// <summary>"en" or "pt-BR". Setting it creates the view again.</summary>
        string Language { get; set; }

        bool KeepRunning { get; set; }

        bool StartWithWindows { get; set; }
    }

    /// <summary>The module's page and its settings, under a title bar.</summary>
    public partial class ShellView
    {
        private readonly FrameboiseModule _module;

        internal ShellView(FrameboiseModule module, IShellOptions options)
        {
            _module = module;
            Resources.MergedDictionaries.Add(Theme.Resources);
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Frameboise;component/Theme/Shell.xaml", UriKind.Relative) });
            InitializeComponent();
            Version.Text = typeof(ShellView).Assembly.GetName().Version.ToString(3);
            Home = (HomeView)module.CreateView();
            CapturesPage.Content = Home;
            ShowMaximized(false);

            StartWithWindows.IsChecked = options.StartWithWindows;
            KeepRunning.IsChecked = options.KeepRunning;
            bool portuguese = options.Language == StandaloneHost.Portuguese;
            Portuguese.IsChecked = portuguese;
            English.IsChecked = !portuguese;

            // After the values above: only the user changes an option.
            StartWithWindows.Click += (s, e) =>
            {
                options.StartWithWindows = StartWithWindows.IsChecked == true;
                StartWithWindows.IsChecked = options.StartWithWindows; // Windows may refuse
            };
            KeepRunning.Click += (s, e) => options.KeepRunning = KeepRunning.IsChecked == true;
            English.Checked += (s, e) => options.Language = StandaloneHost.English;
            Portuguese.Checked += (s, e) => options.Language = StandaloneHost.Portuguese;
            CapturesTab.Checked += (s, e) => ShowPage(false);
            SettingsTab.Checked += (s, e) => ShowPage(true);
            MinimizeButton.Click += (s, e) => MinimizeRequested?.Invoke();
            MaximizeButton.Click += (s, e) => MaximizeRequested?.Invoke();
            CloseButton.Click += (s, e) => CloseRequested?.Invoke();
        }

        public event Action MinimizeRequested;

        public event Action MaximizeRequested;

        public event Action CloseRequested;

        internal HomeView Home { get; }

        internal bool IsOnSettings
        {
            get => SettingsTab.IsChecked == true;
            set => (value ? SettingsTab : CapturesTab).IsChecked = true;
        }

        internal void ShowMaximized(bool maximized)
        {
            SdkUi.SetIcon(MaximizeButton, char.ConvertFromUtf32(maximized ? 0xE923 : 0xE922));
            string name = maximized ? Strings.Get("App.Restore") : Strings.Get("App.Maximize");
            MaximizeButton.ToolTip = name;
            AutomationProperties.SetName(MaximizeButton, name);
        }

        private void ShowPage(bool settings)
        {
            if (settings && ModuleSettings.Child == null)
            {
                ModuleSettings.Child = _module.CreateSettingsView(); // on first use: it asks the engine what the graphics card can do
            }
            SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            CapturesPage.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
            var fade = new DoubleAnimation(0, 1, Theme.Duration("Motion.Slow")) { EasingFunction = Theme.Ease("Ease.Emphasized") };
            var rise = new DoubleAnimation((double)FindResource("Shell.PageRise"), 0, Theme.Duration("Motion.Slow")) { EasingFunction = Theme.Ease("Ease.Emphasized") };
            Pages.BeginAnimation(OpacityProperty, fade);
            PagesMove.BeginAnimation(TranslateTransform.YProperty, rise);
        }
    }
}
