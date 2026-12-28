using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Editor;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Overlay;
using Frameboise.Recording;
using Frameboise.Scrolling;
using Frameboise.Ui;
using SwissTechKnife.Sdk;

namespace Frameboise
{
    /// <summary>
    /// Turns shortcuts and commands into captures. UI thread only. Idle, it holds a message-only window and the
    /// picker's hidden windows: no timer, hook or process.
    /// </summary>
    public sealed class CaptureController : IDisposable
    {
        private const int StopTimeoutMs = 3000;
        private const int MenuCloseMs = 180;
        private const int SmallestScroll = 80; // pixels

        private readonly IModuleContext _context;
        private readonly Engine _engine;
        private readonly List<ResultCard> _cards = new List<ResultCard>();
        private readonly List<Action> _afterGame = new List<Action>();
        private readonly MemoryCare _memory;
        private HotkeyWindow _hotkeys;
        private AreaPicker _picker;
        private readonly List<EditorWindow> _editors = new List<EditorWindow>();
        private List<EditorWindow> _aside = new List<EditorWindow>(); // off the screen while a capture is taken
        private EditorWindow _asideActive; // the one of them that had the focus
        private Recorder _recorder;
        private ScrollShot _scroll;
        private Notice _notice;
        private NativeMethods.WinEventProc _foregroundProc;
        private IntPtr _foregroundHook;
        private IntPtr _game;
        private bool _busy;
        private bool _shortcutsSuspended;

        public CaptureController(IModuleContext context, SettingsStore settings)
        {
            _context = context;
            Settings = settings;
            _engine = new Engine(context.InstallDirectory);
            settings.Changed += OnSettingsChanged;
            _memory = new MemoryCare(context.Dispatcher, Unload);
        }

        public SettingsStore Settings { get; }

        public bool IsRecording => _recorder != null;

        /// <summary>Stopping now would lose something: a capture being taken, an open editor, a recording or its card.</summary>
        internal bool IsInUse => _busy || _recorder != null || _editors.Count > 0 || _cards.Count > 0;

        /// <summary>Shortcut states or the recording changed.</summary>
        public event Action StatusChanged;

        /// <summary>A recording appeared, moved or went away.</summary>
        public event Action RecordingsChanged;

        public HotkeyState StateOf(CaptureKind kind) => _hotkeys == null ? HotkeyState.Off : _hotkeys.StateOf(kind);

        internal Task<EngineEvent> CapabilitiesAsync() => _engine.CapabilitiesAsync();

        public void Start()
        {
            if (_hotkeys != null)
            {
                return;
            }
            _hotkeys = new HotkeyWindow();
            _hotkeys.Pressed += Capture;
            RegisterShortcuts();
            _picker = new AreaPicker(_context.Dispatcher, OwnWindows, ShotOrNull);
            _context.Dispatcher.BeginInvoke(new Action(Warm), DispatcherPriority.ApplicationIdle);
        }

        public void Stop()
        {
            _memory.Dispose();
            _recorder?.StopNow(StopTimeoutMs);
            _recorder = null;
            _scroll?.Cancel();
            StopWatchingGame();
            _afterGame.Clear();
            _picker?.Dispose();
            _picker = null;
            _notice?.CloseNow();
            foreach (EditorWindow editor in _editors.ToList())
            {
                editor.CloseNow();
            }
            foreach (ResultCard card in _cards.ToList())
            {
                card.CloseNow();
            }
            _hotkeys?.Dispose();
            _hotkeys = null;
            StatusChanged?.Invoke();
        }

        public void Dispose()
        {
            Stop();
            _engine.Dispose();
            Settings.Changed -= OnSettingsChanged;
        }

        private void Warm()
        {
            if (_picker != null)
            {
                _picker.Warm();
                _memory.Used();
            }
        }

        /// <summary>Not used for a while: only the shortcuts stay.</summary>
        private bool Unload()
        {
            if (_picker == null || _busy || _picker.IsOpen || _recorder != null)
            {
                return false;
            }
            _picker.Cool();
            return true;
        }

        /// <summary>From a button or a menu: gives the menu time to disappear from the picture.</summary>
        public async void CaptureFromMenu(CaptureKind kind)
        {
            await Task.Delay(MenuCloseMs);
            Capture(kind);
        }

        /// <summary>While the user presses a new combination, the current ones must not fire.</summary>
        public void SuspendShortcuts(bool suspended)
        {
            _shortcutsSuspended = suspended;
            if (suspended)
            {
                _hotkeys?.Unregister();
            }
            else
            {
                RegisterShortcuts();
            }
        }

