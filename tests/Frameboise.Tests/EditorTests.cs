using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Editor;
using Frameboise.Editor.Elements;
using Frameboise.Export;
using Frameboise.Ui;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    internal static class EditorTests
    {
        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["Editor: draw, select, move, undo, redo"] = Drawing,
            ["Editor: a drag on another element draws, on the selected one moves"] = DrawOrMove,
            ["Wheel: many small deltas are one notch (SmoothMice, touchpads)"] = SmoothWheel,
            ["Editor: wheel changes the tool or the selection, one undo per series"] = Wheel,
            ["Editor: steps count up and down"] = Steps,
            ["Editor: a step moves by its circle with the tip in place, or whole by its tip"] = StepParts,
            ["Editor: the outline of the area can be dragged anywhere along it"] = Outline,
            ["Editor: tools answer to the shortcuts chosen for them"] = ToolKeys,
            ["Editor: text is added, edited and removed"] = Text,
            ["Editor: crop keeps everything and can grow back"] = Crop,
            ["Editor: copying or saving marks it clean"] = Clean,
            ["Editor: the captured area moves and resizes in place"] = Frame,
            ["Editor: an annotation outside the area enlarges the image over a blurred background"] = Outside,
            ["Editor: an annotation along the border of the area does not enlarge the image"] = Border,
            ["Editor: the controls float above, below or over the area, always on its monitor"] = Controls,
            ["Editor: Shift and Alt constrain shapes"] = Constraints,
            ["Elements: arrows have no gap at any bend"] = Arrows,
            ["Elements: a line in each style, by its ends"] = Lines,
            ["Elements: handles move what they say"] = Handles,
            ["Elements: the pencil loses the tremor and keeps the shape"] = Pencil,
            ["Elements: rounded rectangles, and tips as wide as their step"] = Outlines,
            ["Blur: hides text, stays inside its area, removable"] = Blur,
            ["Blur: a flat area stays flat and large radii are fast"] = BlurFilterWorks,
            ["Export: what is exported is what is shown"] = Export,
            ["Editor: pictures use the filter asked for, not the slow one"] = Filters,
        };

        public static BitmapSource Paint(int width, int height, Action<DrawingContext> draw)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                draw(dc);
            }
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var opaque = new WriteableBitmap(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0));
            opaque.Freeze();
            return opaque;
        }

        private static BitmapSource Blank(int width = 800, int height = 600) => Paint(width, height, dc => dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height)));

        private static EditorController New(BitmapSource picture = null) => new EditorController(EditorState.For(picture ?? Blank()), new FrameboiseSettings().Tools);

        private static void Drag(EditorController c, double x1, double y1, double x2, double y2, ModifierKeys keys = ModifierKeys.None)
        {
            c.PointerDown(new Point(x1, y1), keys, 6, 4);
            c.PointerMove(new Point((x1 + x2) / 2, (y1 + y2) / 2), keys, 3);
            c.PointerMove(new Point(x2, y2), keys, 3);
            c.PointerUp();
        }

        private static void Click(EditorController c, double x, double y, int clicks = 1)
        {
            c.PointerDown(new Point(x, y), ModifierKeys.None, 6, 4, clicks);
            c.PointerUp();
        }

        private static BitmapSource Render(EditorState state)
        {
            var export = Painter.ExportAsync(state, new BlurCache());
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!export.IsCompleted && DateTime.UtcNow < until)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Thread.Sleep(2);
            }
            Check(export.IsCompleted, "the export did not finish");
            return export.Result;
        }

        private static void Drawing()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Rectangle);
            Drag(c, 100, 100, 300, 200);
            Equal(1, c.State.Elements.Count, "drawn");
            Equal(new Rect(100, 100, 200, 100), c.Selected.Box, "box");
            Equal(ToolKind.Rectangle, c.Tool, "the tool stays");
            c.SetTool(ToolKind.Select);
            Drag(c, 100, 150, 140, 170); // grabbed by its outline
            Equal(new Rect(140, 120, 200, 100), c.State.Elements[0].Box, "moved");
            c.Undo();
            Equal(new Rect(100, 100, 200, 100), c.State.Elements[0].Box, "undo the move");
            c.Undo();
            Equal(0, c.State.Elements.Count, "undo the drawing");
            Check(!c.CanUndo && c.CanRedo, "ends of the history");
            c.Redo();
            c.Redo();
            Equal(new Rect(140, 120, 200, 100), c.State.Elements[0].Box, "redo both");
            Click(c, 141, 160);
            c.DeleteSelected();
            Equal(0, c.State.Elements.Count, "deleted");

            c.SetTool(ToolKind.Rectangle);
            c.PointerDown(new Point(10, 10), ModifierKeys.None, 6, 4);
            c.PointerMove(new Point(90, 90), ModifierKeys.None, 3);
            Check(c.Draft != null && c.CancelGesture() && c.Draft == null, "Esc drops the drag");
            c.PointerUp();
            Equal(0, c.State.Elements.Count, "nothing left of it");
        }

        private static void DrawOrMove()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Rectangle);
            c.ChangeStyle(s => s.WithFill("#FFFFCC00"));
            Drag(c, 100, 100, 300, 200);
            Drag(c, 200, 150, 220, 160);
            Equal(1, c.State.Elements.Count, "the new one is selected: the drag moves it");
            Equal(new Rect(120, 110, 200, 100), c.State.Elements[0].Box, "moved");
            Click(c, 600, 500);
            Check(c.Selected == null, "a click on nothing deselects");
            Drag(c, 200, 150, 260, 180);
            Equal(2, c.State.Elements.Count, "not selected: the drag draws on top");
        }

        private static void SmoothWheel()
        {
            foreach (int delta in new[] { 1, 7, 8, 30, 50, 120, 300 })
            {
                var up = new WheelSteps();
                int sum = 0;
                for (int i = 1; i <= 120; i++)
                {
                    sum += up.Add(delta);
                    Equal(delta * i / 120, sum, "deltas of " + delta);
                }
            }
            var steps = new WheelSteps();
            Equal(0, steps.Add(110), "almost");
            Equal(0, steps.Add(-110), "the other way starts over");
            Equal(-1, steps.Add(-10), "and completes on its own");

            EditorController c = New();
            c.SetTool(ToolKind.Pencil);
            double before = c.ActiveStyle.Size;
            for (int i = 0; i < 15; i++)
            {
                c.Wheel(8);
            }
            double smooth = c.ActiveStyle.Size;
            c.Wheel(-120);
            Equal(before, c.ActiveStyle.Size, "a smooth notch up, a whole one down");
            Check(smooth > before, "the size changed");

            // The scrolling pages have no code of their own: the SDK's theme does it.
            double Scroll(int delta, int messages)
            {
                var viewer = new System.Windows.Controls.ScrollViewer { Content = new System.Windows.Controls.Border { Height = 5000 } };
                viewer.Style = (Style)Application.Current.FindResource(typeof(System.Windows.Controls.ScrollViewer));
                viewer.Measure(new Size(300, 200));
                viewer.Arrange(new Rect(0, 0, 300, 200));
                for (int i = 0; i < messages; i++)
                {
                    viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
                }
                viewer.UpdateLayout();
                return viewer.VerticalOffset;
            }
            Check(Scroll(-120, 1) > 0, "a notch scrolls");
            Check(Math.Abs(Scroll(-120, 1) - Scroll(-8, 15)) < 0.5, "a smooth notch scrolls the same");
        }

        private static void Wheel()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Pencil);
            double size = c.ActiveStyle.Size;
            Check(c.Wheel(120), "the pencil has a size");
            Check(c.ActiveStyle.Size > size && !c.CanUndo, "the tool changes, not the document");
            Drag(c, 100, 100, 200, 180);
            Check(c.Selected == null, "a stroke is not selected");
            c.SetTool(ToolKind.Rectangle);
            Drag(c, 300, 100, 400, 200);
            double before = c.Selected.Style.Size;
            c.Wheel(120);
            c.Wheel(120);
            c.Wheel(120);
            Check(c.Selected.Style.Size > before, "the selection changes");
            Equal(c.Selected.Style.Size, c.Styles[(int)ToolKind.Rectangle].Size, "and the tool remembers it");
            c.Undo();
            Equal(before, c.State.Elements[1].Style.Size, "one undo for the series");
            c.SetTool(ToolKind.Crop);
            Check(!c.Wheel(120), "no size: the view scrolls");
        }

        private static void Steps()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Step);
            Click(c, 100, 100);
            Click(c, 200, 100);
            Drag(c, 300, 100, 380, 60);
            Check(c.State.Elements.OfType<StepElement>().Select(s => s.Number).SequenceEqual(new[] { 1, 2, 3 }), "1, 2, 3");
            Check(((StepElement)c.State.Elements[2]).Tip.HasValue && !((StepElement)c.State.Elements[0]).Tip.HasValue, "only the drag has a pointer");
            c.DeleteSelected();
            Click(c, 300, 200);
            Equal(3, ((StepElement)c.State.Elements[2]).Number, "deleting the last one frees its number");
            c.SetNextStep(10);
            Click(c, 400, 200);
            Equal(10, ((StepElement)c.State.Elements[3]).Number, "chosen number");
            Equal(11, c.State.NextStep, "and it goes on from there");
        }

        private static void StepParts()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Step);
            Drag(c, 300, 300, 500, 300);
            StepElement Step() => (StepElement)c.State.Elements.Single();
            Drag(c, 295, 305, 295, 405);
            Equal(new Point(300, 400), Step().Center, "the circle went along");
            Equal(new Point(500, 300), Step().Tip.Value, "what it points at stayed");
            Equal(1, c.State.Elements.Count, "nothing new was drawn");
            c.Undo();
            Equal(new Point(300, 300), Step().Center, "one undo");
            Drag(c, 400, 300, 420, 350);
            Equal(new Point(320, 350), Step().Center, "by the tip, the circle");
            Equal(new Point(520, 350), Step().Tip.Value, "and the tip go together");
            c.Undo();
            Drag(c, 500, 300, 500, 400);
            Check(Step().Center == new Point(300, 300) && Step().Tip.Value == new Point(500, 400), "the handle at the end still moves only the end");
            c.Undo();
            c.SetTool(ToolKind.Select);
            Drag(c, 277, 300, 257, 300); // just outside the circle, on the far side
            Check(Step().Center == new Point(280, 300) && Step().Tip.Value == new Point(500, 300), "also without selecting it first");
            c.Undo();
            c.PointerDown(new Point(300, 300), ModifierKeys.None, 6, 4);
            c.PointerMove(new Point(495, 300), ModifierKeys.None, 3);
            Check(!((StepElement)c.Shown.Elements[0]).Tip.HasValue, "over what it points at there is no tip");
            c.PointerMove(new Point(500, 400), ModifierKeys.None, 3);
            Equal(new Point(500, 300), ((StepElement)c.Shown.Elements[0]).Tip.Value, "and it comes back in the same drag");
            c.PointerUp();

            c = New();
            c.SetTool(ToolKind.Step);
            Click(c, 100, 100);
            Drag(c, 100, 100, 150, 100);
            Check(Step().Center == new Point(150, 100) && !Step().Tip.HasValue, "without a tip, it just moves");
        }

        private static void Outline()
        {
            var area = new PixelRect(200, 150, 300, 200);
            EditorController Framed() => new EditorController(EditorState.For(Paint(800, 600, dc => { })).WithCrop(area), new FrameboiseSettings().Tools);
            var edges = new Dictionary<HandleKind, Point>
            {
                [HandleKind.Left] = new Point(203, 190),
                [HandleKind.Right] = new Point(496, 300),
                [HandleKind.Top] = new Point(260, 147),
                [HandleKind.Bottom] = new Point(430, 354),
            };
            var results = new Dictionary<HandleKind, PixelRect>
            {
                [HandleKind.Left] = PixelRect.FromEdges(220, 150, 500, 350),
                [HandleKind.Right] = PixelRect.FromEdges(200, 150, 520, 350),
                [HandleKind.Top] = PixelRect.FromEdges(200, 180, 500, 350),
                [HandleKind.Bottom] = PixelRect.FromEdges(200, 150, 500, 380),
            };
            foreach (KeyValuePair<HandleKind, Point> edge in edges)
            {
                Point p = edge.Value;
                EditorController c = Framed();
                Check(c.FrameAt(p, 6, 4, out HandleKind found) && found == edge.Key, "without the crop tool: " + edge.Key);
                Check(c.StartFraming(p, 6, 4), "drag");
                c.PointerMove(p + new Vector(20, 30), ModifierKeys.None, 3);
                c.PointerUp();
                Equal(results[edge.Key], c.State.Crop, edge.Key + " moves by as much as the pointer, and nothing else does");

                c = Framed();
                c.SetTool(ToolKind.Crop);
                Equal(edge.Key, c.HandleAt(p, 6).Value, "with the crop tool");
                Click(c, p.X, p.Y);
                Equal(area.ToRect(), c.CropDraft.Value, "a click moves nothing");
                Drag(c, p.X, p.Y, p.X + 20, p.Y + 30);
                c.ApplyCrop();
                Equal(results[edge.Key], c.State.Crop, edge.Key + " with the crop tool");
            }
            EditorController o = Framed();
            Check(!o.FrameAt(new Point(210, 190), 6, 4, out _) && !o.FrameAt(new Point(190, 190), 6, 4, out _), "not away from it");
            Check(!o.FrameAt(new Point(200, 380), 6, 4, out _), "nor where it would go on");
            Check(o.FrameAt(new Point(201, 152), 6, 4, out HandleKind corner) && corner == HandleKind.TopLeft, "corners are still corners");

            // An annotation over the outline is grabbed there; the handles still win.
            o.SetTool(ToolKind.Rectangle);
            Drag(o, 450, 170, 550, 210);
            o.SetTool(ToolKind.Select);
            Check(!o.StartFraming(new Point(500, 170), 6, 4) && o.StartFraming(new Point(500, 190), 6, 4), "its line, not its open inside");
            o.PointerUp();

            // The whole screen: from inside, out and back.
            o = New();
            o.SetTool(ToolKind.Crop);
            Drag(o, 796, 100, 700, 100);
            Equal(704.0, o.CropDraft.Value.Right, "in");
            Drag(o, 708, 100, 799, 100);
            Equal(800.0, o.CropDraft.Value.Right, "and back to the very end, where the pointer stops");

            // A tiny area can still be moved.
            o = new EditorController(EditorState.For(Paint(800, 600, dc => { })).WithCrop(new PixelRect(100, 100, 40, 16)), new FrameboiseSettings().Tools);
            o.SetTool(ToolKind.Crop);
            Check(!o.HandleAt(new Point(110, 108), 9).HasValue && o.WouldMove(new Point(110, 108), 4), "its middle moves it");
        }

        private static void ToolKeys()
        {
            EditorController c = New();
            Check(c.KeyDown(Key.B, ModifierKeys.None) && c.Tool == ToolKind.Blur, "default");
            Check(c.KeyDown(Key.R, ModifierKeys.Shift) && c.Tool == ToolKind.Rectangle, "a held Shift does not matter");
            var settings = new FrameboiseSettings();
            settings.SetShortcut(ToolKind.Blur, new Shortcut { Key = 'Q' });
            settings.SetShortcut(ToolKind.Arrow, new Shortcut { Ctrl = true, Key = 'D' });
            settings.SetShortcut(ToolKind.Text, new Shortcut { Shift = true, Key = 'Q' });
            settings.SetShortcut(ToolKind.Step, Shortcut.None);
            c.ToolKeys = settings.ToolShortcuts;
            Check(!c.KeyDown(Key.B, ModifierKeys.None) && c.Tool == ToolKind.Rectangle, "the old key is free");
            Check(!c.KeyDown(Key.S, ModifierKeys.None) && !c.KeyDown(Key.None, ModifierKeys.None), "one turned off answers to nothing");
            Check(c.KeyDown(Key.Q, ModifierKeys.None) && c.Tool == ToolKind.Blur, "the new one");
            Check(c.KeyDown(Key.Q, ModifierKeys.Shift) && c.Tool == ToolKind.Text, "the exact combination comes first");
            c.SetTool(ToolKind.Rectangle);
            Drag(c, 100, 100, 200, 200);
            Check(c.KeyDown(Key.D, ModifierKeys.Control) && c.Tool == ToolKind.Arrow && c.State.Elements.Count == 1, "before the command that had it");
            c.Undo();
            Check(c.KeyDown(Key.Y, ModifierKeys.Control) && c.State.Elements.Count == 1, "the other commands stay");
        }

        private static void Text()
        {
            EditorController c = New();
            TextElement asked = null;
            c.TextRequested += t => asked = t;
            c.SetTool(ToolKind.Text);
            Click(c, 100, 100);
            Check(asked != null && c.State.Elements.Count == 0, "asks for the text first");
            c.FinishText(asked, "Hello");
            Equal("Hello", ((TextElement)c.State.Elements.Single()).Text, "added");
            Point inside = c.State.Elements[0].Box.TopLeft + new Vector(5, 10);
            asked = null;
            Click(c, inside.X, inside.Y, clicks: 2);
            Check(asked != null && asked.Text == "Hello", "a double click edits");
            c.FinishText(asked, "Hello there");
            Equal(1, c.State.Elements.Count, "still one");
            c.FinishText((TextElement)c.State.Elements[0], "  ");
            Equal(0, c.State.Elements.Count, "empty removes it");
            c.Undo();
            Equal("Hello there", ((TextElement)c.State.Elements.Single()).Text, "undo brings it back");
        }

        private static void Frame()
        {
            var c = new EditorController(EditorState.For(Paint(800, 600, dc => { })).WithCrop(new PixelRect(200, 150, 300, 200)), new FrameboiseSettings().Tools);
            Check(!c.StartFraming(new Point(350, 250), 6, 4), "the inside moves the picture, not the area");
            Check(c.IsBare(new Point(350, 250), 6, 4), "there is nothing else to grab there");
            Check(c.StartFraming(new Point(500, 350), 6, 4), "a corner of the area");
            c.PointerUp();
            Check(!c.CanUndo && c.CropDraft == null, "a click changes nothing");
            c.StartFraming(new Point(200, 150), 6, 4);
            c.PointerMove(new Point(250, 200), ModifierKeys.None, 3);
            c.PointerUp();
            Equal(new PixelRect(250, 200, 250, 150), c.State.Crop, "cropped by a corner");
            c.StartFraming(new Point(500, 350), 6, 4);
            c.PointerMove(new Point(700, 500), ModifierKeys.None, 3);
            c.PointerUp();
            Equal(new PixelRect(250, 200, 450, 300), c.State.Crop, "enlarged by a corner, beyond what was captured");
            Check(!c.IsDirty, "an area alone is nothing to lose");
            c.Undo();
            c.Undo();
            Equal(new PixelRect(200, 150, 300, 200), c.State.Crop, "one undo step each");
            c.SetTool(ToolKind.Rectangle);
            Check(!c.StartFraming(new Point(200, 150), 6, 4), "with a drawing tool the area stays put");
            Drag(c, 220, 170, 260, 210);
            Check(c.IsDirty, "an annotation is");
        }

        private static void Outside()
        {
            // The area is blue; the rest of the screen is red and must never be in the image.
            BitmapSource screen = Paint(800, 600, dc =>
            {
                dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 800, 600));
                dc.DrawRectangle(Brushes.Blue, null, new Rect(200, 150, 300, 200));
            });
            var area = new PixelRect(200, 150, 300, 200);
            var c = new EditorController(EditorState.For(screen).WithCrop(area), new FrameboiseSettings().Tools);
            c.SetTool(ToolKind.Rectangle);
            Drag(c, 220, 170, 300, 250);
            Equal(area, c.State.Sheet, "all inside: the image is the area");
            ToolStyle solid = ToolStyle.DefaultFor(ToolKind.Rectangle).WithColor(null).WithFill("#FF00FF00");
            EditorState state = c.State.Add(new ShapeElement(ToolKind.Rectangle, new Rect(560, 200, 40, 40), solid));
            Equal(PixelRect.FromEdges(200, 150, 600 + Sheet.Margin, 350), state.Sheet, "only the side it leaves by grows");
            BitmapSource image = Render(state);
            Check(image.PixelWidth == 424 && image.PixelHeight == 200, "image size");
            byte[] pixels = PngEncoder.Bgr(image);
            int stride = pixels.Length / 200, size = stride / 424;
            for (int i = 0; i < pixels.Length; i += size)
            {
                int x = i % stride / size, y = i / stride;
                bool element = x >= 360 && x < 400 && y >= 50 && y < 90;
                if (x > 110 && !element)
                {
                    Check(pixels[i] > 250 && pixels[i + 1] < 5 && pixels[i + 2] < 5, "blue everywhere outside the annotations, at " + x + "," + y);
                }
                Check(!element || pixels[i + 1] == 255, "the annotation in its place");
            }
            Equal(830 + Sheet.Margin, state.Add(new ShapeElement(ToolKind.Rectangle, new Rect(790, 200, 40, 40), solid)).Sheet.Right, "also past the edge of the screen: the picture can be moved");
            EditorState full = EditorState.For(screen);
            Equal(full.Whole, full.Add(new ShapeElement(ToolKind.Rectangle, new Rect(780, 200, 30, 40), solid)).Sheet, "a thick line at the edge of a full screen does not enlarge it");
            Equal(area, c.State.Add(new BlurElement(new Rect(400, 100, 300, 300), ToolStyle.DefaultFor(ToolKind.Blur))).Sheet, "a blur does not enlarge it");
            int count = c.State.Elements.Count;
            c.SetTool(ToolKind.Blur);
            Drag(c, 600, 400, 700, 500);
            Equal(count, c.State.Elements.Count, "there is nothing to blur outside");
            Rect cover = Sheet.Cover(new PixelRect(10, 20, 1000, 200), 300, 200);
            Check(cover.Contains(new Rect(10, 20, 1000, 200)) && Math.Abs(cover.Width / cover.Height - 1.5) < 0.001, "the background fills without distortion");
        }

        /// <summary>Nobody aims to the pixel: a line along the border, or a marker in a corner, is not outside.</summary>
        private static void Border()
        {
            var area = new PixelRect(200, 150, 300, 200); // no side is an edge of the screen
            EditorController With(ToolKind tool, double size)
            {
                var c = new EditorController(EditorState.For(Blank()).WithCrop(area), new FrameboiseSettings().Tools);
                c.SetTool(tool);
                c.ChangeStyle(s => s.WithSize(size));
                return c;
            }
            foreach (ToolKind tool in new[] { ToolKind.Pencil, ToolKind.Rectangle, ToolKind.Ellipse, ToolKind.Line, ToolKind.Arrow, ToolKind.Step })
            {
                double normal = ToolStyle.DefaultFor(tool).Size;
                foreach (double size in new[] { normal, normal * 2 })
                {
                    foreach (double off in new double[] { -6, -3, 0, 1, 5, 12 }) // negative is past the border
                    {
                        string what = tool + " of " + size + ", " + off + " px from the border";
                        EditorController c = With(tool, size);
                        if (tool == ToolKind.Step)
                        {
                            Click(c, 200 + off, 150 + off);
                            Click(c, 500 - off, 350 - off);
                            Equal(2, c.State.Elements.Count, what + ": placed");
                        }
                        else
                        {
                            Drag(c, 200 + off, 150 + off, 500 - off, 350 - off);
                            Equal(1, c.State.Elements.Count, what + ": drawn");
                        }
                        Equal(area, c.State.Sheet, what);
                        Check(new Rect(199, 149, 302, 202).Contains(c.State.Elements[0].Ink), what + ": all of it shows");
                    }
                }
            }

            // An arrow bows to the side that has room, and keeps its usual bow where both do.
            EditorController up = With(ToolKind.Arrow, 9);
            Drag(up, 220, 160, 480, 160);
            Equal(area, up.State.Sheet, "an arrow below the top edge");
            Check(((ArrowElement)up.State.Elements[0]).Bow < 0, "bows down");
            Drag(up, 220, 250, 480, 250);
            Check(((ArrowElement)up.State.Elements[1]).Bow > 0, "bows up in the middle");

            // Text begins inside.
            EditorController typed = With(ToolKind.Text, 28);
            TextElement asked = null;
            typed.TextRequested += e => asked = e;
            Click(typed, 197, 152);
            typed.FinishText(asked, "Text");
            Equal(area, typed.State.Sheet, "text at the corner");

            // A line made thicker, or a box resized to the border.
            EditorController thick = With(ToolKind.Rectangle, 4);
            Drag(thick, 200, 150, 500, 350);
            thick.ChangeStyle(s => s.WithSize(20));
            Equal(area, thick.State.Sheet, "a thicker line");
            EditorController resized = With(ToolKind.Rectangle, 4);
            Drag(resized, 300, 200, 400, 250);
            Drag(resized, 400, 250, 505, 354);
            Equal(area, resized.State.Sheet, "a box resized to the border");

            // Clearly outside is on purpose.
            foreach (ToolKind tool in new[] { ToolKind.Pencil, ToolKind.Rectangle, ToolKind.Ellipse, ToolKind.Line, ToolKind.Arrow })
            {
                EditorController c = With(tool, 4);
                Drag(c, 300, 200, 530, 250);
                Check(c.State.Sheet.Right >= 530 + Sheet.Margin && c.State.Sheet.Left == area.Left, tool + " drawn outside enlarges it");
            }
            EditorController step = With(ToolKind.Step, 40);
            Click(step, 520, 250);
            Check(step.State.Sheet.Right > 540, "a step placed outside enlarges it");
        }

        private static void Controls()
        {
            var monitor = new Rect(0, 0, 1920, 1080);
            var size = new Size(700, 100);
            Equal(new Point(550, 286), ControlsPlacement.Find(new Rect(700, 400, 400, 300), size, monitor, 14, 10), "above");
            Equal(new Point(550, 364), ControlsPlacement.Find(new Rect(700, 50, 400, 300), size, monitor, 14, 10), "below when there is no room above");
            Equal(new Point(610, 10), ControlsPlacement.Find(monitor, size, monitor, 14, 10), "over the top edge when it fills the screen");
            Equal(new Point(1210, 786), ControlsPlacement.Find(new Rect(1800, 900, 100, 100), size, monitor, 14, 10), "never past the monitor");
            Equal(new Point(10, 286), ControlsPlacement.Find(new Rect(-900, 400, 1000, 300), size, monitor, 14, 10), "only the part on this monitor counts");
        }

        private static void Crop()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Rectangle);
            Drag(c, 20, 20, 60, 60);
            c.SetTool(ToolKind.Crop);
            Drag(c, 0, 0, 100, 50); // corner handle
            Equal(new Rect(100, 50, 700, 550), c.CropDraft.Value, "draft");
            c.ApplyCrop();
            Equal(new PixelRect(100, 50, 700, 550), c.State.Crop, "applied");
            Equal(1, c.State.Elements.Count, "elements outside survive");
            BitmapSource image = Render(c.State);
            Check(image.PixelWidth == c.State.Sheet.Width && c.State.Sheet.Width > 700, "and are in the image, outside the area");
            image = Render(EditorState.For(c.State.Picture).WithCrop(c.State.Crop));
            Check(image.PixelWidth == 700 && image.PixelHeight == 550, "exported size");
            c.SetTool(ToolKind.Crop);
            c.ResetCrop();
            c.ApplyCrop();
            Check(!c.State.IsCropped, "back to the whole picture");
            c.Undo();
            Check(c.State.IsCropped, "undo");
            c.SetTool(ToolKind.Crop);
            Drag(c, 780, 580, 2000, 2000);
            c.CancelCrop();
            Equal(new PixelRect(100, 50, 700, 550), c.State.Crop, "cancel changes nothing");
        }

        private static void Clean()
        {
            EditorController c = New();
            Check(!c.IsDirty, "a new capture has nothing to lose");
            c.SetTool(ToolKind.Ellipse);
            Drag(c, 100, 100, 200, 200);
            Check(c.IsDirty, "drawn");
            c.MarkClean(c.State);
            Check(!c.IsDirty, "copied");
            c.SetTool(ToolKind.Ellipse);
            Drag(c, 300, 300, 400, 400);
            Check(c.IsDirty, "drawn after the copy");
            c.Undo();
            c.Undo();
            Check(!c.IsDirty, "all undone: nothing to lose");
        }

        private static void Constraints()
        {
            EditorController c = New();
            c.SetTool(ToolKind.Ellipse);
            Drag(c, 100, 100, 220, 160, ModifierKeys.Shift);
            Equal(c.Selected.Box.Width, c.Selected.Box.Height, "Shift makes a circle");
            Click(c, 700, 500);
            Drag(c, 400, 300, 450, 340, ModifierKeys.Alt);
            Equal(new Rect(350, 260, 100, 80), c.Selected.Box, "Alt draws from the center");
            c.SetTool(ToolKind.Arrow);
            Drag(c, 100, 400, 300, 412, ModifierKeys.Shift);
            Check(Math.Abs(((ArrowElement)c.Selected).End.Y - 400) < 0.01, "Shift snaps the angle");
        }

        // ═══ Elements ═══

        private static void Arrows()
        {
            BitmapSource paper = Blank(500, 500);
            foreach (ArrowStyle style in new[] { ArrowStyle.Frameboise, ArrowStyle.Classic })
            {
                foreach (double bow in new[] { 0, 0.08, -0.2, 0.35, -0.5 })
                {
                    foreach (double size in new[] { 6.0, 20 })
                    {
                        var arrow = new ArrowElement(new Point(120, 380), new Point(380, 250), bow, ToolStyle.DefaultFor(ToolKind.Arrow).WithArrow(style).WithSize(size));
                        byte[] pixels = PngEncoder.Bgr(Render(EditorState.For(paper).Add(arrow)));
                        Equal(1, Islands(pixels, 500, 500), $"{style}, bow {bow}, size {size}: pieces");
                    }
                }
            }
            foreach (double length in new[] { 0.0, 1, 4 })
            {
                var tiny = new ArrowElement(new Point(50, 50), new Point(50 + length, 50), 0.08, ToolStyle.DefaultFor(ToolKind.Arrow));
                Check(!tiny.PaintedBounds.IsEmpty && !double.IsNaN(tiny.PaintedBounds.Width), "a tiny arrow is still something");
            }
        }

        private static void Lines()
        {
            EditorController c = New();
            Check(c.KeyDown(Key.L, ModifierKeys.None) && c.Tool == ToolKind.Line, "its key");
            c.ChangeStyle(s => s.WithColor("#FF2F80ED").WithSize(6).WithLine(LineStyle.Dashed));
            Drag(c, 100, 400, 300, 412, ModifierKeys.Shift);
            var line = (LineElement)c.Selected;
            Check(Math.Abs(line.End.Y - 400) < 0.01, "Shift snaps the angle");
            Check(line.Style.Color == "#FF2F80ED" && line.Style.Size == 6 && line.Style.Line == LineStyle.Dashed, "drawn with the options chosen");
            Drag(c, line.End.X, line.End.Y, 350, 300);
            line = (LineElement)c.Selected;
            Check(line.Start == new Point(100, 400) && line.End == new Point(350, 300), "an end is dragged and the other stays");
            Drag(c, 225, 350, 235, 370);
            line = (LineElement)c.Selected;
            Check(line.Start == new Point(110, 420) && line.End == new Point(360, 320), "dragged by its middle, it moves");
            c.ChangeStyle(s => s.WithLine(LineStyle.Dotted));
            Equal(LineStyle.Dotted, c.Styles[(int)ToolKind.Line].Line, "a change to the selected one is remembered");
            Equal(1, c.State.Elements.Count, "still one line");

            BitmapSource paper = Blank(500, 500);
            int Pieces(LineStyle style, Point to) => Islands(PngEncoder.Bgr(Render(EditorState.For(paper).Add(
                new LineElement(new Point(50, 50), to, ToolStyle.DefaultFor(ToolKind.Line).WithSize(8).WithLine(style))))), 500, 500);
            Equal(1, Pieces(LineStyle.Solid, new Point(450, 200)), "solid: one piece");
            Check(Pieces(LineStyle.Dashed, new Point(450, 200)) > 5, "dashed: several");
            Check(Pieces(LineStyle.Dotted, new Point(450, 200)) > Pieces(LineStyle.Dashed, new Point(450, 200)), "dotted: more");
            foreach (LineStyle style in Enum.GetValues(typeof(LineStyle)))
            {
                Equal(1, Pieces(style, new Point(50, 50)), style + ": with no length, a dot");
            }
        }

        /// <summary>Connected groups of painted pixels. The hair-thin start may antialias into a loose dot: those do not count.</summary>
        private static int Islands(byte[] bgr, int width, int height)
        {
            int stride = bgr.Length / height, bytes = stride / width, islands = 0;
            var seen = new bool[width * height];
            bool Ink(int x, int y) => bgr[y * stride + x * bytes] < 235;
            var stack = new Stack<int>();
            for (int i = 0; i < seen.Length; i++)
            {
                if (seen[i] || !Ink(i % width, i / width))
                {
                    continue;
                }
                int size = 0;
                stack.Push(i);
                seen[i] = true;
                while (stack.Count > 0)
                {
                    int at = stack.Pop(), x = at % width, y = at / width;
                    size++;
                    for (int n = 0; n < 9; n++)
                    {
                        int nx = x + n % 3 - 1, ny = y + n / 3 - 1;
                        if (nx >= 0 && ny >= 0 && nx < width && ny < height && !seen[ny * width + nx] && Ink(nx, ny))
                        {
                            seen[ny * width + nx] = true;
                            stack.Push(ny * width + nx);
                        }
                    }
                }
                islands += size > 4 ? 1 : 0;
            }
            return islands;
        }

        private static void Handles()
        {
            ToolStyle style = ToolStyle.DefaultFor(ToolKind.Rectangle);
            Element box = new ShapeElement(ToolKind.Rectangle, new Rect(100, 100, 200, 100), style);
            foreach (Handle handle in box.Handles)
            {
                Element same = box.DragHandle(handle.Kind, handle.Position, false, false);
                Equal(box.Box, same.Box, handle.Kind + " dropped where it was");
                Equal(box.Id, same.Id, "same element");
            }
            var arrow = new ArrowElement(new Point(0, 0), new Point(100, 0), 0, ToolStyle.DefaultFor(ToolKind.Arrow).WithArrow(ArrowStyle.Classic));
            var bent = (ArrowElement)arrow.DragHandle(HandleKind.Curve, new Point(50, -30), false, false);
            Check((bent.Middle - new Point(50, -30)).Length < 0.01, "the bend follows the pointer: " + bent.Middle);
            var text = new TextElement(new Point(10, 10), "Size", ToolStyle.DefaultFor(ToolKind.Text).WithSize(40));
            Handle corner = text.Handles.OrderByDescending(h => h.Position.X + h.Position.Y).First();
            Element larger = text.DragHandle(corner.Kind, text.Box.TopLeft + (text.Box.BottomRight - text.Box.TopLeft) * 2, false, false);
            Check(Math.Abs(larger.Style.Size - 80) <= 2, "a corner changes the font size: " + larger.Style.Size);
        }

        private static void Pencil()
        {
            var random = new Random(3);
            Point Shaken(Point p) => new Point(Math.Round(p.X + random.NextDouble() * 2 - 1), Math.Round(p.Y + random.NextDouble() * 2 - 1));
            IReadOnlyList<Point> Line(IEnumerable<Point> raw, double unit = 1) => StrokeElement.Smooth(raw.ToArray(), unit, ToolStyle.DefaultFor(ToolKind.Pencil)).Points;
            // The sharpest turn between two pieces of the line, in degrees.
            double Turn(IReadOnlyList<Point> line) => Enumerable.Range(1, line.Count - 2).Max(i => Math.Abs(Vector.AngleBetween(line[i] - line[i - 1], line[i + 1] - line[i])));

            foreach (double pace in new[] { 1.0, 3, 12 })
            {
                Point[] raw = Enumerable.Range(0, (int)(500 / pace)).Select(i => Shaken(new Point(100 + i * pace, 200 + i * pace / 9))).ToArray();
                IReadOnlyList<Point> line = Line(raw);
                Check(Turn(line) < 3, "straight, every " + pace + " px: turns by " + Turn(line));
                Equal(raw[0], line[0], "starts where the pointer did");
                Equal(raw[raw.Length - 1], line[line.Count - 1], "and ends there");

                raw = Enumerable.Range(0, (int)(440 / pace)).Select(i => Shaken(new Point(300 + 70 * Math.Cos(i * pace / 70), 300 + 70 * Math.Sin(i * pace / 70)))).ToArray();
                line = Line(raw);
                double off = line.Max(p => Math.Abs((p - new Point(300, 300)).Length - 70));
                Check(off < 2.5, "circle, every " + pace + " px: off by " + off);
                Check(Turn(line) < 9, "circle, every " + pace + " px: turns by " + Turn(line));
            }

            // Writing: loops of 8 px keep their height.
            IReadOnlyList<Point> loops = Line(Enumerable.Range(0, 300).Select(i => new Point(100 + i * 0.3 + 8 * Math.Sin(i / 6.0), 100 - 8 * Math.Cos(i / 6.0))));
            double height = loops.Max(p => p.Y) - loops.Min(p => p.Y);
            Check(height > 14, "loops 16 px tall stay " + height);
            // A corner is rounded by less than the pencil is wide by default, plus the tremor allowed.
            IReadOnlyList<Point> corner = Line(Enumerable.Range(0, 200).Select(i => i < 100 ? new Point(100 + i, 100) : new Point(200, i)));
            double missed = corner.Min(p => (p - new Point(200, 100)).Length);
            Check(missed < 5, "corner missed by " + missed);
            // Zoomed in, the same movement of the hand is smaller on the picture and smoothed alike.
            Point[] hand = Enumerable.Range(0, 200).Select(i => Shaken(new Point(i * 2, 40 * Math.Sin(i / 20.0)))).ToArray();
            IReadOnlyList<Point> whole = Line(hand), close = Line(hand.Select(p => new Point(p.X / 4, p.Y / 4)), 0.25);
            Equal(whole.Count, close.Count, "same points at any zoom");
            Check(whole.Zip(close, (a, b) => (a - new Point(b.X * 4, b.Y * 4)).Length).Max() < 0.01, "same line at any zoom");
            // Degenerate drags.
            Equal(1, Line(new[] { new Point(5, 5), new Point(5, 5), new Point(5, 5) }).Count, "a dot");
            Equal(2, Line(new[] { new Point(5, 5), new Point(9, 5) }).Count, "two points");
            Check(Line(new[] { new Point(5, 5), new Point(6, 5), new Point(5, 5) }).All(p => !double.IsNaN(p.X + p.Y)), "there and back");

            // What is seen while drawing is what stays.
            EditorController c = New();
            c.SetTool(ToolKind.Pencil);
            c.PointerDown(hand[0] + new Vector(50, 100), ModifierKeys.None, 6, 4);
            foreach (Point p in hand.Skip(1))
            {
                c.PointerMove(p + new Vector(50, 100), ModifierKeys.None, 3);
            }
            IReadOnlyList<Point> draft = ((StrokeElement)c.Draft).Points;
            c.PointerUp();
            Check(((StrokeElement)c.State.Elements[0]).Points.SequenceEqual(draft), "the release changes nothing");

            Point[] scribble = Enumerable.Range(0, 20000).Select(i => new Point(400 + 300 * Math.Sin(i / 31.0), 300 + 200 * Math.Sin(i / 47.0))).ToArray();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Line(scribble);
            Check(watch.ElapsedMilliseconds < 250, "a very long scribble takes " + watch.ElapsedMilliseconds + " ms");
        }

        private static void Outlines()
        {
            ToolStyle solid = ToolStyle.DefaultFor(ToolKind.Rectangle).WithFill("#FFFFCC00").WithSize(2);
            var area = new Rect(100, 100, 200, 100);
            var square = new ShapeElement(ToolKind.Rectangle, area, solid);
            var rounded = new ShapeElement(ToolKind.Rectangle, area, solid.WithRadius(30));
            Check(square.Hit(new Point(101, 101), 0, false) && !rounded.Hit(new Point(101, 101), 0, false), "nothing in a rounded corner");
            Check(rounded.Hit(new Point(110, 110), 0, false) && rounded.Hit(new Point(200, 101), 0, false), "the rest is there");
            var open = new ShapeElement(ToolKind.Rectangle, area, solid.WithFill(null).WithRadius(30));
            Check(open.Hit(new Point(109, 109), 1, false) && !open.Hit(new Point(120, 120), 1, false), "the outline follows the corner");
            Equal(area, rounded.Box, "same box");
            var pill = new ShapeElement(ToolKind.Rectangle, new Rect(0, 0, 60, 20), solid.WithRadius(100));
            Check(pill.Hit(new Point(1, 10), 0, false) && pill.Hit(new Point(30, 1), 0, false) && !pill.Hit(new Point(2, 2), 0, false), "a small box becomes a pill");
            Equal(0.0, ToolStyle.DefaultFor(ToolKind.Rectangle).Radius, "square by default");
            Equal(ToolStyle.MaxRadius, solid.WithRadius(5000).Normalized(ToolKind.Rectangle).Radius, "repaired when read");

            foreach (double angle in new[] { 0.0, 0.7, 2, 3.1, 4.5 })
            {
                var along = new Vector(Math.Cos(angle), Math.Sin(angle));
                var across = new Vector(-along.Y, along.X);
                var center = new Point(300, 300);
                var step = new StepElement(center, 1, center + along * 400, ToolStyle.DefaultFor(ToolKind.Step).WithSize(40));
                Check(step.Hit(center - along * 19.5, 0, false) && !step.Hit(center - along * 21, 0, false), "round behind");
                foreach (int side in new[] { -1, 1 })
                {
                    Check(step.Hit(center + along * 20 + across * 18.5 * side, 0, false), "as wide as the circle where it begins");
                    Check(step.Hit(center + along * 200 + across * 9.5 * side, 0, false) && !step.Hit(center + along * 200 + across * 11 * side, 0, false), "half as wide halfway");
                }
            }
        }

        // ═══ Blur ═══

        private static void Filters()
        {
            BitmapSource two = Paint(2, 1, dc =>
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 1, 1));
                dc.DrawRectangle(Brushes.White, null, new Rect(1, 0, 1, 1));
            });
            int Grays(BitmapScalingMode mode)
            {
                var visual = new PixelVisual { Scaling = mode };
                using (DrawingContext dc = visual.RenderOpen())
                {
                    dc.DrawImage(two, new Rect(0, 0, 64, 4));
                }
                var image = new RenderTargetBitmap(64, 4, 96, 96, PixelFormats.Pbgra32);
                image.Render(visual);
                var row = new byte[64 * 4];
                image.CopyPixels(new Int32Rect(0, 1, 64, 1), row, row.Length, 0);
                return Enumerable.Range(0, 64).Count(x => row[x * 4] > 8 && row[x * 4] < 247);
            }
            Equal(0, Grays(BitmapScalingMode.NearestNeighbor), "sharp");
            Check(Grays(BitmapScalingMode.Linear) > 8, "smooth");
        }

        private static BitmapSource Page() => Paint(400, 200, dc =>
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 400, 200));
            for (int i = 0; i < 9; i++)
            {
                dc.DrawText(new FormattedText("secret 123-45-6789 secret 123-45-6789", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.Black, 1), new Point(10, 10 + i * 20));
            }
        });

        private static void Blur()
        {
            BitmapSource page = Page();
            var area = new Rect(100, 50, 160, 80);
            EditorState state = EditorState.For(page).Add(new BlurElement(area, ToolStyle.DefaultFor(ToolKind.Blur)));
            byte[] before = PngEncoder.Bgr(page), after = PngEncoder.Bgr(Render(state));
            int stride = before.Length / 200, bytes = stride / 400, roughBefore = 0, roughAfter = 0;
            for (int y = 0; y < 200; y++)
            {
                for (int x = 0; x < 399; x++)
                {
                    int at = y * stride + x * bytes;
                    if (area.Contains(x, y) && area.Contains(x + 1, y))
                    {
                        roughBefore = Math.Max(roughBefore, Math.Abs(before[at] - before[at + bytes]));
                        roughAfter = Math.Max(roughAfter, Math.Abs(after[at] - after[at + bytes]));
                    }
                    else if (!area.Contains(x, y))
                    {
                        Check(before[at] == after[at], $"changed outside, at {x},{y}");
                    }
                }
            }
            Check(roughBefore > 150 && roughAfter < 40, $"contrast between neighbors went from {roughBefore} to {roughAfter}");
            Check(PngEncoder.Bgr(Render(state.Remove(state.Elements[0].Id))).SequenceEqual(before), "removing it restores the picture");
        }

        private static void BlurFilterWorks()
        {
            var flat = Enumerable.Repeat((byte)137, 64 * 64 * 4).ToArray();
            byte[] result = BlurFilter.Apply(flat, 64, 64, 20);
            Check(Enumerable.Range(0, 64 * 64).All(i => result[i * 4] == 137), "a flat area stays flat");
            var large = new byte[1920 * 1080 * 4];
            new Random(1).NextBytes(large);
            var time = System.Diagnostics.Stopwatch.StartNew();
            BlurFilter.Apply(large, 1920, 1080, 40);
            Check(time.ElapsedMilliseconds < 3000, "Full HD took " + time.ElapsedMilliseconds + " ms");
        }

        private static void Export()
        {
            BitmapSource page = Page();
            Check(PngEncoder.Bgr(Render(EditorState.For(page))).SequenceEqual(PngEncoder.Bgr(page)), "an untouched capture is exported bit for bit");
            EditorState state = EditorState.For(page).Add(new ShapeElement(ToolKind.Rectangle, new Rect(50, 50, 40, 40), ToolStyle.DefaultFor(ToolKind.Rectangle).WithColor(null).WithFill("#FF102030")));
            byte[] pixels = PngEncoder.Bgr(Render(state));
            int stride = pixels.Length / 200, at = 70 * stride + 70 * (stride / 400);
            Check(pixels[at] == 0x30 && pixels[at + 1] == 0x20 && pixels[at + 2] == 0x10, "exact color");
        }
    }
}
