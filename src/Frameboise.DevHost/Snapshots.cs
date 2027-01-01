using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.App;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Editor;
using Frameboise.Editor.Elements;
using Frameboise.Export;
using Frameboise.Native;
using Frameboise.Overlay;
using Frameboise.Recording;
using Frameboise.Scrolling;
using Frameboise.Ui;
using Frameboise.Views;

namespace Frameboise.DevHost
{
    /// <summary>
    /// Every visual state as a PNG at 1.5x. The content lives in message-only windows and is rendered in memory:
    /// nothing appears on the desktop, and no input, clipboard, shortcut or real setting is touched.
    /// </summary>
    internal static class Snapshots
    {
        private const double Scale = 1.5;
        private static string _output;

        public static int Run(string output)
        {
            _output = output;
            Directory.CreateDirectory(output);
            Picker();
            Editor();
            Sheet();
            Pencil();
            Recording();
            Scrolling();
            Pages();
            App();
            return 0;
        }

        // ═══ Area picker ═══

        private static void Picker()
        {
            BitmapSource desktop = SamplePicture.Desktop();
            var bounds = new PixelRect(0, 0, desktop.PixelWidth, desktop.PixelHeight);
            var monitor = new MonitorInfo(@"\\.\DISPLAY1", bounds, bounds, 1, true);
            using (FrozenScreen screen = FrozenScreen.FromPixels(monitor, PngEncoder.Bgr(desktop), desktop.PixelWidth * 4))
            {
                var areas = new Dictionary<string, PixelRect>
                {
                    ["picker-1-window"] = new PixelRect(300, 130, 1320, 800),
                    ["picker-2-element"] = new PixelRect(568, 378, 670, 516),
                    ["picker-3-small"] = new PixelRect(1450, 162, 134, 40),
                };
                foreach (KeyValuePair<string, PixelRect> area in areas)
                {
                    var view = new OverlayView();
                    view.Load(screen, 1, area.Key == "picker-2-element" ? CaptureKind.Scroll : CaptureKind.Screenshot);
                    using (Host(view, 1920, 1080))
                    {
                        view.Reveal();
                        view.Show(area.Value, glide: false);
                        view.ShowHint(true);
                        Pump(600);
                        Save(view, area.Key, 1);
                    }
                    view.Unload();
                }
                var reading = new OverlayView();
                reading.Load(screen, 1, CaptureKind.Screenshot);
                using (Host(reading, 1920, 1080))
                {
                    reading.Reveal();
                    reading.WantText(true);
                    reading.Show(new PixelRect(568, 378, 670, 516), glide: false);
                    reading.ShowHint(true);
                    Pump(600);
                    Save(reading, "picker-4-text", 1);
                }
                reading.Unload();
            }
            Alone(new Border { Background = Theme.Brush("Brush.Surface2"), Child = Notice.View(Strings.Format("Text.Copied", "Ana Prado $ 182 Jonas Weber $ 96 Mei Tanaka $ 240"), true) }, "text-1-copied");
            Alone(new Border { Background = Theme.Brush("Brush.Surface2"), Child = Notice.View(Strings.Get("Text.NoLanguage"), false) }, "text-2-no-language");
        }

        // ═══ Editor ═══

        private static readonly Vector Window = new Vector(300, 130); // where the sample's application window is

