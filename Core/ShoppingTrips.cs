using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    internal static class ShoppingTrips
    {
        private readonly struct Want
        {
            internal Want(ShoppingProfile profile, int urgency, bool due, string lastVenue) { Profile = profile; Urgency = urgency; Due = due; LastVenue = lastVenue; }
            internal readonly ShoppingProfile Profile;
            internal readonly int Urgency;
            internal readonly bool Due;
            internal readonly string LastVenue;
        }

        internal static bool SoonDue(NeedState need, int day) => need.NextDueDay - day <= (NeedInterval(need) + 2) / 3;
        private static int NeedInterval(NeedState need) => ShoppingRules.For(need.Category)?.Need.IntervalDays ?? 0;

        internal static double Level(CitizenState person) => person.Wallet == null ? 0 : ShoppingRules.IncomeLevel(person.Wallet.BaseIncomeCents);

        internal static void EnsureNeeds(CitizenState person, ShoppingMarket market, int day, int seed)
        {
            if (person.IsVisitor || person.Wallet == null) return;
            double level = Level(person);
            foreach (var profile in ShoppingRules.Profiles)
                if (market.Sells(profile.Type) && person.Needs?.Find(profile.Type) == null && ShoppingRules.Takes(profile, person, level, seed))
                    NeedModel.Ensure(person, profile.Need, day, seed);
        }

        private static List<Want> Wants(CitizenState person, ShoppingMarket market, PlaceKind kind, int day, int seed, double level)
        {
            var wants = new List<Want>();
            foreach (var profile in ShoppingRules.Profiles)
            {
                if (profile.Kind != kind || !market.Sells(profile.Type)) continue;
                if (person.IsVisitor)
                {
                    double gain = market.DemandGain(profile.Type);
                    if (person.Wallet != null && ShoppingRules.VisitorWants(profile, person, level, gain, day, seed, ShoppingRules.PassingVisitorGain))
                        wants.Add(new Want(profile, 0, ShoppingRules.VisitorWants(profile, person, level, gain, day, seed), ""));
                    continue;
                }
                var need = person.Needs?.Find(profile.Type);
                if (need != null && SoonDue(need, day)) wants.Add(new Want(profile, NeedModel.Urgency(need, day), NeedModel.Due(need, day), need.LastVenue));
            }
            wants.Sort((a, b) => a.Due != b.Due ? b.Due.CompareTo(a.Due) : a.Urgency != b.Urgency ? b.Urgency.CompareTo(a.Urgency) : string.CompareOrdinal(a.Profile.Type, b.Profile.Type));
            return wants;
        }

        internal static List<PlanItem>? Plan(CitizenState person, int day, int seed, ShoppingMarket market, Place home, IReadOnlyDictionary<string, Place> places,
            PlaceKind kind, double routineFrom, WorkWindow? work, IReadOnlyList<PlanItem> planned, int maximumStops)
        {
            if (maximumStops < 1) return null;
            double level = Level(person);
            var wants = Wants(person, market, kind, day, seed, level);
            if (wants.Count == 0 || !wants[0].Due) return null;
            bool tourist = CitySpending.Tourist(person);
            places.TryGetValue(person.DayPlaceId, out var job);
            double leavesWork = work.HasValue ? work.Value.EndsAt + DayPlanner.LeavingMinutes(person, seed, day) : 0;
            double homeAgain = work.HasValue && job != null ? leavesWork + market.TravelMinutes(person, job.Position, home.Position) : 0;
            var fromHome = new Dictionary<string, double>(StringComparer.Ordinal);
            var fromWork = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (double start in Starts(person, day, seed, kind, routineFrom, work, tourist, wants[0].Profile, leavesWork))
            {
                bool afterWork = work.HasValue && job != null && start == leavesWork;
                if (work.HasValue && !afterWork && start >= work.Value.StartsAt && start < homeAgain) continue;
                var anchor = afterWork ? job! : home;
                var travel = afterWork ? fromWork : fromHome;
                foreach (var want in wants)
                {
                    if (!want.Due) break;
                    if (start < day * 1440.0 + want.Profile.EarliestMinute) continue;
                    double care = ShoppingRules.PriceCare(want.Profile, level, tourist);
                    double Ends(ShopView view)
                    {
                        if (!travel.TryGetValue(view.Place.Id, out double minutes)) travel.Add(view.Place.Id, minutes = market.TravelMinutes(person, anchor.Position, view.Place.Position));
                        return minutes > ShoppingMarket.LongestTravelMinutes ? double.PositiveInfinity : start + want.Profile.VisitMinutes + minutes;
                    }
                    var first = market.Choose(want.Profile, anchor.Position, double.PositiveInfinity, care, want.LastVenue, person.Identity.Id, day, seed,
                        view => Clear(planned, start, Ends(view)) && OpenFor(view.Place, start, Ends(view)),
                        maximumStops == 1 ? null : (Func<ShopView, int>)(view => Companions(market, wants, view)));
                    if (first == null) continue;
                    var stops = new List<PlanItem> { Stop(first, start, Ends(first)) };
                    if (kind == PlaceKind.Shop) AddNearby(stops, first, want, wants, market, person.Identity.Id, level, tourist, day, seed, planned, maximumStops);
                    return stops;
                }
            }
            return null;
        }

        private static void AddNearby(List<PlanItem> stops, ShopView first, Want primary, List<Want> wants, ShoppingMarket market, string personId, double level, bool tourist,
            int day, int seed, IReadOnlyList<PlanItem> planned, int maximumStops)
        {
            var at = first;
            double reach = Math.Min(ShoppingRules.NearbyMetres, market.WalkMetresPerMinute * ShoppingRules.NearbyWalkMinutes);
            foreach (var want in wants)
            {
                if (stops.Count >= maximumStops) return;
                if (want.Profile.Type == primary.Profile.Type) continue;
                double start = stops[stops.Count - 1].EndsAt;
                var from = at.Place.Position;
                double Ends(ShopView view) => start + want.Profile.VisitMinutes + Math.Ceiling(Position.Distance(from, view.Place.Position) / market.WalkMetresPerMinute * 1.4);
                var next = market.Choose(want.Profile, from, reach, ShoppingRules.PriceCare(want.Profile, level, tourist), want.LastVenue, personId, day, seed,
                    view => Clear(planned, start, Ends(view)) && OpenFor(view.Place, start, Ends(view)));
                if (next == null) continue;
                stops.Add(Stop(next, start, Ends(next)));
                at = next;
            }
        }

        private static int Companions(ShoppingMarket market, List<Want> wants, ShopView view)
        {
            int count = 0;
            foreach (var want in wants)
                if (want.Profile.Type != view.Profile.Type && market.AnyNear(want.Profile.Type, view.Place.Position, ShoppingRules.NearbyMetres)) count++;
            return Math.Min(ShoppingRules.MaximumStops - 1, count);
        }

        private static PlanItem Stop(ShopView view, double start, double ends) => view.Place.Kind == PlaceKind.Leisure
            ? new PlanItem(PlanItemKind.Leisure, Activity.Leisure, view.Place.Id, start, ends, ends, PlanPriority.Optional)
            : new PlanItem(PlanItemKind.Need, Activity.Shop, view.Place.Id, start, ends, ends, PlanPriority.Optional);

        private static IEnumerable<double> Starts(CitizenState person, int day, int seed, PlaceKind kind, double routineFrom, WorkWindow? work, bool tourist, ShoppingProfile first, double leavesWork)
        {
            double midnight = day * 1440.0;
            int own = DayPlanner.OwnMinutes(person, seed, day);
            if (first.Show) yield return midnight + ShoppingRules.ShowStart(first, person.Identity.Id, day, seed);
            if (work.HasValue) yield return leavesWork;
            if (tourist && kind == PlaceKind.Shop) yield return midnight + 660 + Math.Floor(ShoppingRules.Uniform(seed, person.Identity.Id, "start", "tourist", day) * 300);
            else if (routineFrom > 0) yield return routineFrom;
            if (kind == PlaceKind.Leisure)
                foreach (int evening in new[] { 1140, 1200, 1080, 1260, 1320 }) yield return midnight + evening + own;
            for (double start = midnight + 600 + own; start <= midnight + 1200; start += 30) yield return start;
        }

        private static bool Clear(IReadOnlyList<PlanItem> planned, double start, double ends)
        {
            for (int i = 0; i < planned.Count; i++)
            {
                var item = planned[i];
                if (item.Kind == PlanItemKind.Meal) continue;
                double before = item.Priority == PlanPriority.Fixed ? DayPlanner.WorkTravelAllowance : 15;
                if (start < item.EndsAt && ends > item.EarliestStart - before) return false;
            }
            return true;
        }

        private static bool OpenFor(Place place, double from, double until)
        {
            if (double.IsPositiveInfinity(until)) return false;
            var close = DailyRoutine.NextClose(place, from);
            return close.HasValue && close.Value >= until;
        }
    }
}
