using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Editor
{
    /// <summary>
    /// The editor's content: the capture in place, the floating controls that keep next to it, and what opens over them.
    /// </summary>
    public partial class EditorView
    {
        private static Task<IReadOnlyList<FontChoice>> _fonts;

        private readonly EditorController _controller;
        private readonly BlurCache _blurs = new BlurCache();
        private readonly EditorSurface _surface;
        private readonly Dictionary<ToolKind, RadioButton> _toolButtons = new Dictionary<ToolKind, RadioButton>();
        private readonly Dictionary<LineStyle, RadioButton> _lineButtons = new Dictionary<LineStyle, RadioButton>();
        private readonly Dictionary<ArrowStyle, RadioButton> _arrowButtons = new Dictionary<ArrowStyle, RadioButton>();
        private ColorPanel _colors;
        private bool _colorIsFill;
        private bool _loading;
        private ToolKind? _shownKind;
        private bool _hadSelection;
        private List<string> _recent;
        private Rect[] _screens = Array.Empty<Rect>();
        private Rect _home;          // the monitor that holds most of the capture, where every control stays
        private Point? _controlsAt;  // where the controls are, or are gliding to
        private Point? _wanted;      // where the user put them, moving along with the capture; the monitor may not let them get there
        private Point _origin;       // where the capture was then, at this zoom
        private double _originZoom;
        private double _presence = 1; // opacity of the controls: less while something is drawn below them, none while the area moves
        private Rect? _beside;       // what they were last placed next to
        private Rect? _framed;       // the area at its last movement in the current drag
        private bool _framing;       // it is moving
        private readonly DispatcherTimer _rest = new DispatcherTimer(DispatcherPriority.Input); // runs once after each movement, only during such a drag
        private bool _active = true;  // the editor has the focus
        private bool _hovered;       // the pointer is on the capture or its controls, or was a moment ago
        private readonly DispatcherTimer _leave = new DispatcherTimer(DispatcherPriority.Input); // runs once after the pointer leaves
        private Vector? _grip;       // the controls are held by their background
        private bool _dragging;      // and were really dragged, not just clicked

        public EditorView(EditorController controller, IEnumerable<string> recentColors)
        {
            _controller = controller;
            _recent = recentColors.ToList();
            Resources.MergedDictionaries.Add(Theme.Resources);
            InitializeComponent();
            _surface = new EditorSurface(controller, _blurs);
            Stage.Children.Add(_surface);
            BuildButtons();
            controller.Changed += Refresh;
            _surface.Canvas.ViewChanged += OnViewChanged;
            _surface.Canvas.GestureChanged += OnCanvasGesture;
            _surface.Canvas.Moved += OnMovement;
            foreach (Border bar in new[] { MainBar, OptionsBar })
            {
                bar.MouseLeftButtonDown += OnBarDown;
                bar.MouseMove += OnBarMove;
                bar.MouseLeftButtonUp += (s, e) => ((Border)s).ReleaseMouseCapture();
                bar.LostMouseCapture += (s, e) =>
                {
                    _grip = null;
                    _dragging = false;
                };
            }
            Controls.SizeChanged += (s, e) => PlaceControls();
            Controls.MouseLeave += (s, e) => PlaceControls();
            _rest.Interval = Theme.Get<Duration>("Editor.ControlsRest").TimeSpan;
            _rest.Tick += (s, e) => EndFraming();
            _leave.Interval = Theme.Get<Duration>("Editor.ControlsLinger").TimeSpan;
            _leave.Tick += (s, e) => SetHovered(false);
            PreviewMouseMove += (s, e) => PointerAt(e.GetPosition(this));
            MouseLeave += (s, e) => PointerLeft();
            Refresh();
        }

        public event Action CopyRequested;

        /// <summary>Copy the text that the captured area shows.</summary>
        public event Action TextRequested;

        /// <summary>Save; true to be asked where, whatever the settings say.</summary>
        public event Action<bool> SaveRequested;

        public event Action CloseRequested;

        /// <summary>The answer to the question before closing: copy first, or discard.</summary>
        public event Action<bool> CloseAnswered;

        public IReadOnlyList<string> RecentColors => _recent;

        public bool IsQuestionOpen => Question.Visibility == Visibility.Visible;

        internal EditorSurface Surface => _surface;

        internal EditorController Controller => _controller;

        /// <summary>The finished image of the current state, blurs included.</summary>
        public Task<BitmapSource> ExportAsync(out EditorState state)
        {
            _surface.CommitText();
            state = _controller.State;
            return Painter.ExportAsync(state, _blurs);
        }

        internal Task<Tuple<BitmapSource, PixelRect>> ForReadingAsync()
        {
            _surface.CommitText();
            return Painter.ForReadingAsync(_controller.State, _blurs);
        }

        public void ShowMessage(string text, bool ok = true)
        {
            ToastText.Text = text;
            ToastIcon.Icon = ok ? "Icon.Check" : "Icon.Close";
            ToastIcon.Foreground = Theme.Brush(ok ? "Brush.Success" : "Brush.Danger");
            Theme.Flash(Toast, ok ? "Motion.Toast" : "Motion.ToastProblem");
        }

        public void SetReading(bool reading) => TextButton.IsEnabled = !reading;

        public void SetSaving(bool saving) => SaveButton.IsEnabled = !saving;

        /// <summary>What Save does now, for its tooltip.</summary>
        public void SetSaveTip(string tip) => SaveButton.ToolTip = tip;

        /// <param name="screens">The monitors below this view, in its coordinates.</param>
        public void SetScreens(params Rect[] screens)
        {
            _screens = screens;
            FindHome();
            PlaceControls();
        }

        /// <summary>The same for a capture still where it was taken, which will go to the center of its monitor.</summary>
        /// <param name="window">The part of the desktop that can show it.</param>
        public void SetScreens(Rect window, Rect[] screens)
        {
            _screens = screens;
            FindHome();
            _surface.Canvas.CenterIn(Rect.Intersect(_home, window));
            PlaceControls(); // where it will be: they wait for it there
        }

        /// <summary>The picture hides one of the monitors, or almost.</summary>
        public bool CoversScreen => _screens.Any(s => Shared(s) >= 0.9 * s.Width * s.Height);

        /// <summary>Nothing of the editor but the picture and its controls stays over another application.</summary>
        public void SetActive(bool active)
        {
            _active = active;
            _surface.Canvas.IsActive = active;
            if (!active)
            {
                CloseColors();
            }
            UpdatePresence();
        }

        /// <summary>The controls are only for the capture in use: the one with the focus or under the pointer.</summary>
        private bool IsAttended => _active || _hovered;

        /// <summary>The pointer is over the window. Its shadow is not the capture, but on the way to the controls it counts.</summary>
        internal void PointerAt(Point p)
        {
            if (_hovered || Shows(p))
            {
                _leave.Stop();
                SetHovered(true);
            }
        }

        internal void PointerLeft()
        {
            if (_hovered)
            {
                _leave.Stop();
                _leave.Start();
            }
        }

        /// <summary>The capture leaves the screen for a while: the pointer is no longer on it.</summary>
        internal void ForgetPointer() => SetHovered(false);

        private void SetHovered(bool hovered)
        {
            if (!hovered)
            {
                _leave.Stop();
            }
            if (hovered != _hovered)
            {
                _hovered = hovered;
                UpdatePresence();
            }
        }

        /// <summary>The finished picture or the controls are at this point, for the user to see.</summary>
        internal bool Shows(Point p) => _surface.Canvas.SheetArea.Contains(p) || (IsAttended && ControlsBounds.Contains(p));

        /// <summary>The mouse at this point is for this capture, even with another one below.</summary>
        internal bool Holds(Point p)
        {
            double reach = Theme.Number("Editor.HandleHit");
            return IsQuestionOpen || PopupLayer.Visibility == Visibility.Visible || _surface.IsTyping || _controller.IsBusy || Shows(p)
                || Rect.Inflate(_surface.Canvas.SheetArea, reach, reach).Contains(p);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            ArrangeHome();
        }

        /// <summary>Closing would lose changes.</summary>
        public void AskBeforeClosing() => Ask("Close.Title", "Close.Text");

        /// <summary>A right click: changed or not, the picture goes away.</summary>
        public void AskBeforeDiscarding() => Ask("Discard.Title", "Discard.Text");

        private void Ask(string title, string text)
        {
            QuestionTitle.Text = Strings.Get(title);
            QuestionText.Text = Strings.Get(text);
            CloseColors();
            Question.Visibility = Visibility.Visible;
            Question.Opacity = 0;
            Theme.Fade(Question, 1);
            Theme.Enter(QuestionCard);
            CloseCopy.Focus();
        }

        public void HideQuestion() => Theme.Fade(Question, 0, "Motion.Fast", () =>
        {
            if (Question.Opacity < 0.01)
            {
                Question.Visibility = Visibility.Collapsed;
            }
        });

        // ═══ Keyboard ═══

        /// <summary>True when the key was used. An unused Esc closes the window.</summary>
        public bool HandleKey(Key key, ModifierKeys modifiers, char character)
        {
            bool ctrl = (modifiers & ModifierKeys.Control) != 0;
            if (IsQuestionOpen)
            {
                if (key == Key.Escape)
                {
                    HideQuestion();
                    return true;
                }
                return false;
            }
            bool isTool = _controller.ToolOf(key, modifiers).HasValue; // it may have the keys of a command
            if (ctrl && key == Key.S && !isTool)
            {
                SaveRequested?.Invoke((modifiers & ModifierKeys.Shift) != 0);
                return true;
            }
            if (Keyboard.FocusedElement is TextBox field)
            {
                // Typing: only Esc and Enter in the toolbar's own fields matter here; the text on the picture has its own.
                if (!_surface.IsTyping && (key == Key.Escape || key == Key.Enter))
                {
                    CloseColors();
                    _surface.Canvas.Focus();
                    return true;
                }
                return false;
            }
            if (key == Key.Escape && PopupLayer.Visibility == Visibility.Visible)
            {
                CloseColors();
                return true;
            }
            if (isTool)
            {
                return _controller.KeyDown(key, modifiers);
            }
            if (ctrl)
            {
                switch (key)
                {
                    case Key.C when (modifiers & ModifierKeys.Shift) != 0:
                        TextRequested?.Invoke();
                        return true;
                    case Key.C:
                        CopyRequested?.Invoke();
                        return true;
                    case Key.D0:
                    case Key.NumPad0:
                    case Key.D1:
                    case Key.NumPad1:
                        _surface.Canvas.GoHome();
                        return true;
                    case Key.OemPlus:
                    case Key.Add:
                        _surface.Canvas.ZoomBy(1);
                        return true;
                    case Key.OemMinus:
                    case Key.Subtract:
                        _surface.Canvas.ZoomBy(-1);
                        return true;
                }
                if (character == '[' || character == ']')
                {
                    _controller.Reorder(character == ']' ? 1 : -1);
                    return true;
                }
            }
            if (key == Key.Space)
            {
                _surface.Canvas.PanMode = true;
                _surface.Canvas.UpdateCursor();
                return true;
            }
            return _controller.KeyDown(key, modifiers);
        }

        public void HandleKeyUp(Key key)
        {
            if (key == Key.Space)
            {
                _surface.Canvas.PanMode = false;
                _surface.Canvas.UpdateCursor();
            }
        }

        // ═══ Toolbar ═══

        private void BuildButtons()
        {
            foreach (ToolKind tool in ToolKinds.All)
            {
                ToolKind kind = tool;
                _toolButtons[kind] = Segment(Tools, "FbTools", "Icon." + kind, Strings.Get("Tool." + kind), () =>
                {
                    _surface.CommitText();
                    _controller.SetTool(kind);
                });
            }
            SetToolKeys(_controller.ToolKeys);
            foreach (LineStyle line in Enum.GetValues(typeof(LineStyle)))
            {
                LineStyle style = line;
                _lineButtons[style] = Segment(Lines, "FbLines", "Icon.Line." + style, Strings.Get("Line." + style), () => _controller.ChangeStyle(s => s.WithLine(style)));
            }
            foreach (ArrowStyle arrow in Enum.GetValues(typeof(ArrowStyle)))
            {
                ArrowStyle style = arrow;
                _arrowButtons[style] = Segment(Arrows, "FbArrows", style == ArrowStyle.Frameboise ? "Icon.Arrow" : "Icon.Arrow." + style, Strings.Get("Arrow." + style), () => _controller.ChangeStyle(s => s.WithArrow(style)));
            }
            CloseButton.Click += (s, e) => CloseRequested?.Invoke();
            ColorButton.Click += (s, e) => OpenColors(ColorButton, fill: false);
            FillButton.Click += (s, e) => OpenColors(FillButton, fill: true);
            PopupLayer.MouseDown += (s, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, PopupLayer))
                {
                    CloseColors();
                }
            };
            Toggle(Bold, (s, on) => s.WithBold(on));
            Toggle(Italic, (s, on) => s.WithItalic(on));
            Toggle(Underline, (s, on) => s.WithUnderline(on));
            Toggle(Strikethrough, (s, on) => s.WithStrikethrough(on));
            Fonts.SelectionChanged += (s, e) =>
            {
                if (!_loading && Fonts.SelectedItem is FontChoice font)
                {
                    _controller.ChangeStyle(style => style.WithFont(font.Name));
                }
            };
            Fonts.DropDownOpened += (s, e) => LoadFonts();
            SizeSlider.ValueChanged += (s, e) =>
            {
                if (!_loading)
                {
                    _controller.ChangeStyle(style => style.WithSize(Math.Round(SizeSlider.Value)), "size");
                }
            };
            CornerSlider.Maximum = ToolStyle.MaxRadius;
            CornerSlider.ValueChanged += (s, e) =>
            {
                if (!_loading)
                {
                    _controller.ChangeStyle(style => style.WithRadius(Math.Round(CornerSlider.Value)), "radius");
                }
            };
            NextStep.TextChanged += (s, e) =>
            {
                if (!_loading && int.TryParse(NextStep.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int next) && next > 0)
                {
                    _controller.SetNextStep(next);
                }
            };
            CropApply.Click += (s, e) => _controller.ApplyCrop();
            CropCancel.Click += (s, e) => _controller.CancelCrop();
            CropReset.Click += (s, e) => _controller.ResetCrop();
            DeleteButton.Click += (s, e) => _controller.DeleteSelected();
            UndoButton.Click += (s, e) => _controller.Undo();
            RedoButton.Click += (s, e) => _controller.Redo();
            ZoomButton.Click += (s, e) => _surface.Canvas.GoHome();
            SaveButton.Click += (s, e) => SaveRequested?.Invoke((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            TextButton.Click += (s, e) => TextRequested?.Invoke();
            CopyButton.Click += (s, e) => CopyRequested?.Invoke();
            CloseDiscard.Click += (s, e) => CloseAnswered?.Invoke(false);
            CloseCopy.Click += (s, e) => CloseAnswered?.Invoke(true);
            CloseKeep.Click += (s, e) => HideQuestion();
        }

        /// <summary>The shortcut of each tool, also in its tooltip.</summary>
        public void SetToolKeys(IReadOnlyList<Shortcut> keys)
        {
            _controller.ToolKeys = keys;
            foreach (KeyValuePair<ToolKind, RadioButton> button in _toolButtons)
            {
                Shortcut key = keys[(int)button.Key];
                string name = "Tool." + button.Key;
                string tip = Strings.Get(Strings.Has(name + ".Tip") ? name + ".Tip" : name) + (key.IsEmpty ? string.Empty : "  (" + key + ")");
                button.Value.ToolTip = tip;
                System.Windows.Automation.AutomationProperties.SetName(button.Value, tip);
            }
        }

        private RadioButton Segment(Panel panel, string group, string icon, string tip, Action chosen)
        {
            var button = new RadioButton
            {
                Style = Theme.Get<Style>("Fb.IconSegment"),
                GroupName = group,
                Content = new IconView { Icon = icon },
                ToolTip = tip,
            };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.Checked += (s, e) =>
            {
                if (!_loading)
                {
                    chosen();
                }
            };
            panel.Children.Add(button);
            return button;
        }

        private void Toggle(System.Windows.Controls.Primitives.ToggleButton button, Func<ToolStyle, bool, ToolStyle> change)
        {
            System.Windows.Automation.AutomationProperties.SetName(button, (string)button.ToolTip);
            button.Click += (s, e) => _controller.ChangeStyle(style => change(style, button.IsChecked == true));
        }

        private void Refresh()
        {
            _loading = true;
            ToolKind kind = _controller.ActiveKind;
            ToolStyle style = _controller.ActiveStyle;
            bool selected = _controller.Selected != null;
            EditorState state = _controller.State;
            PixelRect shown = _surface.Canvas.Sheet;
            if (_controller.CropDraft.HasValue)
            {
                Rect crop = _controller.CropDraft.Value;
                shown = new PixelRect(0, 0, (int)Math.Round(crop.Width), (int)Math.Round(crop.Height));
            }
            SizeText.Text = shown.Width + " × " + shown.Height;
            _toolButtons[_controller.Tool].IsChecked = true;
            UndoButton.IsEnabled = _controller.CanUndo;
            RedoButton.IsEnabled = _controller.CanRedo;

            bool shape = kind == ToolKind.Rectangle || kind == ToolKind.Ellipse;
            bool colored = kind != ToolKind.Select && kind != ToolKind.Crop && kind != ToolKind.Blur;
            Show(ColorGroup, colored);
            Show(FillButton, shape);
            Show(LineGroup, shape || kind == ToolKind.Line);
            Show(ArrowGroup, kind == ToolKind.Arrow);
            Show(FontGroup, kind == ToolKind.Text);
            Show(SizeGroup, ToolStyle.HasSize(kind));
            Show(CornerGroup, kind == ToolKind.Rectangle);
            Show(StepGroup, kind == ToolKind.Step);
            Show(CropGroup, kind == ToolKind.Crop);
            Show(CropReset, state.IsCropped || (_controller.CropDraft.HasValue && _controller.CropDraft.Value != state.Whole.ToRect()));
            Show(OptionsGap, kind != ToolKind.Select);
            Show(DeleteButton, selected);

            Patch(style.Color, ColorDisc, ColorNone);
            FillPatch.Background = BrushOf(style.Fill);
            Show(FillNone, style.Fill == null);
            _lineButtons[style.Line].IsChecked = true;
            _arrowButtons[style.Arrow].IsChecked = true;
            Bold.IsChecked = style.Bold;
            Italic.IsChecked = style.Italic;
            Underline.IsChecked = style.Underline;
            Strikethrough.IsChecked = style.Strikethrough;
            if (kind == ToolKind.Text)
            {
                ShowFont(style.FontFamily);
            }
            if (ToolStyle.HasSize(kind))
            {
                ToolStyle.Range(kind, out double min, out double max);
                SizeSlider.Minimum = 0; // widen first: setting both ends one by one must never clamp the value
                SizeSlider.Maximum = Math.Max(max, SizeSlider.Maximum);
                SizeSlider.Value = style.Size;
                SizeSlider.Minimum = min;
                SizeSlider.Maximum = max;
                SizeValue.Text = Math.Round(style.Size).ToString(CultureInfo.CurrentCulture) + " px";
                SizeLabel.Text = Strings.Get(kind == ToolKind.Blur ? "Option.Intensity" : kind == ToolKind.Text || kind == ToolKind.Step ? "Option.Size" : "Option.Thickness");
            }
            CornerSlider.Value = style.Radius;
            CornerValue.Text = Math.Round(style.Radius).ToString(CultureInfo.CurrentCulture) + " px";
            string next = state.NextStep.ToString(CultureInfo.InvariantCulture);
            if (NextStep.Text != next && !NextStep.IsKeyboardFocused)
            {
                NextStep.Text = next;
            }
            if (_shownKind.HasValue && (_shownKind != kind || _hadSelection != selected))
            {
                CloseColors();
                Options.BeginAnimation(OpacityProperty, null);
                Options.Opacity = 0;
                Theme.Fade(Options, 1);
            }
            _shownKind = kind;
            _hadSelection = selected;
            _loading = false;
            TrackFraming();
            PlaceControls();
            UpdatePresence();
        }

        private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        private static void Patch(string hex, System.Windows.Shapes.Shape patch, UIElement none)
        {
            patch.Fill = BrushOf(hex);
            Show(none, hex == null);
        }

        private static Brush BrushOf(string hex) => ToolStyle.TryParse(hex, out Color color) ? new SolidColorBrush(color) : null;

        // ═══ Floating controls ═══

        /// <summary>Where the controls are, or are gliding to.</summary>
        internal Rect ControlsBounds => _controlsAt.HasValue ? new Rect(_controlsAt.Value, Controls.RenderSize) : Rect.Empty;

        private double Shared(Rect screen)
        {
            Rect part = Rect.Intersect(screen, _surface.Canvas.RestingArea);
            return part.IsEmpty ? 0 : part.Width * part.Height;
        }

        private void FindHome()
        {
            if (_screens.Length > 0)
            {
                _home = _screens.OrderByDescending(Shared).First();
                ArrangeHome();
            }
        }

        private void ArrangeHome()
        {
            if (_home.Width > 0 && ActualWidth > 0)
            {
                Home.Margin = QuestionHome.Margin = new Thickness(
                    Math.Max(0, _home.Left), Math.Max(0, _home.Top), Math.Max(0, ActualWidth - _home.Right), Math.Max(0, ActualHeight - _home.Bottom));
            }
        }

        private void OnViewChanged()
        {
            double zoom = _surface.Canvas.Zoom;
            ZoomButton.Content = zoom.ToString("P0", CultureInfo.CurrentCulture).Replace(" ", string.Empty).Replace("\u00A0", string.Empty);
            Show(ZoomButton, zoom != 1);
            PlaceControls();
        }

        /// <param name="settled">The capture has just moved: also with the mouse still down on it, and wherever the pointer is.</param>
        private void PlaceControls(bool settled = false)
        {
            if (_home.Width <= 0 || Controls.ActualWidth <= 0 || _framing || (_surface.Canvas.IsMouseCaptured && !settled) || _grip.HasValue)
            {
                return;
            }
            // Under the pointer they stay where they are, even if what they change enlarges the image.
            if (settled || !_beside.HasValue || !Controls.IsMouseOver)
            {
                _beside = _surface.Canvas.RestingArea;
                FindHome();
            }
            double margin = Theme.Number("Editor.ControlsMargin");
            Point at = _wanted.HasValue
                ? ControlsPlacement.Keep(Follow(), Controls.RenderSize, _home, margin)
                : ControlsPlacement.Find(_beside.Value, Controls.RenderSize, _home, Theme.Number("Editor.ControlsGap"), margin);
            if (_controlsAt == at)
            {
                return;
            }
            bool arriving = !_controlsAt.HasValue;
            _controlsAt = at;
            if (arriving)
            {
                Canvas.SetLeft(Controls, at.X);
                Canvas.SetTop(Controls, at.Y);
                if (_presence > 0)
                {
                    Theme.Enter(Controls);
                }
                return;
            }
            if (Controls.Opacity < 0.05)
            {
                MoveControls(at); // out of sight: nothing to follow with the eyes
                return;
            }
            Theme.Glide(Controls, Canvas.LeftProperty, at.X);
            Theme.Glide(Controls, Canvas.TopProperty, at.Y);
        }

        /// <summary>Where the user's place for the controls went with the capture. Zooming does not take it along.</summary>
        private Point Follow()
        {
            Point origin = _surface.Canvas.FromImage(default(Point)) + _surface.Canvas.Remaining;
            if (_originZoom == _surface.Canvas.Zoom)
            {
                _wanted += origin - _origin;
            }
            _origin = origin;
            _originZoom = _surface.Canvas.Zoom;
            return _wanted.Value;
        }

        private void MoveControls(Point at)
        {
            Controls.BeginAnimation(Canvas.LeftProperty, null);
            Controls.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(Controls, at.X);
            Canvas.SetTop(Controls, at.Y);
        }

        private void OnCanvasGesture()
        {
            if (!_surface.Canvas.IsMouseCaptured)
            {
                EndFraming();
            }
            PlaceControls();
            UpdatePresence();
        }

        /// <summary>
        /// What is being drawn matters more than the controls over it, and a moving area more than any controls. A capture
        /// that is not in use has none.
        /// </summary>
        private void UpdatePresence()
        {
            bool covering = _surface.Canvas.IsMouseCaptured && !_controller.CropDraft.HasValue && ControlsBounds.IntersectsWith(_surface.Canvas.SheetArea);
            Controls.IsHitTestVisible = IsAttended;
            double presence = _framing || !IsAttended ? 0 : covering ? Theme.Number("Editor.ControlsFaded") : 1;
            if (presence != _presence)
            {
                _presence = presence;
                Theme.Fade(Controls, presence);
            }
        }

        /// <summary>Notices the edges of the area being dragged.</summary>
        private void TrackFraming()
        {
            Rect? area = _controller.IsBusy ? _controller.CropDraft : null;
            bool moved = area.HasValue && area != _framed;
            _framed = area;
            if (moved)
            {
                OnMovement();
            }
            else if (!area.HasValue)
            {
                EndFraming();
            }
        }

        /// <summary>The controls leave while the capture moves or changes size. It stopped when released, or held still.</summary>
        private void OnMovement()
        {
            _framing = true;
            _rest.Stop();
            _rest.Start();
            UpdatePresence();
        }

        private void EndFraming()
        {
            _rest.Stop();
            if (_framing)
            {
                _framing = false;
                PlaceControls(settled: true);
                UpdatePresence();
            }
        }

        private void OnBarDown(object sender, MouseButtonEventArgs e)
        {
            var bar = (Border)sender;
            _grip = (Vector)e.GetPosition(Controls);
            bar.CaptureMouse();
            e.Handled = true;
        }

        private void OnBarMove(object sender, MouseEventArgs e)
        {
            if (!_grip.HasValue || !((Border)sender).IsMouseCaptured)
            {
                return;
            }
            Point at = e.GetPosition(this) - _grip.Value;
            if (!_dragging && _controlsAt.HasValue && (at - _controlsAt.Value).Length <= EditorCanvas.ClickThreshold)
            {
                return;
            }
            _dragging = true;
            PutControls(at);
        }

        /// <summary>The user's own place for the controls. From here on they keep it relative to the capture.</summary>
        internal void PutControls(Point at)
        {
            at = ControlsPlacement.Keep(at, Controls.RenderSize, _home, Theme.Number("Editor.ControlsMargin"));
            _wanted = at;
            _origin = _surface.Canvas.FromImage(default(Point)) + _surface.Canvas.Remaining;
            _originZoom = _surface.Canvas.Zoom;
            if (at != _controlsAt)
            {
                _controlsAt = at;
                MoveControls(at);
            }
        }

        // ═══ Fonts ═══

        private void ShowFont(string name)
        {
            if (Fonts.SelectedItem is FontChoice current && current.Name == name)
            {
                return;
            }
            IEnumerable<FontChoice> known = Fonts.ItemsSource as IEnumerable<FontChoice>;
            FontChoice match = known?.FirstOrDefault(f => f.Name == name);
            if (match == null)
            {
                // The full list is read only when it is opened; until then it holds the font in use.
                match = new FontChoice(name);
                Fonts.ItemsSource = new[] { match }.Concat(known ?? Enumerable.Empty<FontChoice>()).ToList();
            }
            Fonts.SelectedItem = match;
        }

        private async void LoadFonts()
        {
            if (_fonts == null)
            {
                _fonts = Task.Run(() => (IReadOnlyList<FontChoice>)System.Windows.Media.Fonts.SystemFontFamilies
                    .Select(f => f.Source).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                    .Select(f => new FontChoice(f)).ToList());
            }
            IReadOnlyList<FontChoice> all = await _fonts;
            if (!ReferenceEquals(Fonts.ItemsSource, all))
            {
                _loading = true;
                Fonts.ItemsSource = all;
                ShowFont(_controller.ActiveStyle.FontFamily);
                _loading = false;
            }
        }

        // ═══ Colors ═══

        internal void OpenColors(FrameworkElement anchor, bool fill)
        {
            if (_colors == null)
            {
                _colors = new ColorPanel();
                _colors.Picked += OnColorPicked;
                PopupLayer.Children.Add(_colors);
            }
            _colorIsFill = fill;
            ToolKind kind = _controller.ActiveKind;
            ToolStyle style = _controller.ActiveStyle;
            // Rectangle and ellipse may have no outline or no background, but not neither: that would be nothing.
            bool allowNone = (kind == ToolKind.Rectangle || kind == ToolKind.Ellipse) && (fill || style.Fill != null);
            _colors.Open(fill ? style.Fill : style.Color, _recent, allowNone);
            PopupLayer.Visibility = Visibility.Visible;
            _colors.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = _colors.DesiredSize;
            double gap = Theme.Number("Editor.ControlsGap"), margin = Theme.Number("Editor.ControlsMargin");
            Point button = anchor.TranslatePoint(default(Point), this);
            // Clear of the controls, so the choice shows on them: below when it fits, above when not.
            Rect controls = ControlsBounds;
            bool below = controls.Bottom + gap + size.Height <= _home.Bottom - margin;
            Point at = ControlsPlacement.Keep(new Point(button.X - 12, below ? controls.Bottom + gap : controls.Top - gap - size.Height), size, _home, margin);
            Canvas.SetLeft(_colors, at.X);
            Canvas.SetTop(_colors, at.Y);
            Theme.Enter(_colors, below ? -6 : 6);
        }

        private void CloseColors()
        {
            if (PopupLayer.Visibility == Visibility.Visible)
            {
                PopupLayer.Visibility = Visibility.Collapsed;
                Remember(_colorIsFill ? _controller.ActiveStyle.Fill : _controller.ActiveStyle.Color);
            }
        }

        private void OnColorPicked(string color, bool final)
        {
            _controller.ChangeStyle(s => !_colorIsFill ? s.WithColor(color) : color == null && s.Color == null ? s.WithFill(null).WithColor(ToolStyle.DefaultColor) : s.WithFill(color), _colorIsFill ? "fill" : "color");
            if (final)
            {
                Remember(color);
            }
        }

        private void Remember(string color)
        {
            if (color != null && !Theme.Get<string[]>("Editor.Swatches").Contains(color, StringComparer.OrdinalIgnoreCase))
            {
                _recent = new[] { color }.Concat(_recent.Where(c => !c.Equals(color, StringComparison.OrdinalIgnoreCase))).Take(FrameboiseSettings.MaxRecentColors).ToList();
            }
        }

        private sealed class FontChoice
        {
            public FontChoice(string name)
            {
                Name = name;
            }

            public string Name { get; }

            /// <summary>The host's combo box shows this in the closed box.</summary>
            public override string ToString() => Name;
        }
    }
}
