using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Frameboise.Core;
using Frameboise.Editor.Elements;

namespace Frameboise.Editor
{
    /// <summary>
    /// The editor's behavior with no window: tools, selecting versus drawing, handles, wheel, keys, crop and undo.
    /// Points are image pixels; tolerances come from the canvas, which knows the zoom.
    /// </summary>
    public sealed class EditorController
    {
        /// <summary>Distance at which the canvas hits an element, in device-independent pixels.</summary>
        internal const double HitTolerance = 5;

        /// <summary>
        /// How far past the border of the area a new annotation still means the border, in device-independent pixels.
        /// Farther than that, it was placed outside.
        /// </summary>
        internal const double BorderReach = 8;

        private readonly ToolStyle[] _styles;
        private readonly EditorHistory _history;
        private Gesture _gesture;
        private Point _press;
        private Point _last;
        private Element _hit;        // what the press landed on
        private Element _original;   // the element as it was when the gesture began
        private HandleKind _handle;
        private List<Point> _stroke;
        private double _unit = 1;    // one screen pixel of the hand, in image pixels
        private Rect _cropStart;
        private Vector _grab;        // from the pointer to the edge or corner it holds
        private bool _framing;       // the frame is being dragged without the crop tool
        private bool _framed;        // and it really moved
        private int? _selected;
        private EditorState _preview; // a move or resize in progress
        private WheelSteps _wheel;

        public EditorController(EditorState initial, IEnumerable<ToolStyle> styles)
        {
            _history = new EditorHistory(initial);
            _styles = styles.ToArray();
        }

        private enum Gesture
        {
            None,
            Pressed,
            Drawing,
            Moving,
            Handle,
            CropDrawing,
            CropMoving,
            CropHandle,
        }

        /// <summary>Anything visible may have changed.</summary>
        public event Action Changed;

        /// <summary>A text must be typed: an existing one, or a new one at a point (then it is not in the state yet).</summary>
        public event Action<TextElement> TextRequested;

        public ToolKind Tool { get; private set; } = ToolKind.Select;

        /// <summary>The committed document.</summary>
        public EditorState State => _history.Current;

        /// <summary>What to show now: the document plus the edit in progress.</summary>
        public EditorState Shown => _preview ?? State;

        /// <summary>The element being drawn; it is not in <see cref="Shown"/> until it is finished.</summary>
        public Element Draft { get; private set; }

        /// <summary>The crop being adjusted: while the crop tool is active, or while the frame is dragged.</summary>
        public Rect? CropDraft { get; private set; }

        public Element Selected => _selected.HasValue ? Shown.Find(_selected.Value) : null;

        /// <summary>The kind whose options the toolbar shows and the wheel changes.</summary>
        public ToolKind ActiveKind => Selected?.Kind ?? Tool;

        public ToolStyle ActiveStyle => Selected?.Style ?? Draft?.Style ?? _styles[(int)Tool];

        public IReadOnlyList<ToolStyle> Styles => _styles;

        /// <summary>The shortcut of each tool, by its number.</summary>
        public IReadOnlyList<Shortcut> ToolKeys { get; set; } = FrameboiseSettings.DefaultToolShortcuts();

        public bool CanUndo => _history.CanUndo;

        public bool CanRedo => _history.CanRedo;

        public bool IsDirty => _history.IsDirty;

        public bool IsBusy => _gesture != Gesture.None;

        public void MarkClean(EditorState state) => _history.MarkClean(state);

        // ═══ Tools and options ═══

        public void SetTool(ToolKind tool)
        {
            CancelGesture();
            if (tool == Tool)
            {
                return;
            }
            Tool = tool;
            _selected = null;
            CropDraft = tool == ToolKind.Crop ? State.Crop.ToRect() : (Rect?)null;
            _wheel.Reset();
            Raise();
        }

        /// <param name="series">Consecutive changes with the same name undo as one.</param>
        public void ChangeStyle(Func<ToolStyle, ToolStyle> change, string series = null)
        {
            Element selected = Selected;
            if (selected != null)
            {
                Element next = selected.WithStyle(change(selected.Style));
                _styles[(int)selected.Kind] = next.Style;
                Commit(State.Replace(next), series == null ? null : series + ":" + selected.Id);
                return;
            }
            _styles[(int)Tool] = change(_styles[(int)Tool]);
            if (Draft != null)
            {
                Draft = Draft.WithStyle(_styles[(int)Tool]);
            }
            Raise();
        }

