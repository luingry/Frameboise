using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using Frameboise.Core;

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
        private EngineEvent _progress;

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
            Machine.LogOnce();
            Diagnostics.Detail("Starting the engine: " + arguments);
            Process process;
            try
            {
                process = _engine.Start(arguments);
                Diagnostics.Detail("Engine process " + process.Id);
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Could not start " + _engine.Executable, ex);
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
                if (message == null || message.Name == "log")
                {
                    Diagnostics.Detail("Engine: " + (message?.Message ?? line));
                }
                else
                {
                    Post(() => Handle(message));
                }
            }
            process.WaitForExit();
            int code = process.ExitCode;
            string details = errors.Result;
            process.Dispose();
            // In hexadecimal, Windows' own codes can be looked up: 0xC0000005 is a crash, 0xC0000135 a missing DLL.
            string exit = $"Exit code {code} (0x{code:X8}). {details}".TrimEnd();
            Diagnostics.Detail("The engine ended. " + exit);
            Post(() =>
            {
                bool lost = !_ended && _error == null && !_discarding;
                if (lost)
                {
                    Diagnostics.Log?.Error($"The engine ended without finishing the recording; last report: {_progress?.Milliseconds ?? 0} ms, {_progress?.Frames ?? 0} frames. {exit}");
                }
                End(null, lost ? new EngineEvent { Name = "error", Code = "engine_lost", Message = exit } : _error);
            });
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
            Diagnostics.Detail("Asking the engine to " + command);
            try
            {
                _process?.StandardInput.WriteLine(command);
                _process?.StandardInput.Flush();
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException)
            {
                Diagnostics.Log?.Warn("Engine command " + command + ": " + ex.Message); // its exit is reported by the reader
            }
        }

        private void Handle(EngineEvent message)
        {
            switch (message.Name)
            {
                case "started":
                    Diagnostics.Log?.Info($"Recording {message.Width}x{message.Height} with {message.Encoder} (hardware: {message.Hardware})");
                    Started?.Invoke(message);
                    break;
                case "progress":
                    _progress = message;
                    Progress?.Invoke(message);
                    break;
                case "paused":
                case "resumed":
                    IsPaused = message.Name == "paused";
                    PausedChanged?.Invoke(IsPaused);
                    break;
                case "warning":
                    Diagnostics.Log?.Warn("Engine: " + message.Code + " " + message.Message);
                    Warned?.Invoke(message);
                    break;
                case "error":
                    Diagnostics.Log?.Error("Engine: " + message.Code + " " + message.Message);
                    _error = message; // the file may still be finished: the "stopped" that follows says so
                    break;
                case "stopped":
                    Diagnostics.Log?.Info($"Recorded {message.Milliseconds} ms, {message.Bytes} bytes, {message.Frames} frames, {message.Dropped} dropped");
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
