using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    internal static class ShoppingTrips
    {
        private readonly struct Want
        {
            internal Want(ShoppingProfile profile, int urgency, bool due, string lastVenue, bool inStore) { InStore = inStore; Profile = profile; Urgency = urgency; Due = due; LastVenue = lastVenue; }
            internal readonly ShoppingProfile Profile;
            internal readonly int Urgency;
            internal readonly bool Due;
            internal readonly string LastVenue;
            internal readonly bool InStore;
        }

        internal static bool SoonDue(NeedState need, int day)
        {
            var profile = ShoppingRules.For(need.Category);
            if (profile == null) return need.NextDueDay <= day;
            int lead = profile.PreferEveningOrWeekend ? 2 : (profile.Need.IntervalDays + 2) / 3;
            return need.NextDueDay - day <= lead;
        }

        internal static double Level(CitizenState person) => person.Wallet == null ? 0 : ShoppingRules.IncomeLevel(person.Wallet.BaseIncomeCents);

        internal static void EnsureNeeds(CitizenState person, ShoppingMarket market, int day, int seed, int householdSize = 1)
        {
            if (person.IsVisitor || person.Wallet == null) return;
            double level = Level(person);
            bool copied = false;
            foreach (var profile in ShoppingRules.Profiles)
                if (market.Sells(profile.Type) && person.Needs?.Find(profile.Type) == null && ShoppingRules.Takes(profile, person, level, seed, householdSize))
                {
                    if (!copied && person.Needs != null) { person.Needs = person.Needs.Copy(); copied = true; }
                    NeedModel.Ensure(person, profile.Need, day, seed);
                }
        }

        private static List<Want> Wants(CitizenState person, ShoppingMarket market, PlaceKind kind, int day, int seed, double level)
        {
            var wants = new List<Want>();
            var holiday = market.Holidays?.On(day);
            foreach (var profile in ShoppingRules.Profiles)
            {
                if (profile.Kind != kind || !market.Sells(profile.Type)) continue;
                bool departments = GrandShops.BuysInDepartments(profile, person.Identity.Id, seed);
                if (person.IsVisitor)
                {
                    double gain = market.DemandGain(profile.Type);
                    if (person.Wallet != null && ShoppingRules.VisitorWants(profile, person, level, gain, day, seed, ShoppingRules.PassingVisitorGain, holiday))
                    {
                        bool due = ShoppingRules.VisitorWants(profile, person, level, gain, day, seed, 1, holiday);
                        wants.Add(new Want(profile, 0, due, "", departments && due));
                    }
                    continue;
                }
                var need = person.Needs?.Find(profile.Type);
                bool festive = holiday != null && person.Wallet != null && HolidayRules.Wants(holiday, profile, person, level, day, seed);
                if (need != null && SoonDue(need, day)) wants.Add(new Want(profile, NeedModel.Urgency(need, day), festive || NeedModel.Due(need, day), need.LastVenue, departments && GrandShops.Ready(profile, need, day)));
                else if (festive) wants.Add(new Want(profile, 1, true, need?.LastVenue ?? "", departments));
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
            var holiday = market.Holidays?.On(day);
            int browsing = holiday != null && kind == PlaceKind.Shop ? HolidayRules.BrowsingMinutes : 0;
            places.TryGetValue(person.DayPlaceId, out var job);
            double leavesWork = work.HasValue ? work.Value.EndsAt + DayPlanner.LeavingMinutes(person, seed, day) : 0;
            double homeAgain = work.HasValue && job != null ? leavesWork + market.TravelMinutes(person, job.Position, home.Position) : 0;
            Dictionary<string, double>? fromHome = null, fromWork = null;
            double homeStation = person.Preferences.AllowTransit ? market.StationMetres(home.Position) : 0, workStation = -1;
            foreach (double start in Starts(person, day, seed, kind, routineFrom, work, tourist || holiday != null && !work.HasValue, wants[0].Profile, leavesWork))
            {
                bool afterWork = work.HasValue && job != null && start == leavesWork;
                if (work.HasValue && !afterWork && start >= work.Value.StartsAt && start < homeAgain) continue;
                var anchor = afterWork ? job! : home;
                if (afterWork && workStation < 0) workStation = person.Preferences.AllowTransit ? market.StationMetres(anchor.Position) : 0;
                double station = afterWork ? workStation : homeStation;
                var travel = afterWork ? fromWork ??= new Dictionary<string, double>(StringComparer.Ordinal) : fromHome ??= new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var want in wants)
                {
                    if (!want.Due) break;
                    if (start < day * 1440.0 + want.Profile.EarliestMinute || !Clear(planned, start, start + want.Profile.VisitMinutes + browsing)) continue;
                    double care = ShoppingRules.PriceCare(want.Profile, level, tourist, holiday);
                    double Ends(ShopView view)
                    {
                        if (!travel.TryGetValue(view.Place.Id, out double minutes)) travel.Add(view.Place.Id, minutes = market.TravelMinutes(person, anchor.Position, station, view));
                        return minutes > ShoppingMarket.LongestTravelMinutes ? double.PositiveInfinity : start + want.Profile.VisitMinutes + GrandShops.MinutesPerDepartment * InStore(wants, view) + browsing + minutes;
                    }
                    var first = market.Choose(want.Profile, anchor.Position, double.PositiveInfinity, care, want.LastVenue, person.Identity.Id, day, seed,
                        view => { double ends = Ends(view); return Clear(planned, start, ends) && OpenFor(view.Place, start, ends); },
                        view => GrandShops.OneStopPull * InStore(wants, view) + (maximumStops == 1 ? 0 : ShoppingMarket.CompanionPull * Companions(wants, view)), level, person);
                    if (first == null) continue;
                    var stops = new List<PlanItem> { Stop(first, start, Ends(first)) };
                    if (kind == PlaceKind.Shop) AddNearby(stops, first, want, wants, market, person, level, tourist, day, seed, planned, maximumStops);
                    return stops;
                }
            }
            return null;
        }

        private static void AddNearby(List<PlanItem> stops, ShopView first, Want primary, List<Want> wants, ShoppingMarket market, CitizenState person, double level, bool tourist,
            int day, int seed, IReadOnlyList<PlanItem> planned, int maximumStops)
        {
            var at = first;
            var visited = new List<ShopView> { first };
            var holiday = market.Holidays?.On(day);
            double reach = Math.Min(ShoppingRules.NearbyMetres, market.WalkMetresPerMinute * ShoppingRules.NearbyWalkMinutes);
            foreach (var want in wants)
            {
                if (stops.Count >= maximumStops) return;
                if (want.Profile.Type == primary.Profile.Type || visited.Exists(view => Covers(view, want))) continue;
                double start = stops[stops.Count - 1].EndsAt;
                var from = at.Place.Position;
                double Ends(ShopView view) => start + want.Profile.VisitMinutes + NearbyWalk(market, from, view.Place.Position);
                var next = market.Choose(want.Profile, from, reach, ShoppingRules.PriceCare(want.Profile, level, tourist, holiday), want.LastVenue, person.Identity.Id, day, seed,
                    view => { double ends = Ends(view); return Clear(planned, start, ends) && OpenFor(view.Place, start, ends); }, null, level, person);
                if (next == null) continue;
                visited.Add(next);
                stops.Add(Stop(next, start, Ends(next)));
                at = next;
            }
        }

        private static double NearbyWalk(ShoppingMarket market, Position from, Position to)
            => Math.Ceiling(Position.Distance(from, to) / market.WalkMetresPerMinute * 1.4);

        internal const double ElsewhereTravelMinutes = 90;

        internal static bool GoElsewhere(CitizenState person, ShoppingProfile profile, ShoppingMarket market, Place here, string lastVenue, double leaves, int seed)
        {
            var plan = person.Plan;
            if (plan == null || plan.Items.Count >= DayPlan.MaximumItems) return false;
            int left = -1;
            for (int i = 0; i < plan.Items.Count; i++)
                if (plan.StateOf(i) == PlanItemState.Active && plan.Items[i].VenueId == here.Id && plan.Items[i].EndsAt == person.ActivityUntilMinute
                    && (plan.Items[i].Kind == PlanItemKind.Need || plan.Items[i].Kind == PlanItemKind.Leisure)) left = i;
            if (left < 0 || leaves >= plan.Items[left].EndsAt) return false;
            double planned = plan.Items[left].EndsAt;
            var tried = new HashSet<string>(StringComparer.Ordinal) { here.Id };
            var later = new HashSet<int>();
            var others = new List<PlanItem>();
            double chain = planned;
            int following = -1;
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                if (plan.CauseOf(i) == PlanMissCause.Refused) tried.Add(item.VenueId);
                if (i == left || DayPlan.Terminal(plan.StateOf(i))) continue;
                if (i > left && item.Kind == PlanItemKind.Need && item.EarliestStart == chain) { if (following < 0) following = i; later.Add(i); chain = item.EndsAt; }
                else others.Add(item);
            }
            double Ends(ShopView view)
            {
                double minutes = market.TravelMinutes(person, here.Position, view.Place.Position);
                return minutes > ElsewhereTravelMinutes ? double.PositiveInfinity : Math.Max(leaves + minutes + profile.VisitMinutes, later.Count > 0 ? planned : 0);
            }
            double Detour(ShopView view)
            {
                var next = following < 0 ? null : market.Find(plan.Items[following].VenueId);
                return next == null ? 0 : Math.Max(0, market.TravelMinutes(person, view.Place.Position, next.Place.Position) - NearbyWalk(market, here.Position, next.Place.Position));
            }
            bool Fits(ShopView view)
            {
                double ends = Ends(view), delay = ends - planned, late = delay + Detour(view);
                if (tried.Contains(view.Place.Id) || !OpenFor(view.Place, leaves, ends) || !Clear(others, leaves, later.Count > 0 ? chain + late : ends)) return false;
                foreach (int i in later)
                {
                    var next = market.Find(plan.Items[i].VenueId);
                    if (next == null || !OpenFor(next.Place, plan.Items[i].EarliestStart + (i == following ? delay : late), plan.Items[i].EndsAt + late)) return false;
                }
                return true;
            }
            var choice = market.Choose(profile, here.Position, double.PositiveInfinity, ShoppingRules.PriceCare(profile, Level(person), CitySpending.Tourist(person), market.Holidays?.On(plan.Day)), lastVenue,
                person.Identity.Id, plan.Day, seed, Fits, null, Level(person), person);
            if (choice == null) return false;
            double until = Ends(choice), shift = until - planned, late = shift + Detour(choice);
            var items = new List<PlanItem>(plan.Items.Count + 1);
            var marks = new List<byte>(plan.Items.Count + 1);
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                byte mark = (byte)((int)plan.StateOf(i) | (int)plan.CauseOf(i) << 4);
                if (i == left)
                {
                    items.Add(new PlanItem(item.Kind, item.Activity, item.VenueId, item.EarliestStart, Math.Min(item.LatestStart, leaves), leaves, item.Priority));
                    marks.Add((byte)((int)PlanItemState.Missed | (int)PlanMissCause.Refused << 4));
                    items.Add(Stop(choice, leaves, until)); marks.Add((byte)PlanItemState.Pending);
                    continue;
                }
                items.Add(later.Contains(i) ? new PlanItem(item.Kind, item.Activity, item.VenueId, item.EarliestStart + (i == following ? shift : late), item.LatestStart + late, item.EndsAt + late, item.Priority) : item);
                marks.Add(mark);
            }
            person.Plan = plan.WithItems(plan.WorkplaceId, items.ToArray(), marks.ToArray(), plan.NextWork);
            person.ActivityUntilMinute = person.NextEventMinute = leaves;
            return true;
        }

        private static int Companions(List<Want> wants, ShopView view)
        {
            int count = 0, mask = view.NearbyTypesMask, own = 1 << view.Profile.Index;
            for (int i = 0; i < wants.Count; i++)
            {
                int bit = 1 << wants[i].Profile.Index;
                if (bit != own && (mask & bit) != 0 && !Covers(view, wants[i])) count++;
            }
            return Math.Min(ShoppingRules.MaximumStops - 1, count);
        }

        private static bool Covers(ShopView view, Want want) => (view.StoreMask & 1 << want.Profile.Index) != 0 && (want.InStore || view.MainType == want.Profile.Index);

        private static int InStore(List<Want> wants, ShopView view)
        {
            if (view.StoreMask == 1 << view.Profile.Index) return 0;
            int count = 0;
            for (int i = 0; i < wants.Count; i++) if (wants[i].Profile.Index != view.Profile.Index && Covers(view, wants[i])) count++;
            return count;
        }

        private static readonly int[] EveningStarts = { 1140, 1200, 1080, 1260, 1320 };

        private static PlanItem Stop(ShopView view, double start, double ends) => view.Place.Kind == PlaceKind.Leisure
            ? new PlanItem(PlanItemKind.Leisure, Activity.Leisure, view.Place.Id, start, ends, ends, PlanPriority.Optional)
            : new PlanItem(PlanItemKind.Need, Activity.Shop, view.Place.Id, start, ends, ends, PlanPriority.Optional);

        private static IEnumerable<double> Starts(CitizenState person, int day, int seed, PlaceKind kind, double routineFrom, WorkWindow? work, bool tourist, ShoppingProfile first, double leavesWork)
        {
            double midnight = day * 1440.0;
            int own = DayPlanner.OwnMinutes(person, seed, day);
            if (first.Show) yield return midnight + ShoppingRules.ShowStart(first, person.Identity.Id, day, seed);
            if (first.PreferEveningOrWeekend && !DayPlanner.Weekend(day) && !tourist)
            {
                if (work.HasValue && leavesWork >= midnight + 1020) yield return leavesWork;
                for (double start = midnight + 1020 + own; start <= midnight + 1200; start += 30) yield return start;
                if (work.HasValue && leavesWork < midnight + 1020) yield return leavesWork;
                if (routineFrom >= midnight + 1020) yield return routineFrom;
                for (double start = midnight + 600 + own; start < midnight + 1020; start += 30) yield return start;
                yield break;
            }
            if (work.HasValue) yield return leavesWork;
            if (tourist && kind == PlaceKind.Shop) yield return midnight + 660 + Math.Floor(ShoppingRules.Uniform(seed, person.Identity.Id, "start", "tourist", day) * 300);
            else if (routineFrom > 0) yield return routineFrom;
            if (kind == PlaceKind.Leisure)
                foreach (int evening in EveningStarts) yield return midnight + evening + own;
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
