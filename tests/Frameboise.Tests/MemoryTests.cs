using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Frameboise.Core;
using Frameboise.Editor;
using Frameboise.Native;
using SwissTechKnife.Sdk;
using static Frameboise.Tests.Program;
using static Frameboise.Tests.WindowTests;

namespace Frameboise.Tests
{
    /// <summary>What the module costs in memory, in a process of its own on the invisible desktop, where WPF draws without the graphics card.</summary>
    internal static class MemoryTests
    {
        /// <summary>What Task Manager may show with the page open, resting. In use, a capture adds its own pixels.</summary>
        private const long Resting = 50;
        private const long Using = 70;

        public static readonly Dictionary<string, Action> Inside = new Dictionary<string, Action>
        {
            ["Memory: a session"] = Session,
            ["Memory: what is kept ready goes after a while, and comes back at once"] = Unloading,
        };

        public static readonly Dictionary<string, Action> Opening = new Dictionary<string, Action>
        {
            ["Opening: shortcuts, then the page, in a new process"] = Open,
            ["Memory: several captures open"] = Several, // here because the other process is close to its minute
        };

        private static void Session()
        {
            Report("theme only", Resting);
            using (var host = new Host("memory"))
            {
                Pump(1500);
                Report("module started", Resting);
                Window window = OpenPage(host);
                Pump(2500);
                Report("page and settings open", Resting);
                for (int i = 0; i < 3; i++)
                {
                    Capture(host, window, i == 0);
                    Pump(1500);
                    Report("editor closed", Resting);
                }
                window.Close();
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
            }
        }

        /// <summary>Each one that stays open costs its pixels, and gives them back.</summary>
        private static void Several()
        {
            using (var host = new Host("several"))
            {
                var open = new List<EditorWindow>();
                for (int i = 1; i <= 3; i++)
                {
                    open.Add(Shoot(host, host.Entry.Controller));
                    Pump(2000);
                    Report(i + " captures open");
                }
                open.ForEach(e => e.CloseNow());
                Pump(2000);
                Report("all of them closed", Resting);
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
            }
        }

        private static void Unloading()
        {
            TimeSpan after = MemoryCare.UnloadAfter;
            MemoryCare.UnloadAfter = TimeSpan.FromSeconds(1);
            try
            {
                using (var host = new Host("unloading"))
                {
                    WaitFor(() => Kept() > 0, "ready");
                    WaitFor(() => Kept() == 0, "unloaded");
                    Pump(500);
                    Report("unloaded", Resting);
                    for (int i = 0; i < 3; i++)
                    {
                        double cold = Pick(host);
                        double warm = Pick(host);
                        Console.WriteLine($"          picker after unloading {cold:0} ms, kept ready {warm:0} ms");
                        WaitFor(() => Kept() == 0, "unloaded again");
                    }
                    Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                }
            }
            finally
            {
                MemoryCare.UnloadAfter = after;
            }
        }

        private static void Open()
        {
            DateTime born = Process.GetCurrentProcess().StartTime;
            double Since() => (DateTime.Now - born).TotalMilliseconds;
            double runtime = Since();
            using (var host = new Host("opening"))
            {
                double started = Since();
                Window window = OpenPage(host);
                bool drawn = false;
                window.Dispatcher.BeginInvoke(new Action(() => drawn = true), System.Windows.Threading.DispatcherPriority.Loaded);
                WaitFor(() => drawn, "page");
                Console.WriteLine($"          theme loaded {runtime:0} ms, shortcuts ready {started:0} ms, page drawn {Since():0} ms after the process began");
                window.Close();
            }
        }

        private static Window OpenPage(Host host)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            FrameworkElement page = host.Entry.CreateView(), settings = host.Entry.CreateSettingsView();
            Grid.SetColumn(settings, 1);
            grid.Children.Add(page);
            grid.Children.Add(settings);
            var window = new Window { Width = 1120, Height = 820, Content = grid };
            window.Show();
            ((IModuleViewLifecycle)page).OnViewShown();
            return window;
        }

        private static int Kept() => Application.Current.Windows.OfType<Frameboise.Overlay.OverlayWindow>().Count();

        private static double Pick(Host host)
        {
            var watch = Stopwatch.StartNew();
            host.Entry.Controller.Capture(CaptureKind.Screenshot);
            WaitFor(() => Visible().Count > 0, "picker");
            double took = watch.Elapsed.TotalMilliseconds;
            Pump(300);
            Press(Visible()[0], Key.Escape);
            WaitFor(() => Visible().Count == 0, "closed");
            Pump(300);
            return took;
        }

