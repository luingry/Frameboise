using System;
using System.Threading;

namespace Frameboise.Scrolling
{
    /// <summary>The area being scrolled: its pixels, and the wheel over it.</summary>
    internal interface IScrollTarget
    {
        int Width { get; }

        int Height { get; }

        /// <summary>False when a turn of the wheel would go somewhere else: the pointer left, or a key is held.</summary>
        bool IsReady { get; }

        /// <summary>BGR32, top-down, no padding.</summary>
        void Grab(int[] pixels);

        /// <param name="delta">120 per notch; negative goes down the page.</param>
        void Turn(int delta);
    }

    /// <summary>Time, so tests can run without waiting for it.</summary>
    internal interface IPace
    {
        long Milliseconds { get; }

        /// <summary>False when it is time to stop.</summary>
        bool Wait(int milliseconds);
    }

    internal enum ScrollEnd
    {
        /// <summary>The page has no more.</summary>
        Bottom,
        Stopped,

        /// <summary>The picture reached the largest size allowed.</summary>
        Full,

        /// <summary>The content changed so much that the next frame could not be placed.</summary>
        Lost,

        /// <summary>Nothing moved at all.</summary>
        Nothing,
    }

    /// <summary>
    /// Scrolls an area to its end and joins what it shows. It works by looking: it turns the wheel, watches until the
    /// content rests, places the frame and turns again, by as much as still leaves enough in common. Runs on its own thread.
    /// </summary>
    internal sealed class ScrollLoop
    {
        private const int Notch = 120;
        private const int SmallestTurn = 30;
        private const int MaxNotches = 12;
        private const int FrameMs = 12;
        private const int StillFrames = 2;
        private const int RestMs = 1200;       // content that never rests is taken as it is
        private const int PatienceMs = 300;    // for the first sign of movement
        private const int Misses = 3;          // turns with no effect before this is the end: pages load more there
        private const int AwayMs = 60;
        private const int Tries = 4;
        private const int UnclearTries = 2;
        private const double Step = 0.68;      // of the passage in each turn
        private const double Limit = 0.8;      // still moving, but any further and the thread would be lost

        private readonly IScrollTarget _target;
        private readonly IPace _pace;
        private readonly Stitcher _stitcher;
        private readonly int[] _frame;
        private FrameSignature _now;
        private FrameSignature _before;
        private bool _paused;

        public ScrollLoop(IScrollTarget target, IPace pace, Stitcher stitcher)
        {
            _target = target;
            _pace = pace;
            _stitcher = stitcher;
            _frame = new int[target.Width * target.Height];
            _now = new FrameSignature(target.Width, target.Height);
            _before = new FrameSignature(target.Width, target.Height);
        }

        /// <summary>The first frame; the array is reused after the call.</summary>
        public event Action<int[]> Began;

        /// <summary>Waiting for the pointer to return to the area, or no longer.</summary>
        public event Action<bool> PausedChanged;

        public ScrollEnd Run()
        {
            Rest();
            _stitcher.Begin(_frame);
            Began?.Invoke(_frame);
            double perNotch = 0;
            int turn = Notch, misses = 0, losses = 0, height = 0;
            while (true)
            {
                if (_stitcher.IsFull)
                {
                    return ScrollEnd.Full;
                }
                if (!Ready())
                {
                    return ScrollEnd.Stopped;
                }
                _target.Turn(-turn);
                ScrollMatch match = Follow();
                if (!_pace.Wait(0))
                {
                    return ScrollEnd.Stopped;
                }
                switch (match.Movement)
                {
                    case Movement.Moved:
                        if (_stitcher.Height > height)
                        {
                            height = _stitcher.Height;
                            misses = losses = 0;
                        }
                        perNotch = Math.Max(perNotch, Math.Abs(match.Distance) * (double)Notch / turn);
                        turn = TurnFor(perNotch);
                        break;
                    case Movement.None:
                        if (++misses == Misses)
                        {
                            return _stitcher.HasMoved ? ScrollEnd.Bottom : ScrollEnd.Nothing;
                        }
                        break;
                    default:
                        bool unclear = match.Movement == Movement.Unclear;
                        if (++losses > (unclear ? UnclearTries : Tries))
                        {
                            return !unclear ? ScrollEnd.Lost : _stitcher.HasMoved ? ScrollEnd.Bottom : ScrollEnd.Nothing;
                        }
                        // Back to what is known, and then on in smaller steps.
                        if (!Ready())
                        {
                            return ScrollEnd.Stopped;
                        }
                        _target.Turn(turn);
                        Follow();
                        perNotch = Math.Max(perNotch, _stitcher.Passage * (double)Notch / turn);
                        turn = Math.Max(SmallestTurn, turn > Notch ? turn / 2 / Notch * Notch : turn / 2);
                        break;
                }
            }
        }