        private static void Editor()
        {
            var window = new PixelRect(300, 130, 1320, 800);
            EditorController controller = Annotated(window);
            using (Host(View(controller, out EditorView view), Desk.Width, Desk.Height))
            {
                Pump(900);
                Save(view, "editor-1-annotated", 1);

                controller.SetTool(ToolKind.Rectangle);
                Pump(400);
                view.OpenColors(view.ColorButton, fill: false);
                Pump(500);
                Save(view, "editor-2-color", 1);
                view.HandleKey(Key.Escape, ModifierKeys.None, '\0');

                controller.SetTool(ToolKind.Line);
                controller.ChangeStyle(s => s.WithLine(LineStyle.Dashed).WithColor("#FF2F80ED"));
                Drag(controller, new Point(330, 560) + Window, new Point(690, 500) + Window);
                Pump(400);
                Save(view, "editor-17-line", 1);
                controller.Undo();

                controller.SetTool(ToolKind.Text);
                Pump(400);
                Save(view, "editor-3-text-tool", 1);

                Drag(controller, new Point(300, 300) + Window, new Point(300, 300) + Window); // selects nothing, starts a text
                view.Surface.ShowSize();
                Pump(200);
                Save(view, "editor-4-typing", 1);
                view.Surface.CommitText();

                controller.SetTool(ToolKind.Crop);
                Drag(controller, window.ToRect().TopLeft, window.ToRect().TopLeft + new Vector(250, 90));
                Pump(500);
                Save(view, "editor-5-crop", 1);
                controller.CancelCrop();

                view.ShowMessage(Strings.Get("Message.Copied"));
                Pump(400);
                Save(view, "editor-6-toast", 1);
                view.AskBeforeClosing();
                Pump(500);
                Save(view, "editor-7-question", 1);
                view.AskBeforeDiscarding();
                Pump(500);
                Save(view, "editor-18-discard", 1);
            }

            var places = new Dictionary<string, PixelRect>
            {
                ["editor-8-small-above"] = new PixelRect(568, 378, 670, 516),
                ["editor-9-top-below"] = new PixelRect(300, 40, 700, 300),
                ["editor-10-corner"] = new PixelRect(1700, 900, 200, 160),
                ["editor-11-full-inside"] = new PixelRect(0, 0, 1920, 1080),
            };
            foreach (KeyValuePair<string, PixelRect> place in places)
            {
                var plain = new EditorController(EditorState.For(SamplePicture.Desktop()).WithCrop(place.Value), new FrameboiseSettings().Tools);
                using (Host(View(plain, out EditorView view), Desk.Width, Desk.Height))
                {
                    Pump(700);
                    Save(view, place.Key, 1);
                }
            }

            // Two open: only the one in use has controls.
            var below = new EditorController(EditorState.For(SamplePicture.Desktop()).WithCrop(places["editor-8-small-above"]), new FrameboiseSettings().Tools);
            var above = new EditorController(EditorState.For(SamplePicture.Desktop()).WithCrop(new PixelRect(1100, 640, 520, 300)), new FrameboiseSettings().Tools);
            var both = new Grid { Children = { View(below, out EditorView unused), View(above, out EditorView used) } };
            used.Background = null;
            unused.SetActive(false);
            using (Host(both, Desk.Width, Desk.Height))
            {
                Pump(700);
                Save(both, "editor-16-several-1", 1);
                used.SetActive(false);
                Pump(500);
                Save(both, "editor-16-several-2-none-in-use", 1);
                unused.PointerAt(new Point(700, 500));
                Pump(500);
                Save(both, "editor-16-several-3-pointer", 1);
            }

            // Coming off the screen: as the picker left it, on the way, and there.
            controller = new EditorController(EditorState.For(SamplePicture.Desktop()).WithCrop(places["editor-8-small-above"]), new FrameboiseSettings().Tools);
            using (Host(View(controller, out EditorView arriving), Desk.Width, Desk.Height))
            {
                arriving.Surface.Canvas.Hold(inPlace: true);
                arriving.SetScreens(new Rect(Desk), new[] { new Rect(Desk) });
                Pump(700);
                Save(arriving, "editor-15-arriving-1", 1);
                arriving.Surface.Canvas.Arrive();
                Pump(160);
                Save(arriving, "editor-15-arriving-2", 1);
                Pump(500);
                Save(arriving, "editor-15-arriving-3", 1);
            }

            // Annotations that leave the area, and what Copy makes of them.
            controller = new EditorController(EditorState.For(SamplePicture.Desktop()).WithCrop(new PixelRect(868, 508, 670, 380)), new FrameboiseSettings().Tools);
            controller.SetTool(ToolKind.Rectangle);
            Drag(controller, new Point(1400, 580), new Point(1512, 860));
            controller.SetTool(ToolKind.Arrow);
            Drag(controller, new Point(1700, 420), new Point(1520, 600));
            controller.SetTool(ToolKind.Select);
            controller.FinishText(new TextElement(new Point(1610, 360), "x", ToolStyle.DefaultFor(ToolKind.Text).WithSize(30).WithBold(true)), "Best day yet");
            using (Host(View(controller, out EditorView outside), Desk.Width, Desk.Height))
            {
                Pump(900);
                Save(outside, "editor-13-outside", 1);
                Task<BitmapSource> copy = outside.ExportAsync(out _);
                while (!copy.IsCompleted)
                {
                    Pump(20);
                }
                File.WriteAllBytes(Path.Combine(_output, "editor-14-outside-copied.png"), PngEncoder.Encode(copy.Result));
            }

            // A narrow monitor, with the two longest sets of options.
            controller = Annotated(new PixelRect(300, 130, 700, 800));
            controller.SetTool(ToolKind.Text);
            using (Host(View(controller, out EditorView narrow, 720), 720, Desk.Height))
            {
                Pump(700);
                Save(narrow, "editor-12-narrow", 1);
                controller.SetTool(ToolKind.Rectangle);
                controller.ChangeStyle(s => s.WithRadius(24));
                Drag(controller, new Point(560, 700), new Point(900, 880));
                Pump(700);
                Save(narrow, "editor-12-narrow-rectangle", 1);
            }
        }

