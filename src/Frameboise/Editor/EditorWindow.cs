using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Recording;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>A screenshot on its way to the editor: everything on the monitors it touches, and the area chosen.</summary>
    internal sealed class Shot
    {
        public Shot(BitmapSource image, PixelRect bounds, PixelRect area, IEnumerable<MonitorInfo> monitors, DateTime taken)
        {
            Image = image;
            Bounds = bounds;
            Area = area;
            Monitors = monitors.Where(m => !m.Bounds.Intersect(bounds).IsEmpty).ToList();
            Taken = taken;
            Window = bounds;
        }

        /// <summary>A picture that is not on the screen as such: what an area scrolled through.</summary>
        public static Shot Tall(BitmapSource image, PixelRect area, MonitorInfo monitor, DateTime taken)
        {
            var whole = new PixelRect(area.Left, area.Top, image.PixelWidth, image.PixelHeight);
            return new Shot(image, whole, whole, new[] { monitor }, taken) { Window = monitor.Bounds, IsTall = true };
        }

        /// <summary>The part of the desktop the editor covers.</summary>
        public PixelRect Window { get; private set; }

        public bool IsTall { get; private set; }

        public BitmapSource Image { get; }

        /// <summary>Where the image is on the desktop.</summary>
        public PixelRect Bounds { get; }

        /// <summary>The captured area on the desktop.</summary>
        public PixelRect Area { get; }

        /// <summary>The monitors the image shows.</summary>
        public IReadOnlyList<MonitorInfo> Monitors { get; }

        public DateTime Taken { get; }
    }

    /// <summary>
    /// The editor over the screen: the captured area cut out, sliding from where it was taken to the center, with the controls floating
    /// next to it and the live desktop around. Also copy, save and the question before losing edits.
    /// </summary>
    internal sealed class EditorWindow : ScreenWindow
    {
        private readonly SettingsStore _settings;
        private readonly IntPtr _clipboardOwner;
        private readonly Shot _shot;
        private readonly EditorController _controller;
        private readonly EditorView _view;
        private bool _arrived;
        private bool _closeForSure;
        private bool _inDialog;
        private bool _saving;
        private bool _reading;
        private bool _rightDown;     // the right button went down here
        private readonly Engine _engine;

        /// <param name="clipboardOwner">A window that outlives this one, so the copied image survives closing.</param>
        /// <param name="engine">What reads the text of the picture.</param>
        public EditorWindow(Shot shot, SettingsStore settings, IntPtr clipboardOwner, Engine engine)
            : base(inTaskbar: true, transparent: true)
        {
            _settings = settings;
            _clipboardOwner = clipboardOwner;
            _shot = shot;
            _engine = engine;
            _controller = new EditorController(
                EditorState.For(shot.Image).WithCrop(shot.Area.Offset(-shot.Bounds.Left, -shot.Bounds.Top)), settings.Current.Tools);
            _view = new EditorView(_controller, settings.Current.RecentColors);
            UseLayoutRounding = true;
            Icon = AppIcon();
            Content = _view;
            _view.CopyRequested += () => _ = CopyAsync();
            _view.TextRequested += () => _ = CopyTextAsync();
            _view.SaveRequested += choose => _ = SaveAsync(choose);
            _view.CloseAnswered += OnCloseAnswered;
            _view.CloseRequested += Close;
            _view.SetSaveTip(settings.Current.AutoSave ? Strings.Format("Edit.Save.Tip.Auto", settings.Current.EffectiveSaveFolder) : Strings.Get("Edit.Save.Tip"));
        }

        /// <summary>Saved to this path, and the editor closed.</summary>
        public event Action<string> SavedAndClosed;

        public bool IsDirty => _controller.IsDirty || _view.Surface.IsTyping;

        /// <summary>It had the focus when it closed, so somebody should get it back.</summary>
        public bool ClosedWhileActive { get; private set; }

        /// <param name="painted">Called once it is on the screen, over the very pixels it was taken from.</param>
        public void Open(Action painted)
        {
            _view.Surface.Canvas.Hold(inPlace: !_shot.IsTall);
            Cover(_shot.Window, painted);
        }

        /// <summary>Closes without asking: the module is stopping, or there is nothing to lose.</summary>
        public void CloseNow()
        {
            _closeForSure = true;
            Close();
        }

        /// <summary>Comes to the front, as after a click on it.</summary>
        public void BringForward()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
            if (!_view.IsQuestionOpen)
            {
                _view.Surface.Canvas.Focus();
            }
        }

        protected override void OnScale(double scale)
        {
            Rect[] screens = _shot.Monitors.Select(m => Scaled(m.Bounds.Offset(-_shot.Window.Left, -_shot.Window.Top), scale)).ToArray();
            if (_shot.IsTall)
            {
                _view.SetScreens(screens);
                PixelRect screen = _shot.Monitors[0].Work.Offset(-_shot.Window.Left, -_shot.Window.Top);
                _view.Surface.Canvas.ShowWhole(Scaled(screen, scale), new Point((_shot.Area.Left - _shot.Window.Left) / scale, (_shot.Area.Top - _shot.Window.Top) / scale));
            }
            else if (!_arrived)
            {
                _view.Surface.Canvas.Hold(inPlace: true); // the scale was not known before
                _view.SetScreens(Scaled(new PixelRect(0, 0, _shot.Window.Width, _shot.Window.Height), scale), screens);
            }
            else
            {
                _view.SetScreens(screens);
            }
        }

        protected override void OnPainted()
        {
            _arrived = true;
            _view.Surface.Canvas.Arrive();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.LeftShift || key == Key.RightShift || key == Key.LeftAlt || key == Key.RightAlt)
            {
                _controller.ModifiersChanged(Keyboard.Modifiers);
                e.Handled = key == Key.LeftAlt; // a lone Alt would move the focus to a menu that does not exist
            }
            else if (_view.HandleKey(key, Keyboard.Modifiers, NativeMethods.CharacterOf(KeyInterop.VirtualKeyFromKey(key))))
            {
                e.Handled = true;
            }
            else if (key == Key.Escape && !_view.IsQuestionOpen && !_view.Surface.IsTyping)
            {
                e.Handled = true;
                Close();
            }
            base.OnPreviewKeyDown(e);
        }

        protected override void OnPreviewKeyUp(KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            _view.HandleKeyUp(key);
            if (key == Key.LeftShift || key == Key.RightShift || key == Key.LeftAlt || key == Key.RightAlt)
            {
                _controller.ModifiersChanged(Keyboard.Modifiers);
            }
            base.OnPreviewKeyUp(e);
        }

        protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
        {
            // In the middle of a drag it is a slip of the finger, not a decision.
            _rightDown = e.LeftButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released;
            e.Handled = true;
            base.OnPreviewMouseRightButtonDown(e);
        }

        /// <summary>
        /// A right click anywhere discards the capture, edits included and without asking. On release: closing on the
        /// press would leave the release to the application below, which would open its menu.
        /// </summary>
        protected override void OnPreviewMouseRightButtonUp(MouseButtonEventArgs e)
        {
            bool click = _rightDown;
            _rightDown = false;
            e.Handled = true;
            base.OnPreviewMouseRightButtonUp(e);
            if (click)
            {
                CloseNow();
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            _view.SetActive(true);
            Restack(NativeMethods.HWND_TOPMOST);
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            _view.HandleKeyUp(Key.Space); // its release goes to another window
            _view.SetActive(false);
            if (!_inDialog)
            {
                Dispatcher.BeginInvoke(new Action(StepBack), DispatcherPriority.Background);
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            _view.Surface.CommitText();
            if (!_closeForSure && _controller.IsDirty)
            {
                e.Cancel = true;
                if (!_view.IsQuestionOpen)
                {
                    _view.AskBeforeClosing();
                }
            }
            ClosedWhileActive = IsActive;
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _settings.Update(s =>
            {
                s.Tools = _controller.Styles.ToArray();
                s.RecentColors = _view.RecentColors.ToArray();
            });
            Content = null; // the picture is large: do not wait for the window's own collection
        }

        /// <summary>
        /// Another application came forward. The capture stays pinned over it, unless that would hide the application: a
        /// picture as large as a monitor, the open question, or a full-screen game. Then it goes right behind, edits and all.
        /// </summary>
        private void StepBack()
        {
            if (IsActive || !IsVisible || !(_view.IsQuestionOpen || _view.CoversScreen || FullscreenState.GameMonitor() != null))
            {
                return;
            }
            IntPtr front = NativeMethods.GetForegroundWindow();
            Restack(NativeMethods.HWND_NOTOPMOST); // above every normal window, the one that came forward included
            if (front != IntPtr.Zero && front != Handle && !NativeMethods.IsTopmost(front))
            {
                Restack(front);
            }
        }

        private void Restack(IntPtr after) => NativeMethods.SetWindowPos(Handle, after, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        private static Rect Scaled(PixelRect r, double scale) => new Rect(r.Left / scale, r.Top / scale, r.Width / scale, r.Height / scale);

        private static BitmapSource AppIcon()
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawImage(Theme.Get<ImageSource>("Brand.Logo"), new Rect(0, 0, 64, 64));
            }
            var icon = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            icon.Render(visual);
            icon.Freeze();
            return icon;
        }

        // ═══ Copy and save ═══

        private async Task<bool> CopyAsync()
        {
            try
            {
                long start = Diagnostics.Now();
                BitmapSource image = await _view.ExportAsync(out EditorState state);
                await ClipboardWriter.SetImageAsync(_clipboardOwner, image);
                Diagnostics.Trace("copied", start);
                _controller.MarkClean(state);
                if (_settings.Current.CloseAfterCopy)
                {
                    CloseNow();
                    return true;
                }
                _view.ShowMessage(Strings.Get("Message.Copied"));
                return true;
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Copy failed", ex);
                _view.ShowMessage(Strings.Get("Message.CopyFailed"), ok: false);
                return false;
            }
        }

        /// <summary>The editor stays open: the picture itself was not copied.</summary>
        private async Task CopyTextAsync()
        {
            if (_reading)
            {
                return;
            }
            _reading = true;
            _view.SetReading(true);
            try
            {
                Tuple<BitmapSource, PixelRect> picture = await _view.ForReadingAsync();
                TextCopy copy = await TextCopy.RunAsync(_engine, _clipboardOwner, picture.Item1, picture.Item2);
                _view.ShowMessage(copy.Message, copy.IsCopied);
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Copying the text failed", ex);
                _view.ShowMessage(Strings.Get("Text.Failed"), ok: false);
            }
            finally
            {
                _reading = false;
                _view.SetReading(false);
            }
        }

        /// <param name="choose">Ask where, even when files are saved automatically.</param>
        private async Task SaveAsync(bool choose)
        {
            if (_saving)
            {
                return;
            }
            FrameboiseSettings settings = _settings.Current;
            string path = null;
            if (choose || !settings.AutoSave)
            {
                path = AskWhere(settings);
                if (path == null)
                {
                    return;
                }
            }
            _saving = true;
            _view.SetSaving(true);
            try
            {
                long start = Diagnostics.Now();
                BitmapSource image = await _view.ExportAsync(out EditorState state);
                if (path != null)
                {
                    await ImageFile.SaveAsync(image, path);
                    _settings.Update(s => s.ImageFolder = Path.GetDirectoryName(path));
                }
                else
                {
                    path = await ImageFile.SaveNewAsync(image, settings.EffectiveSaveFolder, ImageFile.NameFor(_shot.Taken));
                }
                Diagnostics.Trace("saved", start);
                _controller.MarkClean(state);
                if (_settings.Current.CloseAfterCopy)
                {
                    CloseNow();
                    SavedAndClosed?.Invoke(path);
                    return;
                }
                _view.ShowMessage(Strings.Format("Message.Saved", Path.GetFileName(path)));
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Save failed", ex);
                _view.ShowMessage(Strings.Format("Message.SaveFailed", ex.Message), ok: false);
            }
            finally
            {
                _saving = false;
                _view.SetSaving(false);
            }
        }

        private string AskWhere(FrameboiseSettings settings)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Strings.Get("Save.Title"),
                FileName = ImageFile.NameFor(_shot.Taken),
                Filter = Strings.Get("Save.Png") + "|*.png|" + Strings.Get("Save.Jpeg") + "|*.jpg",
                DefaultExt = ".png",
                AddExtension = true,
                InitialDirectory = settings.EffectiveImageFolder,
            };
            _inDialog = true;
            try
            {
                return dialog.ShowDialog(this) == true ? dialog.FileName : null;
            }
            finally
            {
                _inDialog = false;
                if (!IsActive)
                {
                    StepBack();
                }
            }
        }

        private async void OnCloseAnswered(bool copy)
        {
            if (copy && !await CopyAsync())
            {
                _view.HideQuestion();
                return;
            }
            CloseNow();
        }
    }
}
