using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class FirstRoutines
    {
        public const int DefaultSpreadMinutes = 60;
        public const int MaximumSpreadMinutes = 120;
        public const double CautiousDetour = 1.5, CautiousMarginMinutes = 60, ShortSpreadMinutes = 30, ShortestSpreadMinutes = 10;
        public const double MaximumActivityShare = .25;

        internal static bool Untouched(CitizenState person, double minute) => person.JoinedMinute == minute && person.NextEventMinute == minute
            && person.ActivityUntilMinute == minute && person.Plan == null && person.CompletedJourneys == 0 && person.RecentVisits.Count == 0
            && person.CommutePreparation.PlaceId.Length == 0 && ResidentLifecycle.IsSafelyHome(person);

        internal static double StartsAt(CitizenState person, int seed, double minute, double spreadMinutes, double walkingMetresPerMinute,
            double clockRate, IReadOnlyDictionary<string, Place> places, IReadOnlyList<Place> portals)
        {
            double limit = Limit(person, seed, minute, spreadMinutes, walkingMetresPerMinute, clockRate, places, portals);
            var slot = DailyRoutine.At(person, seed, minute, places);
            limit = Math.Max(limit, Math.Min(Math.Min(spreadMinutes, ShortestSpreadMinutes), (slot.EndsAt - minute) * MaximumActivityShare));
            if (!(limit > 0)) return minute;
            return minute + limit * (StableRandom.Hash(person.Identity.Id, ":first-routine", seed) / (uint.MaxValue + 1.0));
        }

        private static double Limit(CitizenState person, int seed, double minute, double spread, double walking, double clockRate,
            IReadOnlyDictionary<string, Place> places, IReadOnlyList<Place> portals)
        {
            var slot = DailyRoutine.At(person, seed, minute, places);
            double limit = Math.Min(spread, (slot.EndsAt - minute) * (slot.Activity == Activity.Home ? 1 : MaximumActivityShare));
            if (slot.Activity == Activity.Work || slot.Activity == Activity.Study)
                return Math.Min(Math.Min(limit, BeforeOvernightPlanEnds(person, seed, minute, places)),
                    BeforeShiftEnds(person, places[slot.PlaceId], slot.EndsAt - minute, walking, clockRate, places));
            var next = DailyRoutine.NextWork(person, seed, minute, places);
            if (!next.HasValue || next.Value.PlaceId == person.HomeId) return limit;
            var work = places[next.Value.PlaceId];
            double available = next.Value.StartsAt - minute, left = next.Value.EndsAt - minute;
            if (available >= FastestMinutes(person.Preferences, places[person.HomeId].Position, work.Position, walking, clockRate, portals))
                return Math.Min(limit, Math.Max(Math.Min(ShortSpreadMinutes, available * MaximumActivityShare), Math.Max(DailyRoutine.CommutePreparationAt(person, seed, next.Value, 0) - minute,
                    BeforeShiftStarts(person, slot.Activity, available, walking, Position.Distance(places[person.HomeId].Position, work.Position), clockRate))));
            return Math.Min(slot.Activity == Activity.Home ? Math.Min(spread, left * MaximumActivityShare) : limit,
                BeforeShiftEnds(person, work, left, walking, clockRate, places));
        }

        private static double BeforeOvernightPlanEnds(CitizenState person, int seed, double minute, IReadOnlyDictionary<string, Place> places)
        {
            double left = Math.Floor(minute / 1440) * 1440 + DayPlanner.DayBoundaryMinute - minute;
            if (left <= 0 || minute < 1440) return double.PositiveInfinity;
            var yesterday = DailyRoutine.WorkOnDay(person, seed, minute - 1440, places);
            return yesterday.HasValue && yesterday.Value.EndsAt > minute ? left : double.PositiveInfinity;
        }

        private static double BeforeShiftStarts(CitizenState person, Activity activity, double available, double walking, double metres, double clockRate)
        {
            double walked = person.Preferences.WalkingToleranceMetres, longest = walked / walking;
            if (person.Preferences.OwnsCar || person.Preferences.AllowTransit)
            {
                if (activity != Activity.Home) return 0;
                longest += CautiousDetour * (metres + walked) / Ride(walking, clockRate);
            }
            else if (activity != Activity.Home) longest *= 3;
            return available - longest - CautiousMarginMinutes;
        }

        private static double BeforeShiftEnds(CitizenState person, Place work, double left, double walking, double clockRate, IReadOnlyDictionary<string, Place> places)
        {
            double walked = person.Preferences.WalkingToleranceMetres, longest = walked / walking;
            if (person.Preferences.OwnsCar || person.Preferences.AllowTransit)
            {
                double metres = Position.Distance(places[person.HomeId].Position, work.Position);
                longest = Math.Max(CautiousDetour * metres / walking, longest + CautiousDetour * (metres + walked) / Ride(walking, clockRate));
            }
            return left - longest - CautiousMarginMinutes;
        }

        private static double Ride(double walking, double clockRate) => Math.Max(TravelTiming.SubwayMetresPerScaledSecond / clockRate, walking);

        internal static double FastestMinutes(TravelPreferences preferences, Position from, Position to, double walking, double clockRate,
            IReadOnlyList<Place> portals)
            => FastestMinutes(preferences, from, to, walking, clockRate,
                portals.Count == 0 || !preferences.AllowTransit ? 0 : Nearest(from, portals) + Nearest(to, portals));

        internal static double FastestMinutes(TravelPreferences preferences, Position from, Position to, double walking, double clockRate, double access)
        {
            double metres = Position.Distance(from, to), fastest = metres / walking;
            if (preferences.OwnsCar)
                fastest = Math.Min(fastest, TransportComposition.ModeLowerBound(TravelMode.Car, from, to, preferences, "", walking, gameMinutesPerScaledSecond: clockRate));
            if (preferences.AllowTransit)
                fastest = Math.Min(fastest, TransportComposition.SubwayWaitMinutes + access / walking + Math.Max(0, metres - access) / Ride(walking, clockRate));
            return fastest;
        }

        internal static double Nearest(Position from, IReadOnlyList<Place> portals)
        {
            double nearest = double.PositiveInfinity;
            for (int i = 0; i < portals.Count; i++) nearest = Math.Min(nearest, Position.Distance(from, portals[i].Position));
            return nearest;
        }
    }

    public sealed partial class CitySimulator
    {
        private double firstRoutineSpread;
        private List<Place>? firstRoutinePortals;
        public double FirstRoutineSpreadMinutes => firstRoutineSpread;
        public int FirstRoutinesSpread { get; private set; }

        public void AttachFirstRoutineSpread(double minutes)
        {
            if (!Position.Finite(minutes) || minutes < 0 || minutes > FirstRoutines.MaximumSpreadMinutes) throw new ArgumentOutOfRangeException(nameof(minutes));
            if (pending != null) throw new InvalidOperationException("A citizen event is in flight.");
            firstRoutineSpread = minutes; firstRoutinePortals = null;
            SpreadQueued(State.Citizens); SpreadQueued(State.VisitorRoutines);
        }

        internal void SpreadQueued(IEnumerable<CitizenState> people)
        {
            foreach (var person in people)
            {
                var item = citizenEvents[person.Identity.Id];
                if (!SpreadFirstRoutine(person)) continue;
                due.Remove(item); item.Minute = person.NextEventMinute;
                if (!due.Add(item)) throw new InvalidOperationException("Duplicate citizen event.");
            }
        }

        private bool SpreadFirstRoutine(CitizenState person)
        {
            if (firstRoutineSpread <= 0 || !(routes is IFoodWalkingPace pace) || !(pace.WalkingMetresPerMinute > 0)
                || !FirstRoutines.Untouched(person, State.Minute)) return false;
            if (firstRoutinePortals == null)
            {
                firstRoutinePortals = new List<Place>(State.Portals.Count);
                foreach (string portal in State.Portals) firstRoutinePortals.Add(places[portal]);
            }
            double at = FirstRoutines.StartsAt(person, State.Seed, State.Minute, firstRoutineSpread, pace.WalkingMetresPerMinute,
                State.TravelClockRate, places, firstRoutinePortals);
            if (at <= State.Minute) return false;
            person.NextEventMinute = at;
            if (person.Visitor != null) VisitorSchedules.Sync(person.Visitor);
            FirstRoutinesSpread++;
            return true;
        }
    }
}
