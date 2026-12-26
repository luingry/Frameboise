using System;
using System.Collections.Generic;
using System.Linq;
using Frameboise.Core;

namespace Frameboise.Overlay
{
    /// <summary>
    /// The area picker's behavior, with no window: which area is proposed, the wheel levels, the free drag.
    /// Everything in physical pixels of the virtual desktop.
    /// </summary>
    public sealed class SelectionModel
    {
        public const int DragThreshold = 4;
        private const int Stickiness = 3; // pixels past an edge before the proposal changes, so it never flickers

        private readonly IReadOnlyList<PixelRect> _monitors;
        private readonly bool _oneMonitor;
        private readonly PixelRect _desktop;
        private IReadOnlyList<PixelRect> _areas = Array.Empty<PixelRect>();
        private int _x;
        private int _y;
        private int _pressX;
        private int _pressY;
        private bool _pressed;
        private bool _raised; // the wheel chose a containing area: keep it until the pointer leaves it
        private WheelSteps _wheel;

        /// <param name="oneMonitor">Recordings: whatever is picked is clamped to the monitor holding most of it.</param>
        public SelectionModel(IReadOnlyList<PixelRect> monitors, bool oneMonitor)
        {
            _monitors = monitors;
            _oneMonitor = oneMonitor;
            _desktop = monitors.Aggregate((a, b) => a.Union(b));
        }

        /// <summary>The area that a click, or releasing the button, would capture.</summary>
        public PixelRect Current { get; private set; }

        public bool IsDragging { get; private set; }

        public bool Square { get; set; }

        /// <summary>Space held: the drag moves the area instead of resizing it.</summary>
        public bool Moving { get; set; }

        /// <param name="areas">Recognized areas under the point, smallest first; ignored while dragging.</param>
        public void Move(int x, int y, IReadOnlyList<PixelRect> areas)
        {
            if (_pressed && Moving && IsDragging)
            {
                _pressX += x - _x;
                _pressY += y - _y;
            }
            _x = x;
            _y = y;
            if (_pressed)
            {
                IsDragging |= Math.Abs(x - _pressX) > DragThreshold || Math.Abs(y - _pressY) > DragThreshold;
                if (IsDragging)
                {
                    Current = Clamp(Free());
                }
                return;
            }
            Propose(areas);
        }

        /// <summary>The providers know more about the same point.</summary>
        public void Refresh(IReadOnlyList<PixelRect> areas)
        {
            if (!_pressed)
            {
                Propose(areas);
            }
        }

        public void Press()
        {
            _pressed = true;
            IsDragging = false;
            _pressX = _x;
            _pressY = _y;
        }

        /// <summary>The accepted area, or an empty one when the drag had no size.</summary>
        public PixelRect Release()
        {
            bool dragged = IsDragging;
            _pressed = false;
            IsDragging = false;
            return dragged && (Current.Width < 2 || Current.Height < 2) ? default(PixelRect) : Current;
        }

        /// <summary>Up takes the containing area, down returns to the smaller one. Precision wheels add up.</summary>
        public void Wheel(int delta)
        {
            if (_pressed || _areas.Count == 0)
            {
                return;
            }
            int notches = _wheel.Add(delta);
            if (notches == 0)
            {
                return;
            }
            int now = IndexOf(Current);
            int next = Math.Max(0, Math.Min(_areas.Count - 1, now + notches));
            _raised = next > 0;
            Current = Clamp(_areas[next]);
        }

        /// <summary>The whole monitor under the pointer.</summary>
        public PixelRect Monitor => _monitors.OrderByDescending(m => m.Contains(_x, _y)).First();

        private void Propose(IReadOnlyList<PixelRect> areas)
        {
            _areas = areas;
            if (areas.Count == 0)
            {
                return;
            }
            if (_raised && Current.Contains(_x, _y))
            {
                return;
            }
            _raised = false;
            PixelRect smallest = Clamp(areas[0]);
            bool leftBehind = !Current.IsEmpty && !Current.Contains(_x, _y);
            if (leftBehind && Current.Inflate(Stickiness).Contains(_x, _y) && !Current.Contains(smallest))
            {
                return;
            }
            Current = smallest;
        }

        private int IndexOf(PixelRect area)
        {
            for (int i = 0; i < _areas.Count; i++)
            {
                if (Clamp(_areas[i]).Equals(area))
                {
                    return i;
                }
            }
            int containing = 0;
            while (containing < _areas.Count - 1 && _areas[containing].Area < area.Area)
            {
                containing++;
            }
            return containing;
        }

        private PixelRect Free()
        {
            int x = _x, y = _y;
            if (Square)
            {
                int side = Math.Max(Math.Abs(x - _pressX), Math.Abs(y - _pressY));
                x = _pressX + (x < _pressX ? -side : side);
                y = _pressY + (y < _pressY ? -side : side);
            }
            return PixelRect.FromEdges(Math.Min(_pressX, x), Math.Min(_pressY, y), Math.Max(_pressX, x), Math.Max(_pressY, y));
        }

        private PixelRect Clamp(PixelRect area)
        {
            if (!_oneMonitor)
            {
                return area.Intersect(_desktop);
            }
            return area.Intersect(_monitors.OrderByDescending(m => m.Intersect(area).Area).First());
        }
    }
}
