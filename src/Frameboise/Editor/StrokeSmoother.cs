using System;
using System.Collections.Generic;
using System.Windows;

namespace Frameboise.Editor
{
    /// <summary>
    /// Turns the pointer's path into a clean line. The path is averaged along its length at several strengths, and each
    /// stretch takes the strongest one that keeps it near what was drawn: long lines lose the tremor of the hand and the
    /// staircase of whole pixels, while small letters and corners keep their shape. The result is evenly spaced, because
    /// a curve through uneven points overshoots between them.
    /// </summary>
    internal static class StrokeSmoother
    {
        // Lengths are in the units of the hand: device-independent pixels on the screen, whatever the zoom.
        private const double Spacing = 1.5;     // between samples
        private const int Kept = 2;             // one sample in this many is a point of the result
        private const double Near = 2;           // moved by less than this, a stretch takes the stronger average
        private const double Far = 4;           // and by more than this, it does not
        private const int MaxSamples = 40000;
        private static readonly double[] Strengths = { 3, 6, 12, 22 };

        /// <param name="unit">One device-independent pixel of the screen, in the units of the points.</param>
        public static IReadOnlyList<Point> Smooth(IReadOnlyList<Point> raw, double unit)
        {
            List<Point> path = Distinct(raw);
            if (path.Count < 3)
            {
                return path;
            }
            Point[] samples = Resample(path, Spacing * unit);
            int n = samples.Length;
            if (n < 4)
            {
                return path;
            }

            Point[] result = Average(samples, Strengths[0]);
            Point[] shape = result;
            var share = new double[n];
            for (int i = 0; i < n; i++)
            {
                share[i] = 1;
            }
            for (int level = 1; level < Strengths.Length; level++)
            {
                Point[] stronger = Average(samples, Strengths[level]);
                for (int i = 0; i < n; i++)
                {
                    double moved = (stronger[i] - shape[i]).Length / unit;
                    share[i] = Math.Min(share[i], Math.Max(0, Math.Min(1, (Far - moved) / (Far - Near))));
                }
                // The change from one strength to the next is gradual too, or it would show as a kink. It happens before
                // a corner, not across it: the average of the shares would cut the corner.
                int[] radii = Radii(Strengths[level]);
                double[] gradual = Blur(Lowest(share, radii[0]), radii, mirrored: true);
                var next = new Point[n];
                for (int i = 0; i < n; i++)
                {
                    next[i] = result[i] + (stronger[i] - result[i]) * gradual[i];
                }
                result = next;
            }

            var kept = new List<Point>(n / Kept + 2);
            for (int i = 0; i < n - 1; i += Kept)
            {
                kept.Add(result[i]);
            }
            if (kept.Count > 1 && (n - 1) % Kept != 0)
            {
                kept.RemoveAt(kept.Count - 1); // no short last step: the spacing stays even enough
            }
            kept.Add(result[n - 1]);
            return kept;
        }

        private static List<Point> Distinct(IReadOnlyList<Point> raw)
        {
            var path = new List<Point>(raw.Count);
            foreach (Point p in raw)
            {
                if (path.Count == 0 || (p - path[path.Count - 1]).LengthSquared > 1e-6)
                {
                    path.Add(p);
                }
            }
            return path;
        }

        /// <summary>
        /// Evenly spaced points along a centripetal Catmull-Rom curve, the kind that never loops or overshoots. A fast
        /// drag leaves points far apart, and straight lines between them would end as a polygon.
        /// </summary>
        private static Point[] Resample(List<Point> path, double spacing)
        {
            var curve = new List<Point>(path.Count * 2) { path[0] };
            for (int i = 0; i < path.Count - 1; i++)
            {
                Point from = path[i], to = path[i + 1];
                Point before = i > 0 ? path[i - 1] : from + (from - to), after = i + 2 < path.Count ? path[i + 2] : to + (to - from);
                int parts = (int)Math.Min(64, Math.Ceiling((to - from).Length / (2 * spacing)));
                for (int k = 1; k < parts; k++)
                {
                    curve.Add(Centripetal(before, from, to, after, (double)k / parts));
                }
                curve.Add(to);
            }

            double length = 0;
            for (int i = 1; i < curve.Count; i++)
            {
                length += (curve[i] - curve[i - 1]).Length;
            }
            int steps = (int)Math.Max(1, Math.Min(MaxSamples, Math.Round(length / spacing)));
            double step = length / steps, walked = 0;
            var samples = new Point[steps + 1];
            samples[0] = curve[0];
            samples[steps] = curve[curve.Count - 1];
            int next = 1;
            for (int i = 1; i < curve.Count && next < steps; i++)
            {
                Vector part = curve[i] - curve[i - 1];
                double size = part.Length;
                while (next < steps && next * step <= walked + size)
                {
                    samples[next] = curve[i - 1] + part * ((next * step - walked) / size);
                    next++;
                }
                walked += size;
            }
            for (; next < steps; next++)
            {
                samples[next] = samples[steps]; // rounding of the last fraction
            }
            return samples;
        }

