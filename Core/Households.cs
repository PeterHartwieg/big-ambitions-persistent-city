using System;
using System.Collections.Generic;
using System.Globalization;

namespace PersistentCity.Core
{
    public sealed class Household
    {
        public Household(string homeId, IReadOnlyList<CitizenState> members, string? key = null)
        {
            HomeId = homeId ?? throw new ArgumentNullException(nameof(homeId)); Key = key ?? homeId;
            var copy = new List<CitizenState>(members ?? throw new ArgumentNullException(nameof(members)));
            foreach (var member in copy)
                if (member == null || member.IsVisitor || member.HomeId != homeId) throw new ArgumentException("A household holds the residents of its own home.", nameof(members));
            copy.Sort((a, b) => string.CompareOrdinal(a.Identity.Id, b.Identity.Id));
            Members = copy;
        }
        public string HomeId { get; }
        public string Key { get; }
        public IReadOnlyList<CitizenState> Members { get; }
    }

    public sealed class HouseholdOuting
    {
        internal HouseholdOuting(PlanItem item, IReadOnlyList<string> invited) { Item = item; Invited = invited; }
        public PlanItem Item { get; }
        public IReadOnlyList<string> Invited { get; }
        public bool Invites(string personId)
        {
            for (int i = 0; i < Invited.Count; i++) if (string.Equals(Invited[i], personId, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    public static class Neighbours
    {
        public static List<List<T>> Split<T>(Place? home, List<T> residents) where T : IPersonView
        {
            var households = new List<List<T>>();
            int largest = home == null ? residents.Count : HousingPolicy.LargestHousehold(home);
            if (residents.Count <= 1 || home == null || home.Capacity < 2 * largest) { households.Add(residents); return households; }
            residents.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            for (int next = 0; next < residents.Count;)
            {
                int size = 1 + (int)(StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Begin(0), residents[next].Id), ":household-size")) % (uint)largest);
                size = Math.Min(size, residents.Count - next);
                households.Add(residents.GetRange(next, size)); next += size;
            }
            return households;
        }

        public static string Key(string homeId, int apartment) => apartment == 0 ? homeId : homeId + "#" + apartment.ToString(CultureInfo.InvariantCulture);
    }

    public enum OutingOutcome { None, Pending, Held, Cancelled }

    public static class HouseholdOutings
    {
        public const double EveningStartMinute = 1170, EveningMinutes = 120, WeekendStartMinute = 900, WeekendMinutes = 150;
        public const double GraceMinutes = 30;
        public const int EveningPercent = 15, WeekendPercent = 40;

        public static HouseholdOuting? Draw(Household household, int citySeed, int day, IReadOnlyList<Place> catalogue,
            IReadOnlyDictionary<string, Place> places)
        {
            if (household == null || catalogue == null || places == null || household.Members.Count < 2 || day < 0) return null;
            if (!places.TryGetValue(household.HomeId, out var home)) return null;
            bool weekend = DayPlanner.Weekend(day) || home.Holidays?.On(day) != null;
            uint draw = StableRandom.Finish(StableRandom.AppendDecimal(StableRandom.Append(StableRandom.Append(StableRandom.Begin(citySeed), household.Key), ":outing:"), day));
            if (draw % 100 >= (uint)(weekend ? WeekendPercent : EveningPercent)) return null;
            double start = day * 1440.0 + (weekend ? WeekendStartMinute : EveningStartMinute) + draw / 100 % DayPlanner.OwnMinuteSpread;
            double latest = start + GraceMinutes, ends = start + (weekend ? WeekendMinutes : EveningMinutes);
            string key = household.Key + ":outing-venue:" + day.ToString(CultureInfo.InvariantCulture);
            string venue = DestinationChoice.Choose(catalogue, home, PlaceKind.Leisure, key, citySeed,
                p => DailyRoutine.Open(p, start) && DailyRoutine.Open(p, latest));
            if (venue.Length == 0) return null;
            var invited = new List<string>(household.Members.Count);
            foreach (var member in household.Members)
                if (Free(member, citySeed, day, start, ends, places)) invited.Add(member.Identity.Id);
            if (invited.Count < 2) return null;
            return new HouseholdOuting(new PlanItem(PlanItemKind.Outing, Activity.Leisure, venue, start, latest, ends, PlanPriority.Wanted), invited);
        }