        /// <summary>The largest turn that keeps enough in common between two frames.</summary>
        private int TurnFor(double perNotch)
        {
            double notches = Step * _stitcher.Passage / Math.Max(1, perNotch);
            return notches >= 1 ? Math.Min(MaxNotches, (int)notches) * Notch : Math.Max(SmallestTurn, (int)(notches * Notch));
        }

        /// <summary>Watches the content move and come to rest, and joins it. The movement since the last join.</summary>
        private ScrollMatch Follow()
        {
            long start = _pace.Milliseconds;
            int still = 0, total = 0;
            Look();
            while (true)
            {
                bool more = _pace.Wait(FrameMs);
                bool rests = Look();
                still = rests ? still + 1 : 0;
                long waited = _pace.Milliseconds - start;
                ScrollMatch match = _stitcher.Compare(_now);
                bool tooFar = match.Movement == Movement.Moved && Math.Abs(match.Distance) > Limit * _stitcher.Passage;
                if (tooFar && still < StillFrames)
                {
                    total += _stitcher.Add(_frame).Distance; // still on its way
                    continue;
                }
                bool settled = still >= StillFrames || waited > RestMs;
                if (match.Movement == Movement.None || match.Movement == Movement.Unclear ? waited >= PatienceMs || !more : settled || !more)
                {
                    match = _stitcher.Add(_frame);
                    total += match.Distance;
                    return (match.Movement == Movement.None || match.Movement == Movement.Moved) && total != 0 ? ScrollMatch.Of(total) : match;
                }
            }
        }

        /// <summary>Waits for the first quiet moment: the picker has just left the screen.</summary>
        private void Rest()
        {
            long start = _pace.Milliseconds;
            Look();
            for (int still = 0; still < StillFrames && _pace.Milliseconds - start < RestMs && _pace.Wait(FrameMs);)
            {
                still = Look() ? still + 1 : 0;
            }
        }

        /// <summary>Takes a frame. True when it shows the same as the one before.</summary>
        private bool Look()
        {
            FrameSignature spare = _before;
            _before = _now;
            _now = spare;
            _target.Grab(_frame);
            _now.Read(_frame);
            return ScrollMatch.Find(_before, _now, 0, 0, 0).Movement is Movement movement && (movement == Movement.None || movement == Movement.Unclear);
        }

        private bool Ready()
        {
            while (!_target.IsReady)
            {
                Pause(true);
                if (!_pace.Wait(AwayMs))
                {
                    return false;
                }
            }
            Pause(false);
            return _pace.Wait(0);
        }

        private void Pause(bool paused)
        {
            if (_paused != paused)
            {
                _paused = paused;
                PausedChanged?.Invoke(paused);
            }
        }
    }

    /// <summary>Real time, until somebody asks to stop.</summary>
    internal sealed class Pace : IPace, IDisposable
    {
        private readonly ManualResetEventSlim _stop = new ManualResetEventSlim();
        private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();

        public long Milliseconds => _watch.ElapsedMilliseconds;

        public bool Wait(int milliseconds) => !_stop.Wait(milliseconds);

        public void Stop() => _stop.Set();

        public void Dispose() => _stop.Dispose();
    }
}
