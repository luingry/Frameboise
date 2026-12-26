using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Frameboise.Recording
{
    /// <summary>
    /// One recording: owns the engine process, sends it commands and raises its events on the UI thread.
    /// The file is the engine's; if this process dies, the engine sees its input close and finishes the file.
    /// </summary>
    internal sealed class RecorderSession
    {
        private readonly Engine _engine;
        private readonly Dispatcher _dispatcher;
        private readonly object _gate = new object();
        private Process _process;
        private bool _ended;
        private bool _stopping;
        private bool _discarding;
        private EngineEvent _error;

        public RecorderSession(Engine engine, Dispatcher dispatcher)
        {
            _engine = engine;
            _dispatcher = dispatcher;
        }

        public event Action<EngineEvent> Started;

        public event Action<EngineEvent> Progress;

        public event Action<EngineEvent> Warned;

        public event Action<bool> PausedChanged;

        /// <summary>
        /// The end, exactly once: the finished file (null when discarded or lost) and what went wrong, if anything.
        /// </summary>
        public event Action<EngineEvent, EngineEvent> Ended;

        public bool IsPaused { get; private set; }

        /// <summary>Starts the process off the UI thread: an antivirus may take its time to look at it.</summary>
        public void Start(string arguments) => Task.Run(() =>
        {
            Process process;
            try
            {
                process = _engine.Start(arguments);
            }
            catch (Exception ex)
            {
                Post(() => End(null, new EngineEvent { Name = "error", Code = "engine_missing", Message = ex.Message }));
                return;
            }
            lock (_gate)
            {
                _process = process;
                if (_stopping)
                {
                    Write(_discarding ? "discard" : "stop"); // asked while it was starting
                }
            }
            Task<string> errors = process.StandardError.ReadToEndAsync();
            string line;
            while ((line = process.StandardOutput.ReadLine()) != null)
            {
                EngineEvent message = EngineEvent.Parse(line);
                if (message != null)
                {
                    Post(() => Handle(message));
                }
            }
            process.WaitForExit();
            int code = process.ExitCode;
            string details = errors.Result;
            process.Dispose();
            Post(() => End(null, _error ?? (_discarding ? null : new EngineEvent { Name = "error", Code = "engine_lost", Message = "Exit code " + code + ". " + details })));
        });

        public void Stop() => Finish(discard: false);

        public void Discard() => Finish(discard: true);

        public void TogglePause()
        {
            lock (_gate)
            {
                Write(IsPaused ? "resume" : "pause");
            }
        }

        /// <summary>The module is going away: stop and give the engine a moment to complete the file.</summary>
        public void StopAndWait(int milliseconds)
        {
            Process process;
            lock (_gate)
            {
                process = _process;
                Finish(discard: false);
            }
            try
            {
                process?.WaitForExit(milliseconds);
            }
            catch (InvalidOperationException)
            {
                // already gone
            }
        }

        private void Finish(bool discard)
        {
            lock (_gate)
            {
                if (_stopping)
                {
                    return;
                }
                _stopping = true;
                _discarding = discard;
                Write(discard ? "discard" : "stop");
            }
        }

        private void Write(string command)
        {
            try
            {
                _process?.StandardInput.WriteLine(command);
                _process?.StandardInput.Flush();
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException)
            {
                Core.Diagnostics.Log?.Warn("Engine command " + command + ": " + ex.Message); // its exit is reported by the reader
            }
        }

        private void Handle(EngineEvent message)
        {
            switch (message.Name)
            {
                case "started":
                    Core.Diagnostics.Log?.Info($"Recording {message.Width}x{message.Height} with {message.Encoder} (hardware: {message.Hardware})");
                    Started?.Invoke(message);
                    break;
                case "progress":
                    Progress?.Invoke(message);
                    break;
                case "paused":
                case "resumed":
                    IsPaused = message.Name == "paused";
                    PausedChanged?.Invoke(IsPaused);
                    break;
                case "warning":
                    Core.Diagnostics.Log?.Warn("Engine: " + message.Code + " " + message.Message);
                    Warned?.Invoke(message);
                    break;
                case "error":
                    Core.Diagnostics.Log?.Error("Engine: " + message.Code + " " + message.Message);
                    _error = message; // the file may still be finished: the "stopped" that follows says so
                    break;
                case "stopped":
                    Core.Diagnostics.Log?.Info($"Recorded {message.Milliseconds} ms, {message.Bytes} bytes, {message.Dropped} frames dropped");
                    End(message, _error);
                    break;
                case "discarded":
                    End(null, null);
                    break;
            }
        }

        private void End(EngineEvent file, EngineEvent error)
        {
            if (!_ended)
            {
                _ended = true;
                Ended?.Invoke(file, error);
            }
        }

        private void Post(Action action) => _dispatcher.BeginInvoke(action);
    }
}