        /// <summary>The wheel over the canvas, without Ctrl. False when the active tool has no size: the view scrolls.</summary>
        public bool Wheel(int delta)
        {
            ToolKind kind = ActiveKind;
            if (!ToolStyle.HasSize(kind))
            {
                return false;
            }
            int notches = _wheel.Add(delta);
            if (notches != 0)
            {
                ChangeStyle(s => s.WithSize(ToolStyle.Step(kind, Math.Round(s.Size), notches)), "size");
            }
            return true;
        }

        public void SetNextStep(int number)
        {
            if (number != State.NextStep)
            {
                Commit(State.WithNextStep(number), "next");
            }
        }

        // ═══ Pointer ═══

        /// <param name="handleReach">Distance at which a handle is grabbed, in image pixels.</param>
        /// <param name="tolerance">Distance at which an element is hit, in image pixels.</param>
        public void PointerDown(Point p, ModifierKeys modifiers, double handleReach, double tolerance, int clicks = 1)
        {
            CancelGesture();
            _history.EndSeries();
            _press = _last = p;
            _unit = tolerance / HitTolerance;
            if (Tool == ToolKind.Crop)
            {
                CropDown(p, handleReach);
                return;
            }
            Element selected = Selected;
            if (selected != null && TryHandle(selected.Handles, p, handleReach, out _handle))
            {
                _original = selected;
                _gesture = Gesture.Handle;
                return;
            }
            _hit = HitTest(p, tolerance);
            if (clicks == 2 && _hit is TextElement text)
            {
                _selected = text.Id;
                _gesture = Gesture.None;
                Raise();
                TextRequested?.Invoke(text);
                return;
            }
            _gesture = Gesture.Pressed;
        }

        /// <param name="threshold">Distance that turns a click into a drag, in image pixels.</param>
        public void PointerMove(Point p, ModifierKeys modifiers, double threshold)
        {
            bool shift = (modifiers & ModifierKeys.Shift) != 0, alt = (modifiers & ModifierKeys.Alt) != 0;
            if (_gesture == Gesture.Pressed && (p - _press).Length > threshold)
            {
                BeginDrag();
            }
            _last = p;
            if (_framing && !_framed)
            {
                if ((p - _press).Length <= threshold)
                {
                    return;
                }
                _framed = true;
            }
            switch (_gesture)
            {
                case Gesture.Drawing:
                    Draft = Draw(p, shift, alt);
                    Raise();
                    break;
                case Gesture.Moving:
                    Preview(_original.DragBody(_press, Direction(p - _press, shift), HitTolerance * _unit));
                    break;
                case Gesture.Handle:
                    Preview(_original.DragHandle(_handle, KeepIn(p, _original.Spill), shift, alt));
                    break;
                case Gesture.CropDrawing:
                    CropDraft = Clip(BoxGeometry.FromDrag(_press, p, shift, alt));
                    Raise();
                    break;
                case Gesture.CropMoving:
                    CropDraft = Inside(Rect.Offset(_cropStart, p - _press));
                    Raise();
                    break;
                case Gesture.CropHandle:
                    CropDraft = Clip(BoxGeometry.Drag(_cropStart, _handle, Held(p), shift, alt));
                    Raise();
                    break;
            }
        }

        /// <summary>Shift or Alt changed without the pointer moving.</summary>
        public void ModifiersChanged(ModifierKeys modifiers)
        {
            if (_gesture != Gesture.None && _gesture != Gesture.Pressed)
            {
                PointerMove(_last, modifiers, double.MaxValue);
            }
        }

