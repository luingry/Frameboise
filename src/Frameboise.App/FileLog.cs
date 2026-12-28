using System;
using System.IO;
using System.Threading.Tasks;
using SwissTechKnife.Sdk;

namespace Frameboise.App
{
    /// <summary>frameboise.log, written off the caller's thread. Kept under a megabyte in all: a full file replaces frameboise.old.log.</summary>
    internal sealed class FileLog : IModuleLog
    {
        private const long MaxBytes = 512 * 1024;

        private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private readonly string _path;
        private readonly object _gate = new object();
        private Task _writing = Task.CompletedTask;

        public FileLog(string folder) => _path = Path.Combine(folder, "frameboise.log");

        public void Info(string message) => Write("INFO", message);

        public void Warn(string message) => Write("WARN", message);

        public void Error(string message, Exception exception = null) =>
            Write("ERROR", message + (exception == null ? string.Empty : Environment.NewLine + exception));

        public void Flush()
        {
            Task writing;
            lock (_gate)
            {
                writing = _writing;
            }
            writing.Wait(TimeSpan.FromSeconds(2));
        }

        private void Write(string level, string message)
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}";
            if (!string.IsNullOrEmpty(Profile))
            {
                line = line.Replace(Profile, "%USERPROFILE%");
            }
            lock (_gate)
            {
                _writing = _writing.ContinueWith(t => Append(line), TaskScheduler.Default);
            }
        }

        private void Append(string line)
        {
            try
            {
                var file = new FileInfo(_path);
                if (file.Exists && file.Length > MaxBytes)
                {
                    string old = Path.ChangeExtension(_path, ".old.log");
                    File.Delete(old);
                    File.Move(_path, old);
                }
                File.AppendAllText(_path, line);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Nowhere left to say it.
            }
        }
    }
}
