using System;

namespace Frameboise.Core
{
    /// <summary>
    /// Turns wheel messages into whole notches. SmoothMice, touchpads and high-resolution wheels send one notch (120)
    /// as many small deltas, so they add up as integers; the rest is dropped when the direction changes. Same rule as
    /// the host's docs/MODULES.md, "Mouse wheel".
    /// </summary>
    internal struct WheelSteps
    {
        public const int Notch = 120;

        private int _sum;

        /// <summary>Notches completed by this message, signed; mostly 0 with a smooth wheel.</summary>
        public int Add(int delta)
        {
            if (Math.Sign(delta) != Math.Sign(_sum))
            {
                _sum = 0;
            }
            _sum += delta;
            int notches = _sum / Notch;
            _sum -= notches * Notch;
            return notches;
        }

        public void Reset() => _sum = 0;
    }
}
