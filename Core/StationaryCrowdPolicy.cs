using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum StationarySpawnKind : byte { Ordinary, Homeless, StreetPerformer }

    public readonly struct StationaryCrowdClearResult
    {
        public StationaryCrowdClearResult(int cleared, int inView, int extraZones)
        {
            Cleared = cleared;
            InView = inView;
            ExtraZones = extraZones;
        }

        public int Cleared { get; }
        public int InView { get; }
        public int ExtraZones { get; }
    }

    public static class StationaryCrowdPolicy
    {
        public static bool AllowsSpawn(StationarySpawnKind kind, bool overruling)
            => !overruling || kind == StationarySpawnKind.StreetPerformer;

        public static StationaryCrowdClearResult ClearAll<TZone>(
            IEnumerable<TZone?>? registeredZones,
            IEnumerable<TZone?>? sceneZones,
            Func<TZone, bool> isAlive,
            Func<TZone, bool> isVisible,
            Action<TZone> clearZone,
            Action<TZone> resetVisible)
            where TZone : class
        {
            if (isAlive == null) throw new ArgumentNullException(nameof(isAlive));
            if (isVisible == null) throw new ArgumentNullException(nameof(isVisible));
            if (clearZone == null) throw new ArgumentNullException(nameof(clearZone));
            if (resetVisible == null) throw new ArgumentNullException(nameof(resetVisible));

            var seen = new HashSet<TZone>();
            int cleared = 0, inView = 0, extra = 0;

            void Process(IEnumerable<TZone?>? source, bool countExtra)
            {
                if (source == null) return;
                foreach (var zone in source)
                {
                    if (zone == null || !isAlive(zone) || !seen.Add(zone)) continue;
                    if (isVisible(zone)) inView++;
                    clearZone(zone);
                    resetVisible(zone);
                    cleared++;
                    if (countExtra) extra++;
                }
            }

            Process(registeredZones, countExtra: false);
            Process(sceneZones, countExtra: true);
            return new StationaryCrowdClearResult(cleared, inView, extra);
        }
    }
}
