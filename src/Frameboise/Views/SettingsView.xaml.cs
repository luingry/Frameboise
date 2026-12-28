using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Recording;

namespace Frameboise.Views
{
    /// <summary>The Settings tab. Every control writes its setting at once; <see cref="Load"/> is the only way back.</summary>
    public partial class SettingsView
    {
        private readonly CaptureController _controller;
        private readonly List<ShortcutRow> _rows = new List<ShortcutRow>();
        private bool _loading;

        public SettingsView(CaptureController controller)
        {
            _controller = controller;
            Resources.MergedDictionaries.Add(Ui.Theme.Resources);
            InitializeComponent();
            foreach (ShortcutSlot slot in ShortcutSlot.All)
            {
                var row = new ShortcutRow(controller, slot);
                _rows.Add(row);
                (slot.Tool.HasValue ? ToolShortcuts : Shortcuts).Children.Add(row);
            }

            Bind(Recognize, (s, on) => s.RecognizeElements = on);
            Bind(CloseAfterCopy, (s, on) => s.CloseAfterCopy = on);
            Bind(AutoSave, (s, on) => s.AutoSave = on);
            Bind(Pointer, (s, on) => s.ShowPointer = on);
            Bind(Countdown, (s, on) => s.Countdown = on);
            Bind(Hevc, (s, on) => s.Hevc = on);
            Bind(SystemSound, (s, on) => s.SystemSound = on);
            Bind(Microphone, (s, on) => s.Microphone = on);
            Bind(GifOriginal, (s, on) => s.GifOriginalSize = on);
            Bind(GifDither, (s, on) => s.GifDithering = on);
            Pick(GamesArea, s => s.Games = GameMode.ChooseArea);
            Pick(GamesWhole, s => s.Games = GameMode.WholeScreen);
            Pick(Rate30, s => s.VideoRate = 30);
            Pick(Rate60, s => s.VideoRate = 60);
            Pick(Balanced, s => s.Quality = RecordingQuality.Balanced);
            Pick(High, s => s.Quality = RecordingQuality.High);
            Pick(Gif10, s => s.GifRate = 10);
            Pick(Gif20, s => s.GifRate = 20);
            Pick(Gif25, s => s.GifRate = 25);
            FolderChoose.Click += (s, e) => ChooseFolder();
            FolderReset.Click += (s, e) => SetFolder(null);
            string log = Diagnostics.LogPath;
            Help.Visibility = log == null ? Visibility.Collapsed : Visibility.Visible;
            ShowLog.Click += (s, e) => Launcher.ShowInFolder(log);

            Load(controller.Settings.Current);
            controller.Settings.Changed += Load;
            controller.StatusChanged += () => _rows.ForEach(r => r.Refresh());
            Dispatcher.BeginInvoke(new Action(ShowCapabilities), DispatcherPriority.ContextIdle);
        }

        internal IReadOnlyList<ShortcutRow> ShortcutRows => _rows;

        private void Load(FrameboiseSettings s)
        {
            _loading = true;
            Recognize.IsChecked = s.RecognizeElements;
            CloseAfterCopy.IsChecked = s.CloseAfterCopy;
            GamesArea.IsChecked = s.Games == GameMode.ChooseArea;
            GamesWhole.IsChecked = s.Games == GameMode.WholeScreen;
            Folder.Text = s.EffectiveSaveFolder;
            Folder.ToolTip = s.EffectiveSaveFolder;
            AutoSave.IsChecked = s.AutoSave;
            FolderReset.Visibility = string.IsNullOrEmpty(s.SaveFolder) ? Visibility.Collapsed : Visibility.Visible;
            Pointer.IsChecked = s.ShowPointer;
            Countdown.IsChecked = s.Countdown;
            Rate30.IsChecked = s.VideoRate == 30;
            Rate60.IsChecked = s.VideoRate == 60;
            Balanced.IsChecked = s.Quality == RecordingQuality.Balanced;
            High.IsChecked = s.Quality == RecordingQuality.High;
            Hevc.IsChecked = s.Hevc;
            SystemSound.IsChecked = s.SystemSound;
            Microphone.IsChecked = s.Microphone;
            Gif10.IsChecked = s.GifRate == 10;
            Gif20.IsChecked = s.GifRate == 20;
            Gif25.IsChecked = s.GifRate == 25;
            GifOriginal.IsChecked = s.GifOriginalSize;
            GifDither.IsChecked = s.GifDithering;
            _rows.ForEach(r => r.Refresh()); // one row may have taken the shortcut of another
            _loading = false;
        }

        /// <summary>HEVC is offered only where the graphics card encodes it.</summary>
        private async void ShowCapabilities()
        {
            EngineEvent found = await _controller.CapabilitiesAsync();
            Hevc.Visibility = found != null && found.HevcHardware ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Bind(CheckBox box, Action<FrameboiseSettings, bool> set)
        {
            RoutedEventHandler changed = (s, e) => Write(x => set(x, box.IsChecked == true));
            box.Checked += changed;
            box.Unchecked += changed;
        }

        private void Pick(ToggleButton button, Action<FrameboiseSettings> set) => button.Checked += (s, e) => Write(set);

        private void Write(Action<FrameboiseSettings> change)
        {
            if (!_loading)
            {
                _controller.Settings.Update(change);
            }
        }

        private void ChooseFolder()
        {
            Window window = Window.GetWindow(this);
            string folder = FolderPicker.Pick(window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle, Strings.Get("Settings.Folder.Title"), _controller.Settings.Current.EffectiveSaveFolder);
            if (folder != null)
            {
                SetFolder(folder);
            }
        }

        /// <summary>The save dialog starts there too, instead of at the last place used.</summary>
        private void SetFolder(string folder) => _controller.Settings.Update(s =>
        {
            s.SaveFolder = folder;
            s.ImageFolder = null;
        });
    }
}
