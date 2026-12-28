using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using SwissTechKnife.Sdk;

namespace Frameboise.Core
{
    /// <summary>
    /// The module's own log, next to its settings: everything that goes to the host's log, plus the details that only
    /// matter when something has to be found out. Callers never wait for the disk, and nothing exists between two lines:
    /// a pool thread writes what is waiting and goes. Never pixels, sound or recognized text, and the user's folder is
    /// written as %USERPROFILE%, so the file can be sent to someone. Frameboise.exe has only this log.
    /// </summary>
    internal sealed class LogFile : IModuleLog
    {
        private const long DefaultLimit = 512 * 1024;
        private const int LongestMessage = 8000;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private readonly IModuleLog _host;
        private readonly long _limit;
        private readonly ConcurrentQueue<string> _lines = new ConcurrentQueue<string>();
        private int _writing;

        /// <param name="host">Null where there is no other log.</param>
        /// <param name="folder">Null: only the host's log.</param>
        /// <param name="limit">Size from which the file becomes the previous one, <c>frameboise.old.log</c>.</param>
        public LogFile(IModuleLog host, string folder, long limit = DefaultLimit)
        {
            _host = host;
            _limit = limit;
            Path = folder == null ? null : System.IO.Path.Combine(folder, "frameboise.log");
        }

        /// <summary>Null when there is no file.</summary>
        public string Path { get; }

        public void Info(string message)
        {
            _host?.Info(message);
            Add("INFO ", message);
        }

        public void Warn(string message)
        {
            _host?.Warn(message);
            Add("WARN ", message);
        }

        public void Error(string message, Exception exception = null)
        {
            _host?.Error(message, exception);
            Add("ERROR", exception == null ? message : message + Environment.NewLine + exception);
        }

        /// <summary>Only for this file; the host's log is shared by every module.</summary>
        public void Detail(string message) => Add("     ", message);

        /// <summary>Waits until everything is on the disk, but not for long.</summary>
        public void Flush(int milliseconds) => SpinWait.SpinUntil(() => _lines.IsEmpty && Volatile.Read(ref _writing) == 0, milliseconds);

        private void Add(string level, string message)
        {
            if (Path == null)
            {
                return;
            }
            if (message.Length > LongestMessage)
            {
                message = message.Substring(0, LongestMessage) + "...";
            }
            if (!string.IsNullOrEmpty(Profile))
            {
                message = message.Replace(Profile, "%USERPROFILE%");
            }
            _lines.Enqueue(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ", CultureInfo.InvariantCulture) + level + " " + message + Environment.NewLine);
            Wake();
        }

        private void Wake()
        {
            if (Interlocked.CompareExchange(ref _writing, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ => Write());
            }
        }

        private void Write()
        {
            var text = new StringBuilder();
            while (_lines.TryDequeue(out string line))
            {
                text.Append(line);
            }
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                var file = new FileInfo(Path);
                if (file.Exists && file.Length > _limit)
                {
                    string previous = System.IO.Path.ChangeExtension(Path, ".old.log");
                    File.Delete(previous);
                    File.Move(Path, previous);
                }
                File.AppendAllText(Path, text.ToString(), Utf8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Not worth a failure of anything else; the host's log has the important lines.
            }
            Volatile.Write(ref _writing, 0);
            if (!_lines.IsEmpty)
            {
                Wake(); // came while the file was being written
            }
        }
    }
}
