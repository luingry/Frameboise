using System;
using System.Collections.Generic;

namespace Frameboise.Scrolling
{
    internal enum Movement
    {
        /// <summary>The content is where it was. Something small may have changed: a caret, a video.</summary>
        None,
        Moved,

        /// <summary>
        /// Most is where it was, but a good part changed with nothing recognizable in it: a video, or a small list in a large
        /// window that went too far.
        /// </summary>
        Unclear,

        /// <summary>The frames have nothing recognizable in common.</summary>
        Lost,
    }

    /// <summary>
    /// How far the content moved between two frames. What stays put while the rest moves (a fixed header, a side panel) and
    /// what changes by itself (a video) does not count, as long as enough of the content is recognized.
    /// </summary>
    internal struct ScrollMatch
    {
        private const int Samples = 400;
        private const int Finalists = 12;
        private const int Around = 48;
        private const int MinCells = 12;
        private const double MinShare = 0.5;
        private const double StillShare = 0.3;   // of the content in place: the page itself did not move
        private const double Unchanged = 0.04; // a list may be a small part of a window

        private ScrollMatch(Movement movement, int distance)
        {
            Movement = movement;
            Distance = distance;
        }

        public Movement Movement { get; }

        /// <summary>Pixels the page advanced: positive when its lower part came into view.</summary>
        public int Distance { get; }

        public static ScrollMatch Of(int distance) => new ScrollMatch(Movement.Moved, distance);

        /// <param name="header">Rows at the top known to stay put.</param>
        /// <param name="footer">Rows at the bottom known to stay put.</param>
        /// <param name="expected">The distance that is likely, or 0: decides between equals when the content repeats itself.</param>
        public static ScrollMatch Find(FrameSignature before, FrameSignature after, int header, int footer, int expected)
        {
            int rows = after.Rows, strips = after.Strips, top = header, bottom = rows - footer;
            var moved = new List<int>();
            int still = 0, gone = 0;
            for (int cell = top * strips; cell < bottom * strips; cell++)
            {
                bool same = FrameSignature.Same(before, cell, after, cell);
                if (after.IsTelling(cell))
                {
                    if (same)
                    {
                        still++;
                    }
                    else
                    {
                        moved.Add(cell);
                    }
                }
                else if (!same && before.IsTelling(cell))
                {
                    gone++;
                }
            }
            int changed = moved.Count + gone;
            if (changed < Math.Max(MinCells / 2, Math.Min(MinCells * 3, Unchanged * (changed + still))))
            {
                return new ScrollMatch(Movement.None, 0);
            }
            int distance = moved.Count < MinCells ? 0 : Search(before, after, moved, top, bottom, expected);
            return distance != 0 ? new ScrollMatch(Movement.Moved, distance)
                : new ScrollMatch(still < StillShare * (changed + still) ? Movement.Lost : changed < MinCells * 3 ? Movement.None : Movement.Unclear, 0);
        }

        private static int Search(FrameSignature before, FrameSignature after, List<int> moved, int top, int bottom, int expected)
        {
            int strips = after.Strips, reach = bottom - top - 1;
            int step = Math.Max(1, moved.Count / Samples);
            var values = new double[2 * reach + 1];
            for (int distance = -reach; distance <= reach; distance++)
            {
                if (distance != 0)
                {
                    values[distance + reach] = Score(before, after, moved, step, distance, top * strips, bottom * strips).Value;
                }
            }
            var finalists = new List<KeyValuePair<int, Tally>>();
            Tally best = default(Tally);
            for (int i = 0; i < Finalists; i++)
            {
                // The first two around the expected distance: when all rows are alike, shorter ones would take every place.
                bool near = expected != 0 && i < 2;
                int at = near ? Math.Max(0, expected + reach - Around) : 0;
                int last = near ? Math.Min(values.Length - 1, expected + reach + Around) : values.Length - 1;
                for (int j = at + 1; j <= last; j++)
                {
                    if (values[j] > values[at])
                    {
                        at = j;
                    }
                }
                if (at >= values.Length || values[at] <= 0)
                {
                    continue;
                }
                values[at] = 0;
                Tally tally = Score(before, after, moved, 1, at - reach, top * strips, bottom * strips);
                if (tally.Hits >= Math.Max(MinCells, moved.Count / 40) && tally.Share >= MinShare)
                {
                    finalists.Add(new KeyValuePair<int, Tally>(at - reach, tally));
                    if (tally.Value > best.Value)
                    {
                        best = tally;
                    }
                }
            }
            int chosen = 0;
            double chosenValue = 0;
            foreach (KeyValuePair<int, Tally> finalist in finalists)
            {
                Tally tally = finalist.Value;
                bool equal = tally.Share >= 0.99 * best.Share && tally.Error <= best.Error + 1;
                // Identical rows all the way: the shares are equal, and only the expected distance tells them apart.
                double value = expected == 0 ? tally.Value : equal ? 1.0 / (1 + Math.Abs(finalist.Key - expected)) : 0;
                if (value > chosenValue)
                {
                    chosen = finalist.Key;
                    chosenValue = value;
                }
            }
            return chosen;
        }

        private static Tally Score(FrameSignature before, FrameSignature after, List<int> moved, int step, int distance, int first, int end)
        {
            int shift = distance * after.Strips, hits = 0, seen = 0;
            long error = 0;
            for (int i = 0; i < moved.Count; i += step)
            {
                int from = moved[i] + shift;
                if (from < first || from >= end)
                {
                    continue;
                }
                seen++;
                int difference = FrameSignature.Difference(before, from, after, moved[i]);
                if (difference >= 0)
                {
                    hits++;
                    error += difference;
                }
            }
            return new Tally(hits, seen, error);
        }

        private struct Tally
        {
            public Tally(int hits, int seen, long error)
            {
                Hits = hits;
                Share = seen == 0 ? 0 : (double)hits / seen;
                Error = hits == 0 ? 0 : (double)error / hits;
                Value = hits * Share * (1 - Error / 256) * seen / (seen + 8.0);
            }

            public int Hits { get; }

            public double Share { get; }

            public double Error { get; }

            public double Value { get; }
        }
    }
}
