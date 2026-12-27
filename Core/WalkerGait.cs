using System;

namespace PersistentCity.Core
{
    public sealed class WalkerGait
    {
        public const double WalkBlend = 1.8, JogBlend = 4;
        public const double WalkClipSeconds = 2.85, JogClipSeconds = 0.8;
        public const double WalkClipMetres = 5.1, JogClipMetres = 1.88;
        public const int WalkClipStrides = 3, JogClipStrides = 1;
        public const double StartJogMetresPerSecond = 2.25, StopJogMetresPerSecond = 2.1;
        public const double BlendSeconds = 0.25;
        public const double MovingMetresPerSecond = 0.01;

        private double jogWeight;

        public bool Jogging { get; private set; }
        public double MotionTime { get; private set; }
        public double Blend => WalkBlend + (JogBlend - WalkBlend) * jogWeight;

        public void Rest()
        {
            Jogging = false; jogWeight = 0; MotionTime -= Math.Floor(MotionTime);
        }

        public void Advance(double metresPerSecond, double seconds)
        {
            if (!Position.Finite(metresPerSecond) || !Position.Finite(seconds) || seconds <= 0) return;
            if (metresPerSecond <= MovingMetresPerSecond) { Rest(); return; }
            double target = Jogging ? 1 : 0;
            bool settled = jogWeight == target;
            double next = MotionTime + seconds * metresPerSecond / (Jogging && settled ? JogClipMetres : WalkClipMetres);
            if (settled && !Jogging && metresPerSecond >= StartJogMetresPerSecond) next = JogAtMidStance(next);
            else if (settled && Jogging && metresPerSecond < StopJogMetresPerSecond) Jogging = !ReachesMidStance(next);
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
