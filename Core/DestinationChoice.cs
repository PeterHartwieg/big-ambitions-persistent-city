using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class DestinationChoice
    {
        public static IReadOnlyList<Place> Shortlist(IEnumerable<Place> places, Place origin, PlaceKind kind,
            string choiceKey, int seed, int maximum = 8)
        {
            if (maximum < 1 || maximum > 16) throw new ArgumentOutOfRangeException(nameof(maximum));
            uint key = KeyState(choiceKey, seed);
            var ranked = new List<(Place Place, double Score)>(maximum + 1);
            foreach (var place in places) Rank(place, origin, kind, key, ranked, maximum);
            var shortlist = new Place[ranked.Count];
            for (int i = 0; i < shortlist.Length; i++) shortlist[i] = ranked[i].Place;
            return shortlist;
        }

        internal static void Shortlist(List<Place> places, Place origin, PlaceKind kind,
            string choiceKey, int seed, List<(Place Place, double Score)> ranked, int maximum = 8)
            => Shortlist(places, origin, kind, StableRandom.Append(StableRandom.Begin(seed), choiceKey ?? ""), ranked, maximum);
        internal static void Shortlist(List<Place> places, Place origin, PlaceKind kind,
            uint choiceKeyState, List<(Place Place, double Score)> ranked, int maximum = 8)
        {
            if (maximum < 1 || maximum > 16) throw new ArgumentOutOfRangeException(nameof(maximum));
            uint key = StableRandom.Append(choiceKeyState, ':');
            ranked.Clear();
            for (int i = 0; i < places.Count; i++) Rank(places[i], origin, kind, key, ranked, maximum);
        }

        private static void Rank(Place place, Place origin, PlaceKind kind, uint key, List<(Place Place, double Score)> ranked, int maximum)
        {
            if (place.Kind != kind || place.Capacity <= 0) return;
            if (kind == PlaceKind.Shop && StoreManagers.RestrictedFromOrdinaryShop(place.BusinessType)) return;
            double attraction = Position.Finite(place.AttractionWeight) ? Math.Max(.05, Math.Min(20, place.AttractionWeight)) : 1;
            double traffic = place.NativeTrafficIndex < 0 ? 1 : 1 + Math.Min(100, place.NativeTrafficIndex) / 100.0;
            double distance = Position.Distance(origin.Position, place.Position) / 250.0;
            double uniform = (StableRandom.Finish(StableRandom.Append(key, place.Id)) + 1.0) / (uint.MaxValue + 2.0);
            double score = -Math.Log(uniform) * (1 + distance) * (1 + distance) / (attraction * traffic);
            int index = 0;
            while (index < ranked.Count && (score > ranked[index].Score
                || (score == ranked[index].Score && StringComparer.Ordinal.Compare(place.Id, ranked[index].Place.Id) >= 0))) index++;
            if (index >= maximum) return;
            ranked.Insert(index, (place, score));
            if (ranked.Count > maximum) ranked.RemoveAt(maximum);
        }

        public static string Choose(IEnumerable<Place> places, Place origin, PlaceKind kind,
            string choiceKey, int seed, Func<Place, bool>? eligible = null)
        {
            uint key = KeyState(choiceKey, seed);
            string best = "";
            double bestScore = double.PositiveInfinity;
            foreach (var place in places)
            {
                if (place.Kind != kind || place.Capacity <= 0) continue;
                if (kind == PlaceKind.Shop && StoreManagers.RestrictedFromOrdinaryShop(place.BusinessType)) continue;
                if (eligible != null && !eligible(place)) continue;
                Consider(place, origin, key, ref best, ref bestScore);
            }
            return best;
        }

        internal static string Choose(IReadOnlyList<Place> places, Place origin, PlaceKind kind, string choiceKey, int seed, VisitorGroup group)
        {
            uint key = KeyState(choiceKey, seed);
            string best = "";
            double bestScore = double.PositiveInfinity;
            for (int i = 0; i < places.Count; i++)
            {
                var place = places[i];
                if (place.Kind == kind && place.Capacity > 0 && !(kind == PlaceKind.Shop && StoreManagers.RestrictedFromOrdinaryShop(place.BusinessType)))
                    Consider(place, origin, key, ref best, ref bestScore, group.Weight(place.BusinessType));
            }
            return best;
        }

        internal static string Choose(IReadOnlyList<Place> places, Place origin, PlaceKind kind, uint key)
        {
            string best = "";
            double bestScore = double.PositiveInfinity;
            for (int i = 0; i < places.Count; i++)
            {
                var place = places[i];
                if (place.Kind == kind && place.Capacity > 0) Consider(place, origin, key, ref best, ref bestScore);
            }
            return best;
        }

        private static void Consider(Place place, Place origin, uint key, ref string best, ref double bestScore, double leaning = 1)
        {
            double attraction = Position.Finite(place.AttractionWeight) ? Math.Max(0.05, Math.Min(20, place.AttractionWeight)) : 1;
            double traffic = place.NativeTrafficIndex < 0 ? 1 : 1 + Math.Min(100, place.NativeTrafficIndex) / 100.0;
            double distance = Position.Distance(origin.Position, place.Position) / 1200.0;
            double weight = attraction * traffic * leaning / ((1 + distance) * (1 + distance));
            double uniform = (StableRandom.Finish(StableRandom.Append(key, place.Id)) + 1.0) / (uint.MaxValue + 2.0);
            double score = -Math.Log(uniform) / weight;
            if (score < bestScore || (score == bestScore && StringComparer.Ordinal.Compare(place.Id, best) < 0))
            { bestScore = score; best = place.Id; }
        }

        internal static uint KeyState(string? choiceKey, int seed)
            => StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed), choiceKey ?? ""), ':');
    }
}
