using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Ui;

namespace Frameboise.Recording
{
    /// <summary>The card for one finished recording, at the bottom right of a monitor.</summary>
    internal sealed class ResultCard
    {
        private readonly FloatWindow _window;
        private readonly CardView _view;
        private readonly IntPtr _clipboardOwner;
        private string _path;

        /// <param name="saved">False to ask where the file goes; until then it waits in the save folder.</param>
        public ResultCard(EngineEvent file, string note, MonitorInfo monitor, IntPtr clipboardOwner, bool saved = true)
        {
            _path = file.Path;
            _clipboardOwner = clipboardOwner;
            _view = new CardView(_path, Format.Time(file.Milliseconds) + "  ·  " + Format.Bytes(file.Bytes) + "  ·  " + file.Width + " × " + file.Height, note, saved);
            _view.OpenRequested += Open;
            _view.FolderRequested += () => Launcher.ShowInFolder(_path);
            _view.CopyRequested += () => _ = CopyAsync();
            _view.SaveRequested += () => _ = SaveAsync();
            _view.DeleteRequested += () => _ = DeleteAsync();
            _view.Dismissed += Dismiss;
            Size size = FloatWindow.SizeOn(_view, monitor);
            _window = new FloatWindow(_view, hideFromCapture: false);
            _window.Closed += (s, e) => Closed?.Invoke(this);
            int margin = (int)(Theme.Number("Record.CardMargin") * monitor.Scale);
            _window.ShowAt(new PixelRect(monitor.Work.Right - (int)size.Width - margin, monitor.Work.Bottom - (int)size.Height - margin, (int)size.Width, (int)size.Height));
            _view.Begin();
            LoadPicture(monitor.Scale);
        }

        public event Action<ResultCard> Closed;

        /// <summary>The file moved or went away.</summary>
        public event Action FilesChanged;

        public IntPtr Handle => _window.Handle;

        public void Dismiss() => _window.Leave();

        public void CloseNow() => _window.Close();

        private async void LoadPicture(double scale)
        {
            string path = _path;
            int width = (int)(Theme.Number("Record.CardWidth") * scale), height = (int)(Theme.Number("Record.ThumbHeight") * scale);
            _view.SetPicture(await Task.Run(() => Shell.Thumbnail(path, width, height)));
        }

        private void Open()
        {
            Launcher.Open(_path);
            if (_view.IsSaved)
            {
                Dismiss();
            }
        }

        private async Task CopyAsync()
        {
            try
            {
                await ClipboardWriter.SetFileAsync(_clipboardOwner, _path);
                _view.SetMessage(Strings.Get("Message.FileCopied"));
            }
            catch (Exception ex) when (ex is Win32Exception || ex is OutOfMemoryException)
            {
                Core.Diagnostics.Log?.Error("Copy file failed", ex);
                _view.SetMessage(Strings.Get("Message.CopyFailed"));
            }
        }

        private async Task SaveAsync()
        {
            string extension = Path.GetExtension(_path);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Strings.Get("Save.Title.Recording"),
                FileName = Path.GetFileNameWithoutExtension(_path),
                Filter = extension.TrimStart('.').ToUpperInvariant() + "|*" + extension,
                DefaultExt = extension,
                AddExtension = true,
                RestoreDirectory = true, // the host's current folder is not ours to change
            };
            if (dialog.ShowDialog(_window) != true)
            {
                return;
            }
            try
            {
                string from = _path;
                await Task.Run(() => FileMover.Move(from, dialog.FileName));
                _path = dialog.FileName;
                _view.SetName(_path);
                _view.SetSaved(true);
                _view.SetMessage(Strings.Format("Message.Saved", Path.GetFileName(_path)));
                if (!_view.IsMouseOver)
                {
                    _view.Begin();
                }
                FilesChanged?.Invoke();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Core.Diagnostics.Log?.Error("Save as failed", ex);
                _view.SetMessage(Strings.Format("Message.SaveFailed", ex.Message));
            }
        }

        private async Task DeleteAsync()
        {
            string path = _path;
            if (await Task.Run(() => Shell.Recycle(path)))
            {
                FilesChanged?.Invoke();
                Dismiss();
            }
            else
            {
                _view.SetMessage(Strings.Get("Message.DeleteFailed"));
            }
        }
    }

    internal static class Launcher
    {
        /// <summary>Programs are always started by their full path.</summary>
        internal static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        /// <summary>Opens a file, a folder or a settings page with whatever Windows uses for it.</summary>
        public static void Open(string target) => Task.Run(() =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) when (ex is Win32Exception || ex is FileNotFoundException)
            {
                Core.Diagnostics.Log?.Warn("Could not open " + target + ": " + ex.Message);
            }
        });

        /// <summary>Opens the folder of a file with the file selected.</summary>
        public static void ShowInFolder(string path) => Task.Run(() =>
        {
            if (!File.Exists(path))
            {
                Open(Path.GetDirectoryName(path)); // moved or deleted meanwhile: Explorer would show something else
                return;
            }
            try
            {
                Process.Start(Explorer, "/select,\"" + path + "\"")?.Dispose();
            }
            catch (Exception ex) when (ex is Win32Exception || ex is FileNotFoundException)
            {
                Core.Diagnostics.Log?.Warn("Could not show " + path + ": " + ex.Message);
            }
        });
    }
}