        private static void Capture(Host host, Window page, bool report)
        {
            var watch = Stopwatch.StartNew();
            host.Entry.Controller.Capture(CaptureKind.Screenshot);
            WaitFor(() => Visible().Any(w => w != page), "picker");
            Pump(30);
            Console.WriteLine($"          picker {watch.ElapsedMilliseconds} ms");
            Pump(500);
            if (report)
            {
                Report("picker open");
                var overlays = Visible().Where(w => w != page).Select(w => (Frameboise.Overlay.OverlayView)w.Content).ToList();
                int at = 0;
                Frames("picker, still", () => { });
                Frames("picker, area moving", () => { at++; overlays.ForEach(o => o.Show(new PixelRect(200 + at * 7, 150 + at * 3, 700, 420), glide: true)); });
                Frames("picker, large area", () => { at++; overlays.ForEach(o => o.Show(new PixelRect(20 + at % 40 * 3, 20, 2300, 980), glide: true)); });
            }
            watch.Restart();
            Press(Visible().First(w => w != page), Key.Enter);
            WaitFor(() => Visible().OfType<EditorWindow>().Any(), "editor");
            Pump(600);
            EditorWindow editor = Visible().OfType<EditorWindow>().Single();
            if (report)
            {
                Report("editor open");
            }
            var view = (EditorView)editor.Content;
            view.Controller.SetTool(ToolKind.Blur);
            Draw(view, new Point(100, 100), new Point(700, 500));
            view.Controller.SetTool(ToolKind.Arrow);
            view.Controller.PointerDown(new Point(300, 300), ModifierKeys.None, 6, 4);
            int step = 0;
            if (report)
            {
                Frames("editor, drawing", () => view.Controller.PointerMove(new Point(300 + step++ * 10, 700), ModifierKeys.None, 3));
            }
            view.Controller.PointerMove(new Point(900, 700), ModifierKeys.None, 3);
            view.Controller.PointerUp();
            if (report)
            {
                Point from = new Point(400, 400);
                view.Surface.Canvas.BeginMove(from);
                Frames("editor, picture moving", () => view.Surface.Canvas.MoveTo(from += new Vector(4, 2)));
                view.Surface.Canvas.EndMove();
                view.Surface.Canvas.GoHome();
            }
            Pump(300);
            view.ExportAsync(out _).GetAwaiter().GetResult();
            if (report)
            {
                Report("editor, exported");
            }
            editor.CloseNow();
            Pump(1500);
        }

        private static void Draw(EditorView view, Point from, Point to)
        {
            view.Controller.PointerDown(from, ModifierKeys.None, 6, 4);
            view.Controller.PointerMove(to, ModifierKeys.None, 3);
            view.Controller.PointerUp();
            Pump(400);
        }

        private static void Frames(string what, Action move)
        {
            var times = new List<double>();
            var watch = Stopwatch.StartNew();
            double last = 0;
            EventHandler tick = (s, e) =>
            {
                double now = watch.Elapsed.TotalMilliseconds;
                times.Add(now - last);
                last = now;
                move();
            };
            TimeSpan used = Process.GetCurrentProcess().TotalProcessorTime;
            CompositionTarget.Rendering += tick;
            Pump(800);
            CompositionTarget.Rendering -= tick;
            times.Sort();
            double busy = (Process.GetCurrentProcess().TotalProcessorTime - used).TotalMilliseconds;
            Console.WriteLine($"          {what}: {busy / times.Count:0.0} ms of processor each, {times.Count} frames, median {times[times.Count / 2]:0} ms, slowest {times[times.Count - 2]:0} ms");
        }

        private static void Report(string when, long limit = Using)
        {
            Usage now = Read();
            Console.WriteLine($"          {when,-26} task manager {now.Resident,4} MB, committed {now.Committed,4} MB, managed {GC.GetTotalMemory(false) >> 20,3} MB");
            Check(now.Resident <= limit, $"{when}: {now.Resident} MB, more than {limit}");
        }

        internal struct Usage
        {
            public long Resident;
            public long Committed;
        }

        internal static Usage Read() => Read(Process.GetCurrentProcess());

        internal static Usage Read(Process process)
        {
            var counters = new PROCESS_MEMORY_COUNTERS_EX2 { cb = Marshal.SizeOf(typeof(PROCESS_MEMORY_COUNTERS_EX2)) };
            GetProcessMemoryInfo(process.Handle, ref counters, counters.cb);
            return new Usage { Resident = (long)counters.PrivateWorkingSetSize >> 20, Committed = (long)counters.PrivateUsage >> 20 };
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS_EX2
        {
            public int cb;
            public int PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage, PrivateWorkingSetSize;
            public ulong SharedCommitUsage;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool GetProcessMemoryInfo(IntPtr process, ref PROCESS_MEMORY_COUNTERS_EX2 counters, int size);
    }
}
