using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Frameboise.Scrolling
{
    /// <summary>
    /// Joins frames of a scrolling area into one tall picture. Each frame is placed by what it shows, not by how much
    /// was asked for, so it does not matter who scrolls, how far, or how smoothly. What is fixed at the bottom of the area
    /// is kept out of the joins and appears once, at the end; what is fixed at the top, once, at the beginning.
    /// </summary>
    internal sealed class Stitcher
    {
        private const double MostFixed = 0.45; // of the height, at each end
        private const int FixedWindow = 12;
        private const int FixedRows = 4;
        private const int FixedCells = 4;
        private const double FixedShare = 0.4;
        private const int Exact = 4;           // what does not move is the same to the pixel, unlike two pieces of a photo
        private const double LeastPassage = 0.4;
        private const int BlankAboveFooter = 64;

        private readonly int _width;
        private readonly int _height;
        private readonly int _maxHeight;
        private readonly List<int[]> _pieces = new List<int[]>();
        private int[] _last;           // the frame everything new is compared with
        private FrameSignature _lastSignature;
        private FrameSignature _signature;
        private int _offset;           // where the last frame is on the page
        private bool _moved;
        private int _expected;

        /// <param name="maxHeight">The finished picture is never taller.</param>
        public Stitcher(int width, int height, int maxHeight)
        {
            _width = width;
            _height = height;
            _maxHeight = Math.Max(height, maxHeight);
            _last = new int[width * height];
            _lastSignature = new FrameSignature(width, height);
            _signature = new FrameSignature(width, height);
        }

        /// <summary>Rows joined for good, in order. The array is not touched again.</summary>
        public event Action<int[]> Joined;

        /// <summary>Rows of the picture so far, without what the last frame still shows below them.</summary>
        public int Height { get; private set; }

        public bool IsFull => Height >= _maxHeight;

        /// <summary>Something moved at least once.</summary>
        public bool HasMoved => _moved;

        /// <summary>Rows fixed at the top and at the bottom of the area.</summary>
        public int Header { get; private set; }

        public int Footer { get; private set; }

        /// <summary>The part of the area where the content passes.</summary>
        public int Passage => _height - Header - Footer;

        public void Begin(int[] frame)
        {
            _lastSignature.Read(frame);
            Buffer.BlockCopy(frame, 0, _last, 0, frame.Length * sizeof(int));
        }

        /// <summary>Compares without joining anything.</summary>
        public ScrollMatch Compare(FrameSignature signature)
        {
            ScrollMatch match = ScrollMatch.Find(_lastSignature, signature, Header, Footer, _expected);
            // Little may be left to recognize between the bars.
            return match.Movement == Movement.Moved || Header + Footer == 0 ? match : ScrollMatch.Find(_lastSignature, signature, 0, 0, _expected);
        }

        /// <summary>Places a frame and joins the rows it adds.</summary>
        public ScrollMatch Add(int[] frame)
        {
            _signature.Read(frame);
            ScrollMatch match = Compare(_signature);
            if (match.Movement != Movement.Moved)
            {
                return match;
            }
            FindFixed(match.Distance);
            if (!_moved)
            {
                _moved = true;
                Join(_last, 0, _height - Footer);
            }
            _expected = match.Distance;
            _offset += match.Distance;
            int from = Height - _offset;
            if (from < 0)
            {
                // The page jumped past what was joined: the previous frame has the missing rows, if behind a fixed bar.
                Join(_last, from + match.Distance, match.Distance);
                from = 0;
            }
            Join(frame, from, _height - Footer);
            Buffer.BlockCopy(frame, 0, _last, 0, frame.Length * sizeof(int));
            FrameSignature spare = _lastSignature;
            _lastSignature = _signature;
            _signature = spare;
            return match;
        }

        /// <summary>The finished picture: what was joined and the rest of the last frame. Frozen. Ends the stitcher.</summary>
        public BitmapSource Finish()
        {
            Join(_last, Math.Max(0, Height - _offset), _height);
            var picture = new WriteableBitmap(_width, Height, 96, 96, PixelFormats.Bgr32, null);
            int y = 0;
            for (int i = 0; i < _pieces.Count; i++)
            {
                int rows = _pieces[i].Length / _width;
                picture.WritePixels(new Int32Rect(0, y, _width, rows), _pieces[i], _width * sizeof(int), 0);
                y += rows;
                _pieces[i] = null; // two copies of a tall page would be a lot of memory
            }
            _pieces.Clear();
            picture.Freeze();
            return picture;
        }

        private void Join(int[] frame, int from, int to)
        {
            to = Math.Min(to, from + _maxHeight - Height);
            if (from >= to)
            {
                return;
            }
            var rows = new int[(to - from) * _width];
            Buffer.BlockCopy(frame, from * _width * sizeof(int), rows, 0, rows.Length * sizeof(int));
            _pieces.Add(rows);
            Height += to - from;
            Joined?.Invoke(rows);
        }

        /// <summary>
        /// Finds bars that stay put while the content passes. They only grow: taking a row for fixed by mistake makes the
        /// next join come from higher in the area, which shows the same content.
        /// </summary>
        private void FindFixed(int distance)
        {
            FrameSignature before = _lastSignature, after = _signature;
            int strips = after.Strips;
            var isFixed = new bool[_height * strips];
            for (int y = 0; y < _height; y++)
            {
                for (int strip = 0; strip < strips; strip++)
                {
                    int cell = y * strips + strip;
                    int difference = FrameSignature.Difference(before, cell, after, cell);
                    if (!after.IsTelling(cell) || difference < 0 || difference > Exact)
                    {
                        continue;
                    }
                    bool hasCome = y + distance >= 0 && y + distance < _height, hasGone = y - distance >= 0 && y - distance < _height;
                    bool came = hasCome && FrameSignature.Same(before, cell + distance * strips, after, cell);
                    bool went = hasGone && FrameSignature.Same(after, cell - distance * strips, before, cell);
                    isFixed[cell] = (hasCome || hasGone) && !came && !went; // rows with neither are not known
                }
            }
            int top = 0, bottom = _height, most = (int)(MostFixed * _height);
            bool[] side = FindStill(isFixed, strips, most, ref top, ref bottom);
            for (int y = 0; y < _height; y++)
            {
                // A plain bar has nothing but its edge.
                int still = 0, others = 0;
                for (int strip = 0; strip < strips; strip++)
                {
                    still += side[strip] ? 0 : Kind(isFixed, y, strip, strips, 1);
                    others += side[strip] ? 0 : Kind(isFixed, y, strip, strips, 0);
                }
                if (still >= Math.Max(FixedCells, FixedShare * strips) && others * 2 <= still)
                {
                    top = y < most ? Math.Max(top, y + 1) : top;
                    bottom = y >= _height - most ? Math.Min(bottom, y) : bottom;
                }
            }
            if (bottom < _height)
            {
                // The blank part of the bar above what is written on it.
                for (int limit = Math.Max(_height - most, bottom - BlankAboveFooter); bottom > limit && IsStillRow(before, after, bottom - 1, side); bottom--)
                {
                }
            }
            top = Math.Max(Header, top);
            bottom = Math.Min(_height - Footer, bottom);
            if (bottom - top >= LeastPassage * _height)
            {
                Header = top;
                Footer = _height - bottom;
            }
        }

        /// <summary>
        /// Bars and floating buttons have the content passing beside or above them. A run of strips where nothing passes is a
        /// side panel if things stand still along its height: it goes along with the content next to it. True for its strips.
        /// </summary>
        private bool[] FindStill(bool[] isFixed, int strips, int most, ref int top, ref int bottom)
        {
            var side = new bool[strips];
            var still = new bool[strips][];
            var passing = new bool[strips];
            for (int strip = 0; strip < strips; strip++)
            {
                still[strip] = FindInStrip(isFixed, strip, strips, out passing[strip]);
                if (passing[strip])
                {
                    Extend(still[strip], most, ref top, ref bottom);
                }
            }
            for (int first = 0; first < strips; first++)
            {
                int end = first;
                var all = new bool[_height];
                var thirds = new bool[3];
                for (; end < strips && !passing[end]; end++)
                {
                    for (int y = top; y < bottom; y++)
                    {
                        if (still[end][y])
                        {
                            all[y] = true;
                            thirds[3 * y / _height] = true;
                        }
                    }
                }
                if (thirds[1] || (thirds[0] && thirds[2]))
                {
                    for (int strip = first; strip < end; strip++)
                    {
                        side[strip] = true;
                    }
                }
                else if (thirds[2])
                {
                    Extend(all, most, ref top, ref bottom);
                }
                first = end;
            }
            return side;
        }

        private void Extend(bool[] still, int most, ref int top, ref int bottom)
        {
            for (int y = 0; y < _height; y++)
            {
                if (still[y])
                {
                    top = y < most ? Math.Max(top, y + 1) : top;
                    bottom = y >= _height - most ? Math.Min(bottom, y) : bottom;
                }
            }
        }

        /// <summary>The rows of a strip that belong to something still, by many of them being close together.</summary>
        /// <param name="passing">Content passes through this strip.</param>
        private bool[] FindInStrip(bool[] isFixed, int strip, int strips, out bool passing)
        {
            var still = new bool[_height];
            int count = 0, others = 0, passed = 0;
            for (int y = 0; y < _height; y++)
            {
                count += Kind(isFixed, y, strip, strips, 1);
                int other = Kind(isFixed, y, strip, strips, 0);
                others += other;
                passed += other;
                if (y >= FixedWindow)
                {
                    count -= Kind(isFixed, y - FixedWindow, strip, strips, 1);
                    others -= Kind(isFixed, y - FixedWindow, strip, strips, 0);
                }
                if (count >= FixedRows && others * 2 <= count)
                {
                    for (int i = Math.Max(0, y - FixedWindow + 1); i <= y; i++)
                    {
                        still[i] |= isFixed[i * strips + strip];
                    }
                }
            }
            passing = passed >= FixedRows;
            return still;
        }

        /// <param name="kind">1 to count the fixed cells, 0 to count the ones that say something else.</param>
        private int Kind(bool[] isFixed, int y, int strip, int strips, int kind)
        {
            int cell = y * strips + strip;
            return isFixed[cell] ? kind : _signature.IsTelling(cell) ? 1 - kind : 0;
        }

        private static bool IsStillRow(FrameSignature before, FrameSignature after, int y, bool[] side)
        {
            for (int strip = 0; strip < side.Length; strip++)
            {
                int cell = y * side.Length + strip;
                if (!side[strip] && !FrameSignature.Same(before, cell, after, cell))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