        public async void Capture(CaptureKind kind)
        {
            if (kind.IsRecording() && _recorder != null)
            {
                _recorder.Stop();
                return;
            }
            if (kind == CaptureKind.Scroll && _scroll != null)
            {
                _scroll.Finish();
                return;
            }
            if (_busy || _picker == null)
            {
                return;
            }
            _busy = true;
            _notice?.CloseNow(); // out of the picture
            try
            {
                if (kind == CaptureKind.Scroll && FullscreenState.GameMonitor() != null)
                {
                    // It turns the wheel, and no input is ever sent to a game.
                    _context.Notify(Strings.Get("Scroll.Game"), NotificationKind.Info);
                    return;
                }
                MonitorInfo game = Settings.Current.Games == GameMode.WholeScreen ? FullscreenState.GameMonitor() : null;
                if (game == null && !await StepAsideAsync())
                {
                    return;
                }
                if (kind == CaptureKind.Screenshot)
                {
                    await (game != null ? ShootGameAsync(game) : ShootAsync());
                }
                else if (kind == CaptureKind.Scroll)
                {
                    await ScrollAsync();
                }
                else if (game != null)
                {
                    WatchGame();
                    Record(kind, game, game.Bounds, quiet: true);
                    Chime.Play();
                }
                else
                {
                    await ChooseAndRecordAsync(kind);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Capture failed", ex);
                _context.Notify(Strings.Get("Error.Capture"), NotificationKind.Error);
            }
            finally
            {
                _busy = false;
                ComeBack();
                Rest();
            }
        }

        private void Rest()
        {
            if (_picker != null)
            {
                _memory.Used();
            }
        }

        // ═══ Screenshots ═══

        private async Task ShootAsync()
        {
            DateTime taken = DateTime.Now;
            using (PickResult pick = await _picker.PickAsync(CaptureKind.Screenshot, Settings.Current.RecognizeElements))
            {
                if (pick == null)
                {
                    return;
                }
                if (pick.WantsText)
                {
                    await CopyTextAsync(pick);
                    return;
                }
                try
                {
                    // Everything on the monitors it touches, so the area can still be moved or enlarged.
                    PixelRect bounds = pick.Desktop.Monitors.Select(m => m.Bounds).Where(b => !b.Intersect(pick.Area).IsEmpty).Aggregate((a, b) => a.Union(b));
                    BitmapSource image = await Task.Run(() => pick.Desktop.Crop(bounds));
                    if (_picker != null)
                    {
                        // The picker still shows the frozen screen: it leaves once the editor is painted over it.
                        await EditAsync(new Shot(image, bounds, pick.Area, pick.Desktop.Monitors, taken), picked: true);
                    }
                }
                finally
                {
                    ComeBack(); // below the picker, which then uncovers them
                    _picker?.Release();
                }
            }
        }

        /// <summary>The text of the area goes to the clipboard, and nothing opens.</summary>
        private async Task CopyTextAsync(PickResult pick)
        {
            _picker?.RestoreFocus();
            BitmapSource image = await Task.Run(() => pick.Desktop.Crop(pick.Area));
            if (_hotkeys == null)
            {
                return; // stopped meanwhile
            }
            TextCopy copy = await TextCopy.RunAsync(_engine, _hotkeys.Handle, image, new PixelRect(0, 0, image.PixelWidth, image.PixelHeight));
            if (_hotkeys == null)
            {
                return;
            }
            _notice = new Notice(copy.Message, copy.IsCopied, pick.Area, MonitorInfo.Holding(pick.Desktop.Monitors, pick.Area));
            _notice.Closed += n => _notice = _notice == n ? null : _notice;
        }

        private async Task ScrollAsync()
        {
            DateTime taken = DateTime.Now;
            PixelRect area;
            MonitorInfo monitor;
            using (PickResult pick = await _picker.PickAsync(CaptureKind.Scroll, Settings.Current.RecognizeElements))
            {
                if (pick == null)
                {
                    return;
                }
                monitor = MonitorInfo.Holding(pick.Desktop.Monitors, pick.Area);
                area = pick.Area.Intersect(monitor.Bounds);
            }
            if (area.Width < SmallestScroll || area.Height < SmallestScroll)
            {
                _picker?.RestoreFocus();
                _context.Notify(Strings.Get("Scroll.Small"), NotificationKind.Info);
                return;
            }
            BitmapSource picture;
            ScrollEnd end;
            var scroll = new ScrollShot(monitor, area, ScrollTarget);
            try
            {
                _scroll = scroll;
                _hotkeys?.TakeEscape(scroll.Cancel);
                picture = await scroll.RunAsync();
                end = scroll.End;
            }
            finally
            {
                _scroll = null;
                _hotkeys?.TakeEscape(null);
            }
            if (_picker == null)
            {
                return; // stopped meanwhile
            }
            if (picture == null)
            {
                _picker.RestoreFocus();
                return;
            }
            if (end != ScrollEnd.Bottom && end != ScrollEnd.Stopped)
            {
                _context.Notify(Strings.Get("Scroll.End." + end), NotificationKind.Info);
            }
            await EditAsync(Shot.Tall(picture, area, monitor, taken), picked: true);
        }

        /// <summary>What a scrolling screenshot scrolls: null for the screen. Tests have none.</summary>
        internal static Func<PixelRect, IScrollTarget> ScrollTarget { get; set; }

        /// <summary>Opens the editor; ends when it is on the screen.</summary>
        /// <param name="picked">The area picker took the focus from somebody, who gets it back in the end.</param>
        private Task EditAsync(Shot shot, bool picked)
        {
            long start = Diagnostics.Now();
            var painted = new TaskCompletionSource<bool>();
            var editor = new EditorWindow(shot, Settings, _hotkeys.Handle, _engine);
            _editors.Add(editor);
            editor.Others = () => _editors.Where(e => e != editor);
            editor.SavedAndClosed += path => _context.Notify(Strings.Format("Message.Saved", path), NotificationKind.Success);
            editor.Closed += (s, e) =>
            {
                _editors.Remove(editor);
                Rest();
                if (picked && editor.ClosedWhileActive)
                {
                    _picker?.RestoreFocus();
                }
                painted.TrySetResult(false);
            };
            editor.Open(() =>
            {
                Diagnostics.Trace("editor painted", start);
                editor.BringForward();
                painted.TrySetResult(true);
            });
            return painted.Task;
        }

        /// <summary>
        /// The open captures leave the screen while a new one is taken: they would cover what it is about. False when the
        /// module stopped meanwhile.
        /// </summary>
        private async Task<bool> StepAsideAsync()
        {
            _aside = _editors.Where(e => e.CanStepAside).ToList();
            _asideActive = _aside.FirstOrDefault(e => e.IsActive);
            if (_aside.Count == 0)
            {
                return true;
            }
            foreach (EditorWindow editor in _aside.OrderBy(e => e.IsActive)) // the focus goes straight to the application below
            {
                editor.StepAside();
            }
            await Task.Delay(MenuCloseMs); // out of the picture
            return _picker != null;
        }

        /// <summary>They return as they were, and so does the focus if no new capture took it.</summary>
        private void ComeBack()
        {
            List<EditorWindow> aside = _aside;
            EditorWindow active = _asideActive;
            _aside = new List<EditorWindow>();
            _asideActive = null;
            ComeBack(aside);
            if (active != null && _editors.Contains(active) && !_editors.Any(e => e.IsActive))
            {
                active.BringForward();
            }
        }

        private void ComeBack(IEnumerable<EditorWindow> aside)
        {
            foreach (EditorWindow editor in aside.Where(_editors.Contains))
            {
                editor.ComeBack();
            }
        }

        /// <summary>The whole monitor to the clipboard with no window over the game; the editor waits for its end.</summary>
        private async Task ShootGameAsync(MonitorInfo monitor)
        {
            WatchGame();
            DateTime taken = DateTime.Now;
            BitmapSource image = await Task.Run(() =>
            {
                FrozenScreen screen = FrozenScreen.Grab(monitor);
                if (screen.IsBlack)
                {
                    FrozenScreen better = ShotOrNull(monitor);
                    if (better != null)
                    {
                        screen.Dispose();
                        screen = better;
                    }
                }
                using (var desktop = new FrozenDesktop(new[] { screen }))
                {
                    return desktop.Crop(monitor.Bounds);
                }
            });
            await ClipboardWriter.SetImageAsync(_hotkeys.Handle, image);
            Chime.Play();
            AfterGame(() => EditLater(new Shot(image, monitor.Bounds, monitor.Bounds, new[] { monitor }, taken)));
        }

        /// <summary>Opens a picture taken over a game.</summary>
        private void EditLater(Shot shot)
        {
            if (_picker != null) // not stopped meanwhile
            {
                _ = EditAsync(shot, picked: false);
            }
        }

        /// <summary>The engine's picture of a monitor, or null when it cannot take one. Any worker thread.</summary>
        private FrozenScreen ShotOrNull(MonitorInfo monitor)
        {
            try
            {
                return _engine.Shot(monitor);
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Warn("Engine shot: " + ex.Message);
                return null;
            }
        }

        // ═══ Recordings ═══

        private async Task ChooseAndRecordAsync(CaptureKind kind)
        {
            PixelRect area;
            MonitorInfo monitor;
            using (PickResult pick = await _picker.PickAsync(kind, Settings.Current.RecognizeElements))
            {
                if (pick == null)
                {
                    return;
                }
                monitor = MonitorInfo.Holding(pick.Desktop.Monitors, pick.Area);
                area = pick.Area.Intersect(monitor.Bounds);
            }
            if (_picker != null)
            {
                _picker.RestoreFocus();
                Record(kind, monitor, area, quiet: false);
            }
        }

        private void Record(CaptureKind kind, MonitorInfo monitor, PixelRect area, bool quiet)
        {
            var recorder = new Recorder(_engine, Settings.Current, kind, monitor, area, quiet);
            var aside = new List<EditorWindow>();
            recorder.Finished += (file, note) =>
            {
                _recorder = null;
                ComeBack(aside);
                Rest();
                StatusChanged?.Invoke();
                if (quiet)
                {
                    Chime.Play();
                    AfterGame(() => ShowResult(file, note, monitor));
                }
                else
                {
                    ShowResult(file, note, monitor);
                }
            };
            _recorder = recorder;
            recorder.Start();
            if (_recorder == recorder)
            {
                // The open captures stay out of the recording too, and return when it ends.
                aside.AddRange(_aside);
                _aside.Clear();
                _asideActive = null;
            }
            StatusChanged?.Invoke();
        }

        private void ShowResult(EngineEvent file, string note, MonitorInfo monitor)
        {
            if (file == null)
            {
                if (note != null)
                {
                    _context.Notify(note, NotificationKind.Error);
                }
                return;
            }
            RecordingsChanged?.Invoke();
            foreach (ResultCard old in _cards.ToList())
            {
                old.Dismiss();
            }
            var card = new ResultCard(file, note, monitor, _hotkeys.Handle, Settings.Current.AutoSave);
            _cards.Add(card);
            card.Closed += c =>
            {
                _cards.Remove(c);
                Rest();
            };
            card.FilesChanged += () => RecordingsChanged?.Invoke();
        }

        // ═══ Games ═══

        private void WatchGame()
        {
            _game = NativeMethods.GetForegroundWindow();
        }

        /// <summary>Runs when the game is no longer in front: at once if that already happened.</summary>
        private void AfterGame(Action action)
        {
            if (NativeMethods.GetForegroundWindow() != _game)
            {
                action();
                return;
            }
            _afterGame.Add(action);
            if (_foregroundHook == IntPtr.Zero)
            {
                // Told by Windows when the foreground changes; it runs here, never inside the game, and only now.
                _foregroundProc = (hook, type, window, idObject, idChild, thread, time) => _context.Dispatcher.BeginInvoke(new Action(OnForegroundChanged));
                _foregroundHook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _foregroundProc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
            }
        }

        private void OnForegroundChanged()
        {
            if (_afterGame.Count == 0 || NativeMethods.GetForegroundWindow() == _game)
            {
                return;
            }
            StopWatchingGame();
            Action[] waiting = _afterGame.ToArray();
            _afterGame.Clear();
            foreach (Action action in waiting)
            {
                action();
            }
        }

        private void StopWatchingGame()
        {
            if (_foregroundHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
                _foregroundProc = null;
            }
        }

        // ═══ Shortcuts ═══

        private void OnSettingsChanged(FrameboiseSettings settings)
        {
            if (_hotkeys != null && !_shortcutsSuspended)
            {
                RegisterShortcuts();
            }
        }

        private void RegisterShortcuts()
        {
            if (_hotkeys != null)
            {
                _hotkeys.Register(Settings.Current);
                StatusChanged?.Invoke();
            }
        }

        private IEnumerable<IntPtr> OwnWindows() => _cards.Select(c => c.Handle).Concat(_recorder?.Windows ?? Enumerable.Empty<IntPtr>()).Concat(_scroll?.Windows ?? Enumerable.Empty<IntPtr>());
    }
}
