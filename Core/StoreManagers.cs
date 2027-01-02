using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum StoreManagerErrandKind { None, WholesalerRestock, FixtureRun, BankErrand, OfficeSupplyRun }

    public static class StoreManagers
    {
        public const string Wholesaler = "ba:businesstype_wholesaler";
        public const string ImportExport = "ba:businesstype_importexport";
        public const string Warehouse = "ba:businesstype_warehouse";
        public const string FurnitureStore = "ba:businesstype_furniturestore";
        public const string ApplianceStore = "ba:businesstype_appliancestore";
        public const string Bank = "ba:businesstype_bank";
        public const string OfficeSupplyStore = "ba:businesstype_officesupplystore";
        public const string Clinic = "ba:businesstype_clinic";
        public const string TravelAgency = "ba:businesstype_travelagency";
        public const string Toys = "ba:businesstype_toys";
        public const string Casino = "ba:businesstype_casino";

        public const int RestockPercent = 28;
        public const int FixturePercent = 5;
        public const int BankPercent = 8;
        public const int OfficeSupplyPercent = 6;
        public const double EarliestOffsetMinutes = 90;
        public const double OffsetSpreadMinutes = 180;
        public const double ReturnMarginMinutes = 60;
        public const int RestockVisitMinutes = 25;
        public const int FixtureVisitMinutes = 30;
        public const int BankVisitMinutes = 15;
        public const int OfficeSupplyVisitMinutes = 20;

        private static readonly HashSet<string> NonStoreManagerWorkplaces = new HashSet<string>(StringComparer.Ordinal)
        {
            "", WorkSchedules.School, "ba:businesstype_irs", "ba:businesstype_clinic",
        };

        private static readonly HashSet<string> WholesalerTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            ImportExport, Wholesaler,
        };

        private static readonly HashSet<string> FixtureTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            FurnitureStore, ApplianceStore,
        };

        public static bool IsWholesalerType(string? type) => type != null && WholesalerTypes.Contains(type);

        public static bool IsFixtureType(string? type) => type != null && FixtureTypes.Contains(type);

        public static bool IsErrandDestinationType(string? type)
            => type != null && (WholesalerTypes.Contains(type) || FixtureTypes.Contains(type)
                || type == Bank || type == OfficeSupplyStore);

        public static bool RestrictedFromOrdinaryShop(string? type)
            => type != null && (WholesalerTypes.Contains(type) || FixtureTypes.Contains(type));

        public static bool EligibleWorkplace(Place? place)
            => place != null && place.Kind == PlaceKind.Work
                && !string.IsNullOrEmpty(place.BusinessType)
                && !NonStoreManagerWorkplaces.Contains(place.BusinessType);

        public static bool EligibleWorker(IPersonView? person)
            => person != null && person.DayPlaceId.Length > 0
                && person.Persona != Persona.Retiree && person.Persona != Persona.Student;

        public static string? ManagerIdFor(CityState city, string workplaceId)
        {
            if (city == null || string.IsNullOrEmpty(workplaceId)) return null;
            Place? workplace = null;
            for (int i = 0; i < city.Places.Count; i++)
                if (city.Places[i].Id == workplaceId) { workplace = city.Places[i]; break; }
            if (!EligibleWorkplace(workplace)) return null;
            return SelectManager(city.Seed, workplaceId, city.Citizens, city.VisitorRoutines);
        }

        internal static bool IsManager(ICityView city, CitizenState person, Place? workplace)
        {
            if (!EligibleWorkplace(workplace) || !EligibleWorker(person) || person.DayPlaceId != workplace!.Id) return false;
            int seed = (city as CityView)?.State.Seed ?? 0;
            string? chosen = SelectManager(seed, workplace.Id, city.ResidentList, city.VisitorRoutineList);
            return string.Equals(chosen, person.Identity.Id, StringComparison.Ordinal);
        }

        internal static void BuildIndex(CityState city, IReadOnlyDictionary<string, Place> places,
            Dictionary<string, List<CitizenState>> workersByWorkplace, Dictionary<string, string> byWorkplace, HashSet<string> managers)
        {
            workersByWorkplace.Clear();
            byWorkplace.Clear();
            managers.Clear();
            AddWorkers(city.Citizens);
            AddWorkers(city.VisitorRoutines);
            foreach (var pair in workersByWorkplace)
            {
                if (!places.TryGetValue(pair.Key, out var place) || !EligibleWorkplace(place)) continue;
                string? chosen = SelectManagerFrom(city.Seed, pair.Key, pair.Value);
                if (chosen != null) { byWorkplace.Add(pair.Key, chosen); managers.Add(chosen); }
            }

            void AddWorkers<T>(IReadOnlyList<T> people) where T : CitizenState
            {
                for (int i = 0; i < people.Count; i++)
                {
                    var person = people[i];
                    if (!EligibleWorker(person)) continue;
                    string workId = person.DayPlaceId;
                    if (!workersByWorkplace.TryGetValue(workId, out var list))
                        workersByWorkplace.Add(workId, list = new List<CitizenState>(4));
                    list.Add(person);
                }
            }
        }

        internal static void RefreshWorkplace(int seed, string workplaceId, IReadOnlyDictionary<string, Place> places,
            Dictionary<string, List<CitizenState>> workersByWorkplace, Dictionary<string, string> byWorkplace, HashSet<string> managers)
        {
            if (string.IsNullOrEmpty(workplaceId)) return;
            if (byWorkplace.TryGetValue(workplaceId, out var oldManager))
            {
                byWorkplace.Remove(workplaceId);
                managers.Remove(oldManager);
            }
            if (!places.TryGetValue(workplaceId, out var place) || !EligibleWorkplace(place)) return;
            if (!workersByWorkplace.TryGetValue(workplaceId, out var staff) || staff.Count == 0) return;
            string? chosen = SelectManagerFrom(seed, workplaceId, staff);
            if (chosen != null) { byWorkplace[workplaceId] = chosen; managers.Add(chosen); }
        }

        private static string? SelectManagerFrom(int seed, string workplaceId, List<CitizenState> staff)
        {
            string? bestId = null;
            bool bestVisitor = true;
            uint bestScore = uint.MaxValue;
            for (int i = 0; i < staff.Count; i++)
            {
                var person = staff[i];
                if (!EligibleWorker(person) || person.DayPlaceId != workplaceId) continue;
                uint score = Score(seed, workplaceId, person.Identity.Id);
                if (bestId == null || Better(person.IsVisitor, score, person.Identity.Id, bestVisitor, bestScore, bestId))
                { bestId = person.Identity.Id; bestVisitor = person.IsVisitor; bestScore = score; }
            }
            return bestId;
        }

        private static string? SelectManager<T1, T2>(int seed, string workplaceId, IReadOnlyList<T1> residents, IReadOnlyList<T2> visitors)
            where T1 : IPersonView where T2 : IPersonView
        {
            string? bestId = null;
            bool bestVisitor = true;
            uint bestScore = uint.MaxValue;
            Scan(residents);
            if (bestId == null) Scan(visitors);
            return bestId;

            void Scan<T>(IReadOnlyList<T> people) where T : IPersonView
            {
                for (int i = 0; i < people.Count; i++)
                {
                    var person = people[i];
                    if (!EligibleWorker(person) || person.DayPlaceId != workplaceId) continue;
                    uint score = Score(seed, workplaceId, person.Id);
                    if (bestId == null || Better(person.IsVisitor, score, person.Id, bestVisitor, bestScore, bestId))
                    { bestId = person.Id; bestVisitor = person.IsVisitor; bestScore = score; }
                }
            }
        }

        private static bool Better(bool visitor, uint score, string id, bool otherVisitor, uint otherScore, string otherId)
            => visitor != otherVisitor ? !visitor : score != otherScore ? score < otherScore : string.CompareOrdinal(id, otherId) < 0;

        private static uint Score(int seed, string workplaceId, string personId)
            => StableRandom.Hash(workplaceId, ":store-manager:", personId, seed);

        public static StoreManagerErrandKind ErrandKindForPlace(string? businessType)
        {
            if (string.IsNullOrEmpty(businessType)) return StoreManagerErrandKind.None;
            if (WholesalerTypes.Contains(businessType!)) return StoreManagerErrandKind.WholesalerRestock;
            if (FixtureTypes.Contains(businessType!)) return StoreManagerErrandKind.FixtureRun;
            if (businessType == Bank) return StoreManagerErrandKind.BankErrand;
            if (businessType == OfficeSupplyStore) return StoreManagerErrandKind.OfficeSupplyRun;
            return StoreManagerErrandKind.None;
        }

        public static bool NeedsWholesalerRestock(string? workplaceType)
        {
            if (string.IsNullOrEmpty(workplaceType)) return false;
            if (WholesalerTypes.Contains(workplaceType!) || workplaceType == Warehouse || workplaceType == Bank) return false;
            return WorkplaceStaffing.KindOf(workplaceType) != WorkforceKind.Office;
        }

        public static StoreManagerErrandKind DrawErrandKind(string personId, string workplaceType, int day, int seed)
        {
            if (DayPlanner.Weekend(day)) return StoreManagerErrandKind.None;
            uint roll = StableRandom.Hash(personId, ":manager-errand:", day, "", seed) % 100;
            int restock = NeedsWholesalerRestock(workplaceType) ? RestockPercent : 0;
            if (roll < (uint)restock) return StoreManagerErrandKind.WholesalerRestock;
            roll -= (uint)restock;
            if (roll < FixturePercent) return StoreManagerErrandKind.FixtureRun;
            roll -= FixturePercent;
            if (roll < BankPercent) return StoreManagerErrandKind.BankErrand;
            roll -= BankPercent;
            if (roll < OfficeSupplyPercent) return StoreManagerErrandKind.OfficeSupplyRun;
            return StoreManagerErrandKind.None;
        }

        internal static int VisitMinutes(StoreManagerErrandKind kind) => kind switch
        {
            StoreManagerErrandKind.WholesalerRestock => RestockVisitMinutes,
            StoreManagerErrandKind.FixtureRun => FixtureVisitMinutes,
            StoreManagerErrandKind.BankErrand => BankVisitMinutes,
            StoreManagerErrandKind.OfficeSupplyRun => OfficeSupplyVisitMinutes,
            _ => 20,
        };

        internal static PlanItem? PlanErrand(CitizenState person, int day, int seed, ShoppingMarket market,
            IReadOnlyDictionary<string, Place> places, WorkWindow work)
        {
            if (work.Activity != Activity.Work || DayPlanner.Weekend(day)) return null;
            if (!places.TryGetValue(work.PlaceId, out var workplace) || !EligibleWorkplace(workplace)) return null;
            if (workplace.Holidays?.Closed(workplace, day) == true) return null;
            var kind = DrawErrandKind(person.Identity.Id, workplace.BusinessType, day, seed);
            if (kind == StoreManagerErrandKind.None) return null;
            var candidates = market.ErrandPlaces(kind);
            if (candidates.Count == 0) return null;
            uint timeRoll = StableRandom.Hash(person.Identity.Id, ":manager-errand-time:", day, "", seed);
            double start = work.StartsAt + EarliestOffsetMinutes + timeRoll % (uint)OffsetSpreadMinutes;
            double latestEnd = work.EndsAt - ReturnMarginMinutes;
            if (latestEnd <= start + 15) return null;
            string? workAddress = BusinessTypes.AddressKey(workplace.Id);
            int visit = VisitMinutes(kind);
            Place? best = null;
            double bestScore = double.NegativeInfinity;
            double bestEnd = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                var place = candidates[i];
                if (place.Id == workplace.Id) continue;
                if (workAddress != null && BusinessTypes.AddressKey(place.Id) == workAddress) continue;
                double travel = market.TravelMinutes(person, workplace.Position, place.Position);
                double returnTravel = market.TravelMinutes(person, place.Position, workplace.Position);
                double end = start + travel + visit;
                if (end > latestEnd || end + Math.Max(30, returnTravel) > work.EndsAt || !OpenFor(place, start, end)) continue;
                double distance = Position.Distance(workplace.Position, place.Position);
                double spread = -0.35 * Math.Log(-Math.Log(ShoppingRules.Uniform(seed, person.Identity.Id, place.Id, "manager-errand", day)));
                double score = -distance / ShoppingMarket.DistanceScaleMetres + spread;
                if (score > bestScore) { best = place; bestScore = score; bestEnd = end; }
            }
            return best == null ? null : new PlanItem(PlanItemKind.Need, Activity.Shop, best.Id, start, bestEnd, bestEnd, PlanPriority.Optional);
        }

        internal static StoreManagerErrandKind ActiveErrandKind(CitizenState person, int seed, IReadOnlyDictionary<string, Place> places, double now)
        {
            string targetId = person.Phase == CitizenPhase.AtPlace
                ? person.Activity == Activity.Shop ? person.PlaceId : ""
                : person.DestinationActivity == Activity.Shop ? person.DestinationId : "";
            if (targetId.Length == 0 || !places.TryGetValue(targetId, out var target)) return StoreManagerErrandKind.None;
            var kind = ErrandKindForPlace(target.BusinessType);
            if (kind == StoreManagerErrandKind.None) return StoreManagerErrandKind.None;
            var work = DailyRoutine.WorkOnDay(person, seed, now, places);
            if (!work.HasValue || now < work.Value.StartsAt || now >= work.Value.EndsAt) return StoreManagerErrandKind.None;
            return kind;
        }

        internal static bool IsErrandSlot(CitizenState person, RoutineSlot slot, int seed, IReadOnlyDictionary<string, Place> places, double now)
        {
            if (slot.Activity != Activity.Shop || !places.TryGetValue(slot.PlaceId, out var target)
                || ErrandKindForPlace(target.BusinessType) == StoreManagerErrandKind.None) return false;
            var work = DailyRoutine.WorkOnDay(person, seed, now, places);
            return work.HasValue && now >= work.Value.StartsAt && now < work.Value.EndsAt && slot.EndsAt <= work.Value.EndsAt;
        }

        internal static bool IsErrandItem(DayPlan plan, int index, IReadOnlyDictionary<string, Place> places)
        {
            var item = plan.Items[index];
            if (item.Kind != PlanItemKind.Need || !places.TryGetValue(item.VenueId, out var target)
                || ErrandKindForPlace(target.BusinessType) == StoreManagerErrandKind.None) return false;
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var work = plan.Items[i];
                if (work.Kind == PlanItemKind.Work && plan.StateOf(i) != PlanItemState.Cancelled
                    && item.EarliestStart >= work.EarliestStart && item.EndsAt <= work.EndsAt)
                    return true;
            }
            return false;
        }

        internal static StoreManagerErrandKind ActiveErrandKind(CitizenState person, Func<string, Place?> findPlace, double now)
        {
            string targetId = person.Phase == CitizenPhase.AtPlace
                ? person.Activity == Activity.Shop ? person.PlaceId : ""
                : person.DestinationActivity == Activity.Shop ? person.DestinationId : "";
            if (targetId.Length == 0) return StoreManagerErrandKind.None;
            var target = findPlace(targetId);
            if (target == null) return StoreManagerErrandKind.None;
            var kind = ErrandKindForPlace(target.BusinessType);
            if (kind == StoreManagerErrandKind.None) return StoreManagerErrandKind.None;
            var plan = person.Plan;
            if (plan == null) return StoreManagerErrandKind.None;
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                if (item.Kind == PlanItemKind.Work && plan.StateOf(i) != PlanItemState.Cancelled
                    && now >= item.EarliestStart && now < item.EndsAt)
                    return kind;
            }
            return StoreManagerErrandKind.None;
        }

        public static string ErrandWords(StoreManagerErrandKind kind) => kind switch
        {
            StoreManagerErrandKind.WholesalerRestock => "on a supplier restock run",
            StoreManagerErrandKind.FixtureRun => "on a store fixture run",
            StoreManagerErrandKind.BankErrand => "on a business bank errand",
            StoreManagerErrandKind.OfficeSupplyRun => "on an office-supply run",
            _ => "",
        };

        private static bool OpenFor(Place place, double from, double until)
        {
            if (double.IsPositiveInfinity(until)) return false;
            var close = DailyRoutine.NextClose(place, from);
            return close.HasValue && close.Value >= until;
        }
    }

    public sealed partial class CitySimulator
    {
        private readonly Dictionary<string, List<CitizenState>> workersByWorkplace = new Dictionary<string, List<CitizenState>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> storeManagersByWorkplace = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> storeManagerIds = new HashSet<string>(StringComparer.Ordinal);
        private int storeManagerCitizens = -1, storeManagerVisitors = -1;
        private long storeManagerBusinessRevision = long.MinValue;
        private bool storeManagersBuilt;
        private Func<CitizenState, bool>? storeManagerLookup;
        private Func<CitizenState, bool>? StoreManagerLookup(NeedPlanning? needs) => needs?.Shops != null ? storeManagerLookup ??= IsStoreManager : null;

        private void EnsureStoreManagers()
        {
            long rev = BusinessTypeRefresh.Revision;
            if (storeManagersBuilt && State.Citizens.Count == storeManagerCitizens
                && State.VisitorRoutines.Count == storeManagerVisitors && rev == storeManagerBusinessRevision) return;
            StoreManagers.BuildIndex(State, places, workersByWorkplace, storeManagersByWorkplace, storeManagerIds);
            storeManagerCitizens = State.Citizens.Count; storeManagerVisitors = State.VisitorRoutines.Count;
            storeManagerBusinessRevision = rev; storeManagersBuilt = true;
        }

        private void UpdateStoreManagers(string previousWork, string currentWork, CitizenState person)
        {
            if (!storeManagersBuilt || string.Equals(previousWork, currentWork, StringComparison.Ordinal)) return;
            if (previousWork.Length > 0 && workersByWorkplace.TryGetValue(previousWork, out var oldStaff))
            {
                oldStaff.Remove(person);
                if (oldStaff.Count == 0) workersByWorkplace.Remove(previousWork);
                StoreManagers.RefreshWorkplace(State.Seed, previousWork, places, workersByWorkplace, storeManagersByWorkplace, storeManagerIds);
            }
            if (currentWork.Length > 0 && StoreManagers.EligibleWorker(person))
            {
                if (!workersByWorkplace.TryGetValue(currentWork, out var newStaff))
                    workersByWorkplace.Add(currentWork, newStaff = new List<CitizenState>(4));
                if (!newStaff.Contains(person)) newStaff.Add(person);
                StoreManagers.RefreshWorkplace(State.Seed, currentWork, places, workersByWorkplace, storeManagersByWorkplace, storeManagerIds);
            }
        }

        public bool IsStoreManager(CitizenState person)
        {
            if (person == null || !StoreManagers.EligibleWorker(person)) return false;
            EnsureStoreManagers();
            return storeManagerIds.Contains(person.Identity.Id);
        }

        public string? StoreManagerFor(string workplaceId)
        {
            if (string.IsNullOrEmpty(workplaceId)) return null;
            EnsureStoreManagers();
            return storeManagersByWorkplace.TryGetValue(workplaceId, out var id) ? id : null;
        }
    }
}
