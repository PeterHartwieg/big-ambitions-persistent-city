using System;

namespace PersistentCity.Core
{
    public sealed class StartupClockHold
    {
        public const double MaximumWaitSeconds = 15;
        public const double DependencyWaitSeconds = 120;
        private double waited;
        private bool afterLoading;
        private DonorReadReason dependency = DonorReadReason.NotRead;
        public DonorReadReason Dependency => dependency;
        public bool Holding { get; private set; }
        public bool Released { get; private set; }
        public bool DependencyGaveUp { get; private set; }
        public double WaitedSeconds => waited;
        public double LimitSeconds => DependencyStarting(dependency) ? DependencyWaitSeconds : MaximumWaitSeconds;

        private object? save;
        public bool ForSave(object? current)
        {
            if (ReferenceEquals(save, current)) return false;
            Reset(); save = current;
            return true;
        }

        public bool Begin()
        {
            if (Holding || Released) return false;
            Holding = true; waited = 0;
            return true;
        }

        public void ObserveDependency(DonorReadReason reason) => dependency = reason;

        public static bool DependencyStarting(DonorReadReason reason) => DonorReads.Transient(reason);

        public bool Due => Holding && waited >= LimitSeconds;

        public void Charge(bool loading, double unscaledSeconds)
        {
            if (!Position.Finite(unscaledSeconds) || unscaledSeconds < 0) throw new ArgumentOutOfRangeException(nameof(unscaledSeconds));
            if (!Holding) return;
            if (loading) { afterLoading = true; return; }
            if (afterLoading) { afterLoading = false; return; }
            waited += unscaledSeconds;
        }

        public bool Release()
        {
            if (!Due) return false;
            DependencyGaveUp = DependencyStarting(dependency);
            Holding = false; Released = true;
            return true;
        }

        public bool Wait(bool loading, double unscaledSeconds)
        {
            Charge(loading, unscaledSeconds);
            return !loading && Release();
        }

        public bool Update(bool loading, double unscaledSeconds, bool pollDue, Action poll)
        {
            if (poll == null) throw new ArgumentNullException(nameof(poll));
            Charge(loading, unscaledSeconds);
            if (pollDue || !loading && Due) poll();
            return !loading && Release();
        }

        public void Initializing() => Holding = false;

        public void Reset() { Holding = Released = DependencyGaveUp = afterLoading = false; waited = 0; dependency = DonorReadReason.NotRead; }
    }

    public static class StartupDependencyStatus
    {
        public const string Waiting = "Waiting for RLO to finish starting its city population. The calendar is held so the saved city can resume. If RLO has not started after 120 seconds, a settings check follows.";

        public static string Text(DonorReadReason reason, string dependencyMessage, bool gaveUp)
            => StartupClockHold.DependencyStarting(reason) && !gaveUp ? Waiting
                : gaveUp ? "RLO did not start its city population within "
                    + StartupClockHold.DependencyWaitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " seconds; native time is released. " + dependencyMessage
                : dependencyMessage;
    }
}
