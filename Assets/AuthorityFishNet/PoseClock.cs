using System;

namespace AuthorityFishNet
{
    internal enum BufferMode { Adaptive, Raw, Fixed }

    // Keep network time and presentation time separate. Arrivals can bunch up even when
    // server snapshots were evenly spaced. Never sample beyond the newest published tick.
    internal sealed class PoseClock
    {
        internal double JitterMs { get; private set; }
        private double filteredDelay = BaseDelay, frameTicks;
        // A snapshot interval spans four frames at 60 Hz. Its final sample can land on
        // the latest pose just before the next snapshot. Return at most one stable frame
        // of slack, fading it out under jitter. Never extrapolate past the newest pose.
        internal const double MaxFrameCredit = .50;
        internal double DelayTicks => filteredDelay - frameTicks * Math.Clamp((18 - JitterMs) / 10, 0, 1);
        private double previousArrival, renderTime;
        private uint previousTick;
        private BufferMode mode;
        internal const double BaseDelay = 2.0;
        internal const double ExtraTicks = 1.5;

        internal void Receive(uint tick, double now, double tickDelta, bool reset)
        {
            double gap = now - previousArrival;
            if (reset || previousTick == 0 || gap > .5 || tick <= previousTick)
            {
                JitterMs = renderTime = 0;
                filteredDelay = BaseDelay;
                frameTicks = 0;
            }
            else
            {
                // Separate missing snapshots from variation in transit time.
                double expected = (tick - previousTick) * tickDelta;
                double error = Math.Min(.1, Math.Abs(gap - expected));
                JitterMs += (error * 1000 - JitterMs) * .125;
                double target = BaseDelay + Math.Min(ExtraTicks, Math.Max(0, JitterMs - 3) * .0015 / tickDelta);
                filteredDelay += (target - filteredDelay) * (target > filteredDelay ? .5 : .08);
            }
            previousArrival = now;
            previousTick = tick;
        }

        internal double Sample(BufferMode choice, double now, double tickDelta, double last)
        {
            double current = previousTick + (now - previousArrival) / tickDelta;
            double elapsed = now - renderTime;
            bool reset = renderTime <= 0 || elapsed > .25 || mode != choice;
            if (reset || elapsed > .05) frameTicks = 0;
            else if (elapsed > 0)
                frameTicks += (Math.Min(elapsed / tickDelta, MaxFrameCredit) - frameTicks) * .1;
            double target = current - DelayTicks;
            mode = choice;
            renderTime = now;
            double desired = choice switch
            {
                BufferMode.Raw => previousTick,
                BufferMode.Fixed => current - BaseDelay,
                _ when reset || last == 0 || target - last > 4 => target,
                // Slew towards the new delay instead of rewinding the displayed player.
                _ => last + elapsed / tickDelta * Math.Clamp(1 + (target - last - elapsed/tickDelta) * .18, .70, 1.25)
            };
            return Math.Min(previousTick, Math.Max(last, desired));
        }
    }

}
