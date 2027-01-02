using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class WorkplaceCapacityPolicy
    {
        public const int MaximumOfficeJobs = 1000;
        public const int MaximumFactoryJobs = 500;
        public const int MaximumWarehouseJobs = 250;
        public const string PolicyId = "workplace-bands-offices-by-storeys-v2";
        public const string UnrentablePolicyId = "unrentable-workplace-footprint-floors-v1";
        public const string Evidence = "native:BuildingSizeData.squareMeters;policy:" + PolicyId;
        public const string UnrentableEvidence = "native:building-bounds;policy:" + UnrentablePolicyId;
        public const int OfficeOpenMinute = 8 * 60;
        public const int OfficeCloseMinute = 18 * 60;
        public const int IndustrialOpenMinute = 7 * 60;
        public const int IndustrialCloseMinute = 19 * 60;

        private static readonly Dictionary<string, WorkforceKind> BuildingKinds = new Dictionary<string, WorkforceKind>(StringComparer.Ordinal)
        {
            ["ba:buildingtype_office"] = WorkforceKind.Office,
            ["ba:buildingtype_commercial"] = WorkforceKind.Office,
            ["ba:buildingtype_headquarters"] = WorkforceKind.Office,
            ["ba:buildingtype_skyscraper"] = WorkforceKind.Office,
            ["ba:buildingtype_factory"] = WorkforceKind.Factory,
            ["ba:buildingtype_industrial"] = WorkforceKind.Factory,
            ["ba:buildingtype_warehouse"] = WorkforceKind.Warehouse,
        };

        public static WorkforceKind BuildingWorkforceKind(string? buildingType)
            => buildingType != null && BuildingKinds.TryGetValue(buildingType, out var kind) ? kind : WorkforceKind.None;

        public static WorkforceKind WorkforceKindFor(string? buildingType, string? businessType)
        {
            var fromBusiness = WorkplaceStaffing.KindOf(businessType);
            return fromBusiness != WorkforceKind.None ? fromBusiness : BuildingWorkforceKind(buildingType);
        }

        public static string UnrentableBusinessType(WorkforceKind kind)
            => kind == WorkforceKind.Office ? "ba:businesstype_headquarters"
                : kind == WorkforceKind.Factory ? "ba:businesstype_factory"
                : kind == WorkforceKind.Warehouse ? "ba:businesstype_warehouse" : BusinessTypes.None;

        public static List<OpeningWindow> UnrentableWeeklyHours(WorkforceKind kind)
        {
            var hours = new List<OpeningWindow>(5);
            if (kind == WorkforceKind.None) return hours;
            int from = kind == WorkforceKind.Office ? OfficeOpenMinute : IndustrialOpenMinute;
            int to = kind == WorkforceKind.Office ? OfficeCloseMinute : IndustrialCloseMinute;
            for (int day = 0; day < 5; day++)
                hours.Add(new OpeningWindow { Day = day, FromMinute = from, ToMinute = to });
            return hours;
        }

        public static double SquareMetresPerWorker(WorkforceKind kind)
            => kind == WorkforceKind.Factory ? CityBalance.FactorySquareMetresPerWorker
                : kind == WorkforceKind.Warehouse ? CityBalance.WarehouseSquareMetresPerWorker
                : CityBalance.OfficeSquareMetresPerWorker;

        public static int MaximumJobs(WorkforceKind kind)
            => kind == WorkforceKind.Factory ? MaximumFactoryJobs
                : kind == WorkforceKind.Warehouse ? MaximumWarehouseJobs
                : MaximumOfficeJobs;

        public static int Work(double areaSquareMetres, bool playerOwned)
            => playerOwned && PopulationCensusPolicy.ExcludePlayerOwnedWorkplaces ? 0 : PopulationCensusPolicy.WorkplaceCapacity(areaSquareMetres);

        public static int Work(double areaSquareMetres, bool playerOwned, double footprintSquareMetres, double floors)
            => Work(areaSquareMetres, playerOwned, footprintSquareMetres, floors, WorkforceKind.Office);

        public static int Work(double areaSquareMetres, bool playerOwned, double footprintSquareMetres, double floors, WorkforceKind kind)
        {
            int band = Work(areaSquareMetres, playerOwned);
            if (band == 0 || kind == WorkforceKind.None) return band;
            double minimumFloors = kind == WorkforceKind.Office ? 2 : 1;
            if (!Position.Finite(footprintSquareMetres) || !Position.Finite(floors) || footprintSquareMetres <= 0 || Math.Floor(floors) < minimumFloors) return band;
            double jobs = Math.Floor(footprintSquareMetres * Math.Floor(floors) * CityBalance.BuildingUsableShare / SquareMetresPerWorker(kind));
            if (!Position.Finite(jobs)) return MaximumJobs(kind);
            return (int)Math.Max(band, Math.Min(jobs, MaximumJobs(kind)));
        }

        public static bool TryUnrentableCapacity(double footprintSquareMetres, double floors, WorkforceKind kind, out int capacity)
        {
            capacity = 0;
            if (kind == WorkforceKind.None || !Position.Finite(footprintSquareMetres) || !Position.Finite(floors)
                || footprintSquareMetres <= 0 || floors < 0) return false;
            double jobs = Math.Floor(footprintSquareMetres * Math.Floor(floors) * CityBalance.BuildingUsableShare / SquareMetresPerWorker(kind));
            if (!Position.Finite(jobs)) return false;
            capacity = (int)Math.Min(jobs, MaximumJobs(kind));
            return true;
        }

        public static int Study(double areaSquareMetres) => PopulationCensusPolicy.StudyCapacity(areaSquareMetres);
    }

    public sealed class UnrentableWorkplaceTally
    {
        public int Staffed { get; private set; }
        public int Unreadable { get; private set; }
        public int Empty { get; private set; }
        public long Jobs { get; private set; }

        public int Add(double footprintSquareMetres, double floors, WorkforceKind kind)
        {
            if (!WorkplaceCapacityPolicy.TryUnrentableCapacity(footprintSquareMetres, floors, kind, out int capacity)) { Unreadable++; return 0; }
            if (capacity <= 0) { Empty++; return 0; }
            Staffed++; Jobs += capacity;
            return capacity;
        }

        public string Summary() => "unrentable workplaces staffed=" + Staffed + " jobs=" + Jobs + " unreadable=" + Unreadable + " empty=" + Empty;
    }

    public enum WorkforceKind { None, Office, Factory, Warehouse }

    public static class WorkplaceStaffing
    {
        public const string PolicyId = "workforce-venue-hours-v1";
        public const double ShiftMinutes = 480;

        private static readonly Dictionary<string, WorkforceKind> Kinds = new Dictionary<string, WorkforceKind>(StringComparer.Ordinal)
        {
            ["ba:businesstype_headquarters"] = WorkforceKind.Office,
            ["ba:businesstype_lawfirm"] = WorkforceKind.Office,
            ["ba:businesstype_webdevelopmentagency"] = WorkforceKind.Office,
            ["ba:businesstype_graphicdesigner"] = WorkforceKind.Office,
            ["ba:businesstype_marketingagency"] = WorkforceKind.Office,
            ["ba:businesstype_recruitmentagency"] = WorkforceKind.Office,
            ["ba:businesstype_eventplanningagency"] = WorkforceKind.Office,
            ["ba:businesstype_factory"] = WorkforceKind.Factory,
            ["ba:businesstype_warehouse"] = WorkforceKind.Warehouse,
            ["ba:businesstype_importexport"] = WorkforceKind.Warehouse,
        };

        public static WorkforceKind KindOf(string? businessType)
            => businessType != null && Kinds.TryGetValue(businessType, out var kind) ? kind : WorkforceKind.None;

        public static bool IsWorkforceVenue(Place place) => place.Kind == PlaceKind.Work && KindOf(place.BusinessType) != WorkforceKind.None;

        public static ShiftType Rota(string personId)
            => (StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Begin(0), personId ?? ""), ":rota")) & 1) == 0
                ? ShiftType.Early : ShiftType.Late;

        public static bool Staffs(Place workplace, int day) => ShiftStart(workplace, day, ShiftType.Early).HasValue;

        public static double? ShiftStart(Place workplace, int day, ShiftType shift)
        {
            double midnight = day * 1440.0;
            if (midnight + ShiftMinutes + 10080 > 1000000000) return null;
            foreach (var interval in DailyRoutine.Intervals(workplace, midnight))
            {
                double from = Math.Max(interval.From, midnight), last = Math.Min(interval.To - ShiftMinutes, midnight + 1439);
                if (from <= last) return shift == ShiftType.Late ? last : from;
            }
            return null;
        }
    }

    internal sealed class WorkplaceOccupancy
    {
        private readonly Dictionary<string, int> seated = new Dictionary<string, int>(StringComparer.Ordinal);
        private CityState? city;
        private bool stale;

        public void Rebuild(CityState state)
        {
            city = state; stale = false;
            seated.Clear();
            foreach (var person in PersonTable.Schedules(state)) Add(person.DayPlaceId);
        }

        public bool Vacant(Place place)
        {
            if (stale && city != null) Rebuild(city);
            return Seated(place.Id) < place.Capacity;
        }

        public void Move(string from, string to)
        {
            if (string.Equals(from, to, StringComparison.Ordinal)) return;
            if (from.Length != 0)
            {
                int count = Seated(from);
                if (count <= 0) { stale = true; return; }
                if (count == 1) seated.Remove(from); else seated[from] = count - 1;
            }
            Add(to);
        }

        public bool Matches(CityState state)
        {
            if (stale) return false;
            var other = new WorkplaceOccupancy(); other.Rebuild(state);
            if (other.seated.Count != seated.Count) return false;
            foreach (var pair in seated) if (other.Seated(pair.Key) != pair.Value) return false;
            return true;
        }

        private int Seated(string placeId) => seated.TryGetValue(placeId, out int count) ? count : 0;
        private void Add(string placeId) { if (placeId.Length != 0) seated[placeId] = Seated(placeId) + 1; }
    }
}
