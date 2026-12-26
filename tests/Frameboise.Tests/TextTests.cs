using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Editor;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Recording;
using Frameboise.Ui;
using static Frameboise.Tests.Program;
using static Frameboise.Tests.WindowTests;

namespace Frameboise.Tests
{
    /// <summary>Copying the text of a picture.</summary>
    internal static class TextTests
    {
        private const string First = "Meeting at noon", Second = "Bring the report", Secret = "password hunter";

        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["Engine: reads the text of an area, and nothing where there is none"] = Reads,
            ["Files: the start of the copied text on one line"] = Preview,
            ["Picker: where the result of a copied text shows"] = NoticePlace,
        };

        /// <summary>On the invisible desktop.</summary>
        public static readonly Dictionary<string, Action> Inside = new Dictionary<string, Action>
        {
            ["Text: the editor copies it, without what is blurred"] = FromEditor,
            ["Text: the picker copies it without opening the editor"] = FromPicker,
        };

        private static BitmapSource Page() => EditorTests.Paint(500, 260, dc =>
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 500, 260));
            Write(dc, First, 30);
            Write(dc, Second, 70);
            Write(dc, Secret, 200);
        });

        private static void Write(DrawingContext dc, string text, double y) =>
            dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 20, Brushes.Black, 1), new Point(30, y));

        private static Engine Installed() => new Engine(AppDomain.CurrentDomain.BaseDirectory);

        /// <summary>Windows Server may have no recognition at all: then the user must be told, and nothing else.</summary>
        private static bool CanRead() => Installed().ReadText(Page(), new PixelRect(0, 0, 500, 260))?.Code != "no_language";

        private static void Reads()
        {
            BitmapSource page = Page();
            EngineEvent all = Installed().ReadText(page, new PixelRect(0, 0, 500, 260));
            if (all?.Code == "no_language")
            {
                Console.WriteLine("        Windows has no text recognition here");
                return;
            }
            Equal("text", all?.Name, "answer: " + all?.Code + " " + all?.Message);
            Equal(First + "\n" + Second + "\n\n" + Secret, all.Text, "all of it");
            Equal(Second, Installed().ReadText(page, new PixelRect(10, 65, 400, 40)).Text, "a part");
            Equal(string.Empty, Installed().ReadText(page, new PixelRect(300, 100, 150, 80)).Text, "an empty part");
            Equal(string.Empty, Installed().ReadText(page, new PixelRect(300, 100, 1, 1)).Text, "a single pixel");
            Equal(Strings.Get("Text.Failed"), Wait(TextCopy.RunAsync(new Engine(System.IO.Path.Combine(Root, "nowhere")), IntPtr.Zero, page, new PixelRect(0, 0, 9, 9))).Message, "no engine");
        }

        private static T Wait<T>(System.Threading.Tasks.Task<T> task)
        {
            WaitFor(() => task.IsCompleted, "answer");
            return task.GetAwaiter().GetResult();
        }

        private static void Preview()
        {
            Equal("One two three", TextCopy.Preview("One\r\n\r\ntwo\tthree\r\n"), "one line");
            string cut = TextCopy.Preview(new string('a', 500));
            Check(cut.Length == 81 && cut.EndsWith("…"), "cut");
        }

        private static void NoticePlace()
        {
            var work = new PixelRect(0, 0, 1000, 700);
            Equal(new PixelRect(200, 310, 200, 40), Notice.Place(new PixelRect(100, 100, 400, 200), work, 200, 40, 10), "below, centered");
            Equal(new PixelRect(200, 450, 200, 40), Notice.Place(new PixelRect(100, 500, 400, 190), work, 200, 40, 10), "above");
            Equal(new PixelRect(400, 650, 200, 40), Notice.Place(work, work, 200, 40, 10), "inside a whole screen");
            Equal(new PixelRect(800, 60, 200, 40), Notice.Place(new PixelRect(980, 10, 20, 40), work, 200, 40, 10), "never off the screen");
        }

        private static void FromEditor()
        {
            using (var owner = new HotkeyWindow())
            {
                BitmapSource page = Page();
                var place = new PixelRect(40, 30, page.PixelWidth, page.PixelHeight);
                var editor = new EditorWindow(new Shot(page, place, place, MonitorInfo.All(), DateTime.Now), new SettingsStore(null), owner.Handle, Installed());
                bool painted = false;
                editor.Open(() => painted = true);
                WaitFor(() => painted, "painted");
                var view = (EditorView)editor.Content;
                view.Controller.SetTool(ToolKind.Blur);
                view.Controller.PointerDown(new Point(10, 185), ModifierKeys.None, 6, 4);
                view.Controller.PointerMove(new Point(400, 250), ModifierKeys.None, 3);
                view.Controller.PointerUp();
                view.Controller.SetTool(ToolKind.Rectangle);
                view.Controller.PointerDown(new Point(30, 45), ModifierKeys.None, 6, 4);
                view.Controller.PointerMove(new Point(200, 46), ModifierKeys.None, 3);
                view.Controller.PointerUp();
                Clipboard.Clear();
                view.HandleKey(Key.C, ModifierKeys.Control | ModifierKeys.Shift, (char)0);
                if (!CanRead())
                {
                    WaitFor(() => ((System.Windows.Controls.TextBlock)view.FindName("ToastText")).Text == Strings.Get("Text.NoLanguage"), "the reason");
                    editor.CloseNow();
                    return;
                }
                WaitFor(() => Clipboard.ContainsText(), "text on the clipboard");
                string text = Clipboard.GetText();
                Check(text.StartsWith(First + "\r\n" + Second), "read below the annotations: " + text);
                Check(!text.Contains("password") && !text.Contains("hunter"), "what is hidden stays hidden: " + text);
                Check(editor.IsVisible && !Clipboard.ContainsImage(), "the editor stays, and only the text was copied");
                editor.CloseNow();
            }
        }

        private static void FromPicker()
        {
            Func<MonitorInfo, FrozenScreen> source = FrozenScreen.Source;
            FrozenScreen.Source = Screen;
            using (var host = new Host("text"))
            {
                CaptureController controller = host.Entry.Controller;
                Clipboard.Clear();
                controller.Capture(CaptureKind.Screenshot);
                WaitFor(() => Visible().Count > 0 || host.Errors.Count > 0, "picker");
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
                Window picker = Visible().First();
                Press(picker, Key.T);
                Press(picker, Key.Enter);
                WaitFor(() => Visible().Any(w => w is FloatWindow), "the result");
                Check(!CanRead() || Clipboard.ContainsText() && Clipboard.GetText().Contains(First), "copied: " + Clipboard.GetText());
                Check(!Visible().OfType<EditorWindow>().Any() && !picker.IsVisible, "no editor, and the picker left");
                WaitFor(() => !Visible().Any(w => w is FloatWindow), "it leaves by itself");

                // The next screenshot is a picture again.
                controller.Capture(CaptureKind.Screenshot);
                WaitFor(() => Visible().Count > 0, "picker again");
                Press(Visible().First(), Key.Enter);
                WaitFor(() => Visible().OfType<EditorWindow>().Any(), "the editor");
                Check(host.Errors.Count == 0, string.Join("; ", host.Errors));
            }
            FrozenScreen.Source = source;
        }

        /// <summary>A white screen with the page in its corner.</summary>
        private static FrozenScreen Screen(MonitorInfo monitor)
        {
            BitmapSource page = Page();
            int stride = monitor.Bounds.Width * 4;
            byte[] pixels = Enumerable.Repeat((byte)255, stride * monitor.Bounds.Height).ToArray();
            page.CopyPixels(new Int32Rect(0, 0, page.PixelWidth, page.PixelHeight), pixels, stride, 0);
            return FrozenScreen.FromPixels(monitor, pixels, stride);
        }
    }
}