        public void PointerUp()
        {
            Gesture gesture = _gesture;
            _gesture = Gesture.None;
            if (_framing)
            {
                _framing = false;
                CommitCrop(_framed ? CropDraft : null);
                return;
            }
            switch (gesture)
            {
                case Gesture.Pressed:
                    Click();
                    break;
                case Gesture.Drawing:
                    FinishDrawing();
                    break;
                case Gesture.Moving:
                case Gesture.Handle:
                    EditorState changed = _preview;
                    _preview = null;
                    if (changed != null)
                    {
                        Commit(changed);
                    }
                    break;
                case Gesture.CropDrawing:
                    if (CropDraft.HasValue && (CropDraft.Value.Width < 2 || CropDraft.Value.Height < 2))
                    {
                        CropDraft = _cropStart;
                    }
                    Raise();
                    break;
            }
            _original = null;
            _hit = null;
        }

        /// <summary>Drops the drag in progress. True when there was one.</summary>
        public bool CancelGesture()
        {
            if (_gesture == Gesture.None)
            {
                return false;
            }
            bool visible = _gesture != Gesture.Pressed;
            if (_gesture == Gesture.CropDrawing || _gesture == Gesture.CropMoving || _gesture == Gesture.CropHandle)
            {
                CropDraft = _framing ? (Rect?)null : _cropStart;
            }
            _framing = false;
            _gesture = Gesture.None;
            Draft = null;
            _preview = null;
            _stroke = null;
            _original = null;
            if (visible)
            {
                Raise();
            }
            return true;
        }

        /// <summary>Which handle a pointer here would grab, for the cursor.</summary>
        public HandleKind? HandleAt(Point p, double reach)
        {
            if (Tool == ToolKind.Crop)
            {
                return CropDraft.HasValue && TryArea(CropDraft.Value, p, reach, out HandleKind edge) ? edge : (HandleKind?)null;
            }
            Element selected = Selected;
            return selected != null && TryHandle(selected.Handles, p, reach, out HandleKind kind) ? kind : (HandleKind?)null;
        }

        /// <summary>Whether a drag from here moves something.</summary>
        public bool WouldMove(Point p, double tolerance)
        {
            if (Tool == ToolKind.Crop)
            {
                return CropDraft.HasValue && CropDraft.Value != State.Whole.ToRect() && CropDraft.Value.Contains(p);
            }
            Element hit = HitTest(p, tolerance);
            return hit != null && (hit.Id == _selected || Tool == ToolKind.Select);
        }

        public IReadOnlyList<Handle> CropHandles => CropDraft.HasValue ? HandlesOf(CropDraft.Value) : Array.Empty<Handle>();

        /// <summary>With nothing else to grab, the captured area itself can be resized by its edges.</summary>
        public bool CanFrame => Tool == ToolKind.Select && Selected == null && !IsBusy;

        public IReadOnlyList<Handle> FrameHandles => HandlesOf(State.Crop.ToRect());

        /// <summary>
        /// The corner or edge of the area that a drag from here would move. An annotation that crosses the outline is still
        /// grabbed there, but not at a handle.
        /// </summary>
        public bool FrameAt(Point p, double reach, double tolerance, out HandleKind handle)
        {
            handle = default(HandleKind);
            return CanFrame && (TryHandle(FrameHandles, p, reach, out handle)
                || (TryArea(State.Crop.ToRect(), p, reach, out handle) && !State.Elements.Any(e => e.Hit(p, tolerance, generous: false))));
        }

        /// <summary>Whether there is only picture here, with nothing of its own to grab.</summary>
        public bool IsBare(Point p, double reach, double tolerance) =>
            Tool == ToolKind.Select && !IsBusy && !HandleAt(p, reach).HasValue && HitTest(p, tolerance) == null;

        /// <summary>Begins such a drag. The new area is committed on release, as one undo step.</summary>
        public bool StartFraming(Point p, double reach, double tolerance)
        {
            CancelGesture();
            if (!FrameAt(p, reach, tolerance, out HandleKind handle))
            {
                return false;
            }
            _history.EndSeries();
            _press = _last = p;
            _cropStart = State.Crop.ToRect();
            CropDraft = _cropStart;
            _handle = handle;
            _grab = GrabOf(_cropStart, handle, p);
            _gesture = Gesture.CropHandle;
            _framing = true;
            _framed = false;
            return true;
        }

