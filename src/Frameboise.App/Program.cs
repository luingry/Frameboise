using System;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Frameboise.Core;
using SwissTechKnife.Sdk;

namespace Frameboise.App
{
    /// <summary>
    /// Frameboise without SwissTechKnife.
    ///   (no arguments)   opens the window, or the one of the app that is already running
    ///   --startup        started with Windows: only the shortcuts and the notification-area icon
    /// FRAMEBOISE_HOME moves the app's folder and makes it an instance of its own, for tests.
    /// </summary>
    internal static class Program
    {
        // installer/Frameboise.iss uses both names.
        private const string MutexName = @"Local\Frameboise.SingleInstance";
        private const string HostTitle = "Frameboise.Host";
        private const int LogTimeoutMs = 2000;

        [STAThread]
        private static int Main(string[] args)
        {
            string home = Environment.GetEnvironmentVariable("FRAMEBOISE_HOME");
            string suffix = string.IsNullOrEmpty(home) ? string.Empty : "." + Digest(Path.GetFullPath(home));
            if (string.IsNullOrEmpty(home))
            {
                home = Path.Combine(LocalData(), "Frameboise");
            }

            // Before any file is read: two of them would overwrite each other's settings and fight for the shortcuts.
            using (var instance = new Mutex(true, MutexName + suffix, out bool first))
            {
                if (!first)
                {
                    TrayIcon.OpenRunning(HostTitle + suffix);
                    return 0;
                }
                try
                {
                    return Run(home, HostTitle + suffix, args.Contains(StartupRegistration.Argument, StringComparer.OrdinalIgnoreCase));
                }
                finally
                {
                    instance.ReleaseMutex();
                }
            }
        }

        private static int Run(string home, string hostTitle, bool atLogin)
        {
            Directory.CreateDirectory(home);
            ProfileOptimization.SetProfileRoot(home); // compiles what the last start used, on spare cores
            ProfileOptimization.StartProfile("startup.jitprofile");
            var log = new LogFile(null, home);
            Diagnostics.Log = log;
            log.Info("Frameboise " + typeof(Program).Assembly.GetName().Version.ToString(3) + " starting");
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                log.Error("Unhandled exception", e.ExceptionObject as Exception);
                log.Flush(LogTimeoutMs);
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                log.Error("Unobserved task exception", e.Exception);
                e.SetObserved();
            };

            // Before any window: on the graphics card, its driver alone takes some 200 MB of this process (docs/PLAN.md).
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SwissTechKnife.Sdk;component/Theme/Theme.xaml") });
            var shell = new StandaloneHost(home, hostTitle, log);
            app.DispatcherUnhandledException += (s, e) =>
            {
                // One failed action does not take the shortcuts away.
                log.Error("Exception on the UI thread", e.Exception);
                e.Handled = true;
                shell.Notify(Strings.Get("App.Failed"), NotificationKind.Error);
            };
            app.SessionEnding += (s, e) => shell.Dispose();
            shell.Start(showWindow: !atLogin);
            int code = app.Run();
            log.Info("Exit");
            log.Flush(LogTimeoutMs);
            return code;
        }

        /// <summary>At sign-in GetFolderPath can answer with nothing.</summary>
        private static string LocalData()
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            return string.IsNullOrEmpty(folder) ? Environment.GetEnvironmentVariable("LOCALAPPDATA") : folder;
        }

        private static string Digest(string path)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant())), 0, 6).Replace("-", string.Empty);
            }
        }
    }
}
