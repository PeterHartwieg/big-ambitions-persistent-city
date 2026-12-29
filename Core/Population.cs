using System;
using System.Collections.Generic;
using System.Linq;

namespace PersistentCity.Core
{
    public static class StableRandom
    {
        public static uint Hash(string text, int seed)
        {
            unchecked
            {
                uint value = 2166136261u ^ (uint)seed;
                foreach (char c in text) { value ^= c; value *= 16777619u; }
                value ^= value >> 16; value *= 0x7feb352du; value ^= value >> 15;
                return value;
            }
        }

        public static uint Hash(string first, string second, int seed) => Finish(Append(Append(Begin(seed), first ?? ""), second ?? ""));

        public static uint Hash(string first, string second, string third, int seed)
            => Finish(Append(Append(Append(Begin(seed), first ?? ""), second ?? ""), third ?? ""));

        public static uint Hash(string first, string second, int day, string third, int seed)
            => Finish(Append(AppendDecimal(Append(Append(Begin(seed), first ?? ""), second ?? ""), day), third ?? ""));

        internal static uint Begin(int seed) { unchecked { return 2166136261u ^ (uint)seed; } }

        internal static uint Append(uint state, string text)
        {
            unchecked
            {
                foreach (char c in text) { state ^= c; state *= 16777619u; }
                return state;
            }
        }

        internal static uint Append(uint state, char c) { unchecked { state ^= c; return state * 16777619u; } }
        internal static uint Append(uint state, ReadOnlySpan<char> text)
        {
            unchecked
            {
                for (int i = 0; i < text.Length; i++) { state ^= text[i]; state *= 16777619u; }
                return state;
            }
        }

        internal static uint AppendDecimal(uint state, int value)
        {
            uint magnitude;
            if (value < 0) { state = Append(state, '-'); magnitude = unchecked((uint)(-(long)value)); }
            else magnitude = (uint)value;
            uint divisor = 1;
            while (magnitude / divisor >= 10) divisor *= 10;
            for (; divisor > 0; divisor /= 10) state = Append(state, (char)('0' + magnitude / divisor % 10));
            return state;
        }

        internal static uint Finish(uint state)
        {
            unchecked
            {
                state ^= state >> 16; state *= 0x7feb352du; state ^= state >> 15;
                return state;
            }
        }
    }

    public static class Population
    {
        public static CityState Create(IEnumerable<CitizenIdentity> identities, IEnumerable<Place> places,
            string populationKey, string rloVersion, int seed, double minute)
            => CreatePopulation(identities, places, populationKey, rloVersion, seed, minute, false);

        public static CityState CreateFromHousing(IEnumerable<CitizenIdentity> identities, IEnumerable<Place> places,
            string populationKey, string rloVersion, int seed, double minute, int residentTotal = CityBalance.CityResidentTotal)
            => CreatePopulation(identities, places, populationKey, rloVersion, seed, minute, true, residentTotal);

        private static CityState CreatePopulation(IEnumerable<CitizenIdentity> identities, IEnumerable<Place> places,
            string populationKey, string rloVersion, int seed, double minute, bool useHousing, int residentTotal = CityBalance.CityResidentTotal)
        {
            if (!Position.Finite(minute) || minute < 0 || minute > 1e9) throw new ArgumentOutOfRangeException(nameof(minute));
            if (string.IsNullOrWhiteSpace(populationKey)) throw new ArgumentException("A population key is required.");
            var city = new CityState { Seed = seed, Minute = minute, PopulationKey = populationKey, RloVersion = rloVersion };
            city.Places = places.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
            if (city.Places.Count == 0 || city.Places.Any(p => string.IsNullOrWhiteSpace(p.Id) || !p.Position.IsFinite || p.Capacity < 0 || !Enum.IsDefined(typeof(PlaceKind), p.Kind))
                || city.Places.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != city.Places.Count)
                throw new ArgumentException("Places must have unique IDs, known kinds, finite positions and nonnegative capacities.");
            var people = identities.OrderBy(p => p.Id, StringComparer.Ordinal).Select(CloneIdentity).ToList();
            if (people.Count == 0 || people.Any(p => string.IsNullOrWhiteSpace(p.Id) || p.Id.StartsWith("pc:", StringComparison.Ordinal)
                || !Enum.IsDefined(typeof(Persona), p.Persona)) || people.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != people.Count)
                throw new ArgumentException("Citizens must have unique, nonempty identities and known personas.");
            long beds = city.Places.Where(p => p.Kind == PlaceKind.Home).Sum(p => (long)p.Capacity);
            int target = useHousing ? HousingPolicy.CityTarget(beds, residentTotal) : people.Count;
            if (beds < target) throw new InvalidOperationException("The catalogue has insufficient residential capacity; no population was created.");
            city.SourceIdentities = people.Select(CloneIdentity).ToList();
            city.PopulationTarget = target;
            city.InitialImportedResidents = Math.Min(target, people.Count);
            var used = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var identity in people.Take(city.InitialImportedResidents))
            {
                var person = CreateResident(city, identity, minute, used);
                city.Citizens.Add(person);
                Count(used, person.HomeId);
                if (person.DayPlaceId != "") Count(used, person.DayPlaceId);
            }
            AppendResidents(city, target, used);
            return city;
        }

        public static void ExpandToHousing(CityState city)
        {
            if (city.Places.Any(p => p.Kind == PlaceKind.Home && p.Capacity < 0))
                throw new InvalidOperationException("Residential capacities must be nonnegative.");
            long beds = city.Places.Where(p => p.Kind == PlaceKind.Home).Sum(p => (long)p.Capacity);
            int target = beds <= 1 && city.Citizens.Count > 0 ? city.Citizens.Count : HousingPolicy.Target(beds);
            AppendResidents(city, target, Assignments(city));
            city.PopulationTarget = Math.Max(city.Citizens.Count, target);
        }