        private void BeginDrag()
        {
            if (_hit != null && (_hit.Id == _selected || Tool == ToolKind.Select))
            {
                _selected = _hit.Id;
                _original = _hit;
                _gesture = Gesture.Moving;
                return;
            }
            if (Tool == ToolKind.Select || Tool == ToolKind.Text)
            {
                return; // nothing to draw: the release decides, as in a click
            }
            _selected = null;
            _stroke = new List<Point> { KeepIn(_press, _styles[(int)Tool].Size / 2) };
            _gesture = Gesture.Drawing;
        }

        private Element Draw(Point p, bool shift, bool alt)
        {
            ToolStyle style = _styles[(int)Tool];
            int id = Draft?.Id ?? 0;
            Point from = _press;
            if (Tool == ToolKind.Step)
            {
                from = KeepIn(from, style.Size / 2);
            }
            else if (Tool != ToolKind.Blur)
            {
                double half = Tool == ToolKind.Pencil || Tool == ToolKind.Arrow || style.Color != null ? style.Size / 2 : 0;
                from = KeepIn(from, half);
                p = KeepIn(p, half);
            }
            switch (Tool)
            {
                case ToolKind.Pencil:
                    if (_stroke[_stroke.Count - 1] != p)
                    {
                        _stroke.Add(p);
                    }
                    return StrokeElement.Smooth(_stroke, _unit, style, id);
                case ToolKind.Line:
                    return new LineElement(from, shift ? ArrowElement.Snap(from, p) : p, style, id);
                case ToolKind.Arrow:
                    Point end = shift ? ArrowElement.Snap(from, p) : p;
                    var arrow = new ArrowElement(from, end, ArrowElement.BowFor(style.Arrow, from, end), style, id);
                    if (arrow.Bow != 0 && Enlarges(arrow) && Area.Contains(from) && Area.Contains(end))
                    {
                        // Both ends are inside and only the bow leaves: it bows to the other side.
                        var other = new ArrowElement(from, end, -arrow.Bow, style, id);
                        return Enlarges(other) ? arrow : other;
                    }
                    return arrow;
                case ToolKind.Step:
                    return new StepElement(from, State.NextStep, shift ? ArrowElement.Snap(from, p) : p, style, id);
                case ToolKind.Blur:
                    return new BlurElement(BoxGeometry.FromDrag(_press, p, shift, alt), style, id);
                default:
                    return new ShapeElement(Tool, BoxGeometry.FromDrag(from, p, shift, alt), style, id);
            }
        }

        private Rect Area => State.Crop.ToRect();

        private bool Enlarges(Element element) => !Sheet.Around(State.Crop, new[] { element }, State.Whole).Equals(State.Crop);

        /// <summary>
        /// A point of an annotation, moved just enough for what is painted around it to stay in the area. One placed clearly
        /// outside stays where it is: that is how the image is enlarged on purpose.
        /// </summary>
        /// <param name="room">How far the annotation reaches around the point.</param>
        private Point KeepIn(Point p, double room)
        {
            Rect area = Area;
            double reach = BorderReach * _unit;
            if (!Rect.Inflate(area, reach, reach).Contains(p))
            {
                return p;
            }
            double across = Math.Min(room, area.Width / 2), down = Math.Min(room, area.Height / 2);
            return new Point(
                Math.Max(area.Left + across, Math.Min(area.Right - across, p.X)),
                Math.Max(area.Top + down, Math.Min(area.Bottom - down, p.Y)));
        }

        private void FinishDrawing()
        {
            Element drawn = Draft;
            Draft = null;
            _stroke = null;
            if (drawn is BlurElement && !drawn.PaintedBounds.IntersectsWith(State.Crop.ToRect()))
            {
                drawn = null;
            }
            if (drawn == null)
            {
                Raise();
                return;
            }
            // A pencil is used for several strokes in a row; anything else is usually adjusted next.
            _selected = drawn.Kind == ToolKind.Pencil ? (int?)null : drawn.Id;
            Commit(State.Add(drawn));
        }