        private static Point Centripetal(Point p0, Point p1, Point p2, Point p3, double at)
        {
            double t1 = Math.Sqrt((p1 - p0).Length), t2 = t1 + Math.Sqrt((p2 - p1).Length), t3 = t2 + Math.Sqrt((p3 - p2).Length);
            double t = t1 + (t2 - t1) * at;
            Point a1 = p0 + (p1 - p0) * (t / t1), a2 = p1 + (p2 - p1) * ((t - t1) / (t2 - t1)), a3 = p2 + (p3 - p2) * ((t - t2) / (t3 - t2));
            Point b1 = a1 + (a2 - a1) * (t / t2), b2 = a2 + (a3 - a2) * ((t - t1) / (t3 - t1));
            return b1 + (b2 - b1) * ((t - t1) / (t2 - t1));
        }

        /// <summary>A Gaussian average along the path; what it takes from the curves is measured and given back once.</summary>
        private static Point[] Average(Point[] samples, double strength)
        {
            int n = samples.Length;
            int[] radii = Radii(strength);
            var x = new double[n];
            var y = new double[n];
            for (int i = 0; i < n; i++)
            {
                x[i] = samples[i].X;
                y[i] = samples[i].Y;
            }
            double[] sx = Restored(x, radii), sy = Restored(y, radii);
            var result = new Point[n];
            for (int i = 0; i < n; i++)
            {
                result[i] = new Point(sx[i], sy[i]);
            }
            return result;
        }

        private static double[] Restored(double[] values, int[] radii)
        {
            double[] smooth = Blur(values, radii, mirrored: false);
            var lost = new double[values.Length];
            for (int i = 0; i < lost.Length; i++)
            {
                lost[i] = values[i] - smooth[i];
            }
            lost = Blur(lost, radii, mirrored: false);
            for (int i = 0; i < lost.Length; i++)
            {
                smooth[i] += lost[i];
            }
            return smooth;
        }

        /// <summary>The lowest value within a distance of each one.</summary>
        private static double[] Lowest(double[] values, int radius)
        {
            var lowest = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                double low = values[i];
                for (int k = Math.Max(0, i - radius), end = Math.Min(values.Length - 1, i + radius); k <= end; k++)
                {
                    low = Math.Min(low, values[k]);
                }
                lowest[i] = low;
            }
            return lowest;
        }

        /// <summary>Three box averages are close to a Gaussian, and their cost does not depend on the strength.</summary>
        private static int[] Radii(double strength)
        {
            double sigma = strength / Spacing;
            int radius = (int)Math.Max(1, Math.Round((Math.Sqrt(4 * sigma * sigma + 1) - 1) / 2));
            return new[] { radius, radius, radius };
        }

        /// <param name="mirrored">
        /// What lies past the ends: the same values again, or, for positions, the path turned around its end point, so
        /// the line starts and ends exactly where the pointer did.
        /// </param>
        private static double[] Blur(double[] values, int[] radii, bool mirrored)
        {
            int n = values.Length;
            foreach (int wanted in radii)
            {
                int r = Math.Min(wanted, n - 1);
                double first = values[0], last = values[n - 1];
                double At(int i) =>
                    i < 0 ? (mirrored ? values[-i] : 2 * first - values[-i])
                    : i >= n ? (mirrored ? values[2 * (n - 1) - i] : 2 * last - values[2 * (n - 1) - i])
                    : values[i];
                var next = new double[n];
                double sum = 0;
                for (int i = -r; i <= r; i++)
                {
                    sum += At(i);
                }
                for (int i = 0; i < n; i++)
                {
                    next[i] = sum / (2 * r + 1);
                    if (i < n - 1)
                    {
                        sum += At(i + r + 1) - At(i - r);
                    }
                }
                values = next;
            }
            return values;
        }
    }
}