        private static bool Free(CitizenState member, int citySeed, int day, double start, double ends, IReadOnlyDictionary<string, Place> places)
        {
            if (member.IsVisitor) return false;
            var keys = RoutineKeys.For(member, citySeed);
            for (int d = day - 1; d <= day; d++)
            {
                if (d < 0) continue;
                var work = DayPlanner.WorkFor(member, keys, d, places);
                if (work.HasValue && work.Value.StartsAt - DayPlanner.WorkTravelAllowance < ends && work.Value.EndsAt > start) return false;
            }
            return true;
        }

        public static OutingOutcome Outcome(Household household, int day)
        {
            int invited = 0, arrived = 0, open = 0;
            foreach (var member in household.Members)
            {
                var plan = member.Plan;
                if (plan == null || plan.Day != day) continue;
                for (int i = 0; i < plan.Items.Count; i++)
                {
                    if (plan.Items[i].Kind != PlanItemKind.Outing) continue;
                    invited++;
                    var state = plan.StateOf(i);
                    if (state == PlanItemState.Active || state == PlanItemState.Done) arrived++;
                    else if (!DayPlan.Terminal(state)) open++;
                }
            }
            if (invited == 0) return OutingOutcome.None;
            if (arrived >= 2) return OutingOutcome.Held;
            return open > 0 && arrived + open >= 2 ? OutingOutcome.Pending : OutingOutcome.Cancelled;
        }
    }

    public sealed partial class CitySimulator
    {
        private readonly Dictionary<string, (string Key, List<CitizenState> Members)> householdMembers = new Dictionary<string, (string Key, List<CitizenState> Members)>(StringComparer.Ordinal);
        private int householdDay = int.MinValue, householdCitizens = -1;
        private Func<CitizenState, Household?>? householdLookup;
        private Func<CitizenState, int>? householdSizeLookup;

        public bool HouseholdOutingsEnabled { get; set; }

        private Func<CitizenState, Household?>? HouseholdLookup => HouseholdOutingsEnabled ? householdLookup ??= HouseholdOf : null;
        private Func<CitizenState, int>? HouseholdSizeLookup(NeedPlanning? needs) => needs?.Shops != null ? householdSizeLookup ??= HouseholdSizeOf : null;

        private void EnsureHouseholds()
        {
            int day = DayPlanner.PlanDay(State.Minute);
            if (day == householdDay && State.Citizens.Count == householdCitizens) return;
            householdMembers.Clear();
            var buildings = new Dictionary<string, List<CitizenState>>(StringComparer.Ordinal);
            foreach (var citizen in State.Citizens)
            {
                if (citizen.IsVisitor || citizen.HomeId.Length == 0) continue;
                if (!buildings.TryGetValue(citizen.HomeId, out var list)) buildings.Add(citizen.HomeId, list = new List<CitizenState>(2));
                list.Add(citizen);
            }
            foreach (var building in buildings)
            {
                int apartment = 0;
                foreach (var household in Neighbours.Split(places.TryGetValue(building.Key, out var home) ? home : null, building.Value))
                {
                    string key = Neighbours.Key(building.Key, apartment++);
                    foreach (var member in household) householdMembers[member.Identity.Id] = (key, household);
                }
            }
            householdDay = day; householdCitizens = State.Citizens.Count;
        }

        internal int HouseholdSizeOf(CitizenState person)
        {
            if (person == null || person.IsVisitor || person.HomeId.Length == 0) return 1;
            EnsureHouseholds();
            return householdMembers.TryGetValue(person.Identity.Id, out var entry) ? Math.Max(1, entry.Members.Count) : 1;
        }

        public Household? HouseholdOf(CitizenState person)
        {
            if (person == null || person.IsVisitor || person.HomeId.Length == 0) return null;
            EnsureHouseholds();
            if (!householdMembers.TryGetValue(person.Identity.Id, out var entry) || entry.Members.Count < 2) return null;
            var members = entry.Members;
            var current = new List<CitizenState>(members.Count);
            bool found = false;
            foreach (var member in members)
            {
                bool self = string.Equals(member.Identity.Id, person.Identity.Id, StringComparison.Ordinal);
                found |= self;
                if (self || member.HomeId == person.HomeId) current.Add(self ? person : member);
            }
            return found && current.Count >= 2 ? new Household(person.HomeId, current, entry.Key) : null;
        }
    }
}
