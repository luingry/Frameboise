using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Editor.Elements;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>
    /// The pixels of every blur, computed off the UI thread from the picture and whatever lies below in the stack.
    /// While one is being computed, only the newest request waits; older ones are dropped.
    /// </summary>
    internal sealed class BlurCache
    {
        private const double BehindIntensity = 60; // the strongest blur: what a blur hides stays hidden behind it too

        private readonly Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();
        private PixelRect _behindArea;
        private Task<BitmapSource> _behind;

        /// <summary>New pixels for the element with this id, or 0 for the background of the sheet. UI thread.</summary>
        public event Action<int> Ready;

        /// <summary>
        /// The pixels for a blur, or the last ones known while newer ones are computed (then drawn at the place
        /// they were computed for). Null when there are none yet.
        /// </summary>
        public BlurPixels Get(EditorState state, BlurElement blur)
        {
            Entry entry = EntryOf(blur.Id);
            Request request = Describe(state, blur);
            if (request == null)
            {
                return entry.Pixels; // something below is still being computed; its Ready brings us back
            }
            if (!request.Same(entry.Done) && !request.Same(entry.Running) && !request.Same(entry.Waiting))
            {
                entry.Waiting = request;
                if (entry.Running == null)
                {
                    _ = RunAsync(blur.Id, entry);
                }
            }
            return entry.Pixels;
        }

        /// <summary>Completes when every blur of this state is computed, so the state can be exported.</summary>
        public async Task PrepareAsync(EditorState state)
        {
            foreach (BlurElement blur in state.Elements.OfType<BlurElement>())
            {
                while (true)
                {
                    Entry entry = EntryOf(blur.Id);
                    Get(state, blur);
                    if (entry.Work == null || entry.Running == null)
                    {
                        break;
                    }
                    await entry.Work;
                }
            }
        }

        /// <summary>The captured area, blurred, to fill the sheet around it. Null while it is computed.</summary>
        public BitmapSource Behind(EditorState state)
        {
            Task<BitmapSource> work = BehindAsync(state);
            return work.Status == TaskStatus.RanToCompletion ? work.Result : null;
        }

        public Task<BitmapSource> BehindAsync(EditorState state)
        {
            if (_behind == null || !_behindArea.Equals(state.Crop))
            {
                _behindArea = state.Crop;
                _behind = BlurBehindAsync(state.Picture, state.Crop);
            }
            return _behind;
        }

        private async Task<BitmapSource> BlurBehindAsync(BitmapSource picture, PixelRect area)
        {
            try
            {
                long start = Diagnostics.Now();
                BitmapSource image = await Task.Run(() => Compute(picture, area, BehindIntensity));
                Diagnostics.Trace("background " + area.Width + "x" + area.Height, start);
                Ready?.Invoke(0);
                return image;
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Background blur failed", ex);
                throw;
            }
        }

        /// <summary>Drops the pixels of elements that no state can bring back into view soon.</summary>
        public void Keep(EditorState state)
        {
            foreach (int id in _entries.Keys.Where(id => state.Find(id) == null).ToList())
            {
                _entries.Remove(id);
            }
        }

        private Entry EntryOf(int id)
        {
            if (!_entries.TryGetValue(id, out Entry entry))
            {
                _entries[id] = entry = new Entry();
            }
            return entry;
        }

        private Request Describe(EditorState state, BlurElement blur)
        {
            PixelRect area = blur.Pixels.Intersect(state.Whole);
            var below = new List<Element>();
            var pixels = new List<BlurPixels>();
            foreach (Element element in state.Elements.TakeWhile(e => e.Id != blur.Id))
            {
                if (area.IsEmpty || !element.PaintedBounds.IntersectsWith(area.ToRect()))
                {
                    continue;
                }
                below.Add(element);
                if (element is BlurElement lower)
                {
                    Get(state, lower);
                    Entry entry = EntryOf(lower.Id);
                    if (entry.Running != null)
                    {
                        return null;
                    }
                    pixels.Add(entry.Pixels);
                }
            }
            return new Request { State = state, Area = area, Intensity = blur.Style.Size, Below = below, BelowPixels = pixels };
        }

        private Task RunAsync(int id, Entry entry) => entry.Work = RunCoreAsync(id, entry);

        private async Task RunCoreAsync(int id, Entry entry)
        {
            while (entry.Waiting != null)
            {
                Request request = entry.Running = entry.Waiting;
                entry.Waiting = null;
                try
                {
                    long start = Diagnostics.Now();
                    BlurPixels pixels = null;
                    if (!request.Area.IsEmpty)
                    {
                        // Elements belong to the UI thread's drawing; only a blur over other elements needs this.
                        BitmapSource source = request.Below.Count == 0
                            ? request.State.Picture
                            : Painter.Render(request.State.Picture, request.Below, this, request.State, request.Area);
                        PixelRect part = request.Below.Count == 0 ? request.Area : new PixelRect(0, 0, request.Area.Width, request.Area.Height);
                        BitmapSource image = await Task.Run(() => Compute(source, part, request.Intensity));
                        pixels = new BlurPixels(image, request.Area);
                    }
                    entry.Pixels = pixels;
                    Diagnostics.Trace("blur " + request.Area.Width + "x" + request.Area.Height, start);
                }
                catch (Exception ex)
                {
                    Diagnostics.Log?.Error("Blur failed", ex);
                }
                entry.Done = request;
                entry.Done.State = null; // the key needs only the list below
                entry.Running = null;
                Ready?.Invoke(id);
            }
        }

        internal static BitmapSource Compute(BitmapSource source, PixelRect part, double intensity)
        {
            int stride = part.Width * 4;
            var pixels = new byte[stride * part.Height];
            source.CopyPixels(new Int32Rect(part.Left, part.Top, part.Width, part.Height), pixels, stride, 0);
            BitmapSource image = BitmapSource.Create(part.Width, part.Height, 96, 96, PixelFormats.Bgr32, null, BlurFilter.Apply(pixels, part.Width, part.Height, intensity), stride);
            image.Freeze();
            return image;
        }

        private sealed class Entry
        {
            public BlurPixels Pixels;
            public Request Done;
            public Request Running;
            public Request Waiting;
            public Task Work;
        }

        private sealed class Request
        {
            public EditorState State;
            public PixelRect Area;
            public double Intensity;
            public List<Element> Below;
            public List<BlurPixels> BelowPixels;

            public bool Same(Request other) =>
                other != null && Area.Equals(other.Area) && Intensity == other.Intensity
                && Below.SequenceEqual(other.Below) && BelowPixels.SequenceEqual(other.BelowPixels);
        }
    }

    /// <summary>Blurred pixels and the place they belong to.</summary>
    internal sealed class BlurPixels
    {
        public BlurPixels(BitmapSource image, PixelRect area)
        {
            Image = image;
            Area = area;
        }

        public BitmapSource Image { get; }

        public PixelRect Area { get; }
    }

    /// <summary>Draws a state: the one code path behind the screen, the clipboard and saved files.</summary>
    internal static class Painter
    {
        public static void Draw(DrawingContext dc, Element element, BlurCache blurs, EditorState state)
        {
            if (element is BlurElement blur)
            {
                BlurPixels pixels = blurs.Get(state, blur);
                if (pixels != null)
                {
                    dc.DrawImage(pixels.Image, pixels.Area.ToRect());
                }
                return;
            }
            element.Draw(dc);
        }

        /// <summary>Picture plus elements, cut to an area, at image resolution. UI thread.</summary>
        public static BitmapSource Render(BitmapSource picture, IEnumerable<Element> elements, BlurCache blurs, EditorState state, PixelRect area)
        {
            var visual = new PixelVisual { Scaling = BitmapScalingMode.NearestNeighbor };
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(-area.Left, -area.Top));
                dc.DrawImage(picture, new Rect(0, 0, picture.PixelWidth, picture.PixelHeight));
                foreach (Element element in elements)
                {
                    Draw(dc, element, blurs, state);
                }
                dc.Pop();
            }
            var target = new RenderTargetBitmap(area.Width, area.Height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            target.Freeze();
            return target;
        }

        /// <summary>The background of a sheet larger than the captured area.</summary>
        public static void DrawBehind(DrawingContext dc, BitmapSource blurred, PixelRect sheet)
        {
            dc.PushClip(new RectangleGeometry(sheet.ToRect()));
            dc.DrawImage(blurred, Sheet.Cover(sheet, blurred.PixelWidth, blurred.PixelHeight));
            dc.Pop();
        }

        private static BitmapSource RenderSheet(EditorState state, BlurCache blurs, BitmapSource behind, PixelRect sheet)
        {
            var root = new ContainerVisual { Transform = new TranslateTransform(-sheet.Left, -sheet.Top) };
            var back = new DrawingVisual(); // smoothed as on the screen, which suits a blurred picture
            using (DrawingContext dc = back.RenderOpen())
            {
                DrawBehind(dc, behind, sheet);
            }
            var front = new PixelVisual { Scaling = BitmapScalingMode.NearestNeighbor };
            using (DrawingContext dc = front.RenderOpen())
            {
                var area = new RectangleGeometry(state.Crop.ToRect());
                dc.PushClip(area);
                dc.DrawImage(state.Picture, state.Whole.ToRect());
                dc.Pop();
                foreach (Element element in state.Elements)
                {
                    bool inside = element is BlurElement;
                    if (inside)
                    {
                        dc.PushClip(area);
                    }
                    Draw(dc, element, blurs, state);
                    if (inside)
                    {
                        dc.Pop();
                    }
                }
            }
            root.Children.Add(back);
            root.Children.Add(front);
            var target = new RenderTargetBitmap(sheet.Width, sheet.Height, 96, 96, PixelFormats.Pbgra32);
            target.Render(root);
            target.Freeze();
            return target;
        }

        /// <summary>
        /// What to read text from: the captured area without the annotations drawn over it, but with its blurs, since what
        /// was hidden must not come out as text. The second value is where the area is in that picture.
        /// </summary>
        public static async Task<Tuple<BitmapSource, PixelRect>> ForReadingAsync(EditorState state, BlurCache blurs)
        {
            List<Element> hidden = state.Elements.Where(e => e is BlurElement).ToList();
            if (hidden.Count == 0)
            {
                return Tuple.Create(state.Picture, state.Crop);
            }
            await blurs.PrepareAsync(state);
            return Tuple.Create(Render(state.Picture, hidden, blurs, state, state.Crop), new PixelRect(0, 0, state.Crop.Width, state.Crop.Height));
        }

        /// <summary>The finished image: what Copy and Save produce.</summary>
        public static async Task<BitmapSource> ExportAsync(EditorState state, BlurCache blurs)
        {
            if (state.Elements.Count == 0)
            {
                if (!state.IsCropped)
                {
                    return state.Picture;
                }
                var part = new CroppedBitmap(state.Picture, new Int32Rect(state.Crop.Left, state.Crop.Top, state.Crop.Width, state.Crop.Height));
                part.Freeze();
                return part;
            }
            await blurs.PrepareAsync(state);
            PixelRect sheet = state.Sheet;
            if (!sheet.Equals(state.Crop))
            {
                return RenderSheet(state, blurs, await blurs.BehindAsync(state), sheet);
            }
            return Render(state.Picture, state.Elements, blurs, state, state.Crop);
        }
    }
}