        private void Click()
        {
            if (_hit != null)
            {
                _selected = _hit.Id;
                Raise();
                return;
            }
            if (Tool == ToolKind.Step)
            {
                var step = new StepElement(KeepIn(_press, _styles[(int)Tool].Size / 2), State.NextStep, null, _styles[(int)Tool]);
                _selected = step.Id;
                Commit(State.Add(step));
                return;
            }
            bool wasSelected = _selected.HasValue;
            _selected = null;
            if (Tool == ToolKind.Text)
            {
                ToolStyle style = _styles[(int)Tool];
                var text = new TextElement(_press, string.Empty, style);
                Raise();
                // The click marks the middle of the first line.
                var middle = new Point(KeepIn(_press, 0).X, KeepIn(_press, text.Box.Height / 2).Y);
                TextRequested?.Invoke((TextElement)text.Move(middle - _press + new Vector(0, -text.Box.Height / 2)));
            }
            else if (wasSelected)
            {
                Raise();
            }
        }

        private Element HitTest(Point p, double tolerance)
        {
            Element precise = State.Elements.LastOrDefault(e => e.Hit(p, tolerance, generous: false));
            return precise ?? (Tool == ToolKind.Select ? State.Elements.LastOrDefault(e => e.Hit(p, tolerance, generous: true)) : null);
        }

        private static bool TryHandle(IReadOnlyList<Handle> handles, Point p, double reach, out HandleKind kind)
        {
            // The last one wins a tie: end points matter more than the middle, edges' handles come after corners.
            kind = default(HandleKind);
            double best = reach;
            bool found = false;
            foreach (Handle handle in handles)
            {
                double distance = (handle.Position - p).Length;
                if (distance <= best)
                {
                    best = distance;
                    kind = handle.Kind;
                    found = true;
                }
            }
            return found;
        }

        /// <summary>A handle of an area, or else the edge that passes here: all of the outline can be dragged.</summary>
        private bool TryArea(Rect area, Point p, double reach, out HandleKind kind)
        {
            if (TryHandle(HandlesOf(area), p, reach, out kind))
            {
                return true;
            }
            if (!Rect.Inflate(area, reach, reach).Contains(p))
            {
                return false;
            }
            // Inside a small area some room must be left to move it.
            double across = Math.Min(reach, area.Width / 4), down = Math.Min(reach, area.Height / 4), best = double.MaxValue;
            foreach ((HandleKind edge, double inside, double limit) in new[]
            {
                (HandleKind.Left, p.X - area.Left, across),
                (HandleKind.Right, area.Right - p.X, across),
                (HandleKind.Top, p.Y - area.Top, down),
                (HandleKind.Bottom, area.Bottom - p.Y, down),
            })
            {
                if (inside <= limit && Math.Abs(inside) < best)
                {
                    best = Math.Abs(inside);
                    kind = edge;
                }
            }
            return best < double.MaxValue;
        }

        private Vector GrabOf(Rect area, HandleKind handle, Point p) => HandlesOf(area).First(h => h.Kind == handle).Position - p;

        /// <summary>
        /// Where the edge goes: it keeps its distance to the pointer, so grabbing it does not move it. At the end of the
        /// picture, which can be the end of the screen, the pointer goes no further and the edge must still get there.
        /// </summary>
        private Point Held(Point p)
        {
            Point to = p + _grab;
            return new Point(
                p.X <= 0 ? Math.Min(to.X, p.X) : p.X >= State.Whole.Width - 1 ? Math.Max(to.X, State.Whole.Width) : to.X,
                p.Y <= 0 ? Math.Min(to.Y, p.Y) : p.Y >= State.Whole.Height - 1 ? Math.Max(to.Y, State.Whole.Height) : to.Y);
        }

        private static Vector Direction(Vector by, bool straight) =>
            !straight ? by : Math.Abs(by.X) >= Math.Abs(by.Y) ? new Vector(by.X, 0) : new Vector(0, by.Y);

        // ═══ Text ═══