        private static readonly Size Desk = new Size(1920, 1080);

        private static EditorView View(EditorController controller, out EditorView view, double width = 1920)
        {
            view = new EditorView(controller, new[] { "#FF7C5CFF", "#FF0F766E" });
            view.Background = new ImageBrush(SamplePicture.Desktop()) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            view.SetScreens(new Rect(0, 0, width, Desk.Height));
            return view;
        }

        /// <summary>The sample screen with every kind of annotation over its application window.</summary>
        private static EditorController Annotated(PixelRect area)
        {
            var controller = new EditorController(EditorState.For(SamplePicture.Desktop()).WithCrop(area), new FrameboiseSettings().Tools);
            controller.SetTool(ToolKind.Blur);
            Drag(controller, new Point(1034, 330) + Window, new Point(1168, 352) + Window);
            Drag(controller, new Point(1034, 404) + Window, new Point(1168, 426) + Window);
            controller.SetTool(ToolKind.Rectangle);
            Drag(controller, new Point(806, 330) + Window, new Point(910, 752) + Window);
            controller.SetTool(ToolKind.Step);
            Drag(controller, new Point(716, 300) + Window, new Point(716, 300) + Window);
            controller.SetTool(ToolKind.Step);
            Drag(controller, new Point(1080, 100) + Window, new Point(1146, 60) + Window);
            controller.SetTool(ToolKind.Arrow);
            Drag(controller, new Point(520, 470) + Window, new Point(794, 366) + Window);
            controller.SetTool(ToolKind.Select);
            var style = ToolStyle.DefaultFor(ToolKind.Text).WithSize(30).WithBold(true);
            controller.FinishText(new TextElement(new Point(316, 462) + Window, "x", style), "Best day yet");
            controller.SetTool(ToolKind.Arrow);
            controller.SetTool(ToolKind.Select);
            Drag(controller, new Point(520, 470) + Window, new Point(520, 470) + Window);
            return controller;
        }

        private static void Drag(EditorController controller, Point from, Point to)
        {
            controller.PointerDown(from, ModifierKeys.None, 6, 4);
            if (from != to)
            {
                controller.PointerMove(from + (to - from) / 2, ModifierKeys.None, 3);
                controller.PointerMove(to, ModifierKeys.None, 3);
            }
            controller.PointerUp();
        }

