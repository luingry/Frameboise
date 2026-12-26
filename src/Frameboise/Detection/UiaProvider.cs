using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Frameboise.Core;
using Frameboise.Native;

namespace Frameboise.Detection
{
    /// <summary>
    /// The elements of a window, from UI Automation, descending only along the pointer: the window under the
    /// mouse is asked, never the others, because accessibility costs the asked application something.
    /// Runs on its own MTA thread, which exists only while the overlay is open.
    /// </summary>
    /// <remarks>
    /// It starts from the window handle instead of <c>ElementFromPoint</c>, which would find the overlay.
    /// Each answered level is cached, so moving inside a known area asks nothing.
    /// </remarks>
    internal sealed class UiaProvider : IDisposable
    {
        private const int BudgetMs = 150;
        private const int MaxDepth = 32;
        private const int MaxChildren = 600;

        private readonly object _gate = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Dictionary<IntPtr, Node> _windows = new Dictionary<IntPtr, Node>();
        private readonly Action _updated;
        private Thread _thread;
        private Request _pending;
        private volatile bool _disposed;

        /// <param name="updated">Called on the worker thread when new elements are known.</param>
        public UiaProvider(Action updated)
        {
            _updated = updated;
        }

        /// <summary>
        /// Adds the known elements under a point to <paramref name="found"/>, largest first. True when nothing is
        /// left to ask there.
        /// </summary>
        public bool Collect(IntPtr window, int x, int y, List<PixelRect> found)
        {
            lock (_gate)
            {
                if (!_windows.TryGetValue(window, out Node node))
                {
                    return false;
                }
                while (node.Children != null)
                {
                    node = Best(node, x, y);
                    if (node == null)
                    {
                        return true;
                    }
                    if (!node.Bounds.IsEmpty)
                    {
                        found.Add(node.Bounds);
                    }
                }
                return node.Closed;
            }
        }

        /// <summary>Asks for the elements under a point. Only the latest request counts.</summary>
        public void Ask(IntPtr window, int x, int y)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _pending = new Request { Window = window, X = x, Y = y };
                if (_thread == null)
                {
                    _thread = new Thread(Run) { IsBackground = true, Name = "Frameboise detection", Priority = ThreadPriority.BelowNormal };
                    _thread.SetApartmentState(ApartmentState.MTA);
                    _thread.Start();
                }
            }
            _wake.Set();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _pending = null;
            }
            // The worker may be inside a slow provider; it leaves by itself and disposes nothing shared.
            _wake.Set();
        }

        private void Run()
        {
            try
            {
                Uia.IUIAutomation automation = Uia.Create();
                Uia.IUIAutomationCacheRequest cache = automation.CreateCacheRequest();
                cache.AddProperty(Uia.BoundingRectangleProperty);
                cache.AddProperty(Uia.IsOffscreenProperty);
                Uia.IUIAutomationCondition condition = automation.GetControlViewCondition();
                while (!_disposed)
                {
                    Request request;
                    lock (_gate)
                    {
                        request = _pending;
                        _pending = null;
                    }
                    if (request == null)
                    {
                        _wake.WaitOne();
                        continue;
                    }
                    Descend(automation, cache, condition, request);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Warn("UI Automation is not available: " + ex.Message);
            }
        }

        private void Descend(Uia.IUIAutomation automation, Uia.IUIAutomationCacheRequest cache, Uia.IUIAutomationCondition condition, Request request)
        {
            var watch = Stopwatch.StartNew();
            Node node;
            lock (_gate)
            {
                _windows.TryGetValue(request.Window, out node);
            }
            if (node == null)
            {
                if (automation.ElementFromHandleBuildCache(request.Window, cache, out Uia.IUIAutomationElement root) != 0 || root == null)
                {
                    return;
                }
                node = new Node(root, BoundsOf(root));
                lock (_gate)
                {
                    _windows[request.Window] = node;
                }
            }
            for (int depth = 0; depth < MaxDepth && node != null && !_disposed; depth++)
            {
                if (node.Children == null)
                {
                    List<Node> children = Children(node, cache, condition);
                    lock (_gate)
                    {
                        node.Children = children;
                    }
                    if (_disposed)
                    {
                        return;
                    }
                    _updated();
                }
                if (watch.ElapsedMilliseconds > BudgetMs)
                {
                    return; // too slow for this hover; what is known stays cached and the next move continues
                }
                lock (_gate)
                {
                    if (_pending != null && _pending.Window != request.Window)
                    {
                        return;
                    }
                    node = Best(node, request.X, request.Y);
                }
            }
        }

        private static List<Node> Children(Node node, Uia.IUIAutomationCacheRequest cache, Uia.IUIAutomationCondition condition)
        {
            var children = new List<Node>();
            if (node.Element.FindAllBuildCache(Uia.TreeScopeChildren, condition, cache, out Uia.IUIAutomationElementArray found) != 0 || found == null)
            {
                return children;
            }
            int count = Math.Min(found.GetLength(), MaxChildren);
            for (int i = 0; i < count; i++)
            {
                Uia.IUIAutomationElement element = found.GetElement(i);
                if (element.GetCachedPropertyValue(Uia.IsOffscreenProperty, out object offscreen) == 0 && offscreen is bool hidden && hidden)
                {
                    continue;
                }
                PixelRect bounds = BoundsOf(element);
                if (!bounds.IsEmpty)
                {
                    children.Add(new Node(element, bounds));
                }
            }
            return children;
        }

        private static PixelRect BoundsOf(Uia.IUIAutomationElement element)
        {
            // VT_R8 | VT_ARRAY: left, top, width, height in physical pixels.
            if (element.GetCachedPropertyValue(Uia.BoundingRectangleProperty, out object value) != 0 || !(value is double[] r) || r.Length != 4
                || double.IsInfinity(r[0]) || double.IsNaN(r[0]) || r[2] <= 0 || r[3] <= 0 || r[2] > 100000 || r[3] > 100000)
            {
                return default(PixelRect);
            }
            return PixelRect.FromEdges((int)Math.Floor(r[0]), (int)Math.Floor(r[1]), (int)Math.Ceiling(r[0] + r[2]), (int)Math.Ceiling(r[1] + r[3]));
        }

        /// <summary>The smallest child under the point: overlapping siblings are usually a layer over its content.</summary>
        private static Node Best(Node node, int x, int y)
        {
            Node best = null;
            if (node.Children != null)
            {
                foreach (Node child in node.Children)
                {
                    if (child.Bounds.Contains(x, y) && (best == null || child.Bounds.Area < best.Bounds.Area))
                    {
                        best = child;
                    }
                }
            }
            return best;
        }

        private sealed class Request
        {
            public IntPtr Window;
            public int X;
            public int Y;
        }

        private sealed class Node
        {
            public Node(Uia.IUIAutomationElement element, PixelRect bounds)
            {
                Element = element;
                Bounds = bounds;
            }

            public Uia.IUIAutomationElement Element { get; }

            public PixelRect Bounds { get; }

            /// <summary>Null until asked.</summary>
            public List<Node> Children { get; set; }

            public bool Closed => Children != null;
        }
    }
}
