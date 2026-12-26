using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Frameboise.Core;
using SwissTechKnife.Sdk;

namespace Frameboise.DevHost
{
    /// <summary>
    /// Runs the module without SwissTechKnife.
    ///   (no arguments)                      the page and the settings in a window, shortcuts active
    ///   --snapshot &lt;dir&gt; [en|pt-BR]         every visual state to PNG, with no window on the desktop
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Before any window: with the graphics card, its driver alone takes some 200 MB of this process. What the module
            // draws is quick enough without it; recording uses the card from the engine's own process.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            // Exactly what the host does: its theme in the application resources, inherited by module pages.
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SwissTechKnife.Sdk;component/Theme/Theme.xaml") });

            int snapshot = Array.IndexOf(args, "--snapshot");
            if (snapshot >= 0)
            {
                string output = snapshot + 1 < args.Length ? args[snapshot + 1] : Path.Combine(Environment.CurrentDirectory, "snapshots");
                Strings.SetLanguage(snapshot + 2 < args.Length ? args[snapshot + 2] : "en");
                return Snapshots.Run(output);
            }

            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frameboise.DevHost", "data", "frameboise");
            var context = new DevContext(data, Dispatcher.CurrentDispatcher, log: true);
            var module = new FrameboiseModule();
            module.Initialize(context);
            Strings.SetLanguage(args.Contains("pt-BR") ? "pt-BR" : "en");
            module.Start();
            var window = new DevWindow(module, context);
            window.Closed += (s, e) => app.Shutdown();
            window.Show();
            app.Run();
            module.Stop();
            module.Dispose();
            return 0;
        }
    }

    /// <summary>Minimal stand-in for the host's IModuleContext.</summary>
    internal sealed class DevContext : IModuleContext, IModuleLog
    {
        private readonly string _logPath;

        public DevContext(string dataDirectory, Dispatcher dispatcher, bool log)
        {
            DataDirectory = dataDirectory;
            Dispatcher = dispatcher;
            if (log)
            {
                Directory.CreateDirectory(dataDirectory);
                _logPath = Path.Combine(dataDirectory, "devhost.log");
            }
        }

        public event Action<string, NotificationKind> Notified;

        public string ModuleId => "frameboise";

        public Version ModuleVersion => typeof(FrameboiseModule).Assembly.GetName().Version;

        public Version HostVersion => new Version(0, 0, 0);

        public string InstallDirectory => AppDomain.CurrentDomain.BaseDirectory;

        public string DataDirectory { get; }

        public Dispatcher Dispatcher { get; }

        public IModuleLog Log => this;

        public void Notify(string message, NotificationKind kind = NotificationKind.Info) => Notified?.Invoke(message, kind);

        public void ShowModulePage()
        {
        }

        public void Info(string message) => Write("INFO", message);

        public void Warn(string message) => Write("WARN", message);

        public void Error(string message, Exception exception = null) => Write("ERROR", message + (exception == null ? string.Empty : Environment.NewLine + exception));

        private void Write(string level, string message)
        {
            string line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
            if (_logPath == null)
            {
                Console.WriteLine(line);
                return;
            }
            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }
}
