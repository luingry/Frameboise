using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Frameboise.App;
using Frameboise.Core;
using Frameboise.Native;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    /// <summary>Frameboise.exe, the module without SwissTechKnife. Never the installed one, its settings or the Run key.</summary>
    internal static class AppTests
    {
        private const int WmClose = 0x0010;
        private const int GwlStyle = -16;
        private const long WsVisible = 0x10000000;

        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["App: settings survive, damaged or missing"] = Settings,
            ["App: speaks the language of Windows until one is chosen"] = Language,
            ["App: the installer closes the running app by the names it really has"] = InstallerNames,
        };

        /// <summary>On the invisible desktop, with the real executable.</summary>
        public static readonly Dictionary<string, Action> Inside = new Dictionary<string, Action>
        {
            ["App: opens once, hides when closed, comes back and leaves when asked"] = Life,
            ["App: started with Windows, it opens no window"] = AtSignIn,
            ["App: another language, with the window open"] = ChangeLanguage,
        };

        private static void Settings()
        {
            string home = Path.Combine(Root, "app");
            var settings = new HostSettings(home);
            settings.Load();
            Check(settings.Current.KeepRunning && settings.Current.Language == null, "defaults");
            settings.Update(s => s.Language = "pt-BR");
            settings.Update(s => s.KeepRunning = false);
            settings.Update(s => s.Window = new WindowPlacement { Left = -1200, Top = 40, Width = 900, Height = 700, Maximized = true });
            settings.Flush();

            var again = new HostSettings(home);
            again.Load();
            Equal("pt-BR", again.Current.Language, "language");
            Equal(false, again.Current.KeepRunning, "keep running");
            Equal(-1200.0, again.Current.Window.Left, "place");
            Core.Strings.UseHostLanguage(Path.Combine(home, "data", "frameboise"));
            string found = Core.Strings.Culture.Name;
            Core.Strings.SetLanguage("en");
            Equal("pt-BR", found, "the module finds the language where SwissTechKnife would have it");

            File.WriteAllText(Path.Combine(home, "settings.json"), "{ \"language\": ");
            again.Load();
            Equal("pt-BR", again.Current.Language, "the previous file, when the last one is damaged");
            File.WriteAllText(Path.Combine(home, "settings.json"), "{}");
            again.Load();
            Check(again.Current.KeepRunning, "what the file does not say has its default");
        }

        private static void Language()
        {
            Equal("pt-BR", StandaloneHost.LanguageOf(CultureInfo.GetCultureInfo("pt-BR")), "Brazil");
            Equal("pt-BR", StandaloneHost.LanguageOf(CultureInfo.GetCultureInfo("pt-PT")), "Portugal");
            Equal("en", StandaloneHost.LanguageOf(CultureInfo.GetCultureInfo("de-DE")), "Germany");
        }

        private static void InstallerNames()
        {
            string installer = File.ReadAllText(Path.Combine(Repository, "installer", "Frameboise.iss"));
            string program = File.ReadAllText(Path.Combine(Repository, "src", "Frameboise.App", "Program.cs"));
            foreach (string name in new[] { "MutexName", "HostTitle" })
            {
                string value = Regex.Match(program, name + " = @?\"([^\"]+)\"").Groups[1].Value;
                Check(value.Length > 0 && installer.Contains(value), name + ": " + value);
            }
        }

        private static void Life()
        {
            string home = Path.Combine(Root, "app-life");
            using (Process app = Launch(home, string.Empty))
            {
                try
                {
                    WindowTests.WaitFor(() => MainWindow(app) != IntPtr.Zero, "the window");
                    WindowTests.Pump(3000);
                    ReportMemory(app, "app, page open");

                    PostMessage(MainWindow(app), WmClose, IntPtr.Zero, IntPtr.Zero);
                    WindowTests.WaitFor(() => MainWindow(app) == IntPtr.Zero, "the window hides");
                    Check(!app.HasExited, "closing the window keeps the shortcuts");

                    using (Process second = Launch(home, string.Empty))
                    {
                        Check(second.WaitForExit(10000) && second.ExitCode == 0, "a second launch leaves");
                    }
                    WindowTests.WaitFor(() => MainWindow(app) != IntPtr.Zero, "and brings the window back");

                    PostMessage(Windows(app).Single(w => w.Value.StartsWith("Frameboise.Host")).Key, WmClose, IntPtr.Zero, IntPtr.Zero);
                    Check(app.WaitForExit(10000), "leaves when the installer asks");
                    Equal(0, app.ExitCode, "exit code");
                }
                finally
                {
                    End(app);
                }
            }
            string log = File.ReadAllText(Path.Combine(home, "frameboise.log"));
            Check(log.Contains("Exit") && !log.Contains("ERROR"), log);
            Check(File.Exists(Path.Combine(home, "settings.json")), "settings of the app");
            Check(!File.Exists(Path.Combine(home, "data", "frameboise", "settings.json")), "none of the module, where nothing was changed");
        }

        private static void AtSignIn()
        {
            using (Process app = Launch(Path.Combine(Root, "app-startup"), "--startup"))
            {
                try
                {
                    WindowTests.WaitFor(() => Windows(app).Values.Any(t => t.StartsWith("Frameboise.Host")), "the app is there");
                    WindowTests.Pump(3000);
                    ReportMemory(app, "app, only the shortcuts");
                    Check(MainWindow(app) == IntPtr.Zero, "no window");
                    PostMessage(Windows(app).Single(w => w.Value.StartsWith("Frameboise.Host")).Key, WmClose, IntPtr.Zero, IntPtr.Zero);
                    Check(app.WaitForExit(10000) && app.ExitCode == 0, "leaves");
                }
                finally
                {
                    End(app);
                }
            }
        }

        /// <summary>In this process, to look inside.</summary>
        private static void ChangeLanguage()
        {
            string home = Path.Combine(Root, "app-language");
            var host = new StandaloneHost(home, "Frameboise.Host.Tests", new LogFile(null, home));
            try
            {
                Directory.CreateDirectory(home);
                File.WriteAllText(Path.Combine(home, "settings.json"), "{\"language\":\"en\"}");
                host.Start(showWindow: true);
                MainWindow window = System.Windows.Application.Current.Windows.OfType<MainWindow>().Single();
                window.View.IsOnSettings = true;
                ShellView before = window.View;
                Equal("Settings", before.SettingsTab.Content, "English");
                before.Portuguese.IsChecked = true;
                WindowTests.WaitFor(() => window.View != before, "the window is written again");
                Equal("Configurações", window.View.SettingsTab.Content, "Portuguese");
                Check(window.View.IsOnSettings && window.View.Portuguese.IsChecked == true, "on the same page");
                Equal("pt-BR", host.Language, "kept");
                window.View.English.IsChecked = true;
                WindowTests.WaitFor(() => Equals(window.View.SettingsTab.Content, "Settings"), "and back");
            }
            finally
            {
                host.Dispose();
                Core.Strings.SetLanguage("en");
            }
            Check(!System.Windows.Application.Current.Windows.OfType<MainWindow>().Any(), "no window is left");
        }

        private static void ReportMemory(Process app, string when)
        {
            MemoryTests.Usage now = MemoryTests.Read(app);
            Console.WriteLine($"          {when,-26} task manager {now.Resident,4} MB, committed {now.Committed,4} MB");
            Check(now.Resident < 50, when + ": " + now.Resident + " MB");
        }

        // ═══ Tools ═══

        private static Process Launch(string home, string arguments)
        {
            var start = new ProcessStartInfo(typeof(StandaloneHost).Assembly.Location, arguments) { UseShellExecute = false };
            start.EnvironmentVariables["FRAMEBOISE_HOME"] = home;
            return Process.Start(start);
        }

        private static void End(Process app)
        {
            if (!app.HasExited)
            {
                app.Kill();
                app.WaitForExit();
            }
        }

        /// <summary>The app's window while it is shown. By its own style: nothing counts as visible on an invisible desktop.</summary>
        private static IntPtr MainWindow(Process app) =>
            Windows(app).Where(w => w.Value == "Frameboise" && (NativeMethods.GetWindowLongPtr(w.Key, GwlStyle).ToInt64() & WsVisible) != 0 && Width(w.Key) >= 600).Select(w => w.Key).FirstOrDefault();

        private static int Width(IntPtr window)
        {
            NativeMethods.GetWindowRect(window, out NativeMethods.RECT rect);
            return rect.Right - rect.Left;
        }

        private static Dictionary<IntPtr, string> Windows(Process app)
        {
            var found = new Dictionary<IntPtr, string>();
            NativeMethods.EnumWindows((window, data) =>
            {
                GetWindowThreadProcessId(window, out int process);
                if (process == app.Id)
                {
                    var title = new StringBuilder(256);
                    GetWindowText(window, title, title.Capacity);
                    found[window] = title.ToString();
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr window, out int process);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }
}
