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

        public bool Active => save != null;
        public int Attempts { get; private set; }
        public string Refusal { get; private set; } = "";
        public double FirstRefusedAt { get; private set; }

        public bool ForSave(object? current) => save != null && ReferenceEquals(save, current);

        public string SavedKey => savedKey;

        public bool Refused(object current, string expectedKey, double now, string refusal)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (!Position.Finite(now)) throw new ArgumentOutOfRangeException(nameof(now));
            if (string.IsNullOrEmpty(expectedKey)) return false;
            if (!ReferenceEquals(save, current))
            {
                save = current; Attempts = 0; FirstRefusedAt = now; deadline = now + WindowSeconds;
            }
            savedKey = expectedKey;
            Refusal = refusal ?? "";
            Attempts++;
            return Attempts < MaximumAttempts && now < deadline;
        }

        public PopulationKeyRetryDecision Decide(object? current, string? liveKey, double now)
        {
            if (save == null) return PopulationKeyRetryDecision.Start;
            if (!ReferenceEquals(save, current)) { Reset(); return PopulationKeyRetryDecision.Start; }
            if (!(now < deadline)) return PopulationKeyRetryDecision.Refuse;
            return string.Equals(liveKey, savedKey, StringComparison.Ordinal) ? PopulationKeyRetryDecision.Start : PopulationKeyRetryDecision.Wait;
        }

        public void Reset()
        {
            save = null; savedKey = ""; Refusal = ""; Attempts = 0; deadline = FirstRefusedAt = 0;
        }
    }
}
