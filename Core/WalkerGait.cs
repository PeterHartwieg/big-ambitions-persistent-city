using System;

namespace PersistentCity.Core
{
    public sealed class WalkerGait
    {
        public const double WalkBlend = 1.8, JogBlend = 4;
        public const double WalkClipSeconds = 2.85, JogClipSeconds = 0.8;
        public const double WalkClipMetres = 5.1, JogClipMetres = 1.88;
        public const int WalkClipStrides = 3, JogClipStrides = 1;
        public const double StartJogMetresPerSecond = 2.6, StopJogMetresPerSecond = 2.15;
        public const double ForceWalkMetresPerSecond = 1.6;
        public const double MinimumGaitSeconds = 2.0;
        public const double BlendSeconds = 0.25;
        public const double MovingMetresPerSecond = 0.01;

        private double jogWeight;
        private double sinceGaitChange = MinimumGaitSeconds;

        public bool Jogging { get; private set; }
        public double MotionTime { get; private set; }
        public double Blend => WalkBlend + (JogBlend - WalkBlend) * jogWeight;

        public void Rest()
        {
            Jogging = false; jogWeight = 0; sinceGaitChange = MinimumGaitSeconds; MotionTime -= Math.Floor(MotionTime);
        }

        public void Advance(double metresPerSecond, double seconds, bool allowStartJog = true)
        {
            if (!Position.Finite(metresPerSecond) || !Position.Finite(seconds) || seconds <= 0) return;
            if (metresPerSecond <= MovingMetresPerSecond)
            {
                if (Jogging) sinceGaitChange = 0;
                else sinceGaitChange = Math.Min(MinimumGaitSeconds, sinceGaitChange + seconds);
                Jogging = false; jogWeight = 0; MotionTime -= Math.Floor(MotionTime);
                return;
            }
            sinceGaitChange = Math.Min(MinimumGaitSeconds, sinceGaitChange + seconds);
            double target = Jogging ? 1 : 0;
            bool settled = jogWeight == target;
            double next = MotionTime + seconds * metresPerSecond / (Jogging && settled ? JogClipMetres : WalkClipMetres);
            if (allowStartJog && settled && !Jogging && metresPerSecond >= StartJogMetresPerSecond && sinceGaitChange >= MinimumGaitSeconds)
                next = JogAtMidStance(next);
            else if (settled && Jogging && (metresPerSecond < ForceWalkMetresPerSecond
                || metresPerSecond < StopJogMetresPerSecond && sinceGaitChange >= MinimumGaitSeconds))
            {
                if (ReachesMidStance(next)) { Jogging = false; sinceGaitChange = 0; }
            }
            else if (!settled)
            {
                double change = seconds / BlendSeconds;
                jogWeight = Jogging ? Math.Min(1, jogWeight + change) : Math.Max(0, jogWeight - change);
            }
            MotionTime = next;
        }

        private double JogAtMidStance(double next)
        {
            const int steps = 2 * WalkClipStrides;
            double step = Math.Floor(next * steps);
            if (step <= Math.Floor(MotionTime * steps)) return next;
            double beat = step % steps;
            bool swingFootWouldJump = beat == 1 || beat == steps - 1;
            if (swingFootWouldJump) return next;
            Jogging = true;
            sinceGaitChange = 0;
            double skippedStrides = step % WalkClipStrides;
            return next + skippedStrides / WalkClipStrides;
        }

        private bool ReachesMidStance(double next)
        {
            const int steps = 2 * JogClipStrides;
            return Math.Floor(next * steps) > Math.Floor(MotionTime * steps);
        }
    }
}
