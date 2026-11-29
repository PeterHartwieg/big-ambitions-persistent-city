using System;

namespace PersistentCity.Core
{
    public enum PopulationKeyRetryDecision { Start, Wait, Refuse }

    public sealed class PopulationKeyRetry
    {
        public const double WindowSeconds = StartupClockHold.MaximumWaitSeconds;
        public const int MaximumAttempts = 4;

        private object? save;
        private string savedKey = "";
        private double deadline;
        private bool waitedForDependency;

        public bool Active => save != null;
        public int Attempts { get; private set; }
        public string Refusal { get; private set; } = "";
        public double FirstRefusedAt { get; private set; }

        public bool ForSave(object? current) => save != null && ReferenceEquals(save, current);

        public string SavedKey => savedKey;
        public CityState? Expected { get; private set; }
        public bool Provisional { get; private set; }

        public bool Refused(object current, string expectedKey, double now, string refusal, CityState? expected = null, bool provisional = false, bool dependencyStarting = false)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (!Position.Finite(now)) throw new ArgumentOutOfRangeException(nameof(now));
            if (string.IsNullOrEmpty(expectedKey)) return false;
            if (!ReferenceEquals(save, current))
            {
                save = current; Attempts = 0; FirstRefusedAt = now; deadline = now + WindowSeconds; waitedForDependency = false;
            }
            if (dependencyStarting) waitedForDependency = true;
            savedKey = expectedKey;
            Expected = expected;
            Provisional = provisional;
            Refusal = refusal ?? "";
            Attempts++;
            bool window = now < deadline || dependencyStarting && now < FirstRefusedAt + StartupClockHold.DependencyWaitSeconds;
            return Attempts < MaximumAttempts && window;
        }

        public PopulationKeyRetryDecision Decide(object? current, string? liveKey, double now, bool dependencyStarting = false)
        {
            if (save == null) return PopulationKeyRetryDecision.Start;
            if (!ReferenceEquals(save, current)) { Reset(); return PopulationKeyRetryDecision.Start; }
            bool dependencyWindow = now < FirstRefusedAt + StartupClockHold.DependencyWaitSeconds;
            if (dependencyStarting)
            {
                if (!dependencyWindow) return PopulationKeyRetryDecision.Refuse;
                waitedForDependency = true;
                return PopulationKeyRetryDecision.Wait;
            }
            bool start = Provisional ? !string.IsNullOrEmpty(liveKey) : string.Equals(liveKey, savedKey, StringComparison.Ordinal);
            bool afterDependency = waitedForDependency; waitedForDependency = false;
            if (start && afterDependency && dependencyWindow) return PopulationKeyRetryDecision.Start;
            if (!(now < deadline)) return PopulationKeyRetryDecision.Refuse;
            return start ? PopulationKeyRetryDecision.Start : PopulationKeyRetryDecision.Wait;
        }

        public string AttemptField(bool deadline)
            => "attempt=" + (deadline ? Attempts : Attempts + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public void Reset()
        {
            save = null; savedKey = ""; Refusal = ""; Expected = null; Provisional = false; Attempts = 0; deadline = FirstRefusedAt = 0; waitedForDependency = false;
        }
    }
}
