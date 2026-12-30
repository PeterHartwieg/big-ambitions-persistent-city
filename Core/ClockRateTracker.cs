using System;

namespace PersistentCity.Core
{
    public sealed class ClockRateTracker
    {
        private int frame = -1;
        private double minutes, seconds;
        private double? candidate;
        private bool constrained;
        public double? Rate { get; private set; }
        public bool Held { get; private set; }
        public string Error { get; private set; } = "";

        public void Observe(int currentFrame, double gameMinutes, double scaledSeconds, bool accountingLimited = false)
        {
            if (!Position.Finite(gameMinutes) || gameMinutes < 0 || !Position.Finite(scaledSeconds) || scaledSeconds <= 0)
            { Error = "Unsupported native clock sample: negative or nonfinite minutes, or invalid frame duration."; return; }
            if (frame != currentFrame)
            {
                if (frame >= 0) CompleteFrame();
                frame = currentFrame; minutes = 0; seconds = scaledSeconds; constrained = false;
            }
            minutes += gameMinutes;
            constrained |= accountingLimited;
            Held = minutes == 0;
        }
        public const double RelativeTolerance = .0001;
        public static bool Same(double a, double b) => Math.Abs(a - b) <= RelativeTolerance * Math.Max(Math.Abs(a), Math.Abs(b));
        private void CompleteFrame()
        {
            if (constrained) { candidate = null; return; }
            double rate = minutes / seconds;
            if (rate == 0) { candidate = null; return; }
            if (Rate.HasValue && Same(rate, Rate.Value))
            { candidate = null; Error = ""; return; }
            if (!candidate.HasValue || !Same(rate, candidate.Value))
            { candidate = rate; return; }
            if (!Position.Finite(rate) || rate < .01 || rate > 1000)
            { Error = "Unsupported sustained native clock rate (supported .01–1000 game minutes per scaled second)."; return; }
            Rate = rate; candidate = null; Error = "";
        }
    }
}
