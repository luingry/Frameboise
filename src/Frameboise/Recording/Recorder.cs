using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Ui;

namespace Frameboise.Recording
{
    /// <summary>One recording from the user's side: countdown, corner marks, controls, engine, result.</summary>
    internal sealed class Recorder
    {
        private readonly Engine _engine;
        private readonly FrameboiseSettings _settings;
        private readonly RecorderSession _session;
        private readonly List<string> _notes = new List<string>();
        private AreaFrame _corners;
        private CountdownView _countdown;
        private FloatWindow _countdownWindow;
        private PillView _pill;
        private FloatWindow _pillWindow;
        private bool _finished;

        /// <param name="quiet">Over a full-screen game: sounds in place of windows.</param>
        public Recorder(Engine engine, FrameboiseSettings settings, CaptureKind kind, MonitorInfo monitor, PixelRect area, bool quiet)
        {
            _engine = engine;
            _settings = settings;
            Kind = kind;
            Monitor = monitor;
            Area = area;
            IsQuiet = quiet;
            _session = new RecorderSession(engine, Dispatcher.CurrentDispatcher);
            _session.Started += e => _pill?.SetStarted();
            _session.Progress += e => _pill?.SetProgress(e.Milliseconds, e.Bytes);
            _session.PausedChanged += paused => _pill?.SetPaused(paused);
            _session.Warned += OnWarning;
            _session.Ended += Finish;
        }

        /// <summary>Exactly once: the file (null if there is none), and what to tell the user (null if nothing).</summary>
        public event Action<EngineEvent, string> Finished;

        public CaptureKind Kind { get; }

        public MonitorInfo Monitor { get; }

        public PixelRect Area { get; }

        public bool IsQuiet { get; }

        public IEnumerable<IntPtr> Windows => (_corners?.Handles ?? Enumerable.Empty<IntPtr>()).Concat(new[] { _pillWindow, _countdownWindow }.Where(w => w != null).Select(w => w.Handle));

        public void Start()
        {
            Diagnostics.Detail($"Recording asked for: {Kind}, area {Area} on {Monitor.Device} {Monitor.Bounds} at {Monitor.Scale * 100:0}%, over a full-screen game: {IsQuiet}");
            if (!IsQuiet)
            {
                _corners = new AreaFrame(Area, Monitor);
                if (_settings.Countdown)
                {
                    CountDown();
                    return;
                }
            }
            Begin();
        }

        public void Stop()
        {
            if (_countdown != null)
            {
                _countdown.Cancel();
                return;
            }
            _pill?.SetStopping();
            _session.Stop();
        }

        /// <summary>The module is stopping: finish the file, but do not hold the host for long.</summary>
        public void StopNow(int milliseconds)
        {
            _finished = true;
            _countdown?.Cancel();
            _session.StopAndWait(milliseconds);
            CloseWindows();
        }

        private void CountDown()
        {
            _countdown = new CountdownView();
            Size size = FloatWindow.SizeOn(_countdown, Monitor);
            _countdownWindow = new FloatWindow(_countdown, hideFromCapture: true);
            _countdown.Ended += finished =>
            {
                _countdown = null;
                _countdownWindow.Close();
                _countdownWindow = null;
                if (finished)
                {
                    Begin();
                }
                else
                {
                    Diagnostics.Detail("Canceled during the countdown");
                    Finish(null, null);
                }
            };
            _countdownWindow.ShowAt(new PixelRect(Area.Left + (Area.Width - (int)size.Width) / 2, Area.Top + (Area.Height - (int)size.Height) / 2, (int)size.Width, (int)size.Height));
            _countdown.Begin();
        }

        private async void Begin()
        {
            try
            {
                await BeginAsync();
            }
            catch (Exception ex)
            {
                // Nobody else would see it: a recording that never starts and never ends.
                Diagnostics.Log?.Error("Could not start the recording", ex);
                Finish(null, new EngineEvent { Name = "error", Code = "start_failed", Message = ex.Message });
            }
        }

        private async Task BeginAsync()
        {
            if (!IsQuiet)
            {
                ShowPill();
            }
            var request = new RecordRequest { Kind = Kind, Monitor = Monitor, Area = Area };
            // Also when files are not saved automatically: the card then moves it or discards it, and nothing is lost
            // if the host closes before that.
            string folder = _settings.EffectiveSaveFolder;
            string name = ImageFile.NameFor(DateTime.Now), extension = Kind == CaptureKind.Gif ? ".gif" : ".mp4";
            try
            {
                request.Path = await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    return ImageFile.Unused(folder, name, extension);
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                Diagnostics.Log?.Error("Recording folder " + folder, ex);
                Finish(null, new EngineEvent { Name = "error", Code = "folder", Message = ex.Message });
                return;
            }
            if (!_finished)
            {
                _session.Start(request.Arguments(_settings), request.Path);
            }
        }

        private void ShowPill()
        {
            _pill = new PillView();
            _pill.PauseRequested += _session.TogglePause;
            _pill.StopRequested += Stop;
            _pill.DiscardRequested += () =>
            {
                _pill.SetStopping();
                _session.Discard();
            };
            _pillWindow = new FloatWindow(_pill, hideFromCapture: true);
            IReadOnlyList<MonitorInfo> monitors = MonitorInfo.All();
            PixelRect? place = null;
            // On another monitor of a different DPI the size changes with it.
            foreach (MonitorInfo target in new[] { Monitor }.Concat(monitors.Where(m => m.Device != Monitor.Device)))
            {
                Size size = FloatWindow.SizeOn(_pill, target);
                place = PillPlacement.Find(Area, Monitor, monitors, (int)size.Width, (int)size.Height, (int)(Theme.Number("Record.PillGap") * target.Scale), _pillWindow.IsHiddenFromCapture);
                if (place == null || target.Bounds.Contains(place.Value))
                {
                    break;
                }
            }
            if (place == null)
            {
                _pillWindow.Close(); // the shortcut stops it
                _pillWindow = null;
                _pill = null;
                return;
            }
            _pillWindow.ShowAt(place.Value);
        }

        private void OnWarning(EngineEvent warning)
        {
            string key = "Warning." + warning.Code;
            if (Strings.Has(key))
            {
                _notes.Add(Strings.Get(key));
            }
        }

        private void Finish(EngineEvent file, EngineEvent error)
        {
            CloseWindows();
            if (_finished)
            {
                return;
            }
            _finished = true;
            if (error != null)
            {
                string key = "Error." + error.Code;
                _notes.Insert(0, Strings.Get(Strings.Has(key) ? key : file != null ? "Error.Cut" : "Error.Record"));
            }
            Finished?.Invoke(file, _notes.Count == 0 ? null : string.Join(" ", _notes.Distinct()));
        }

        private void CloseWindows()
        {
            _corners?.Dispose();
            _corners = null;
            _pillWindow?.Leave();
            _pillWindow = null;
            _pill = null;
        }
    }
}
