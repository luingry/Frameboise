using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Detection;
using Frameboise.Native;

namespace Frameboise.Overlay
{
    /// <summary>What the user picked. The frozen screens stay alive until <see cref="Dispose"/>.</summary>
    internal sealed class PickResult : IDisposable
    {
        public PickResult(FrozenDesktop desktop, PixelRect area, bool wantsText)
        {
            WantsText = wantsText;
            Desktop = desktop;
            Area = area;
        }

        public FrozenDesktop Desktop { get; }

        public PixelRect Area { get; }

        /// <summary>The user asked for the text of the area and not for its picture.</summary>
        public bool WantsText { get; }

        public void Dispose() => Desktop.Dispose();
    }

    /// <summary>
    /// The area picker: freezes every monitor, shows it, follows the pointer. The windows are kept hidden between
    /// uses; everything else (pixels, detection) exists only while it is open. After a screenshot is chosen they
    /// stay up until <see cref="Release"/>, so the editor appears in the same place with nothing in between.
    /// </summary>
    internal sealed class AreaPicker : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly List<OverlayWindow> _windows = new List<OverlayWindow>();
        private readonly Func<IEnumerable<IntPtr>> _ownWindows;
        private readonly Func<MonitorInfo, FrozenScreen> _fallback;
        private TaskCompletionSource<PickResult> _completion;
        private FrozenDesktop _desktop;
        private DetectionService _detection;
        private SelectionModel _model;
        private IntPtr _previousWindow;
        private CaptureKind _kind;
        private bool _activated;
        private bool _text; // T was pressed
        private bool _refreshQueued;
        private bool _disposed;

        /// <param name="ownWindows">The module's own floating windows, which are never a target.</param>
        /// <param name="fallback">Another way to see a monitor that GDI returns black.</param>
        public AreaPicker(Dispatcher dispatcher, Func<IEnumerable<IntPtr>> ownWindows, Func<MonitorInfo, FrozenScreen> fallback)
        {
            _fallback = fallback;
            _dispatcher = dispatcher;
            _ownWindows = ownWindows;
        }

        public bool IsOpen => _completion != null;

        /// <summary>Creates the hidden windows ahead of the first shortcut.</summary>
        public void Warm() => EnsureWindows(MonitorInfo.All().Count);

        /// <summary>Lets the hidden windows go; the next pick creates them again.</summary>
        public void Cool()
        {
            foreach (OverlayWindow window in _windows)
            {
                window.Close();
            }
            _windows.Clear();
        }

        /// <summary>Null when canceled. Must be called on the UI thread; the grab itself is not on it.</summary>
        public async Task<PickResult> PickAsync(CaptureKind kind, bool recognizeElements)
        {
            long start = Diagnostics.Now();
            _kind = kind;
            _text = false;
            _completion = new TaskCompletionSource<PickResult>();
            Task<PickResult> result = _completion.Task;
            try
            {
                _previousWindow = NativeMethods.GetForegroundWindow();
                var ignore = new HashSet<IntPtr>(_windows.Select(w => w.Handle).Concat(_ownWindows()));
                Task<IReadOnlyList<WindowEntry>> windows = Task.Run(() => WindowProvider.Snapshot(ignore));
                _desktop = await Task.Run(() => FrozenDesktop.Grab(_fallback));
                Diagnostics.Trace("screens frozen", start);
                IReadOnlyList<WindowEntry> entries = await windows;
                if (_disposed)
                {
                    // The module stopped while the screens were being read.
                    _desktop.Dispose();
                    _desktop = null;
                    _completion = null;
                    return null;
                }
                _detection = new DetectionService(_desktop, entries, recognizeElements);
                _detection.Updated += OnDetectionUpdated;
                _model = new SelectionModel(_desktop.Monitors.Select(m => m.Bounds).ToList(), oneMonitor: kind != CaptureKind.Screenshot);
                Open(kind, start);
            }
            catch
            {
                _desktop?.Dispose();
                Close();
                _completion = null;
                throw;
            }
            return await result;
        }

        /// <summary>Closes without a result, e.g. when the module stops.</summary>
        public void Cancel() => Finish(default(PixelRect));

        public void Dispose()
        {
            _disposed = true;
            Cancel();
            Cool();
        }

        private void Open(CaptureKind kind, long start)
        {
            EnsureWindows(_desktop.Screens.Count);
            NativeMethods.ClipCursor(IntPtr.Zero); // games confine the pointer to their window
            _activated = false;
            for (int i = 0; i < _desktop.Screens.Count; i++)
            {
                OverlayWindow window = _windows[i];
                bool last = i == _desktop.Screens.Count - 1;
                window.Open(_desktop.Screens[i], kind, () =>
                {
                    if (last)
                    {
                        Diagnostics.Trace("picker visible", start);
                    }
                });
            }
            OverlayWindow active = WindowUnderPointer();
            active.Activate();
            NativeMethods.SetForegroundWindow(active.Handle);
            active.Focus();
            FollowPointer(glide: false);
        }

        private void EnsureWindows(int count)
        {
            while (_windows.Count < count)
            {
                var window = new OverlayWindow();
                window.MouseMove += (s, e) => FollowPointer(glide: true);
                window.MouseLeftButtonDown += OnPress;
                window.MouseLeftButtonUp += OnRelease;
                window.MouseRightButtonDown += (s, e) => Cancel();
                window.MouseWheel += OnWheel;
                window.PreviewKeyDown += OnKeyDown;
                window.PreviewKeyUp += OnKeyUp;
                window.Activated += (s, e) => _activated = true;
                window.Deactivated += OnDeactivated;
                window.LostMouseCapture += OnLostCapture;
                window.Closing += (s, e) => Cancel();
                _windows.Add(window);
            }
        }

