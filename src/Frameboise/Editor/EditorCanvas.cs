using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Editor.Elements;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>
    /// Shows the captured area cut out and pinned over the desktop, at first right where it was taken; it can be moved.
    /// Annotations may leave it: the blurred background that the finished image will have around the area then shows
    /// too. Everywhere else the canvas is transparent. Turns mouse input into image coordinates. One visual per element: an edit
    /// redraws only what changed, and zooming or panning only moves a transform.
    /// </summary>
    internal sealed class EditorCanvas : FrameworkElement
    {
        public const double MinZoom = 0.1;
        public const double MaxZoom = 16;
        private const double HitTolerance = EditorController.HitTolerance;

        /// <summary>How much of the way to the center is done, from 0 to 1.</summary>
        private static readonly DependencyProperty TravelProperty = DependencyProperty.Register("Travel", typeof(double), typeof(EditorCanvas),
            new PropertyMetadata(0.0, (d, e) => ((EditorCanvas)d).OnTravel((double)e.NewValue)));

        internal const double ClickThreshold = 3;

        private readonly EditorController _controller;
        private readonly PixelVisual _backdrop = new PixelVisual(); // the picker's frozen screen, while it fades
        private readonly DrawingVisual _catch = new DrawingVisual();    // invisible, but it receives the mouse
        private readonly DrawingVisual _catchSelected = new DrawingVisual();
        private readonly DrawingVisual _shadow = new DrawingVisual();
        private readonly PictureShadow _shadowPaint = new PictureShadow();
        private readonly ContainerVisual _world = new ContainerVisual();
        private readonly DrawingVisual _behind = new DrawingVisual();
        private readonly PixelVisual _picture = new PixelVisual();
        private readonly DrawingVisual _shade = new DrawingVisual();
        private readonly ContainerVisual _stack = new ContainerVisual();
        private readonly DrawingVisual _draft = new DrawingVisual();
        private readonly DrawingVisual _frame = new DrawingVisual();
        private readonly DrawingVisual _adorner = new DrawingVisual();
        private readonly VisualCollection _children;
        private readonly Dictionary<int, ElementVisual> _visuals = new Dictionary<int, ElementVisual>();
        private readonly MatrixTransform _transform = new MatrixTransform();
        private PixelRect _region;       // the part of the picture on view: the crop, and what a new one adds to it
        private PixelRect _sheet;        // the finished image: the area and what leaves it, also while either is dragged
        private BitmapSource _blurred;   // the background last drawn, and where
        private PixelRect _blurredSheet;
        private bool _behindShown;
        private AnimationClock _behindFade;
        private bool _held;              // before the first frame: what sets the picture apart from the screen is not there yet
        private AnimationClock _lift;    // its fade
        // What each of these was last drawn for. Drawing one again, even the same, repaints all of the screen it covers.
        private Rect _shadowDone = Rect.Empty;
        private Rect _catchDone = Rect.Empty;
        private Rect _catchSelectedDone = Rect.Empty;
        private (Rect Area, Size View, bool Framed, bool Cropping) _frameDone;
        private (Rect Lit, PixelRect Region, bool Cropping) _litDone;
        private RectangleGeometry _litArea;
        private double _zoom = 1;        // screen pixels per image pixel
        private double _minZoom = MinZoom;
        private Vector _offset;          // DIPs from the canvas corner to image pixel (0, 0); zero where it was captured
        private Vector _place;           // the same at 100%, where the user left it
        private Vector? _target;         // the offset it is to slide to by itself, or is sliding to
        private Vector _from;
        private bool _traveling;
        private bool _moving;
        private bool _moved;
        private Point _moveFrom;
        private bool _active = true;
        private DispatcherTimer _sharpen;

        public EditorCanvas(EditorController controller, BlurCache blurs)
        {
            _controller = controller;
            Blurs = blurs;
            ClipToBounds = true;
            Focusable = true;
            FocusVisualStyle = null;
            _world.Transform = _transform;
            _world.Children.Add(_behind);
            _world.Children.Add(_picture);
            _world.Children.Add(_shade);
            _world.Children.Add(_stack);
            _world.Children.Add(_draft);
            _children = new VisualCollection(this) { _backdrop, _catch, _catchSelected, _shadow, _world, _frame, _adorner };
            _backdrop.Scaling = BitmapScalingMode.NearestNeighbor;
            using (DrawingContext dc = _picture.RenderOpen())
            {
                dc.DrawImage(controller.State.Picture, controller.State.Whole.ToRect());
            }
            _region = controller.State.Crop;
            _sheet = controller.State.Sheet;
            controller.Changed += Sync;
            blurs.Ready += id => Dispatcher.BeginInvoke(new Action(Sync), DispatcherPriority.Render);
        }

        /// <summary>Zoom or position changed.</summary>
        public event Action ViewChanged;

        /// <summary>The pointer went down on the canvas or was released.</summary>
        public event Action GestureChanged;

        /// <summary>The user moved the picture.</summary>
        public event Action Moved;

        public BlurCache Blurs { get; }

        /// <summary>The centers of the other open captures, on this canvas. A new one does not stop exactly over them.</summary>
        public IReadOnlyList<Point> Occupied { get; set; } = Array.Empty<Point>();

        public double Zoom => _zoom;

        /// <summary>DIPs per image pixel.</summary>
        public double Scale => _zoom / Dpi;

        /// <summary>The captured area on the canvas, also while its frame is dragged.</summary>
        public Rect Area => ToCanvas(_controller.CropDraft ?? _region.ToRect());

        /// <summary>Everything the finished image will show, on the canvas.</summary>
        public Rect SheetArea => ToCanvas(_sheet.ToRect());

        /// <summary>How far the picture still has to go by itself.</summary>
        public Vector Remaining => _target.HasValue ? _target.Value - _offset : default;

        /// <summary><see cref="SheetArea"/>, once it gets there.</summary>
        public Rect RestingArea => Rect.Offset(SheetArea, Remaining);

        /// <summary>Size of the finished image, in pixels.</summary>
        public PixelRect Sheet => _sheet;

        /// <summary>Space held: the left button moves the picture, whatever is below the pointer.</summary>
        public bool PanMode { get; set; }

        /// <summary>The editor has the focus. Without it, only the picture itself receives the mouse.</summary>
        public bool IsActive
        {
            get => _active;
            set
            {
                _active = value;
                DrawAdorner();
            }
        }

        /// <summary>Element being typed: its text box stands for it.</summary>
        public int EditingId { get; set; }

        protected override int VisualChildrenCount => _children.Count;

        public double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

        public Point ToImage(Point p) => new Point((p.X - _offset.X) / Scale, (p.Y - _offset.Y) / Scale);

        public Point FromImage(Point p) => new Point(p.X * Scale + _offset.X, p.Y * Scale + _offset.Y);

        /// <summary>100%, in the center of the monitor or where it was last moved to.</summary>
        public void GoHome()
        {
            EndTravel();
            _zoom = 1;
            _offset = _place;
            Place();
        }

        /// <summary>
        /// Begins with a picture larger than the screen, reduced until all of it is in view, or until it is as narrow as can
        /// still be read. At 100% it is where it was captured.
        /// </summary>
        /// <param name="screen">The monitor, on the canvas.</param>
        /// <param name="taken">Where the area was, on the canvas.</param>
        public void ShowWhole(Rect screen, Point taken)
        {
            PixelRect whole = _controller.State.Whole;
            double margin = Theme.Number("Editor.ControlsMargin"), top = Theme.Number("Editor.TallTop");
            double width = whole.Width / Dpi, height = whole.Height / Dpi;
            double fit = Math.Min((screen.Height - top - margin) / height, (screen.Width - 2 * margin) / width);
            _minZoom = Math.Min(MinZoom, fit);
            _zoom = Math.Min(1, Math.Max(fit, Theme.Number("Editor.TallWidth") / width));
            _place = (Vector)taken;
            _offset = new Vector(screen.Left + (screen.Width - width * _zoom) / 2, screen.Top + top + Math.Max(0, (screen.Height - top - margin - height * _zoom) / 2));
            _offset += Cascade(new Rect(_offset.X, _offset.Y, width * _zoom, height * _zoom), screen);
            Place();
        }

        /// <summary>
        /// Where <see cref="Arrive"/> takes the picture: the center of the screen. In a direction in which it is larger than
        /// the screen it stays where it was taken: centering would hide a part that is in view.
        /// </summary>
        public void CenterIn(Rect screen)
        {
            Rect area = SheetArea;
            var way = new Vector(
                area.Width > screen.Width ? 0 : screen.Left + (screen.Width - area.Width) / 2 - area.Left,
                area.Height > screen.Height ? 0 : screen.Top + (screen.Height - area.Height) / 2 - area.Top);
            _target = Snap(_offset + way + Cascade(Rect.Offset(area, way), screen));
        }

        /// <summary>Steps down and to the right, while they stay on the screen, until no other capture has the same center.</summary>
        private Vector Cascade(Rect area, Rect screen)
        {
            double step = Theme.Number("Editor.Cascade");
            double across = Math.Max(0, screen.Right - area.Right), down = Math.Max(0, screen.Bottom - area.Bottom);
            var center = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            for (int i = 0; ; i++)
            {
                var shift = new Vector(Math.Min(across, i * step), Math.Min(down, i * step));
                if (Occupied.All(p => (p - (center + shift)).Length >= step / 2))
                {
                    return shift;
                }
                if (i * step >= Math.Max(across, down))
                {
                    return default; // no room left: over the first one again
                }
            }
        }

        /// <summary>How the first frame looks, before <see cref="Arrive"/>.</summary>
        /// <param name="inPlace">
        /// The picture is where it was taken: begins as the picker left it, with the frozen, dimmed screen around the area.
        /// Otherwise there is nothing to continue from, and it begins invisible.
        /// </param>
        public void Hold(bool inPlace)
        {
            if (!inPlace)
            {
                Opacity = 0;
                return;
            }
            _held = true;
            DrawLifted();
            using (DrawingContext dc = _backdrop.RenderOpen())
            {
                DrawScreen(dc);
            }
        }

        /// <summary>
        /// The picture comes off the screen. In place, its own pixels are already in view and fading them would blink: the
        /// frozen screen around them fades out, and the shadow and the handles fade in. Meanwhile it slides to where
        /// <see cref="CenterIn"/> said.
        /// </summary>
        public void Arrive()
        {
            var appear = new DoubleAnimation(0, 1, Theme.Duration("Motion.Lift"));
            if (!_held)
            {
                BeginAnimation(OpacityProperty, appear);
                return;
            }
            _held = false;
            _lift = appear.CreateClock();
            DrawLifted();
            AnimationClock leave = new DoubleAnimation(1, 0, appear.Duration).CreateClock();
            leave.Completed += (s, e) => _backdrop.RenderOpen().Close();
            using (DrawingContext dc = _backdrop.RenderOpen())
            {
                dc.PushOpacity(1, leave);
                DrawScreen(dc);
                dc.Pop();
            }
            Travel();
        }

        private void Travel()
        {
            if (!_target.HasValue)
            {
                return;
            }
            _from = _offset;
            _place = _target.Value;
            Duration duration = Theme.Duration("Motion.Center");
            if (_from == _place || duration.TimeSpan == TimeSpan.Zero)
            {
                _target = null;
                GoHome();
                return;
            }
            _traveling = true;
            var slide = new DoubleAnimation(0, 1, duration) { EasingFunction = Theme.Ease("Ease.InOut") };
            slide.Completed += (s, e) =>
            {
                if (_traveling)
                {
                    GoHome();
                }
            };
            BeginAnimation(TravelProperty, slide);
        }

        private void OnTravel(double done)
        {
            if (_traveling)
            {
                _offset = _from + (_place - _from) * done;
                Place();
            }
        }

        /// <summary>The user took over: it stays where it got to.</summary>
        private void StopTravel()
        {
            if (_traveling)
            {
                _place = _offset;
                EndTravel();
            }
        }

        private void EndTravel()
        {
            if (_traveling)
            {
                _traveling = false;
                _target = null;
                BeginAnimation(TravelProperty, null);
            }
        }

        /// <summary>Again, now with another opacity.</summary>
        private void DrawLifted()
        {
            _shadowDone = Rect.Empty;
            _frameDone = default;
            DrawShadow();
            DrawFrame();
        }

        /// <summary>What is drawn until the clock's first tick, which comes one frame after it is made: not a flash of all of it.</summary>
        private double LiftBase => _held || _lift != null ? 0 : 1;

        /// <summary>How far the shadow has come in, from 0 to 1.</summary>
        internal double Lift => _held ? 0 : _lift == null ? 1 : _lift.CurrentProgress ?? 0;

        // ═══ Moving the picture ═══

        public void BeginMove(Point at)
        {
            StopTravel();
            _moving = true;
            _moved = false;
            _moveFrom = at;
        }

        public void MoveTo(Point p)
        {
            if (!_moving || (!_moved && (p - _moveFrom).Length <= ClickThreshold))
            {
                return;
            }
            Vector before = _offset;
            _moved = true;
            _offset += p - _moveFrom;
            _moveFrom = p;
            Place();
            _place += _offset - before;
            if (_offset != before)
            {
                Moved?.Invoke();
            }
        }

        public void EndMove()
        {
            if (_moving)
            {
                _moving = false;
                UpdateCursor();
                GestureChanged?.Invoke();
            }
        }

        /// <param name="anchor">The point that stays still, in canvas coordinates; the center of the area by default.</param>
        public void ZoomTo(double zoom, Point? anchor = null)
        {
            if (Math.Abs(zoom - 1) < 0.001)
            {
                GoHome();
                return;
            }
            StopTravel();
            Rect area = Area;
            Point fixedPoint = anchor ?? new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            Point image = ToImage(fixedPoint);
            _zoom = Math.Max(_minZoom, Math.Min(MaxZoom, zoom));
            _offset = new Vector(fixedPoint.X - image.X * Scale, fixedPoint.Y - image.Y * Scale);
            Place();
        }

        public void ZoomBy(double notches, Point? anchor = null)
        {
            double next = _zoom * Math.Pow(1.2, notches);
            // Passing 100% stops there: it is the one level where every pixel is itself.
            if ((_zoom < 0.999 && next > 1) || (_zoom > 1.001 && next < 1))
            {
                next = 1;
            }
            ZoomTo(next, anchor);
        }

        /// <summary>Only what does not fit moves: the rest is all in view already.</summary>
        public void Pan(Vector by)
        {
            StopTravel();
            PixelRect all = Extent;
            _offset += new Vector(
                all.Width * Scale > ActualWidth ? by.X : 0,
                all.Height * Scale > ActualHeight ? by.Y : 0);
            Place();
        }

        protected override Visual GetVisualChild(int index) => _children[index];

        protected override HitTestResult HitTestCore(PointHitTestParameters hit) => new PointHitTestResult(this, hit.HitPoint);

        protected override Size MeasureOverride(Size available) =>
            new Size(double.IsInfinity(available.Width) ? 0 : available.Width, double.IsInfinity(available.Height) ? 0 : available.Height);

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            Place();
            Sync();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            GoHome();
        }

        // ═══ Drawing ═══

        public void Sync()
        {
            EditorState state = _controller.Shown;
            Rect lit = _controller.CropDraft ?? state.Crop.ToRect();
            var litPixels = PixelRect.FromEdges((int)Math.Round(lit.Left), (int)Math.Round(lit.Top), (int)Math.Round(lit.Right), (int)Math.Round(lit.Bottom));
            Element draft = _controller.Draft;
            _sheet = Editor.Sheet.Around(litPixels, draft == null ? state.Elements : state.Elements.Concat(new[] { draft }), state.Whole);
            _region = _controller.CropDraft.HasValue ? state.Crop.Union(litPixels) : state.Crop;
            if (_litArea == null || !_litDone.Equals((lit, _region, _controller.CropDraft.HasValue)))
            {
                _litDone = (lit, _region, _controller.CropDraft.HasValue);
                _litArea = new RectangleGeometry(lit);
                _picture.Clip = new RectangleGeometry(_region.ToRect());
                DrawShade(state, _litArea);
            }
            RectangleGeometry area = _litArea;
            DrawBehind(state);

            bool reorder = state.Elements.Count != _stack.Children.Count;
            for (int i = 0; i < state.Elements.Count; i++)
            {
                Element element = state.Elements[i];
                if (!_visuals.TryGetValue(element.Id, out ElementVisual visual))
                {
                    _visuals[element.Id] = visual = new ElementVisual();
                }
                visual.Update(element, Blurs, state);
                double opacity = element.Id == EditingId ? 0 : 1;
                if (visual.Opacity != opacity)
                {
                    visual.Opacity = opacity;
                }
                if (element is BlurElement && visual.Clip != area)
                {
                    visual.Clip = area;
                }
                reorder = reorder || _stack.Children[i] != visual;
            }
            if (reorder)
            {
                _stack.Children.Clear();
                foreach (Element element in state.Elements)
                {
                    _stack.Children.Add(_visuals[element.Id]);
                }
                foreach (int id in _visuals.Keys.Where(id => state.Find(id) == null).ToList())
                {
                    _visuals.Remove(id);
                }
                Blurs.Keep(state);
            }
            _draft.Clip = draft is BlurElement ? area : null;
            using (DrawingContext dc = _draft.RenderOpen())
            {
                draft?.Draw(dc);
            }
            DrawAdorner();
            UpdateCursor();
        }

        /// <summary>While a new area is chosen, the part of the current one that it leaves out is dimmed, below the annotations.</summary>
        private void DrawShade(EditorState state, Geometry area)
        {
            using (DrawingContext dc = _shade.RenderOpen())
            {
                if (_controller.CropDraft.HasValue)
                {
                    dc.DrawGeometry(Theme.Brush("Brush.Pick.Dim"), null, Geometry.Combine(new RectangleGeometry(_region.ToRect()), area, GeometryCombineMode.Exclude, null));
                }
            }
        }

        /// <summary>The background of the enlarged image, as Copy and Save will make it. Not while the area is dragged.</summary>
        private void DrawBehind(EditorState state)
        {
            BitmapSource image = _controller.CropDraft.HasValue || _sheet.Equals(state.Crop) ? null : Blurs.Behind(state);
            bool show = image != null;
            if (show == _behindShown && (!show || (ReferenceEquals(image, _blurred) && _sheet.Equals(_blurredSheet))))
            {
                return;
            }
            if (show != _behindShown)
            {
                _behindShown = show;
                _behindFade = new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, Theme.Duration("Motion.Normal")).CreateClock();
            }
            if (show)
            {
                _blurred = image;
                _blurredSheet = _sheet;
            }
            using (DrawingContext dc = _behind.RenderOpen())
            {
                dc.PushOpacity(show ? 1 : 0, _behindFade);
                Painter.DrawBehind(dc, _blurred, _blurredSheet);
                dc.Pop();
            }
        }

        private void DrawScreen(DrawingContext dc)
        {
            Rect all = _controller.State.Whole.ToRect();
            all.Scale(1 / Dpi, 1 / Dpi);
            dc.DrawImage(_controller.State.Picture, all);
            dc.DrawRectangle(Theme.Brush("Brush.Pick.Dim"), null, all);
        }

        /// <summary>
        /// Windows sends the mouse to what is behind wherever nothing is painted. A tool draws anywhere, so it gets the
        /// whole canvas; to select, a rim around what can be grabbed is enough and the desktop stays usable.
        /// </summary>
        private void DrawCatch()
        {
            double reach = Theme.Number("Editor.HandleHit");
            bool all = _active && _controller.Tool != ToolKind.Select;
            Fill(_catch, all ? new Rect(RenderSize) : Rect.Inflate(SheetArea, reach, reach), ref _catchDone);
            Fill(_catchSelected, all || _controller.Selected == null ? Rect.Empty : Rect.Inflate(ToCanvas(_controller.Selected.PaintedBounds), reach, reach), ref _catchSelectedDone);
        }

        private static void Fill(DrawingVisual visual, Rect place, ref Rect done)
        {
            if (place == done)
            {
                return;
            }
            done = place;
            using (DrawingContext dc = visual.RenderOpen())
            {
                if (!place.IsEmpty)
                {
                    dc.DrawRectangle(Theme.Brush("Brush.Editor.Catch"), null, place);
                }
            }
        }

        /// <summary>Lifts the picture from the desktop it was cut from.</summary>
        private void DrawShadow()
        {
            Rect picture = ToCanvas(Extent.ToRect());
            if (picture == _shadowDone)
            {
                return;
            }
            _shadowDone = picture;
            using (DrawingContext dc = _shadow.RenderOpen())
            {
                dc.PushOpacity(LiftBase, _lift);
                _shadowPaint.Draw(dc, picture);
                dc.Pop();
            }
        }

        /// <summary>The brackets around the area, and the handles that change it.</summary>
        private void DrawFrame()
        {
            bool cropping = _controller.CropDraft.HasValue;
            var now = (cropping ? ToCanvas(_controller.CropDraft.Value) : Area, RenderSize, !cropping && _controller.CanFrame, cropping);
            if (now.Equals(_frameDone))
            {
                return;
            }
            _frameDone = now;
            using (DrawingContext dc = _frame.RenderOpen())
            {
                if (cropping)
                {
                    DrawCrop(dc, _controller.CropDraft.Value);
                    return;
                }
                CornerMarks.DrawFrame(dc, Area, new Rect(RenderSize));
                if (_controller.CanFrame)
                {
                    dc.PushOpacity(LiftBase, _lift);
                    DrawHandles(dc, Middles(_controller.FrameHandles));
                    dc.Pop();
                }
            }
        }

        private void DrawAdorner()
        {
            DrawCatch();
            DrawShadow();
            DrawFrame();
            using (DrawingContext dc = _adorner.RenderOpen())
            {
                Element selected = _controller.Selected;
                if (_controller.CropDraft.HasValue || selected == null || selected.Id == EditingId)
                {
                    return;
                }
                if (selected.HasBox)
                {
                    var outline = new Pen(Theme.Brush("Brush.Accent"), Theme.Number("Editor.Outline"));
                    dc.DrawRectangle(null, outline, ToCanvas(selected.Box));
                }
                else if (selected is StepElement step)
                {
                    var outline = new Pen(Theme.Brush("Brush.Accent"), Theme.Number("Editor.Outline"));
                    double r = step.Radius * Scale + 3;
                    dc.DrawEllipse(null, outline, FromImage(step.Center), r, r);
                }
                DrawHandles(dc, selected.Handles);
            }
        }

        private void DrawCrop(DrawingContext dc, Rect crop)
        {
            Rect open = ToCanvas(crop);
            var guide = new Pen(Theme.Brush("Brush.Editor.Guide"), 1);
            for (int i = 1; i < 3; i++)
            {
                double x = open.Left + open.Width * i / 3, y = open.Top + open.Height * i / 3;
                dc.DrawLine(guide, new Point(x, open.Top), new Point(x, open.Bottom));
                dc.DrawLine(guide, new Point(open.Left, y), new Point(open.Right, y));
            }
            CornerMarks.DrawFrame(dc, open, new Rect(RenderSize));
            DrawHandles(dc, Middles(_controller.CropHandles));
        }

        /// <summary>The corners have their brackets.</summary>
        private static IEnumerable<Handle> Middles(IEnumerable<Handle> handles) =>
            handles.Where(h => h.Kind == HandleKind.Top || h.Kind == HandleKind.Bottom || h.Kind == HandleKind.Left || h.Kind == HandleKind.Right);

        private void DrawHandles(DrawingContext dc, IEnumerable<Handle> handles)
        {
            double r = Theme.Number("Editor.Handle") / 2;
            var ring = new Pen(Theme.Brush("Brush.Accent"), Theme.Number("Editor.Outline"));
            foreach (Handle handle in handles)
            {
                Point p = FromImage(handle.Position);
                dc.DrawEllipse(Theme.Brush("Brush.Editor.HandleShadow"), null, new Point(p.X, p.Y + 0.5), r + 1.5, r + 1.5);
                dc.DrawEllipse(handle.Kind == HandleKind.Curve ? Theme.Brush("Brush.Accent") : Theme.Brush("Brush.Editor.Handle"), ring, p, r, r);
            }
        }

        private Rect ToCanvas(Rect r) => new Rect(FromImage(r.TopLeft), FromImage(r.BottomRight));

        /// <summary>What zooming and panning keep in view.</summary>
        private PixelRect Extent => _controller.CropDraft.HasValue ? _region : _sheet;

        private void Place()
        {
            PixelRect all = Extent;
            _offset = new Vector(
                Bound(_offset.X, all.Left * Scale, all.Width * Scale, ActualWidth),
                Bound(_offset.Y, all.Top * Scale, all.Height * Scale, ActualHeight));
            _offset = Snap(_offset);
            _transform.Matrix = new Matrix(Scale, 0, 0, Scale, _offset.X, _offset.Y);
            if (_zoom >= 1)
            {
                _picture.Scaling = BitmapScalingMode.NearestNeighbor;
            }
            else
            {
                // The fine filter takes several frames' time: only once the zoom rests.
                _picture.Scaling = BitmapScalingMode.Linear;
                _sharpen?.Stop();
                _sharpen = new DispatcherTimer(Theme.Duration("Motion.Normal").TimeSpan, DispatcherPriority.Background, (s, e) =>
                {
                    ((DispatcherTimer)s).Stop();
                    if (_zoom < 1)
                    {
                        _picture.Scaling = BitmapScalingMode.HighQuality;
                    }
                }, Dispatcher);
            }
            DrawAdorner();
            ViewChanged?.Invoke();
        }

        /// <summary>On whole pixels: sharp at 100%.</summary>
        private Vector Snap(Vector offset)
        {
            double dpi = Dpi;
            return new Vector(Math.Round(offset.X * dpi) / dpi, Math.Round(offset.Y * dpi) / dpi);
        }

        /// <summary>Anywhere, as long as enough of it stays in view to be grabbed again.</summary>
        private static double Bound(double offset, double start, double size, double space)
        {
            double keep = Math.Min(size, Theme.Number("Editor.KeepInView"));
            return space <= 0 ? offset : Math.Max(keep - size, Math.Min(space - keep, offset + start)) - start;
        }

        // ═══ Mouse ═══

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus();
            StopTravel(); // what is under the pointer must not slide away from it
            Point p = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && PanMode))
            {
                BeginMove(p);
                CaptureMouse();
                UpdateCursor();
            }
            else if (e.ChangedButton == MouseButton.Left)
            {
                Point at = ToImage(p);
                double reach = Theme.Number("Editor.HandleHit") / Scale, tolerance = HitTolerance / Scale;
                if (e.ClickCount == 1 && _controller.StartFraming(at, reach, tolerance))
                {
                    CaptureMouse();
                }
                else if (IsPicture(at) && _controller.IsBare(at, reach, tolerance))
                {
                    if (_controller.Selected != null)
                    {
                        _controller.Deselect();
                    }
                    BeginMove(p);
                    CaptureMouse();
                }
                else if (IsOutside(at))
                {
                    _controller.Deselect();
                }
                else
                {
                    CaptureMouse();
                    _controller.PointerDown(at, Keyboard.Modifiers, reach, tolerance, e.ClickCount);
                }
            }
            if (IsMouseCaptured)
            {
                GestureChanged?.Invoke();
            }
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point p = e.GetPosition(this);
            if (_moving)
            {
                MoveTo(p);
                return;
            }
            _controller.PointerMove(ToImage(p), Keyboard.Modifiers, ClickThreshold / Scale);
            UpdateCursor();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (_moving && (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left))
            {
                ReleaseMouseCapture();
            }
            else if (e.ChangedButton == MouseButton.Left && IsMouseCaptured)
            {
                _controller.PointerUp();
                ReleaseMouseCapture();
            }
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            EndMove();
            _controller.CancelGesture(); // after a normal release there is no gesture left
            GestureChanged?.Invoke();
        }

        private bool IsPicture(Point p) => _sheet.ToRect().Contains(p);

        /// <summary>Where the blur has nothing to hide and there is nothing to grab. Any other annotation can go outside the area.</summary>
        private bool IsOutside(Point p)
        {
            double reach = Theme.Number("Editor.HandleHit") / Scale;
            return _controller.Tool == ToolKind.Blur
                && !Rect.Inflate(_region.ToRect(), reach, reach).Contains(p)
                && !_controller.HandleAt(p, reach).HasValue
                && !_controller.WouldMove(p, HitTolerance / Scale);
        }

        public void UpdateCursor()
        {
            Cursor cursor = Cursors.Arrow;
            if (PanMode || _moving)
            {
                cursor = _moving ? Cursors.SizeAll : Cursors.Hand;
            }
            else if (!_controller.IsBusy)
            {
                Point p = ToImage(Mouse.GetPosition(this));
                double reach = Theme.Number("Editor.HandleHit") / Scale;
                HandleKind? handle = _controller.HandleAt(p, reach);
                cursor = _controller.FrameAt(p, reach, HitTolerance / Scale, out HandleKind edge) ? CursorOf(edge)
                    : IsPicture(p) && _controller.IsBare(p, reach, HitTolerance / Scale) ? Cursors.SizeAll
                    : IsOutside(p) ? Cursors.Arrow
                    : handle.HasValue ? CursorOf(handle.Value)
                    : _controller.WouldMove(p, HitTolerance / Scale) ? Cursors.SizeAll
                    : _controller.Tool == ToolKind.Select ? Cursors.Arrow
                    : _controller.Tool == ToolKind.Text ? Cursors.IBeam
                    : Cursors.Cross;
            }
            else
            {
                return; // the gesture keeps the cursor it began with
            }
            if (Cursor != cursor)
            {
                Cursor = cursor;
            }
        }

        private static Cursor CursorOf(HandleKind handle)
        {
            switch (handle)
            {
                case HandleKind.TopLeft:
                case HandleKind.BottomRight:
                    return Cursors.SizeNWSE;
                case HandleKind.TopRight:
                case HandleKind.BottomLeft:
                    return Cursors.SizeNESW;
                case HandleKind.Left:
                case HandleKind.Right:
                    return Cursors.SizeWE;
                case HandleKind.Top:
                case HandleKind.Bottom:
                    return Cursors.SizeNS;
                default:
                    return Cursors.Hand;
            }
        }

        private sealed class ElementVisual : DrawingVisual
        {
            private Element _element;
            private BlurPixels _pixels;

            public void Update(Element element, BlurCache blurs, EditorState state)
            {
                // A blur can change because of what is below it, with the element itself untouched.
                BlurPixels pixels = element is BlurElement blur ? blurs.Get(state, blur) : null;
                if (ReferenceEquals(element, _element) && ReferenceEquals(pixels, _pixels))
                {
                    return;
                }
                _element = element;
                _pixels = pixels;
                using (DrawingContext dc = RenderOpen())
                {
                    Painter.Draw(dc, element, blurs, state);
                }
            }
        }
    }
}
