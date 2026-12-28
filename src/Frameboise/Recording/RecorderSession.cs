using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Recording
{
    /// <summary>
    /// One recording: owns the engine process, sends it commands and raises its events on the UI thread.
    /// The file is the engine's; if this process dies, the engine sees its input close and finishes the file.
    /// </summary>
    internal sealed class RecorderSession
    {
        /// <summary>
        /// Checks in a row without a byte written before an engine that was asked to end counts as stuck: a minute. It
        /// normally takes 0.3 s, and its own longest wait is 3 s; a slow disk still writes now and then.
        /// </summary>
        private const int QuietChecks = 60;
        private const int KillChecks = 5;
        private readonly Engine _engine;
        private readonly Dispatcher _dispatcher;
        private readonly object _gate = new object();
        private Process _process; // null before it starts and once it is gone
        private volatile bool _created; // the engine has a file of its own
        private volatile bool _closed; // and is done with it
        private string _path;
        private bool _ended;
        private bool _stopping;
        private bool _discarding;
        private EngineEvent _error;
        private EngineEvent _progress;
        private EngineEvent _started;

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

        internal int CheckMs { get; set; } = 1000;

        /// <summary>Starts the process off the UI thread: an antivirus may take its time to look at it.</summary>
        /// <param name="path">The file it will write, to find what is left if it dies.</param>
        public void Start(string arguments, string path = null) => Task.Run(() =>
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
                    _ = WatchAsync(path);
                }
                _path = path;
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
                    _created |= message.Name == "started";
                    _closed |= message.Name == "stopped" || message.Name == "discarded";
                    Post(() => Handle(message));
                }
            }
            process.WaitForExit();
            int code = process.ExitCode;
            string details = errors.Result;
            lock (_gate)
            {
                _process = null;
                process.Dispose();
            }
            // In hexadecimal, Windows' own codes can be looked up: 0xC0000005 is a crash, 0xC0000135 a missing DLL.
            string exit = $"Exit code {code} (0x{code:X8}). {details}".TrimEnd();
            Diagnostics.Detail("The engine ended. " + exit);
            Gone(path, exit);
        });

        /// <summary>The engine will say nothing more. Reports the end, if it did not, with what is left of the file.</summary>
        private void Gone(string path, string exit)
        {
            bool cut = _created && !_closed && path != null;
            if (cut && _discarding)
            {
                Remove(path);
            }
            long bytes = cut && !_discarding ? PartialFile.PlayableBytes(path) : 0;
            Post(() =>
            {
                bool lost = !_ended && _error == null && !_discarding;
                if (lost)
                {
                    Diagnostics.Log?.Error($"The engine ended without finishing the recording; last report: {_progress?.Milliseconds ?? 0} ms, {_progress?.Frames ?? 0} frames. {exit}");
                }
                EngineEvent left = bytes == 0 ? null : new EngineEvent
                {
                    Name = "stopped",
                    Path = path,
                    Bytes = bytes,
                    Milliseconds = _progress?.Milliseconds ?? 0,
                    Width = _started?.Width ?? 0,
                    Height = _started?.Height ?? 0,
                };
                End(left, lost ? new EngineEvent { Name = "error", Code = "engine_lost", Message = exit } : _error);
            });
        }

        /// <summary>What the engine does itself when it is told to discard.</summary>
        private static void Remove(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Diagnostics.Log?.Warn("Could not remove the discarded recording: " + ex.Message);
            }
        }

        /// <summary>
        /// From the request to end until the process is gone. As long as it writes, it may take all the time it needs;
        /// one that does nothing at all is ended, so that the next recording can start.
        /// </summary>
        private async Task WatchAsync(string path)
        {
            try
            {
                ulong written = 0;
                for (int quiet = 0; quiet < QuietChecks; quiet++)
                {
                    await Task.Delay(CheckMs).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (_process == null)
                        {
                            return;
                        }
                        if (NativeMethods.GetProcessIoCounters(_process.Handle, out NativeMethods.IO_COUNTERS io) && io.WriteTransferCount != written)
                        {
                            written = io.WriteTransferCount;
                            quiet = 0;
                        }
                    }
                }
                Diagnostics.Log?.Error($"The engine does not end and wrote nothing in the last {QuietChecks * CheckMs / 1000} s: ending it");
                Kill();
                await Task.Delay(KillChecks * CheckMs).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_process == null)
                    {
                        return; // reported by the reader
                    }
                }
                Gone(path, "Windows could not end it.");
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Watching the engine", ex);
            }
        }

        private void Kill()
        {
            lock (_gate)
            {
                try
                {
                    _process?.Kill();
                }
                catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
                {
                    Diagnostics.Detail("Ending the engine: " + ex.Message); // on its way out already
                }
            }
        }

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
                if (process?.WaitForExit(milliseconds) == false && _closed)
                {
                    Kill(); // the file is complete; only the process is left, and it holds the module's folder
                }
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
                if (_process != null)
                {
                    _ = WatchAsync(_path);
                }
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
                    _started = message;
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