        private OverlayWindow WindowUnderPointer()
        {
            NativeMethods.GetCursorPos(out NativeMethods.POINT p);
            MonitorInfo monitor = MonitorInfo.At(_desktop.Monitors, p.X, p.Y);
            for (int i = 0; i < _desktop.Screens.Count; i++)
            {
                if (_desktop.Screens[i].Monitor == monitor)
                {
                    return _windows[i];
                }
            }
            return _windows[0];
        }

        // ═══ Input ═══

        private void FollowPointer(bool glide)
        {
            if (_model == null || !NativeMethods.GetCursorPos(out NativeMethods.POINT p))
            {
                return;
            }
            _model.Square = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            _model.Move(p.X, p.Y, _detection.At(p.X, p.Y));
            Present(glide);
        }

        private void Present(bool glide)
        {
            OverlayWindow under = WindowUnderPointer();
            for (int i = 0; i < _desktop.Screens.Count; i++)
            {
                _windows[i].View.Show(_model.Current, glide && !_model.IsDragging);
                _windows[i].View.ShowHint(_windows[i] == under && !_model.IsDragging);
            }
        }

        private void OnPress(object sender, MouseButtonEventArgs e)
        {
            if (_model == null)
            {
                return;
            }
            FollowPointer(glide: true);
            _model.Press();
            ((OverlayWindow)sender).CaptureMouse();
        }

        private void OnRelease(object sender, MouseButtonEventArgs e)
        {
            if (_model == null || !((OverlayWindow)sender).IsMouseCaptured)
            {
                return;
            }
            FollowPointer(glide: true);
            PixelRect area = _model.Release();
            ((OverlayWindow)sender).ReleaseMouseCapture();
            if (!area.IsEmpty)
            {
                Finish(area);
            }
        }

        private void OnLostCapture(object sender, MouseEventArgs e)
        {
            if (_model != null && _model.IsDragging)
            {
                _model.Release();
                FollowPointer(glide: true);
            }
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (_model != null)
            {
                _model.Wheel(e.Delta);
                Present(glide: true);
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (_model == null)
            {
                return;
            }
            switch (e.Key)
            {
                case Key.Escape:
                    Cancel();
                    break;
                case Key.Enter:
                    Finish(_model.Monitor);
                    break;
                case Key.T when _kind == CaptureKind.Screenshot:
                    if (!e.IsRepeat)
                    {
                        _text = !_text;
                        _windows.ForEach(w => w.View.WantText(_text));
                    }
                    break;
                case Key.Space:
                    _model.Moving = true;
                    break;
                case Key.LeftShift:
                case Key.RightShift:
                    FollowPointer(glide: true);
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (_model == null)
            {
                return;
            }
            if (e.Key == Key.Space)
            {
                _model.Moving = false;
            }
            else if (e.Key == Key.LeftShift || e.Key == Key.RightShift)
            {
                FollowPointer(glide: true);
            }
        }

        /// <summary>Another application took the focus: the picker must not stay on top of it.</summary>
        private void OnDeactivated(object sender, EventArgs e)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_model != null && _activated && !_windows.Any(w => w.IsActive))
                {
                    Cancel();
                }
            }), DispatcherPriority.Background);
        }

        private void OnDetectionUpdated()
        {
            if (_refreshQueued)
            {
                return;
            }
            _refreshQueued = true;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshQueued = false;
                if (_model != null && NativeMethods.GetCursorPos(out NativeMethods.POINT p))
                {
                    _model.Refresh(_detection.At(p.X, p.Y));
                    Present(glide: true);
                }
            }), DispatcherPriority.Input);
        }

        // ═══ End ═══

        private void Finish(PixelRect area)
        {
            TaskCompletionSource<PickResult> completion = _completion;
            if (completion == null || _model == null)
            {
                return;
            }
            FrozenDesktop desktop = _desktop;
            _completion = null;
            if (!area.IsEmpty && _kind == CaptureKind.Screenshot && !_text)
            {
                StopPicking();
                foreach (OverlayWindow window in _windows.Where(w => w.IsVisible))
                {
                    window.View.Settle(area);
                    window.Cursor = null;
                }
            }
            else
            {
                Close();
            }
            if (area.IsEmpty)
            {
                desktop.Dispose();
                RestoreFocus();
                completion.SetResult(null);
                return;
            }
            completion.SetResult(new PickResult(desktop, area, _text));
        }

        /// <summary>Gives the focus back to the application that had it (canceled, or a recording begins).</summary>
        public void RestoreFocus()
        {
            if (_previousWindow != IntPtr.Zero && NativeMethods.IsWindow(_previousWindow))
            {
                NativeMethods.SetForegroundWindow(_previousWindow);
            }
            _previousWindow = IntPtr.Zero;
        }

        /// <summary>Hides what stayed up after a screenshot was chosen.</summary>
        public void Release()
        {
            foreach (OverlayWindow window in _windows.Where(w => w.IsVisible))
            {
                window.ReleaseMouseCapture();
                window.Retire();
                window.Cursor = Cursors.Cross;
            }
        }

        private void Close()
        {
            StopPicking();
            Release();
        }

        private void StopPicking()
        {
            _model = null;
            if (_detection != null)
            {
                _detection.Updated -= OnDetectionUpdated;
                _detection.Dispose();
                _detection = null;
            }
            _desktop = null;
        }
    }
}
