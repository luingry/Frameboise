using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Recording
{
    /// <summary>The recorder executable: where it is and its short commands. It never stays running.</summary>
    internal sealed class Engine : IDisposable
    {
        private const int ShotTimeoutMs = 4000;
        private const int TextTimeoutMs = 30000; // a scrolling screenshot can have sixty times the pixels of a small window
        private const int RowsAtOnce = 64;
        private readonly object _gate = new object();
        private Task<EngineEvent> _capabilities;
        private ProcessJob _job;
        private bool _disposed;

        public Engine(string installDirectory)
        {
            Executable = Path.Combine(installDirectory, "frameboise-engine.exe");
        }

        public string Executable { get; }

        /// <summary>Generous: the first use of the graphics driver after Windows starts is slow.</summary>
        internal int ProbeTimeoutMs { get; set; } = 30000;

        /// <summary>What the graphics card can encode. Asked once, when the settings page needs it. Null when unknown.</summary>
        public Task<EngineEvent> CapabilitiesAsync() => _capabilities ?? (_capabilities = Task.Run(() =>
        {
            try
            {
                using (Process process = StartCommand("probe"))
                {
                    process.StandardInput.Close();
                    Task<string> read = process.StandardOutput.ReadLineAsync();
                    if (Task.WaitAny(new Task[] { read }, ProbeTimeoutMs) < 0)
                    {
                        process.Kill();
                        _capabilities = null; // asked again the next time
                        Diagnostics.Log?.Warn("Engine probe: no answer");
                        return null;
                    }
                    string answer = read.GetAwaiter().GetResult();
                    Diagnostics.Detail("Engine probe: " + answer);
                    return EngineEvent.Parse(answer);
                }
            }
            catch (Exception ex) when (ex is Win32Exception || ex is IOException || ex is InvalidOperationException)
            {
                Diagnostics.Log?.Warn("Engine probe: " + ex.Message);
                return null;
            }
        }));

        /// <summary>
        /// One of the short commands, which ends with this process or with <see cref="Dispose"/>. A recording does not:
        /// it is started with <see cref="Start"/> and completes its file by itself.
        /// </summary>
        private Process StartCommand(string arguments)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(Engine));
                }
                Process process = Start(arguments);
                try
                {
                    (_job = _job ?? new ProcessJob()).Add(process);
                }
                catch (Win32Exception ex)
                {
                    Diagnostics.Detail("Engine job: " + ex.Message); // its time limit still holds, or it is gone already
                }
                return process;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _job?.Dispose();
            }
        }

        public Process Start(string arguments)
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo(Executable, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = Path.GetDirectoryName(Executable),
                },
            };
            try
            {
                process.Start();
                return process;
            }
            catch
            {
                process.Dispose();
                throw;
            }
        }

        /// <summary>
        /// A picture of a monitor through desktop duplication, for exclusive full screen, where GDI sees only black.
        /// Blocking; never call it on the UI thread.
        /// </summary>
        public FrozenScreen Shot(MonitorInfo monitor)
        {
            using (Process process = StartCommand("shot --monitor " + RecordRequest.Quote(monitor.Device)))
            {
                process.StandardInput.Close();
                Task<string> error = process.StandardError.ReadToEndAsync();
                Task<FrozenScreen> read = Task.Run(() => ReadShot(process.StandardOutput.BaseStream, monitor));
                if (!read.Wait(ShotTimeoutMs))
                {
                    process.Kill();
                    throw new TimeoutException("The engine did not answer.");
                }
                return read.Result ?? throw new InvalidOperationException("Engine shot failed: " + error.Result);
            }
        }

        /// <summary>
        /// The text in a part of a picture, read by the recognizer of Windows. In the engine, so its memory goes with it.
        /// Blocking; never call it on the UI thread. An event "text" or "error"; null when the engine said nothing.
        /// </summary>
        public EngineEvent ReadText(BitmapSource image, PixelRect area)
        {
            using (Process process = StartCommand("text"))
            {
                Task<string> answer = process.StandardOutput.ReadToEndAsync();
                Task sent = Task.Run(() =>
                {
                    try
                    {
                        WritePicture(process.StandardInput.BaseStream, image, area);
                        process.StandardInput.Close();
                    }
                    catch (IOException)
                    {
                        // The engine refused the picture and left: its answer says why.
                    }
                });
                if (!Task.WhenAll(answer, sent).Wait(TextTimeoutMs))
                {
                    process.Kill();
                    throw new TimeoutException("The engine did not answer.");
                }
                return EngineEvent.Parse(answer.Result);
            }
        }

        /// <summary>"FBT1", then width and height, then BGRA rows from the top.</summary>
        private static void WritePicture(Stream stream, BitmapSource image, PixelRect area)
        {
            if (image.Format.BitsPerPixel != 32)
            {
                throw new ArgumentException("32 bits per pixel expected", nameof(image));
            }
            stream.Write(Encoding.ASCII.GetBytes("FBT1"), 0, 4);
            stream.Write(BitConverter.GetBytes(area.Width), 0, 4);
            stream.Write(BitConverter.GetBytes(area.Height), 0, 4);
            var rows = new byte[area.Width * 4 * Math.Min(RowsAtOnce, area.Height)];
            for (int y = 0; y < area.Height; y += RowsAtOnce)
            {
                int count = Math.Min(RowsAtOnce, area.Height - y);
                image.CopyPixels(new Int32Rect(area.Left, area.Top + y, area.Width, count), rows, area.Width * 4, 0);
                stream.Write(rows, 0, area.Width * 4 * count);
            }
        }

        /// <summary>"FBS1", then width, height and stride, then BGRA rows from the top.</summary>
        internal static FrozenScreen ReadShot(Stream stream, MonitorInfo monitor)
        {
            var header = new byte[16];
            if (!Fill(stream, header) || Encoding.ASCII.GetString(header, 0, 4) != "FBS1")
            {
                return null;
            }
            int width = BitConverter.ToInt32(header, 4), height = BitConverter.ToInt32(header, 8), stride = BitConverter.ToInt32(header, 12);
            if (width != monitor.Bounds.Width || height != monitor.Bounds.Height || stride < width * 4 || stride > width * 4 + 4096)
            {
                return null; // the mode changed in between
            }
            var pixels = new byte[stride * height];
            return Fill(stream, pixels) ? FrozenScreen.FromPixels(monitor, pixels, stride) : null;
        }

        private static bool Fill(Stream stream, byte[] buffer)
        {
            for (int read = 0; read < buffer.Length;)
            {
                int n = stream.Read(buffer, read, buffer.Length - read);
                if (n <= 0)
                {
                    return false;
                }
                read += n;
            }
            return true;
        }
    }
}
