using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Native;
using Frameboise.Ui;
using SwissTechKnife.Sdk;
using SdkUi = SwissTechKnife.Sdk.Ui;

namespace Frameboise.App
{
    /// <summary>
    /// What SwissTechKnife does for the module, for one module: its context, window, notification-area icon and messages.
    /// Idle, it adds one invisible window. UI thread only.
    /// </summary>
    internal sealed class StandaloneHost : IModuleContext, IShellOptions, IDisposable
    {
        public const string English = "en";
        public const string Portuguese = "pt-BR";

        private readonly HostSettings _settings;
        private readonly string _trayTitle;
        private readonly ContextMenu _menu = new ContextMenu();
        private FrameboiseModule _module;
        private MainWindow _window;
        private TrayIcon _tray;
        private Notice _notice;
        private bool _languagePending;
        private bool _leaving;

        /// <param name="home">The app's folder. Inside, the same layout as SwissTechKnife's: settings.json and data\&lt;module&gt;.</param>
        public StandaloneHost(string home, string trayTitle, IModuleLog log)
        {
            Log = log;
            _trayTitle = trayTitle;
            DataDirectory = Path.Combine(home, "data", ModuleId);
            _settings = new HostSettings(home);
        }

        // ═══ IModuleContext ═══

        public string ModuleId => "frameboise";

        public Version ModuleVersion => typeof(FrameboiseModule).Assembly.GetName().Version;

        public Version HostVersion => typeof(StandaloneHost).Assembly.GetName().Version;

        public string InstallDirectory => AppDomain.CurrentDomain.BaseDirectory;

        public string DataDirectory { get; }

        public Dispatcher Dispatcher { get; } = Dispatcher.CurrentDispatcher;

        public IModuleLog Log { get; }

        public void ShowModulePage() => ShowWindow();

        /// <summary>A line at the bottom of the screen in use, left out of captures. Never over a game.</summary>
        public void Notify(string message, NotificationKind kind = NotificationKind.Info)
        {
            _notice?.CloseNow();
            if (FullscreenState.GameMonitor() != null)
            {
                Log.Info("Not shown over a game: " + kind);
                return;
            }
            MonitorInfo monitor = MonitorInfo.AtCursor();
            if (monitor == null)
            {
                return;
            }
            PixelRect work = monitor.Work;
            _notice = new Notice(message, kind, new PixelRect(work.Left, work.Bottom, work.Width, 0), monitor, hideFromCapture: true);
            _notice.Closed += n => _notice = _notice == n ? null : _notice;
        }

        // ═══ IShellOptions ═══

        public string Language
        {
            get => _settings.Current.Language ?? LanguageOf(CultureInfo.CurrentUICulture);
            set
            {
                if (value == Language)
                {
                    _languagePending = false; // changed back before it was applied
                    return;
                }
                _settings.Update(s => s.Language = value);
                _languagePending = true;
                if (_module.Controller.IsInUse)
                {
                    Notify(Strings.Get("App.Language.Later"));
                    return;
                }
                // After the click is over: the control that was clicked goes away.
                Dispatcher.BeginInvoke(new Action(ApplyLanguage), DispatcherPriority.Background);
            }
        }

        public bool KeepRunning
        {
            get => _settings.Current.KeepRunning;
            set => _settings.Update(s => s.KeepRunning = value);
        }

        public bool StartWithWindows
        {
            get => StartupRegistration.IsEnabled;
            set => StartupRegistration.Set(value, Log);
        }

        /// <summary>Portuguese where Windows is in Portuguese, English anywhere else.</summary>
        internal static string LanguageOf(CultureInfo windows) => windows.TwoLetterISOLanguageName == "pt" ? Portuguese : English;

        // ═══ Life ═══

        public void Start(bool showWindow)
        {
            _settings.Load(); // a few bytes, and the first text depends on it
            StartModule();
            _tray = new TrayIcon(_trayTitle);
            _tray.Opened += ShowWindow;
            _tray.MenuRequested += ShowMenu;
            _tray.CloseRequested += Exit;
            if (showWindow)
            {
                ShowWindow();
            }
        }

        /// <summary>Before the application closes the windows by itself, which would cut a recording short.</summary>
        public void Dispose()
        {
            if (_leaving)
            {
                return;
            }
            _leaving = true;
            _menu.IsOpen = false;
            _window?.Close();
            StopModule(); // a recording in progress is finished here
            _notice?.CloseNow();
            _tray?.Dispose();
            _settings.Flush();
        }

        private void StartModule()
        {
            _module = new FrameboiseModule();
            _module.Initialize(this);
            Strings.SetLanguage(Language); // the module reads the file, which may not have the last choice yet
            _module.Start();
        }

        private void StopModule()
        {
            _module?.Stop();
            _module?.Dispose();
            _module = null;
        }

        /// <summary>Texts are read when something is created, so everything is created again. Waits for open captures and recordings.</summary>
        private void ApplyLanguage()
        {
            if (!_languagePending || _leaving || _module.Controller.IsInUse)
            {
                return;
            }
            _languagePending = false;
            StopModule();
            StartModule();
            if (_window != null)
            {
                _window.View = new ShellView(_module, this) { IsOnSettings = _window.View.IsOnSettings };
            }
        }

        private void ShowWindow()
        {
            if (_leaving)
            {
                return;
            }
            if (_window == null)
            {
                _window = new MainWindow(_settings) { HideOnClose = HideOnClose, View = new ShellView(_module, this) };
                _window.Activated += (s, e) => ApplyLanguage();
            }
            _window.BringToFront();
        }

        private bool HideOnClose()
        {
            if (_leaving)
            {
                return false;
            }
            if (!KeepRunning)
            {
                Dispatcher.BeginInvoke(new Action(Exit));
                return false;
            }
            if (!_settings.Current.HintShown)
            {
                _settings.Update(s => s.HintShown = true);
                Notify(Strings.Get("App.StillRunning"));
            }
            return true;
        }

        private void Exit()
        {
            Dispose();
            Application.Current.Shutdown();
        }

        private void ShowMenu()
        {
            _menu.Items.Clear();
            _menu.Items.Add(Item(Strings.Get("App.Open"), 0xE8A7, ShowWindow));
            _menu.Items.Add(new Separator());
            foreach (Control item in _module.CreateTrayMenuItems())
            {
                _menu.Items.Add(item);
            }
            _menu.Items.Add(new Separator());
            _menu.Items.Add(Item(Strings.Get("App.Exit"), 0xE7E8, Exit));
            _menu.Placement = PlacementMode.MousePoint;
            _menu.IsOpen = true;
            // Without the focus, a click somewhere else would not close it.
            if (PresentationSource.FromVisual(_menu) is HwndSource source)
            {
                NativeMethods.SetForegroundWindow(source.Handle);
            }
        }

        private static MenuItem Item(string text, int glyph, Action action)
        {
            var item = new MenuItem { Header = text };
            SdkUi.SetIcon(item, char.ConvertFromUtf32(glyph));
            item.Click += (s, e) => action();
            return item;
        }
    }
}