        public static void GrowTo(CityState city, int residents)
        {
            if (residents > HousingPolicy.MaximumResidents) throw new ArgumentOutOfRangeException(nameof(residents));
            AppendResidents(city, residents, Assignments(city));
            city.PopulationTarget = Math.Max(city.PopulationTarget, city.Citizens.Count);
        }

        private static void AppendResidents(CityState city, int target, Dictionary<string, int> used)
        {
            int additional = Math.Max(0, target - city.Citizens.Count);
            if (city.NextResidentSequence < 1 || (long)city.NextResidentSequence + additional > int.MaxValue)
                throw new InvalidOperationException("Resident identity sequence exhausted.");
            if (additional == 0) return;
            var remix = ResidentLifecycle.CreateRemixer(city);
            var residents = new List<CitizenState>();
            for (int index = 0; index < additional; index++)
            {
                var identity = remix(city.NextResidentSequence + index);
                var person = CreateResident(city, identity, city.Minute, used);
                residents.Add(person);
                Count(used, person.HomeId);
                if (person.DayPlaceId != "") Count(used, person.DayPlaceId);
            }
            city.Citizens.AddRange(residents);
            city.NextResidentSequence += additional;
        }

        public static CitizenIdentity CloneIdentity(CitizenIdentity value) => new CitizenIdentity
        {
            Id = value.Id, Name = value.Name, District = value.District, Age = value.Age,
            Female = value.Female, Persona = value.Persona, AppearanceSeed = value.AppearanceSeed
        };

        public static bool EqualIdentity(CitizenIdentity a, CitizenIdentity b) => a.Id == b.Id && a.Name == b.Name
            && a.District == b.District && a.Age == b.Age && a.Female == b.Female
            && a.Persona == b.Persona && a.AppearanceSeed == b.AppearanceSeed;

        internal static CitizenState CreateResident(CityState city, CitizenIdentity identity, double minute, Dictionary<string, int> used)
        {
            uint homeKey = StableRandom.Append(StableRandom.Append(StableRandom.Begin(city.Seed), identity.Id), ":home:");
            Place? home = null; double homeScore = double.PositiveInfinity;
            foreach (var place in city.Places)
            {
                if (place.Kind != PlaceKind.Home || Used(used, place.Id) >= place.Capacity) continue;
                double score = -Math.Log((StableRandom.Finish(StableRandom.Append(homeKey, place.Id)) + 1.0) / (uint.MaxValue + 2.0)) / place.Capacity;
                if (home != null && (score > homeScore || score == homeScore && string.CompareOrdinal(place.Id, home.Id) >= 0)) continue;
                home = place; homeScore = score;
            }
            if (home == null) throw new InvalidOperationException("No residential vacancy is available for the new resident.");
            string day = identity.Persona == Persona.Retiree ? "" : DestinationChoice.Choose(city.Places, home,
                identity.Persona == Persona.Student ? PlaceKind.Study : PlaceKind.Work, identity.Id + ":day", city.Seed,
                p => Used(used, p.Id) < p.Capacity);
            var person = new CitizenState
            {
                Identity = CloneIdentity(identity), HomeId = home.Id, PlaceId = home.Id, DayPlaceId = day,
                ShopId = DestinationChoice.Choose(city.Places, home, PlaceKind.Shop, identity.Id + ":shop", city.Seed),
                LeisureId = DestinationChoice.Choose(city.Places, home, PlaceKind.Leisure, identity.Id + ":leisure", city.Seed),
                Activity = Activity.Home, Phase = CitizenPhase.AtPlace, NextEventMinute = minute, ActivityUntilMinute = minute,
                Preferences = new TravelPreferences
                {
                    OwnsCar = identity.Persona != Persona.Student && StableRandom.Hash(identity.Id + ":car", city.Seed) % 100 < 35,
                    AllowTransit = StableRandom.Hash(identity.Id + ":transit", city.Seed) % 100 < 90,
                    WalkingToleranceMetres = (identity.Persona == Persona.Sporty ? 2200 : identity.Persona == Persona.Retiree ? 700 : 1200)
                        * (0.75 + StableRandom.Hash(identity.Id + ":walking", city.Seed) % 51 / 100.0),
                    FareWeightMinutes = (identity.Persona == Persona.Student ? 5 : 2)
                        * (0.75 + StableRandom.Hash(identity.Id + ":fare", city.Seed) % 51 / 100.0)
                }
            };
            person.Traits = ResidentTraits.Generate(city.Seed, person.Identity.Id);
            ResidentLifecycle.Initialize(person, city.Seed, minute);
            return person;
        }

        internal static Dictionary<string, int> Assignments(CityState city, CitizenState? excluded = null)
        {
            var used = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var person in city.Citizens)
            {
                if (excluded != null && (ReferenceEquals(person, excluded) || ReferenceEquals(person.Identity, excluded.Identity))) continue;
                Count(used, person.HomeId);
                if (person.DayPlaceId != "") Count(used, person.DayPlaceId);
            }
            foreach (var visitor in city.VisitorRoutines)
            {
                if (excluded != null && (ReferenceEquals(visitor, excluded) || ReferenceEquals(visitor.Identity, excluded.Identity))) continue;
                if (visitor.DayPlaceId != "") Count(used, visitor.DayPlaceId);
            }
            return used;
        }
        internal static int Used(Dictionary<string, int> values, string id) => values.TryGetValue(id, out var count) ? count : 0;
        private static void Count(Dictionary<string, int> values, string id) => values[id] = Used(values, id) + 1;
    }
}