        /// <summary>The typed text. Empty removes the element, or adds nothing.</summary>
        public void FinishText(TextElement element, string text)
        {
            bool exists = State.Find(element.Id) != null;
            if (string.IsNullOrWhiteSpace(text))
            {
                _selected = null;
                if (exists)
                {
                    Commit(State.Remove(element.Id));
                }
                else
                {
                    Raise();
                }
                return;
            }
            TextElement next = element.WithText(text);
            _styles[(int)ToolKind.Text] = next.Style;
            _selected = next.Id;
            if (!exists)
            {
                Commit(State.Add(next));
            }
            else if (State.Find(element.Id) is TextElement before && (before.Text != text || !ReferenceEquals(before.Style, next.Style)))
            {
                Commit(State.Replace(next));
            }
            else
            {
                Raise();
            }
        }

        // ═══ Crop ═══

        public void ApplyCrop()
        {
            if (Tool != ToolKind.Crop || !CropDraft.HasValue)
            {
                return;
            }
            _gesture = Gesture.None;
            Tool = ToolKind.Select;
            CommitCrop(CropDraft);
        }

        private void CommitCrop(Rect? area)
        {
            CropDraft = null;
            Rect r = area ?? State.Crop.ToRect();
            PixelRect crop = PixelRect.FromEdges((int)Math.Round(r.Left), (int)Math.Round(r.Top), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
            if (crop.Width >= 1 && crop.Height >= 1 && !crop.Equals(State.Crop))
            {
                Commit(State.WithCrop(crop));
            }
            else
            {
                Raise();
            }
        }

        private IReadOnlyList<Handle> HandlesOf(Rect area) => new ShapeElement(ToolKind.Rectangle, area, _styles[(int)ToolKind.Rectangle], int.MaxValue).Handles;

        public void CancelCrop()
        {
            if (Tool == ToolKind.Crop)
            {
                SetTool(ToolKind.Select);
            }
        }

        /// <summary>Back to the whole picture, still adjustable.</summary>
        public void ResetCrop()
        {
            if (Tool == ToolKind.Crop)
            {
                CropDraft = State.Whole.ToRect();
                Raise();
            }
        }

        private void CropDown(Point p, double reach)
        {
            _cropStart = CropDraft ?? State.Whole.ToRect();
            if (TryArea(_cropStart, p, reach, out _handle))
            {
                _grab = GrabOf(_cropStart, _handle, p);
                _gesture = Gesture.CropHandle;
            }
            else
            {
                _gesture = WouldMove(p, 0) ? Gesture.CropMoving : Gesture.CropDrawing;
                _press = Clamp(p);
            }
        }

        private Point Clamp(Point p) => new Point(Math.Max(0, Math.Min(State.Whole.Width, p.X)), Math.Max(0, Math.Min(State.Whole.Height, p.Y)));

        private Rect Clip(Rect r)
        {
            Rect clipped = Rect.Intersect(r, State.Whole.ToRect());
            return clipped.IsEmpty ? new Rect(Clamp(r.TopLeft), new Size(0, 0)) : clipped;
        }

        private Rect Inside(Rect r) => new Rect(
            Math.Max(0, Math.Min(State.Whole.Width - r.Width, r.X)),
            Math.Max(0, Math.Min(State.Whole.Height - r.Height, r.Y)), r.Width, r.Height);

        // ═══ Commands ═══

        public void Undo() => Travel(_history.Undo);

        public void Redo() => Travel(_history.Redo);

        public void DeleteSelected()
        {
            if (Selected != null)
            {
                int id = _selected.Value;
                _selected = null;
                Commit(State.Remove(id));
            }
        }

        public void Duplicate()
        {
            Element selected = Selected;
            if (selected == null)
            {
                return;
            }
            Element copy = selected.Copy().Move(new Vector(12, 12));
            if (copy is StepElement step)
            {
                copy = step.WithNumber(State.NextStep);
            }
            _selected = copy.Id;
            Commit(State.Add(copy));
        }

        public void Reorder(int by)
        {
            if (Selected != null)
            {
                Commit(State.Reorder(_selected.Value, by));
            }
        }

        public void Nudge(Vector by)
        {
            Element selected = Selected;
            if (selected != null)
            {
                Commit(State.Replace(selected.Move(by)), "nudge:" + selected.Id);
            }
        }

        public void Deselect()
        {
            _selected = null;
            Raise();
        }

        /// <summary>
        /// Editor keys. Ctrl + [ and ] are not here: where those characters are depends on the keyboard layout, so the
        /// window finds them. False when the key means nothing here.
        /// </summary>
        public bool KeyDown(Key key, ModifierKeys modifiers)
        {
            // First: the user may have given a tool the key of a command.
            if (ToolOf(key, modifiers) is ToolKind tool)
            {
                SetTool(tool);
                return true;
            }
            bool ctrl = (modifiers & ModifierKeys.Control) != 0, shift = (modifiers & ModifierKeys.Shift) != 0;
            if (ctrl)
            {
                switch (key)
                {
                    case Key.Z:
                        if (shift)
                        {
                            Redo();
                        }
                        else
                        {
                            Undo();
                        }
                        return true;
                    case Key.Y:
                        Redo();
                        return true;
                    case Key.D:
                        Duplicate();
                        return true;
                }
                return false;
            }
            switch (key)
            {
                case Key.Delete:
                case Key.Back:
                    DeleteSelected();
                    return true;
                case Key.Left:
                case Key.Right:
                case Key.Up:
                case Key.Down:
                    double step = shift ? 10 : 1;
                    Nudge(new Vector(
                        key == Key.Left ? -step : key == Key.Right ? step : 0,
                        key == Key.Up ? -step : key == Key.Down ? step : 0));
                    return true;
                case Key.Enter:
                    if (Tool == ToolKind.Crop)
                    {
                        ApplyCrop();
                        return true;
                    }
                    if (Selected is TextElement text)
                    {
                        TextRequested?.Invoke(text);
                        return true;
                    }
                    return false;
                case Key.Escape:
                    return Escape();
            }
            return false;
        }

        /// <summary>The tool these keys choose. A Shift held for something else does not get in the way.</summary>
        public ToolKind? ToolOf(Key key, ModifierKeys modifiers)
        {
            Shortcut pressed = Shortcut.Of(key, modifiers);
            ToolKind? tool = ToolOf(pressed);
            if (!tool.HasValue && modifiers == ModifierKeys.Shift && EditorCommands.NameOf(pressed) == null)
            {
                tool = ToolOf(Shortcut.Of(key, ModifierKeys.None));
            }
            return tool;
        }

        private ToolKind? ToolOf(Shortcut pressed)
        {
            for (int i = 0; i < ToolKeys.Count && !pressed.IsEmpty; i++)
            {
                if (ToolKeys[i].SameAs(pressed))
                {
                    return (ToolKind)i;
                }
            }
            return null;
        }

        /// <summary>One step back: the drag, then the crop, then the selection. False when nothing is left.</summary>
        private bool Escape()
        {
            if (CancelGesture())
            {
                return true;
            }
            if (Tool == ToolKind.Crop)
            {
                CancelCrop();
                return true;
            }
            if (_selected.HasValue)
            {
                Deselect();
                return true;
            }
            return false;
        }

        private void Travel(Action step)
        {
            CancelGesture();
            step();
            if (Tool == ToolKind.Crop)
            {
                CropDraft = State.Crop.ToRect();
            }
            if (Selected == null)
            {
                _selected = null;
            }
            Raise();
        }

        private void Preview(Element changed)
        {
            _preview = State.Replace(changed);
            Raise();
        }

        private void Commit(EditorState next, string series = null)
        {
            PixelRect before = State.Sheet;
            _preview = null;
            _history.Commit(next, series);
            LogSheet(before);
            Raise();
        }

        /// <summary>Which annotation enlarged the image and by how much, for a report of one that should not have.</summary>
        private void LogSheet(PixelRect before)
        {
            PixelRect sheet = State.Sheet;
            if (sheet.Equals(before) || sheet.Equals(State.Crop))
            {
                return;
            }
            string outside = string.Join("; ", State.Elements.Where(Enlarges).Select(e => FormattableString.Invariant($"{e.Kind} size {e.Style.Size:0.#} at {e.Ink:0.#}")));
            Diagnostics.Detail(FormattableString.Invariant($"Editor: the image grew from {State.Crop} to {sheet}, in a picture of {State.Whole.Width}x{State.Whole.Height}, {_unit:0.##} px per DIP: {outside}"));
        }

        private void Raise() => Changed?.Invoke();
    }
}
