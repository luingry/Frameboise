using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Editor;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Recording;
using Frameboise.Ui;
using SwissTechKnife.Sdk;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    /// <summary>
    /// The tests that need real windows and a clipboard. They run in a second process on a window station of their
    /// own: invisible, with its own clipboard, focus and shortcuts, so the desktop in use is never touched. Input is
    /// raised inside the process, never sent to Windows.
    /// </summary>
    internal static class WindowTests
    {
        public const string Argument = "--invisible-desktop";

        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["Windows: editor, picker, clipboard and module, on an invisible desktop"] = () => RunInside("windows"),
            ["Windows: copying text, on an invisible desktop"] = () => RunInside("text"),
            ["Windows: the app without SwissTechKnife, on an invisible desktop"] = () => RunInside("app"),
            ["Memory: at rest, in use and after it, on an invisible desktop"] = () => RunInside("memory"),
            ["Memory: opening, on an invisible desktop"] = () => RunInside("opening"),
        };

        public static readonly Dictionary<string, Action> Inside = new Dictionary<string, Action>
        {
            ["Clipboard: image as PNG and bitmap, file as a drop"] = Clipboards,
            ["Editor window: copy, the question before losing edits, settings kept"] = EditorWindows,
            ["Editor window: a right click asks before discarding"] = RightClick,
            ["Editor window: comes off the screen with a fade and a shadow"] = () => Arriving(true),
            ["Editor window: the same with the animations of Windows off"] = () => Arriving(false),
            ["Editor window: the controls leave while the area moves"] = MovingArea,
            ["Editor window: in place, saves by itself where the settings say"] = SavingInPlace,
            ["Module: idle uses no processor, timer or process"] = Idle,
            ["Module: starts, picks an area, edits it, stops clean"] = Module,
            ["Module: a failed recording says so and leaves nothing"] = FailedRecording,
            ["Module: stopping while the picker opens leaves no window"] = StopWhilePicking,
            ["Module: scrolls an area and opens the tall picture"] = Scrolls,
            ["Module: a new capture leaves the open ones as they are"] = CaptureAgain,
            ["Module: open captures stay out of a recording"] = RecordAgain,
            ["Editor window: several at once, controls only for the one in use"] = Several,
            ["Settings: pressing a used shortcut asks before replacing it, also in open editors"] = ReplacingShortcut,
            ["Result card: shows and leaves"] = Card,
            ["Result card: not saved yet, it waits and asks before discarding"] = UnsavedCard,
        };

        // ═══ The invisible desktop ═══

        /// <param name="part">Which tests the second process runs: memory is measured in a process that did nothing else.</param>
        private static void RunInside(string part)
        {
            IntPtr original = GetProcessWindowStation();
            IntPtr station = CreateWindowStation(null, 0, GenericAll, IntPtr.Zero);
            if (station == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            IntPtr desktop;
            SetProcessWindowStation(station);
            try
            {
                desktop = CreateDesktop("frameboise", null, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
            }
            finally
            {
                SetProcessWindowStation(original);
            }
            if (desktop == IntPtr.Zero)
            {
                throw new Win32Exception();
            }
            string report = Path.Combine(Root, part + ".txt");
            var startup = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), lpDesktop = NameOf(station) + "\\frameboise" };
            var line = new StringBuilder(RecordRequest.Quote(Process.GetCurrentProcess().MainModule.FileName) + " " + Argument + " " + part + " " + RecordRequest.Quote(report));
            if (!CreateProcess(null, line, IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow, IntPtr.Zero, null, ref startup, out PROCESS_INFORMATION child))
            {
                throw new Win32Exception();
            }
            try
            {
                bool ended = WaitForSingleObject(child.hProcess, 60000) == 0;
                if (!ended)
                {
                    TerminateProcess(child.hProcess, 1);
                }
                string text = ReadShared(report);
                Console.Write(string.Concat(text.Split('\n').Where(l => l.Trim().Length > 0).Select(l => "        " + l.TrimEnd() + Environment.NewLine)));
                Check(ended, "did not end in a minute");
                Check(text.Contains(" 0 failed"), "see the lines above");
            }
            finally
            {
                CloseHandle(child.hThread);
                CloseHandle(child.hProcess);
                CloseDesktop(desktop);
                CloseWindowStation(station);
            }
        }

        /// <summary>Also while a process that was just ended still holds the file: what it got to is what matters then.</summary>
        private static string ReadShared(string path)
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }
            using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                return reader.ReadToEnd();
            }
        }

        /// <summary>Refuses to go on where a window could be seen, and sends the output to the file the parent reads.</summary>
        public static void RequireInvisibleDesktop()
        {
            string station = NameOf(GetProcessWindowStation());
            if (string.Equals(station, "WinSta0", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("This part runs only on an invisible desktop.");
                Environment.Exit(2);
            }
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // as inside a running application
            // That desktop has no pixels to read.
            FrozenScreen.Source = monitor =>
            {
                var pixels = new byte[monitor.Bounds.Width * 4]; // one row, for all of them
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = (byte)(200 + i % 40);
                }
                return FrozenScreen.FromPixels(monitor, pixels, 0);
            };
            Console.SetOut(new StreamWriter(Environment.GetCommandLineArgs().Last()) { AutoFlush = true });
        }

        public static Dictionary<string, Action> Part(string[] args)
        {
            switch (args[Array.IndexOf(args, Argument) + 1])
            {
                case "memory": return MemoryTests.Inside;
                case "opening": return MemoryTests.Opening;
                case "app": return AppTests.Inside;
                case "text": return TextTests.Inside;
                default: return Inside;
            }
        }

        private static string NameOf(IntPtr station)
        {
            var name = new StringBuilder(256);
            GetUserObjectInformation(station, 2, name, name.Capacity * 2, out _);
            return name.ToString();
        }

        // ═══ Tools ═══

        internal static void WaitFor(Func<bool> done, string what, int seconds = 12)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(seconds);
            while (!done())
            {
                Check(DateTime.UtcNow < until, "timed out: " + what);
                Pump(15);
            }
        }

        internal static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        private static void Wait(Task task)
        {
            WaitFor(() => task.IsCompleted, "task");
            task.GetAwaiter().GetResult();
        }

        internal static void Press(Window window, Key key) =>
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

        internal static List<Window> Visible() => Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible).ToList();

        private static BitmapSource Picture() => EditorTests.Paint(320, 200, dc =>
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 320, 200));
            dc.DrawRectangle(System.Windows.Media.Brushes.Crimson, null, new Rect(20, 20, 60, 40));
        });

        internal sealed class Host : IModuleContext, IModuleLog, IDisposable
        {
            public readonly List<string> Notices = new List<string>();
            public readonly List<string> Errors = new List<string>();

            public Host(string name)
            {
                DataDirectory = Path.Combine(Root, name, "data", "frameboise");
                Directory.CreateDirectory(DataDirectory);
                Videos = Path.Combine(Root, name, "videos");
                var store = new SettingsStore(DataDirectory);
                store.Load();
                store.Update(s => s.SaveFolder = Videos);
                store.Flush();
                Entry = new FrameboiseModule();
                Entry.Initialize(this);
                Entry.Start();
            }

            public FrameboiseModule Entry { get; }

            public string Videos { get; }

            public string ModuleId => "frameboise";

            public Version ModuleVersion => new Version(0, 1, 0);

            public Version HostVersion => new Version(0, 0, 0);

            public string InstallDirectory => AppDomain.CurrentDomain.BaseDirectory;

            public string DataDirectory { get; }

            public Dispatcher Dispatcher => Dispatcher.CurrentDispatcher;

            public IModuleLog Log => this;

            public void Notify(string message, NotificationKind kind = NotificationKind.Info) => Notices.Add(message);

            public void ShowModulePage()
            {
            }

            public void Info(string message)
            {
                if (Diagnostics.Tracing)
                {
                    Console.WriteLine($"          {DateTime.Now:ss.fff} {message}");
                }
            }

            public void Warn(string message)
            {
            }

            public void Error(string message, Exception exception = null) => Errors.Add(message + " " + exception);

            public void Dispose()
            {
                Entry.Stop();
                Entry.Dispose();
            }
        }

        // ═══ Tests ═══

        private static void Clipboards()
        {
            using (var owner = new HotkeyWindow())
            {
                BitmapSource image = Picture();
                Wait(ClipboardWriter.SetImageAsync(owner.Handle, image));
                var png = (MemoryStream)Clipboard.GetData("PNG");
                Check(png != null, "PNG");
                BitmapSource back = BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(back.PixelWidth == 320 && back.PixelHeight == 200, "PNG size");
                BitmapSource bitmap = Clipboard.GetImage();
                Check(bitmap != null && bitmap.PixelWidth == 320, "bitmap");
                var pixel = new byte[4];
                new FormatConvertedBitmap(bitmap, System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(new Int32Rect(30, 30, 1, 1), pixel, 4, 0);
                Check(pixel[2] == 0xDC && pixel[1] == 0x14 && pixel[0] == 0x3C, "the right way up, in the right colors");

                string file = Path.Combine(Root, "á clip.mp4");
                File.WriteAllText(file, "x");
                Wait(ClipboardWriter.SetFileAsync(owner.Handle, file));
                Equal(file, Clipboard.GetFileDropList().Cast<string>().Single(), "file");
            }
        }

        private static void EditorWindows()
        {
            using (var owner = new HotkeyWindow())
            {
                var settings = new SettingsStore(null);
                EditorWindow editor = OpenEditor(settings, owner);
                var view = (EditorView)editor.Content;
                Press(editor, Key.R);
                Equal(ToolKind.Rectangle, view.Controller.Tool, "a letter picks the tool");
                view.Controller.PointerDown(new Point(40, 40), ModifierKeys.None, 6, 4);
                view.Controller.PointerMove(new Point(200, 120), ModifierKeys.None, 3);
                view.Controller.PointerUp();
                view.Controller.ChangeStyle(s => s.WithSize(11));
                editor.Close();
                Check(editor.IsVisible && view.IsQuestionOpen, "asks before losing edits");
                Press(editor, Key.Escape);
                Pump(300);
                Check(editor.IsVisible && !view.IsQuestionOpen, "Esc keeps editing");
                Clipboard.Clear();
                settings.Update(s => s.CloseAfterCopy = false);
                view.HandleKey(Key.C, ModifierKeys.Control, (char)0);
                WaitFor(() => Clipboard.ContainsImage() && !view.Controller.IsDirty, "copied");
                Check(editor.IsVisible, "stays open when the settings say so");
                BitmapSource copied = Clipboard.GetImage();
                Check(copied.PixelWidth == 200 && copied.PixelHeight == 120, "only the area is copied");
                editor.Close();
                Check(!editor.IsVisible, "nothing to lose: closes");
                Equal(11.0, settings.Current.StyleOf(ToolKind.Rectangle).Size, "the tool's size is remembered");

                settings.Update(s => s.CloseAfterCopy = true);
                Clipboard.Clear();
                editor = OpenEditor(settings, owner);
                ((EditorView)editor.Content).HandleKey(Key.C, ModifierKeys.Control, (char)0);
                WaitFor(() => !editor.IsVisible, "copying closes it");
                Check(Clipboard.ContainsImage(), "with the image copied");
            }
        }

        /// <summary>A right click asks before discarding, with or without edits, and with the animations of Windows on or off.</summary>
        private static void RightClick()
        {
            Func<bool> windows = Theme.Animates;
            try
            {
                using (var owner = new HotkeyWindow())
                {
                    var settings = new SettingsStore(null);
                    EditorWindow editor;
                    EditorView view;
                    foreach ((bool edited, bool animated) in new[] { (false, true), (true, false) })
                    {
                        Theme.Animates = () => animated;
                        Clipboard.Clear();
                        editor = OpenEditor(settings, owner);
                        view = (EditorView)editor.Content;
                        if (edited)
                        {
                            view.Controller.SetTool(ToolKind.Rectangle);
                            view.Controller.PointerDown(new Point(40, 40), ModifierKeys.None, 6, 4);
                            view.Controller.PointerMove(new Point(200, 120), ModifierKeys.None, 3);
                            view.Controller.PointerUp();
                        }
                        RightButton(view.Surface.Canvas, Mouse.PreviewMouseUpEvent);
                        Check(editor.IsVisible && !view.IsQuestionOpen, "a release that began elsewhere, as in the picker, does nothing");
                        RightButton(view.Surface.Canvas, Mouse.PreviewMouseDownEvent);
                        Check(!view.IsQuestionOpen, "nor does the press alone");
                        RightButton(view.Surface.Canvas, Mouse.PreviewMouseUpEvent);
                        Check(editor.IsVisible && view.IsQuestionOpen && view.QuestionTitle.Text == Strings.Get("Discard.Title"), "a right click asks");
                        Press(editor, Key.Escape);
                        WaitFor(() => !view.IsQuestionOpen, "Esc keeps the capture");
                        for (int i = 0; i < 2; i++)
                        {
                            RightButton(view.Surface.Canvas, Mouse.PreviewMouseDownEvent);
                            RightButton(view.Surface.Canvas, Mouse.PreviewMouseUpEvent);
                        }
                        Check(editor.IsVisible && view.IsQuestionOpen, "a second right click is not an answer");
                        view.CloseDiscard.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Check(!editor.IsVisible, "Discard closes it");
                        Check(!Clipboard.ContainsImage(), "and copies nothing");
                    }
                }
            }
            finally
            {
                Theme.Animates = windows;
            }
        }

        private static void RightButton(UIElement target, RoutedEvent what) =>
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = what });

        private static readonly PixelRect Place = new PixelRect(40, 30, 320, 200);

        /// <summary>The sample picture on a corner of the screen, with a part of it chosen.</summary>
        private static EditorWindow OpenEditor(SettingsStore settings, HotkeyWindow owner)
        {
            var editor = new EditorWindow(new Shot(Picture(), Place, new PixelRect(60, 50, 200, 120), MonitorInfo.All(), new DateTime(2026, 12, 26, 14, 3, 22)), settings, owner.Handle, null);
            bool painted = false;
            editor.Open(() => painted = true);
            WaitFor(() => painted, "painted");
            WaitFor(() => ((EditorView)editor.Content).Surface.Canvas.Remaining.Length == 0, "in the center");
            return editor;
        }

        private static void Arriving(bool animated)
        {
            Func<bool> windows = Theme.Animates;
            Theme.Animates = () => animated;
            Theme.Resources["Motion.Center"] = new Duration(TimeSpan.FromSeconds(3)); // over the merged one: a slow machine must not miss the way
            try
            {
                ArrivingWith(animated);
            }
            finally
            {
                Theme.Animates = windows;
                Theme.Resources.Remove("Motion.Center");
            }
        }

        private static void ArrivingWith(bool animated)
        {
            using (var owner = new HotkeyWindow())
            {
                var area = new PixelRect(110, 90, 120, 40);
                var editor = new EditorWindow(new Shot(Picture(), Place, area, MonitorInfo.All(), DateTime.Now), new SettingsStore(null), owner.Handle, null);
                EditorCanvas canvas = ((EditorView)editor.Content).Surface.Canvas;
                double lift = -1, inside = -1;
                var view = (EditorView)editor.Content;
                Rect start = Rect.Empty, waiting = Rect.Empty;
                byte[] below = null;
                // The canvas at a point of the desktop, and how opaque it is there.
                byte[] Pixel(int x, int y)
                {
                    var image = new RenderTargetBitmap(Place.Width, Place.Height, 96 * canvas.Dpi, 96 * canvas.Dpi, System.Windows.Media.PixelFormats.Pbgra32);
                    image.Render(canvas);
                    var pixel = new byte[4];
                    image.CopyPixels(new Int32Rect(x - Place.Left, y - Place.Top, 1, 1), pixel, 4, 0);
                    return pixel;
                }
                double At(int x, int y) => Pixel(x, y)[3] / 255.0;
                editor.Show(); // laid out and drawn before: what it holds back must go again
                editor.Hide();
                editor.Open(() =>
                {
                    lift = canvas.Lift;
                    start = canvas.SheetArea;
                    waiting = view.ControlsBounds;
                    below = Pixel(150, area.Bottom + 3);
                    inside = At(150, 115);
                });
                WaitFor(() => lift >= 0, "painted");
                if (animated)
                {
                    Check(lift < 0.5, "the shadow is not there at first");
                    var source = new byte[4];
                    new FormatConvertedBitmap(Picture(), System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(150 - Place.Left, area.Bottom + 3 - Place.Top, 1, 1), source, 4, 0);
                    System.Windows.Media.Color dim = Theme.Color("Color.Pick.Dim");
                    double expected = source[1] * (1 - dim.A / 255.0) + dim.G * dim.A / 255.0;
                    Check(below[3] == 255 && Math.Abs(below[1] - expected) < 4, $"the picker's screen still is, with nothing over it: {below[1]}, expected {expected:0}");
                }
                Equal(1.0, inside, "the picture never blinks");
                double dpi = canvas.Dpi;
                Point MiddleOf(Rect r) => new Point((r.Left + r.Width / 2) * dpi, (r.Top + r.Height / 2) * dpi);
                bool Near(Point a, Point b) => (a - b).Length < 1.5;
                if (animated)
                {
                    Check(Near(MiddleOf(start), new Point(area.Left - Place.Left + area.Width / 2, area.Top - Place.Top + area.Height / 2)), $"begins where it was taken: {start}");
                    bool between = false;
                    WaitFor(() =>
                    {
                        between |= canvas.SheetArea.Left > start.Left && canvas.Remaining.X > 0;
                        return canvas.Remaining.Length == 0;
                    }, "in the center");
                    Check(between, "it slides there, it does not jump");
                }
                WaitFor(() => canvas.Remaining.Length == 0, "in the center");
                Check(Near(MiddleOf(canvas.SheetArea), new Point(Place.Width / 2, Place.Height / 2)), $"the center of what shows it: {canvas.SheetArea}");
                Equal(waiting, view.ControlsBounds, "the controls were already waiting there");
                area = new PixelRect(Place.Left + (int)Math.Round(canvas.SheetArea.Left * dpi), Place.Top + (int)Math.Round(canvas.SheetArea.Top * dpi), area.Width, area.Height);
                WaitFor(() => canvas.Lift == 1 && At(150, area.Bottom + 3) < 1, "arrived, and the frozen screen gone");
                double near = At(150, area.Bottom + 3), far = At(150, area.Bottom + 30), beyond = At(150, area.Bottom + 75);
                Check(near > 0.3 && far > 0 && far < near && beyond == 0, $"a shadow that fades away from the picture: {near:0.00}, {far:0.00}, {beyond:0.00}");
                Equal(1.0, At(150, 115), "the picture is whole");
                editor.CloseNow();

                // Taken over on the way: it stays where it got to, and 100% is that place.
                if (animated)
                {
                    editor = new EditorWindow(new Shot(Picture(), Place, new PixelRect(45, 35, 60, 40), MonitorInfo.All(), DateTime.Now), new SettingsStore(null), owner.Handle, null);
                    canvas = ((EditorView)editor.Content).Surface.Canvas;
                    editor.Open(() => { });
                    WaitFor(() => canvas.SheetArea.Left * dpi > 40 && canvas.Remaining.X > 0, "on the way");
                    canvas.BeginMove(new Point(50, 50));
                    Rect caught = canvas.SheetArea;
                    canvas.EndMove();
                    Pump(500);
                    Equal(caught, canvas.SheetArea, "caught on the way");
                    canvas.ZoomBy(1);
                    canvas.GoHome();
                    Equal(caught, canvas.SheetArea, "and 100% is there");
                    editor.CloseNow();
                }

                // What was scrolled is not where it was taken: all of it fades in.
                double opacity = -1;
                editor = new EditorWindow(Shot.Tall(Picture(), area, MonitorInfo.All()[0], DateTime.Now), new SettingsStore(null), owner.Handle, null);
                canvas = ((EditorView)editor.Content).Surface.Canvas;
                editor.Open(() => opacity = canvas.Opacity);
                WaitFor(() => opacity >= 0, "painted");
                Check(!animated || opacity < 0.5, "a tall picture begins invisible");
                WaitFor(() => canvas.Opacity == 1, "and appears");
                editor.CloseNow();
            }
        }

        private static void MovingArea()
        {
            using (var owner = new HotkeyWindow())
            {
                EditorWindow editor = OpenEditor(new SettingsStore(null), owner);
                var view = (EditorView)editor.Content;
                EditorController c = view.Controller;
                WaitFor(() => view.Controls.Opacity > 0.99, "controls shown");
                EditorCanvas canvas = view.Surface.Canvas;
                Rect before = canvas.SheetArea;
                Point At() => new Point(System.Windows.Controls.Canvas.GetLeft(view.Controls), System.Windows.Controls.Canvas.GetTop(view.Controls));
                double beside = At().Y - before.Top;
                void Follows(string when) => WaitFor(() => Math.Abs(canvas.SheetArea.Top + beside - At().Y) < 0.01, "the controls keep next to it, " + when);
                canvas.BeginMove(new Point(100, 90));
                Pump(100);
                Check(view.Controls.Opacity > 0.99, "a press alone hides nothing");
                canvas.MoveTo(new Point(110, 95));
                WaitFor(() => view.Controls.Opacity < 0.01, "gone while it moves");
                WaitFor(() => view.Controls.Opacity > 0.99, "back when it stops, still held");
                Follows("still held");
                canvas.MoveTo(new Point(120, 100));
                WaitFor(() => view.Controls.Opacity < 0.01, "gone again");
                canvas.EndMove();
                WaitFor(() => view.Controls.Opacity > 0.99, "back on release");
                Follows("released");
                Equal(before.Left + 20, canvas.SheetArea.Left, "and the picture moved");
                Equal(new PixelRect(20, 20, 200, 120), c.State.Crop, "with the same area in it");
                canvas.ZoomBy(1);
                canvas.GoHome();
                Equal(before.Left + 20, canvas.SheetArea.Left, "100% is where it was left");
                // Placed by hand, they still go along with the picture.
                WaitFor(() => view.Controls.Opacity > 0.99, "shown");
                view.PutControls(new Point(0, 60));
                beside = At().Y - canvas.SheetArea.Top;
                canvas.BeginMove(new Point(0, 0));
                canvas.MoveTo(new Point(0, 15));
                Equal(60.0, At().Y, "not while it moves");
                canvas.EndMove();
                Follows("where the user put them");
                Equal(75.0, view.ControlsBounds.Y, "by as much as the picture");
                canvas.BeginMove(new Point(0, 0));
                canvas.MoveTo(new Point(-5000, 0));
                canvas.EndMove();
                Check(canvas.SheetArea.Right > 0, "it cannot be lost");
                Check(c.StartFraming(canvas.ToImage(canvas.SheetArea.BottomRight), 6, 4), "on a corner");
                c.PointerMove(canvas.ToImage(canvas.SheetArea.BottomRight) + new Vector(-20, -20), ModifierKeys.None, 3);
                WaitFor(() => view.Controls.Opacity < 0.01, "gone while it changes size");
                c.PointerUp();
                WaitFor(() => view.Controls.Opacity > 0.99, "back again");
                Equal(180, c.State.Crop.Width, "resized");
                editor.CloseNow();
            }
        }

        private static void SavingInPlace()
        {
            using (var owner = new HotkeyWindow())
            {
                string folder = Path.Combine(Root, "shots"), expected = Path.Combine(folder, "Frameboise 2026-12-26 14.03.22.png");
                var settings = new SettingsStore(null);
                settings.Update(s => s.SaveFolder = folder);
                Check(settings.Current.AutoSave, "on by default");
                EditorWindow editor = OpenEditor(settings, owner);
                NativeMethods.GetWindowRect(editor.Handle, out NativeMethods.RECT rect);
                Equal(Place, PixelRect.FromEdges(rect.Left, rect.Top, rect.Right, rect.Bottom), "exactly over what it shows");
                Equal(1.0, ((EditorView)editor.Content).Surface.Canvas.Zoom, "at 100%");
                Check(!Directory.Exists(folder), "nothing is saved before Save");
                string saved = null;
                editor.SavedAndClosed += path => saved = path;
                ((EditorView)editor.Content).HandleKey(Key.S, ModifierKeys.Control, (char)0);
                WaitFor(() => saved != null, "saved");
                Check(!editor.IsVisible, "and closed");
                Equal(expected, saved, "path");
                BitmapSource image = BitmapFrame.Create(new Uri(saved), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(image.PixelWidth == 200 && image.PixelHeight == 120, "only the area");

                settings.Update(s => s.CloseAfterCopy = false);
                editor = OpenEditor(settings, owner);
                ((EditorView)editor.Content).HandleKey(Key.S, ModifierKeys.Control, (char)0);
                WaitFor(() => Directory.GetFiles(folder, "*.png").Length == 2, "a second one never replaces the first");
                Check(editor.IsVisible, "stays open when the settings say so");
                editor.CloseNow();
            }
        }

        private static void CaptureAgain()
        {
            using (var host = new Host("again"))
            {
                CaptureController controller = host.Entry.Controller;
                EditorWindow first = Shoot(host, controller);
                Annotate(first);
                EditorWindow second = Shoot(host, controller);
                Check(first.IsVisible && second.IsVisible, "both stay open");
                Check(!((EditorView)first.Content).IsQuestionOpen, "and nothing is asked: no edit is lost");
                WaitFor(() => first.Content is EditorView view && view.Opacity == 1, "the first one is back in view");
                Check(second.IsActive && !first.IsActive, "the new one has the focus");
                WaitFor(() => ((EditorView)second.Content).Controls.Opacity == 1 && ((EditorView)first.Content).Controls.Opacity == 0, "and is the only one with controls");

                // While the next one is chosen they are off the screen; canceled, they return as they were.
                controller.Capture(CaptureKind.Screenshot);
                WaitFor(() => Visible().Any(w => !(w is EditorWindow)) || host.Errors.Count > 0, "picker");
                Equal(0, Visible().OfType<EditorWindow>().Count(), "out of the picture");
                Press(Visible().First(), Key.Escape);
                WaitFor(() => Visible().OfType<EditorWindow>().Count() == 2 && Visible().Count == 2, "both are back");
                WaitFor(() => second.IsActive, "and the focus is where it was");
                Check(((EditorView)first.Content).Controller.IsDirty, "with the edits");

                second.CloseNow();
                Check(first.IsVisible, "closing one leaves the other");
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                Shoot(host, controller);
            }
            Pump(200);
            Equal(0, Visible().Count, "stopping closes all of them");
        }

        private static void RecordAgain()
        {
            using (var host = new Host("aside"))
            {
                CaptureController controller = host.Entry.Controller;
                EditorWindow editor = Shoot(host, controller);
                controller.Capture(CaptureKind.Video);
                WaitFor(() => Visible().Any(w => !(w is EditorWindow)) || host.Errors.Count > 0, "picker");
                Press(Visible().First(w => !(w is EditorWindow)), Key.Enter);
                WaitFor(() => controller.IsRecording, "recording");
                Check(!editor.IsVisible, "not in the recording");
                WaitFor(() => !controller.IsRecording || Directory.Exists(host.Videos) && Directory.GetFiles(host.Videos).Length > 0, "started or failed");
                if (controller.IsRecording)
                {
                    controller.Capture(CaptureKind.Video);
                }
                WaitFor(() => !controller.IsRecording && editor.IsVisible, "back when it ends");
            }
            WaitFor(() => Visible().Count == 0, "no window left");
        }

        private static void Several()
        {
            using (var owner = new HotkeyWindow())
            {
                var settings = new SettingsStore(null);
                var open = new List<EditorWindow>();
                EditorWindow Next(PixelRect area)
                {
                    var place = new PixelRect(0, 0, 640, 400);
                    BitmapSource picture = EditorTests.Paint(640, 400, dc => dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 640, 400)));
                    var editor = new EditorWindow(new Shot(picture, place, area, MonitorInfo.All(), DateTime.Now), settings, owner.Handle, null);
                    editor.Others = () => open.Where(e => e != editor);
                    bool painted = false;
                    editor.Open(() => painted = true);
                    WaitFor(() => painted && ((EditorView)editor.Content).Surface.Canvas.Remaining.Length == 0, "in place");
                    open.Add(editor);
                    editor.BringForward();
                    return editor;
                }
                EditorView ViewOf(EditorWindow editor) => (EditorView)editor.Content;
                Rect Picture(EditorWindow editor) => ViewOf(editor).Surface.Canvas.SheetArea;

                EditorWindow a = Next(new PixelRect(0, 0, 200, 100)), b = Next(new PixelRect(300, 200, 200, 100)), c = Next(new PixelRect(0, 0, 200, 100));
                double step = Theme.Number("Editor.Cascade");
                Check((Picture(b).TopLeft - Picture(a).TopLeft - new Vector(step, step)).Length < 2, $"the second one is not right over the first: {Picture(a)}, {Picture(b)}");
                Check((Picture(c).TopLeft - Picture(b).TopLeft - new Vector(step, step)).Length < 2, "nor the third over either");
                EditorWindow whole = Next(new PixelRect(0, 0, 640, 400)), again = Next(new PixelRect(0, 0, 640, 400));
                Equal(Picture(whole), Picture(again), "one as large as the screen has nowhere to go");
                whole.CloseNow();
                again.CloseNow();
                open.Remove(whole);
                open.Remove(again);

                // The controls: for the one with the focus or under the pointer.
                a.BringForward();
                WaitFor(() => a.IsActive && ViewOf(a).Controls.Opacity == 1 && ViewOf(b).Controls.Opacity == 0 && ViewOf(c).Controls.Opacity == 0, "only the one with the focus has controls");
                Check(!ViewOf(b).Controls.IsHitTestVisible, "hidden, they take no click");
                ViewOf(b).PointerAt(new Point(Picture(b).Left - 20, Picture(b).Top + 20));
                Pump(100);
                Equal(0.0, ViewOf(b).Controls.Opacity, "its shadow is not the picture");
                ViewOf(b).PointerAt(new Point(Picture(b).Left + 20, Picture(b).Top + 20));
                WaitFor(() => ViewOf(b).Controls.Opacity == 1, "shown with the pointer over it");
                ViewOf(b).PointerLeft();
                Pump(150);
                ViewOf(b).PointerAt(new Point(Picture(b).Left - 10, Picture(b).Top - 5));
                Pump(700);
                Equal(1.0, ViewOf(b).Controls.Opacity, "it came back in time, on the way to the controls");
                ViewOf(b).PointerLeft();
                WaitFor(() => ViewOf(b).Controls.Opacity == 0, "gone after the pointer");
                Equal(1.0, ViewOf(a).Controls.Opacity, "the focus still counts");

                // With a tool active the window takes the mouse everywhere, but not over another capture.
                double dpi = ViewOf(a).Surface.Canvas.Dpi;
                bool Passes(Point p) => SendMessage(a.Handle, NativeMethods.WM_NCHITTEST, IntPtr.Zero, new IntPtr((int)(p.Y * dpi) << 16 | (int)(p.X * dpi))).ToInt64() == NativeMethods.HTTRANSPARENT;
                ViewOf(a).Controller.SetTool(ToolKind.Rectangle);
                Pump(300);
                Point onlyC = Picture(c).BottomRight - new Vector(4, 4), shared = Picture(a).BottomRight - new Vector(4, 4);
                Check(!ViewOf(a).ControlsBounds.Contains(onlyC), "the test's point is free");
                Check(Passes(onlyC), "the mouse goes to the other capture");
                Check(!Passes(shared), "not where this one is above it");
                Check(!Passes(new Point(2, Picture(a).Bottom + 20)), "nor where there is no other: a tool draws there");

                // Each one remembers only what was changed in it.
                ViewOf(b).Controller.SetTool(ToolKind.Rectangle);
                ViewOf(b).Controller.ChangeStyle(s => s.WithSize(17));
                b.CloseNow();
                ViewOf(a).Controller.SetTool(ToolKind.Arrow);
                ViewOf(a).Controller.ChangeStyle(s => s.WithSize(23));
                a.CloseNow();
                c.CloseNow();
                Equal(17.0, settings.Current.StyleOf(ToolKind.Rectangle).Size, "kept, although another one closed later");
                Equal(23.0, settings.Current.StyleOf(ToolKind.Arrow).Size, "and what that one changed");
            }
        }

        private static void Annotate(EditorWindow editor)
        {
            var view = (EditorView)editor.Content;
            view.Controller.SetTool(ToolKind.Rectangle);
            view.Controller.PointerDown(new Point(40, 40), ModifierKeys.None, 6, 4);
            view.Controller.PointerMove(new Point(200, 160), ModifierKeys.None, 3);
            view.Controller.PointerUp();
            Pump(100);
        }

        internal static EditorWindow Shoot(Host host, CaptureController controller)
        {
            List<Window> before = Visible();
            controller.Capture(CaptureKind.Screenshot);
            WaitFor(() => Visible().Except(before).Any() || host.Errors.Count > 0, "picker");
            Press(Visible().Except(before).First(), Key.Enter);
            WaitFor(() => Visible().OfType<EditorWindow>().Except(before).Any() && Visible().Count == before.Count + 1, "editor, and the ones before it");
            Pump(50);
            return Visible().OfType<EditorWindow>().Except(before).Cast<EditorWindow>().Single();
        }

        private static void UnsavedCard()
        {
            using (var owner = new HotkeyWindow())
            {
                string file = Path.Combine(Root, "unsaved.mp4");
                File.WriteAllText(file, "not really a video");
                var card = new ResultCard(new EngineEvent { Name = "stopped", Path = file, Milliseconds = 8000, Bytes = 18, Width = 640, Height = 360 }, null, MonitorInfo.All()[0], owner.Handle, saved: false);
                WaitFor(() => Visible().Count == 1, "shown");
                var view = Descendants(Visible()[0]).OfType<CardView>().Single();
                bool discard = false;
                view.DeleteRequested += () => discard = true;
                Check(Button(view, "Card.Folder").Visibility != Visibility.Visible, "no location to open yet");
                Button(view, "Window.Close").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Pump(100);
                Check(!discard && Visible().Count == 1 && File.Exists(file), "the first click only asks");
                view.SetSaved(true);
                Check(Button(view, "Card.Folder").Visibility == Visibility.Visible, "saved: its location can be opened");
                card.CloseNow();
                Check(File.Exists(file), "the file stays");
            }
        }

        private static System.Windows.Controls.Button Button(DependencyObject root, string name) =>
            Descendants(root).OfType<System.Windows.Controls.Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == Strings.Get(name));

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (DependencyObject deeper in Descendants(child))
                {
                    yield return deeper;
                }
            }
        }

        private static void Idle()
        {
            using (var host = new Host("idle"))
            {
                Pump(1500);
                Process self = Process.GetCurrentProcess();
                TimeSpan before = self.TotalProcessorTime;
                var clock = Stopwatch.StartNew();
                var frame = new DispatcherFrame();
                Task.Delay(4000).ContinueWith(t => frame.Continue = false);
                Dispatcher.PushFrame(frame); // the message loop, as in the host; nothing else
                self.Refresh();
                double used = (self.TotalProcessorTime - before).TotalMilliseconds;
                Console.WriteLine($"          {used:0} ms of processor in {clock.ElapsedMilliseconds} ms");
                Check(used <= 60, "idle used " + used + " ms");
                Check(Process.GetProcessesByName("frameboise-engine").All(p => p.StartTime < self.StartTime), "the engine is running");
            }
        }

        private static void Module()
        {
            using (var host = new Host("module"))
            {
                Pump(400);
                Equal(0, Visible().Count, "idle: no window");
                CaptureController controller = host.Entry.Controller;
                Check(controller.StateOf(CaptureKind.Screenshot) != HotkeyState.Off, "shortcut asked for"); // Windows grants none on a desktop nobody uses
                controller.Capture(CaptureKind.Screenshot);
                WaitFor(() => Visible().Count > 0 || host.Errors.Count > 0, "picker");
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                Press(Visible()[0], Key.Escape);
                WaitFor(() => Visible().Count == 0, "Esc closes the picker");
                Pump(50); // the canceled capture ends on the next turn of the loop

                controller.Capture(CaptureKind.Screenshot);
                WaitFor(() => Visible().Count > 0, "picker again");
                Press(Visible()[0], Key.Enter);
                WaitFor(() => Visible().OfType<EditorWindow>().Any(), "the whole screen opens in the editor");
                Pump(300);
                Equal(1, Visible().Count, "only the editor is left");
                Check(host.Entry.CreateView() != null && host.Entry.CreateSettingsView() != null, "page and settings");
                Equal(6, host.Entry.CreateTrayMenuItems().Count(), "menu");
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
            }
            Pump(300);
            Equal(0, Visible().Count, "stopping closes everything");
        }

        private static void ReplacingShortcut()
        {
            using (var host = new Host("shortcuts"))
            {
                CaptureController controller = host.Entry.Controller;
                var settings = (Views.SettingsView)host.Entry.CreateSettingsView();
                var window = new Window { Content = settings, Width = 600, Height = 800 };
                var editor = new EditorWindow(new Shot(Picture(), new PixelRect(0, 0, 320, 200), new PixelRect(0, 0, 320, 200), new MonitorInfo[0], DateTime.Now), controller.Settings, IntPtr.Zero, null);
                window.Show();
                Pump(200);
                try
                {
                    Views.ShortcutRow row = settings.ShortcutRows.Single(r => r.Slot.Tool == ToolKind.Pencil), blur = settings.ShortcutRows.Single(r => r.Slot.Tool == ToolKind.Blur);
                    List<Button> Buttons() => Descendants(row).OfType<Button>().Where(b => b.IsVisible).ToList();
                    void Click(string text) => Buttons().Single(b => text == null ? !(b.Content is string) : b.Content as string == text).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    void Type(Key key) => Buttons().Single(b => !(b.Content is string)).RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    string Key(ToolKind tool) => controller.Settings.Current.ShortcutOf(tool).ToString();
                    string Shown() => string.Join(" | ", Descendants(row).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));

                    Click(null);
                    Type(System.Windows.Input.Key.B);
                    Pump(50);
                    Check(Shown().Contains(Strings.Format("Shortcut.Used", "Blur")), "the conflict is named: " + Shown());
                    Check(Key(ToolKind.Pencil) == "P" && Key(ToolKind.Blur) == "B", "nothing changes before the answer");
                    Click("Cancel");
                    Pump(50);
                    Check(Key(ToolKind.Pencil) == "P" && Buttons().Count == 1, "canceled");

                    Click(null);
                    Type(System.Windows.Input.Key.B);
                    Pump(50);
                    Click("Replace");
                    Pump(50);
                    Check(Key(ToolKind.Pencil) == "B" && Key(ToolKind.Blur) == string.Empty, "replaced");
                    Check(Descendants(blur).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == "Off"), "the other row shows it is off");
                    var view = (EditorView)editor.Content;
                    Check(view.HandleKey(System.Windows.Input.Key.B, ModifierKeys.None, (char)0) && view.Controller.Tool == ToolKind.Pencil, "an editor already open follows");

                    Click(null);
                    Type(System.Windows.Input.Key.Q);
                    Pump(50);
                    Check(Key(ToolKind.Pencil) == "Q", "a free key needs no answer");
                }
                finally
                {
                    editor.CloseNow();
                    window.Close();
                }
            }
        }

        private static void Scrolls()
        {
            ScrollTests.Page page = null;
            CaptureController.ScrollTarget = area => page = new ScrollTests.Page(area.Width, area.Height, area.Height * 4) { Clock = Stopwatch.StartNew() };
            try
            {
                using (var host = new Host("scrolling"))
                {
                    CaptureController controller = host.Entry.Controller;
                    StartScrolling(host, controller, () => page);
                    WaitFor(() => Visible().OfType<EditorWindow>().Any() || host.Errors.Count > 0, "the editor");
                    Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                    Pump(400);
                    Equal(1, Visible().Count, "only the editor is left");
                    var view = (EditorView)Visible().Single().Content;
                    Equal(page.Content.Length / page.Width, view.Controller.State.Picture.PixelHeight, "height");
                    Equal(page.Width, view.Controller.State.Picture.PixelWidth, "width");
                    Check(!view.Controller.State.IsCropped, "all of it is the picture");
                    Rect shown = view.Surface.Canvas.Area;
                    bool narrowest = Math.Abs(shown.Width - Theme.Number("Editor.TallWidth")) < 1; // a low screen: it would be too narrow to read
                    Check(view.Surface.Canvas.Zoom < 1 && shown.Top >= 0 && (narrowest || shown.Bottom <= view.ActualHeight), "reduced to be all in view: " + shown);
                    view.HandleKey(Key.D0, ModifierKeys.Control, '0');
                    Equal(1.0, view.Surface.Canvas.Zoom, "100%");
                    ((EditorWindow)Visible().Single()).CloseNow();

                    // The shortcut again ends it early; Cancel leaves nothing.
                    ScrollTests.Page first = page;
                    StartScrolling(host, controller, () => page == first ? null : page);
                    WaitFor(() => page.Turns >= 1, "scrolling");
                    controller.Capture(CaptureKind.Scroll);
                    WaitFor(() => Visible().OfType<EditorWindow>().Any(), "the editor with a part of it");
                    Pump(300);
                    view = (EditorView)Visible().Single().Content;
                    Check(view.Controller.State.Picture.PixelHeight < first.Content.Length / first.Width, "shorter");
                    ((EditorWindow)Visible().Single()).CloseNow();
                    ScrollTests.Page other = page;
                    StartScrolling(host, controller, () => page == other ? null : page);
                    Window panel = Visible().FirstOrDefault();
                    if (panel != null)
                    {
                        Button(panel, "Scroll.Cancel").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        WaitFor(() => Visible().Count == 0, "gone");
                        Pump(300);
                        Equal(0, Visible().Count, "and no editor");
                    }
                    Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                }
            }
            finally
            {
                CaptureController.ScrollTarget = null;
            }
            WaitFor(() => Visible().Count == 0, "stopping in the middle leaves no window");
        }

        private static void StartScrolling(Host host, CaptureController controller, Func<ScrollTests.Page> page)
        {
            controller.Capture(CaptureKind.Scroll);
            WaitFor(() => Visible().Any(w => !(w is EditorWindow)) || host.Errors.Count > 0, "picker");
            Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
            Press(Visible().First(w => !(w is EditorWindow)), Key.Enter);
            WaitFor(() => page() != null || host.Errors.Count > 0, "scrolling");
        }

        private static void FailedRecording()
        {
            using (var host = new Host("recording"))
            {
                CaptureController controller = host.Entry.Controller;
                Pump(200);
                controller.Capture(CaptureKind.Video);
                WaitFor(() => Visible().Count > 0 || host.Errors.Count > 0, "picker");
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                Press(Visible()[0], Key.Enter);
                WaitFor(() => controller.IsRecording, "recording");
                WaitFor(() => !controller.IsRecording || Directory.Exists(host.Videos) && Directory.GetFiles(host.Videos).Length > 0, "started or failed");
                if (controller.IsRecording)
                {
                    controller.Capture(CaptureKind.Video); // this desktop can be recorded after all: stop it
                    WaitFor(() => !controller.IsRecording, "stopped");
                }
                else
                {
                    Equal(1, host.Notices.Count, "one notice");
                    Check(host.Notices[0].Length > 10 && !host.Notices[0].StartsWith("Error."), host.Notices[0]);
                    Equal(0, Directory.GetFiles(host.Videos).Length, "no broken file");
                }
            }
            WaitFor(() => Visible().Count == 0, "no window left");
        }

        private static void StopWhilePicking()
        {
            using (var host = new Host("stopping"))
            {
                host.Entry.Controller.Capture(CaptureKind.Screenshot);
            }
            Pump(1200);
            Equal(0, Visible().Count, "windows");
        }

        private static void Card()
        {
            using (var owner = new HotkeyWindow())
            {
                string file = Path.Combine(Root, "card.mp4");
                File.WriteAllText(file, "not really a video");
                bool closed = false;
                var card = new ResultCard(new EngineEvent { Name = "stopped", Path = file, Milliseconds = 8000, Bytes = 18, Width = 640, Height = 360 }, "A note.", MonitorInfo.All()[0], owner.Handle);
                card.Closed += c => closed = true;
                WaitFor(() => Visible().Count == 1, "shown");
                Pump(300);
                card.Dismiss();
                WaitFor(() => closed && Visible().Count == 0, "gone");
                Check(File.Exists(file), "closing the card keeps the file");
            }
        }

        // ═══ Native ═══

        private const uint GenericAll = 0x10000000;
        private const uint CreateNoWindow = 0x08000000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetProcessWindowStation();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessWindowStation(IntPtr station);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowStation(string name, uint flags, uint access, IntPtr security);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, uint flags, uint access, IntPtr security);

        [DllImport("user32.dll")]
        private static extern bool CloseWindowStation(IntPtr station);

        [DllImport("user32.dll")]
        private static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder text, int length, out int needed);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder line, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string folder, ref STARTUPINFO startup, out PROCESS_INFORMATION information);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(IntPtr process, uint code);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