        /// <summary>Every arrow, outline, step, text and blur through the export path.</summary>
        private static void Sheet()
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1500, 1160));
                for (int i = 0; i < 40; i++)
                {
                    dc.DrawText(new FormattedText("Lorem ipsum 0123456789", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.Black, 1), new Point(1080 + i % 2 * 200, 760 + i / 2 * 19));
                }
            }
            var paper = new RenderTargetBitmap(1500, 1160, 96, 96, PixelFormats.Pbgra32);
            paper.Render(visual);
            paper.Freeze();
            EditorState state = EditorState.For(paper);
            ToolStyle arrow = ToolStyle.DefaultFor(ToolKind.Arrow);
            void Add(Element element) => state = state.Add(element);

            int column = 0;
            foreach (ArrowStyle kind in Enum.GetValues(typeof(ArrowStyle)))
            {
                double x = 30 + column++ * 260;
                foreach (double size in new[] { 3.0, 6, 12, 24 })
                {
                    double y = 60 + (size == 3 ? 0 : size == 6 ? 70 : size == 12 ? 150 : 260);
                    Point a = new Point(x, y + 30), b = new Point(x + 210, y);
                    Add(new ArrowElement(a, b, ArrowElement.BowFor(kind, a, b), arrow.WithArrow(kind).WithSize(size)));
                }
                Point c = new Point(x + 20, 440), d = new Point(x + 26, 360);
                Add(new ArrowElement(c, d, ArrowElement.BowFor(kind, c, d), arrow.WithArrow(kind).WithSize(8)));
                Point e = new Point(x + 90, 420), f = new Point(x + 104, 412);
                Add(new ArrowElement(e, f, ArrowElement.BowFor(kind, e, f), arrow.WithArrow(kind).WithSize(8)));
                Point g = new Point(x + 210, 370), h = new Point(x + 130, 440);
                Add(new ArrowElement(g, h, kind == ArrowStyle.Frameboise ? 0.35 : 0, arrow.WithArrow(kind).WithSize(8)));
            }
            column = 0;
            foreach (LineStyle line in Enum.GetValues(typeof(LineStyle)))
            {
                double x = 30 + column++ * 260;
                ToolStyle box = ToolStyle.DefaultFor(ToolKind.Rectangle).WithLine(line);
                Add(new ShapeElement(ToolKind.Rectangle, new Rect(x, 490, 200, 90), box.WithSize(4)));
                Add(new ShapeElement(ToolKind.Ellipse, new Rect(x, 600, 200, 90), box.WithSize(8).WithColor("#FF2F80ED").WithFill("#402F80ED")));
                Add(new ShapeElement(ToolKind.Rectangle, new Rect(x, 712, 200, 60), box.WithSize(16).WithColor("#FF34C759")));
            }
            foreach (LineStyle style in Enum.GetValues(typeof(LineStyle)))
            {
                ToolStyle line = ToolStyle.DefaultFor(ToolKind.Line).WithLine(style);
                double y = 612 + (int)style * 50;
                Add(new LineElement(new Point(815, y), new Point(1000, y - 20), line.WithSize(3)));
                Add(new LineElement(new Point(815, y + 20), new Point(1000, y), line.WithSize(10).WithColor("#FF2F80ED")));
            }
            Add(new ShapeElement(ToolKind.Rectangle, new Rect(810, 490, 200, 90), ToolStyle.DefaultFor(ToolKind.Rectangle).WithColor(null).WithFill("#FFFFCC00")));
            double[] radii = { 8, 24, 100 };
            for (int i = 0; i < radii.Length; i++)
            {
                ToolStyle rounded = ToolStyle.DefaultFor(ToolKind.Rectangle).WithRadius(radii[i]).WithLine((LineStyle)i);
                Add(new ShapeElement(ToolKind.Rectangle, new Rect(1070 + i * 140, 660, 120, 70), rounded.WithSize(5).WithFill("#402F80ED")));
            }
            double[] sizes = { 20, 40, 70, 120 };
            string[] colors = { "#FFFF3B30", "#FFFFCC00", "#FF111111", "#FF2F80ED" };
            double left = 60;
            for (int i = 0; i < 4; i++)
            {
                ToolStyle step = ToolStyle.DefaultFor(ToolKind.Step).WithSize(sizes[i]).WithColor(colors[i]);
                Add(new StepElement(new Point(left, 870), i == 3 ? 128 : i * 6 + 1, null, step));
                Add(new StepElement(new Point(left, 1030), i + 1, new Point(left + sizes[i] * 1.3, 1030 - sizes[i]), step));
                left += 80 + sizes[i] * 1.5;
            }
            ToolStyle text = ToolStyle.DefaultFor(ToolKind.Text).WithSize(28);
            Add(new TextElement(new Point(700, 820), "Regular ção", text));
            Add(new TextElement(new Point(700, 870), "Bold italic", text.WithBold(true).WithItalic(true).WithColor("#FF9B51E0")));
            Add(new TextElement(new Point(700, 920), "Underline", text.WithUnderline(true)));
            Add(new TextElement(new Point(700, 970), "Strikethrough", text.WithStrikethrough(true)));
            Add(new TextElement(new Point(700, 1030), "Two lines\nof Georgia", text.WithFont("Georgia").WithColor("#FF0F766E")));
            var wave = Enumerable.Range(0, 120).Select(i => new Point(1080 + i * 3, 560 + Math.Sin(i / 9.0) * 40)).ToList();
            Add(StrokeElement.Smooth(wave, 1, ToolStyle.DefaultFor(ToolKind.Pencil).WithSize(6)));
            ToolStyle blur = ToolStyle.DefaultFor(ToolKind.Blur);
            Add(new BlurElement(new Rect(1070, 800, 180, 80), blur.WithSize(4)));
            Add(new BlurElement(new Rect(1270, 800, 180, 80), blur.WithSize(12)));
            Add(new BlurElement(new Rect(1070, 920, 380, 100), blur.WithSize(40)));

            var export = Painter.ExportAsync(state, new BlurCache());
            while (!export.IsCompleted)
            {
                Pump(20);
            }
            File.WriteAllBytes(Path.Combine(_output, "sheet-elements.png"), PngEncoder.Encode(export.Result));
        }

        /// <summary>Lines of an unsteady hand in whole pixels: what the pointer did (left) and the pencil's line (right).</summary>
        private static void Pencil()
        {
            var shapes = new List<Func<double, Point>>
            {
                t => new Point(40 + 560 * t, 60 + 26 * t),                                  // almost straight
                t => new Point(40 + 560 * t, 170 + 45 * Math.Sin(t * 12)),                  // wave
                t => new Point(130 + 80 * Math.Cos(t * 6.6), 340 + 70 * Math.Sin(t * 6.6)), // circle
                t => t < 0.35 ? new Point(270 + 130 * t, 340 + 200 * t) : new Point(315.5 + 230 * (t - 0.35), 410 - 230 * (t - 0.35)), // check mark
                t => new Point(500 + 90 * t + 11 * Math.Sin(t * 38), 340 - 14 * Math.Cos(t * 38)), // small loops, as in writing
            };
            double[] sizes = { 4, 10, 4, 8, 3 }, lengths = { 560, 700, 480, 230, 420 };
            var random = new Random(7);
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1300, 900));
                foreach (double pace in new[] { 1.5, 14 }) // pixels between two events: slow, fast
                {
                    dc.PushTransform(new TranslateTransform(0, pace < 2 ? 0 : 440));
                    for (int s = 0; s < shapes.Count; s++)
                    {
                        int count = (int)(lengths[s] / pace);
                        double drift = random.NextDouble() * 6;
                        List<Point> raw = Enumerable.Range(0, count + 1).Select(i =>
                        {
                            Point p = shapes[s]((double)i / count);
                            double along = i * pace;
                            return new Point(
                                Math.Round(p.X + Math.Sin(along / 5 + drift) * 0.8 + random.NextDouble() - 0.5),
                                Math.Round(p.Y + Math.Sin(along / 7 + drift) * 1.1 + random.NextDouble() - 0.5));
                        }).ToList();
                        ToolStyle style = ToolStyle.DefaultFor(ToolKind.Pencil).WithSize(sizes[s]);
                        new StrokeElement(raw, style).Draw(dc);
                        dc.PushTransform(new TranslateTransform(650, 0));
                        StrokeElement.Smooth(raw, 1, style).Draw(dc);
                        dc.Pop();
                    }
                    dc.Pop();
                }
            }
            var image = new RenderTargetBitmap(1300, 900, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            File.WriteAllBytes(Path.Combine(_output, "sheet-pencil.png"), PngEncoder.Encode(image));
        }

        // ═══ Recording ═══

        private static void Recording()
        {
            var pill = new PillView { Background = Theme.Brush("Brush.Surface2") };
            pill.SetStarted();
            pill.SetProgress(83000, 14_800_000);
            Alone(pill, "record-1-pill");
            pill = new PillView { Background = Theme.Brush("Brush.Surface2") };
            pill.SetStarted();
            pill.SetProgress(83000, 14_800_000);
            pill.SetPaused(true);
            Alone(pill, "record-2-paused");
            Alone(new CountdownView(), "record-3-countdown");
            var card = new CardView(@"C:\Users\You\Videos\Frameboise\Frameboise 2026-12-26 14.03.22.mp4", "1:23  ·  " + Format.Bytes(14_800_000) + "  ·  1320 × 800", null);
            card.SetPicture(SamplePicture.Picture());
            Alone(card, "record-4-card");
            Alone(new CardView(@"C:\x\Frameboise 2026-12-26 14.05.10.gif", "0:08  ·  1.2 MB  ·  640 × 360", Strings.Get("Error.Cut")), "record-5-card-note");
            card = new CardView(@"C:\Users\You\Videos\Frameboise\Frameboise 2026-12-26 14.03.22.mp4", "1:23  ·  " + Format.Bytes(14_800_000) + "  ·  1320 × 800", null, saved: false);
            card.SetPicture(SamplePicture.Picture());
            Alone(card, "record-6-card-unsaved");
        }

        private static void Scrolling()
        {
            BitmapSource tall = SamplePicture.Tall(6);
            var pixels = new int[tall.PixelWidth * tall.PixelHeight];
            tall.CopyPixels(pixels, tall.PixelWidth * 4, 0);
            foreach (int parts in new[] { 1, 5 })
            {
                var panel = new ScrollPanel { Background = Theme.Brush("Brush.Surface2") };
                var small = new Thumbnail(tall.PixelWidth, (int)(ScrollPanel.PictureWidth * 2));
                for (int i = 0; i < parts; i++)
                {
                    var rows = new int[pixels.Length / 6];
                    Array.Copy(pixels, i * rows.Length, rows, 0, rows.Length);
                    BitmapSource piece = small.Add(rows);
                    int height = (i + 1) * tall.PixelHeight / 6;
                    if (i == 0)
                    {
                        panel.Restart(piece, height);
                    }
                    else
                    {
                        panel.Add(piece, height);
                    }
                }
                panel.SetPaused(parts == 5);
                Alone(panel, parts == 1 ? "scroll-1-begins" : "scroll-2-paused");
            }

            foreach (int pages in new[] { 3, 12 })
            {
                var controller = new EditorController(EditorState.For(pages == 3 ? SamplePicture.Tall(3) : SamplePicture.Tall(12)), new FrameboiseSettings().Tools);
                using (Host(View(controller, out EditorView view), Desk.Width, Desk.Height))
                {
                    view.Surface.Canvas.ShowWhole(new Rect(0, 0, Desk.Width, Desk.Height), new Point(300, 130));
                    Pump(900);
                    controller.SetTool(ToolKind.Rectangle);
                    Drag(controller, new Point(200, 900), new Point(900, 1400));
                    Pump(500);
                    Save(view, pages == 3 ? "scroll-3-editor" : "scroll-4-editor-very-tall", 1);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    BitmapSource image = view.ExportAsync(out _).GetAwaiter().GetResult();
                    Console.WriteLine($"export {image.PixelWidth}x{image.PixelHeight}: {watch.ElapsedMilliseconds} ms");
                    view.HandleKey(Key.D0, ModifierKeys.Control, '0');
                    Pump(500);
                    if (pages == 3)
                    {
                        Save(view, "scroll-5-editor-100", 1);
                    }
                }
            }
        }

        private static void Alone(FrameworkElement view, string name)
        {
            view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = view.DesiredSize;
            using (Host(view, size.Width, size.Height))
            {
                Pump(500);
                Save(view, name, 2);
            }
        }

        // ═══ Module page and settings ═══

        private static void Pages()
        {
            var context = new DevContext(Path.Combine(Path.GetTempPath(), "frameboise-snapshots"), Dispatcher.CurrentDispatcher, log: false);
            var controller = new CaptureController(context, new SettingsStore(null));
            var home = new HomeView(controller) { Background = (Brush)Application.Current.FindResource("Brush.Surface1") };
            var now = new DateTime(2026, 12, 26, 14, 3, 22);
            BitmapSource picture = SamplePicture.Picture();
            using (Host(home, 940, 760))
            {
                home.Show(Enumerable.Range(0, 4).Select(i => new RecentRecording
                {
                    Name = ImageFile.NameFor(now.AddMinutes(-37 * i)) + (i % 2 == 0 ? ".mp4" : ".gif"),
                    Details = now.AddMinutes(-37 * i).ToString("g", Strings.Culture) + "  ·  " + Format.Bytes(14_800_000 / (i * 3 + 1)),
                    Icon = i % 2 == 0 ? "Icon.Video" : "Icon.Gif",
                    Picture = i == 3 ? null : picture,
                }).ToList(), string.Empty);
                Pump(500);
                Save(home, "page-1-home");
                home.Show(new RecentRecording[0], @"C:\Users\You\Videos\Frameboise");
                Pump(200);
                Save(home, "page-2-empty");
            }
            Diagnostics.Log = new LogFile(null, Path.Combine(Path.GetTempPath(), "frameboise-snapshots", "logs")); // its row shows only where there is one
            var settings = new SettingsView(controller);
            var card = new Border { Background = (Brush)Application.Current.FindResource("Brush.Surface2"), Padding = new Thickness(24), Width = 548, Child = settings };
            card.Measure(new Size(548, double.PositiveInfinity));
            using (Host(card, 548, card.DesiredSize.Height + 60))
            {
                Pump(900);
                Save(card, "page-3-settings");
            }
            card.Child = settings = new SettingsView(controller);
            settings.ShortcutRows.Single(r => r.Slot.Tool == ToolKind.Pencil).Offer(new Shortcut { Key = 'B' });
            settings.ShortcutRows.Single(r => r.Slot.Capture == CaptureKind.Gif).Offer(new Shortcut { Ctrl = true, Key = 'C' });
            controller.Settings.Update(s => s.SetShortcut(ToolKind.Text, Shortcut.None));
            card.Measure(new Size(548, double.PositiveInfinity));
            using (Host(card, 548, card.DesiredSize.Height + 60))
            {
                Pump(900);
                Save(card, "page-4-shortcut-conflicts");
            }
        }

        // ═══ The app without SwissTechKnife ═══

        private static void App()
        {
            string language = Strings.Culture.Name == "pt-BR" ? "pt-BR" : "en";
            var module = new FrameboiseModule();
            module.Initialize(new DevContext(Path.Combine(Path.GetTempPath(), "frameboise-snapshots"), Dispatcher.CurrentDispatcher, log: false));
            Strings.SetLanguage(language);
            var view = new ShellView(module, new SampleOptions { Language = language });
            view.Home.Show(new RecentRecording[0], @"C:\Users\You\Videos\Frameboise");
            using (Host(view, 940, 780))
            {
                Pump(500);
                Save(view, "app-1-captures");
                view.IsOnSettings = true;
                Pump(900);
                Save(view, "app-2-settings");
            }
            module.Dispose();
        }

        private sealed class SampleOptions : IShellOptions
        {
            public string Language { get; set; }

            public bool KeepRunning { get; set; } = true;

            public bool StartWithWindows { get; set; } = true;
        }

        // ═══ Tools ═══

        private static HwndSource Host(FrameworkElement view, double width, double height)
        {
            var source = new HwndSource(new HwndSourceParameters("Frameboise snapshot") { ParentWindow = NativeMethods.HWND_MESSAGE, WindowStyle = 0, Width = (int)width, Height = (int)height });
            view.Width = width;
            view.Height = height;
            source.RootVisual = view;
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            return source;
        }

        private static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        private static void Save(FrameworkElement view, string name, double scale = Scale)
        {
            view.UpdateLayout();
            var image = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * scale), (int)Math.Ceiling(view.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(view);
            image.Freeze();
            File.WriteAllBytes(Path.Combine(_output, name + ".png"), PngEncoder.Encode(image));
        }
    }
}
