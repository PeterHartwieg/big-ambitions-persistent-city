using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;
using Xunit;
using Xunit.Abstractions;

namespace PersistentCity.Tests;

public sealed class FirstRoutineSpreadTests
{
    private const double ClockRate = 1.0 / 3, Walking = 6;
    private const int Morning = 1440 + 480;
    private readonly ITestOutputHelper output;
    public FirstRoutineSpreadTests(ITestOutputHelper output) { this.output = output; }

    private sealed class Planner : ICitizenRoutePlanner, ICommuteTimingPlanner, IFoodWalkingPace
    {
        private readonly List<Place> stations;
        private readonly double detour;
        private readonly double? fixedMetres;
        public readonly SortedDictionary<int, int> PerMinute = new();
        public Planner(CityState state, double detour, double? fixedMetres = null)
        { stations = state.Places.Where(PortalPlaces.Is).ToList(); this.detour = detour; this.fixedMetres = fixedMetres; }
        public double WalkingMetresPerMinute => Walking;
        public Route? Plan(Place from, Place to, double minute, TravelPreferences preferences)
        {
            PerMinute[(int)minute] = PerMinute.GetValueOrDefault((int)minute) + 1;
            double Metres(Position a, Position b) => fixedMetres ?? Math.Max(1, Position.Distance(a, b) * detour);
            double best = double.PositiveInfinity, direct = Metres(from.Position, to.Position);
            if (direct <= preferences.WalkingToleranceMetres) best = direct / 6;
            if (preferences.AllowTransit && stations.Count > 1)
                foreach (var a in stations.OrderBy(s => Position.Distance(from.Position, s.Position)).Take(2))
                    foreach (var b in stations.OrderBy(s => Position.Distance(to.Position, s.Position)).Take(2))
                    {
                        double walked = Metres(from.Position, a.Position) + Metres(b.Position, to.Position);
                        if (a != b && walked <= preferences.WalkingToleranceMetres) best = Math.Min(best, walked / 6 + 3 + Metres(a.Position, b.Position) / 30);
                    }
            if (preferences.OwnsCar) best = Math.Min(best, 10 + direct / 12);
            return double.IsPositiveInfinity(best) ? null
                : new Route { Legs = { new RouteLeg { From = from.Position, To = to.Position, Mode = TravelMode.Walk, Minutes = best } } };
        }
        public Route? Plan(Place from, Place to, double minute, CitizenState citizen) => Plan(from, to, minute, citizen.Preferences);
    }

    private sealed class NoPace : IRoutePlanner
    {
        private readonly Planner planner;
        public NoPace(Planner planner) { this.planner = planner; }
        public Route? Plan(Place from, Place to, double minute, TravelPreferences preferences) => planner.Plan(from, to, minute, preferences);
    }

    private static CityState City(int start, int seed = 77, int homes = 300, double size = 2500)
    {
        var random = new Random(seed);
        Position At() => new(random.NextDouble() * size, 0, random.NextDouble() * size);
        var places = new List<Place>();
        void Add(string id, int count, PlaceKind kind, int capacity, int open = 0, int close = 1440)
        {
            for (int i = 0; i < count; i++)
                places.Add(new Place { Id = id + i.ToString("000"), Name = id + i, Kind = kind, Capacity = capacity, Position = At(), OpenMinute = open, CloseMinute = close,
                    ResidentialAreaSquareMetres = kind == PlaceKind.Home ? 120 : 0 });
        }
        Add("home:", homes, PlaceKind.Home, 6); Add("work:", 150, PlaceKind.Work, 20); Add("study:", 4, PlaceKind.Study, 300);
        Add("shop:", 60, PlaceKind.Shop, 20, 480, 1320); Add("leisure:", 20, PlaceKind.Leisure, 50, 480, 1380);
        var people = Enumerable.Range(0, homes * 3).Select(i => new CitizenIdentity { Id = "c" + i.ToString("0000"), Name = "Person " + i,
            Persona = (Persona)(i % 8), Age = i % 8 == (int)Persona.Student ? 20 : i % 8 == (int)Persona.Retiree ? 70 : 30 + i % 15 });
        var state = Population.CreateFromHousing(people, places, "first-routines", "0.45.0", seed, start);
        TravelTiming.Apply(state, 2, ClockRate);
        PortalPlaces.Add(state, Enumerable.Range(0, 12).Select(i => new PortalStation("subway:" + i, At())));
        return state;
    }

    private static (CitySimulator City, Planner Planner) Start(CityState state, double? spread, double detour = 1.5, bool food = true, double? metres = null)
    {
        var planner = new Planner(state, detour, metres);
        var city = new CitySimulator(state, planner);
        if (spread.HasValue) city.AttachFirstRoutineSpread(spread.Value);
        if (food) Feed(city);
        return (city, planner);
    }

    private static void Feed(CitySimulator city)
    {
        var state = city.State;
        state.Food ??= new FoodCommerceState { MealRhythmVersion = MealRhythm.PolicyVersion, HouseholdFinanceVersion = HouseholdFinance.PolicyVersion,
            RepresentationFactor = CityBalance.ConsumerRepresentationFactor,
            Shops = new() { new FoodScope { PlaceId = "shop:000", BusinessId = "b0", ProductId = FoodProducts.Croissant } } };
        city.AttachFoodMarket(new VisitorRoutineTests.Market { Shops = F5gPopulationFillTests.Shops(state) });
    }

    private static void Advance(CitySimulator city, double minute) { while (!city.AdvanceTo(minute, 64).CaughtUp) { } }

    private static Dictionary<string, double> FirstArrivals(CitySimulator city, double until)
    {
        var arrivals = new Dictionary<string, double>(StringComparer.Ordinal);
        city.ActivityObserved += (id, person, minute) =>
        {
            if (person.Phase == CitizenPhase.AtPlace && person.Activity is Activity.Work or Activity.Study) arrivals.TryAdd(id, minute);
            else if (person.Phase == CitizenPhase.WaitingForOpening && person.DestinationActivity is Activity.Work or Activity.Study) arrivals.TryAdd(id, minute);
        };
        Advance(city, until);
        return arrivals;
    }

    [Fact]
    public void TheFirstMorningNoLongerPlansTheWholeCityInOneMinute()
    {
        var before = Start(City(Morning), 0);
        var after = Start(City(Morning), FirstRoutines.DefaultSpreadMinutes);
        int held = before.City.DuePersonEventsAtOrBefore(Morning), left = after.City.DuePersonEventsAtOrBefore(Morning);
        int busiest = after.City.State.Citizens.Concat(after.City.State.VisitorRoutines).Where(p => p.NextEventMinute > Morning)
            .GroupBy(p => (int)p.NextEventMinute).Max(g => g.Count());
        Advance(before.City, Morning + 120); Advance(after.City, Morning + 120);
        output.WriteLine("persons due at 08:00: " + held + " -> " + left + "; busiest later minute " + busiest);
        output.WriteLine("route requests in the first minute " + before.Planner.PerMinute[Morning] + " -> " + after.Planner.PerMinute[Morning]
            + ", in two hours " + before.Planner.PerMinute.Values.Sum() + " -> " + after.Planner.PerMinute.Values.Sum());
        Assert.Equal(2000, held);
        Assert.Equal(held - left, after.City.FirstRoutinesSpread);
        Assert.True(left * 2 < held, "still due at once: " + left);
        Assert.True(busiest * 40 < held, "busiest minute " + busiest);
    }

    [Theory]
    [InlineData(Morning, 1.0)] [InlineData(Morning, 1.5)] [InlineData(Morning, 3.0)] [InlineData(1440 + 360, 2.0)] [InlineData(1440 + 420, 1.0)] [InlineData(1440 + 420, 3.0)]
    [InlineData(1440 + 660, 1.0)] [InlineData(1440 + 660, 2.0)] [InlineData(1440, 1.5)] [InlineData(1440, 3.0)]
    public void NobodyWhoWouldHaveBeenOnTimeBecomesLate(int start, double detour)
        => Punctual(start, Start(City(start), 0, detour).City, Start(City(start), FirstRoutines.DefaultSpreadMinutes, detour).City, 10);

    [Theory]
    [InlineData(300)] [InlineData(330)] [InlineData(360)] [InlineData(375)] [InlineData(390)] [InlineData(405)] [InlineData(420)]
    public void AWalkerWithALongPermittedDetourIsStillOnTime(int minute)
    {
        CityState Walkers()
        {
            var state = City(1440 + minute, size: 210);
            foreach (var person in state.Citizens.Concat(state.VisitorRoutines))
                person.Preferences = new TravelPreferences { OwnsCar = false, AllowTransit = false, WalkingToleranceMetres = 1056 };
            return state;
        }
        Punctual(1440 + minute, Start(Walkers(), 0, metres: 900).City, Start(Walkers(), FirstRoutines.DefaultSpreadMinutes, metres: 900).City, 50);
    }

    private void Punctual(int start, CitySimulator before, CitySimulator after, int enough)
    {
        var shifts = before.State.Citizens.Concat(before.State.VisitorRoutines).ToDictionary(p => p.Identity.Id, p =>
        {
            var today = DailyRoutine.WorkOnDay(p, before.State.Seed, start, before.PlaceIndex);
            return today.HasValue && today.Value.EndsAt > start ? today : DailyRoutine.NextWork(p, before.State.Seed, start, before.PlaceIndex);
        });
        var starts = after.State.Citizens.Concat(after.State.VisitorRoutines).ToDictionary(p => p.Identity.Id, p => p.NextEventMinute);
        var plain = FirstArrivals(before, start + 1440); var spread = FirstArrivals(after, start + 1440);
        int onTime = 0, late = 0; double added = 0;
        foreach (var (id, minute) in plain)
        {
            if (shifts[id] is not WorkWindow shift || shift.EndsAt > start + 1440) continue;
            Assert.True(spread.TryGetValue(id, out double now), id + " lost its shift " + shift.StartsAt + "-" + shift.EndsAt + ", before " + minute + ", first start " + starts[id]);
            if (minute <= shift.StartsAt) { onTime++; Assert.True(now <= shift.StartsAt, id + " arrives at " + now + ", shift starts " + shift.StartsAt + ", before " + minute); }
            else { late++; added += now - minute; Assert.True(now - minute < FirstRoutines.DefaultSpreadMinutes + 1, id + " is " + (now - minute) + " later"); }
        }
        output.WriteLine("on time " + onTime + ", already late " + late + " by a mean of " + (late == 0 ? 0 : added / late).ToString("0.0") + " more minutes");
        Assert.True(onTime > enough, "on time " + onTime);
    }

    [Fact]
    public void ASpreadCityReloadsIntoTheSameCityDuringTheSpread()
    {
        var reference = Start(City(Morning, homes: 60), 60).City;
        var city = Start(City(Morning, homes: 60), 60).City;
        foreach (double at in new[] { 0, 7.5, 30, 59, 600 })
        {
            Advance(reference, Morning + at); Advance(city, Morning + at);
            string saved = SaveCodec.Write(city.State);
            Assert.Equal(SaveCodec.Write(reference.State), saved);
            var read = SaveCodec.Read(saved);
            Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
            city = Start(read.State!, 60).City;
            Assert.Equal(saved, SaveCodec.Write(city.State));
        }
        Advance(reference, Morning + 1500); Advance(city, Morning + 1500);
        Assert.Equal(SaveCodec.Write(reference.State), SaveCodec.Write(city.State));
        F5gPopulationFillTests.Conserved(city.State, "spread city");
    }

    [Fact]
    public void ACityInProgressAndASwitchedOffSpreadAreUntouched()
    {
        var plain = Start(City(Morning, homes: 60), null).City;
        var off = Start(City(Morning, homes: 60), 0).City;
        Advance(plain, Morning + 200); Advance(off, Morning + 200);
        string saved = SaveCodec.Write(plain.State);
        Assert.Equal(saved, SaveCodec.Write(off.State));
        off.AttachFirstRoutineSpread(60);
        Assert.Equal(0, off.FirstRoutinesSpread);
        Assert.Equal(saved, SaveCodec.Write(off.State));
    }

    [Fact]
    public void AnUnknownWalkingPaceSpreadsNobodyAndAnInvalidSpreadIsRefused()
    {
        var state = City(Morning, homes: 20);
        var city = new CitySimulator(state, new NoPace(new Planner(state, 1)));
        city.AttachFirstRoutineSpread(60);
        Assert.Equal(0, city.FirstRoutinesSpread);
        Assert.All(state.Citizens, c => Assert.Equal(Morning, c.NextEventMinute));
        foreach (double minutes in new[] { -1, double.NaN, FirstRoutines.MaximumSpreadMinutes + 1 })
            Assert.Throws<ArgumentOutOfRangeException>(() => city.AttachFirstRoutineSpread(minutes));
    }

    [Fact]
    public void VisitorsAddedAtMidnightSpreadTooAndARouteRebuildKeepsTheSetting()
    {
        (CitySimulator City, int Due) Filled(double spread)
        {
            var (state, market) = F5gPopulationFillTests.City();
            var fill = Enumerable.Range(60, 200).Select(n => F5gPopulationFillTests.TryCatalogueFor(state, 12, n)).First(f => f != null)!.Value.Catalogue;
            var city = new CitySimulator(state, new Planner(state, 1.5));
            city.AttachFirstRoutineSpread(spread);
            city = city.RebuildRoutes(new Planner(state, 1.5));
            city.AttachFoodMarket(market); city.AttachPopulationFill(fill);
            while (city.PopulationFillCreated == 0 || city.PopulationFillPending) city.AdvanceTo(2880, 1);
            return (city, city.State.VisitorRoutines.Count(v => v.JoinedMinute == 2880 && v.NextEventMinute == 2880));
        }
        var before = Filled(0); var after = Filled(60);
        Assert.Equal(60, after.City.FirstRoutineSpreadMinutes);
        Assert.Equal(before.City.State.Visitors.Count, after.City.State.Visitors.Count);
        output.WriteLine("visitors due at midnight " + before.Due + " -> " + after.Due);
        Assert.True(before.Due >= 40 && after.Due * 4 < before.Due, before.Due + " -> " + after.Due);
        Assert.All(after.City.State.Visitors, v => Assert.Equal(v.Routine!.NextEventMinute, v.Stay.NextStayStart));
        Advance(after.City, 2880 + 1440);
        Assert.Equal(SaveReadStatus.Loaded, SaveCodec.Read(SaveCodec.Write(after.City.State)).Status);
    }

    [Theory]
    [InlineData("{}", 60)] [InlineData("{\"FirstRoutineSpreadMinutes\":0}", 0)] [InlineData("{\"FirstRoutineSpreadMinutes\":-5}", 0)]
    [InlineData("{\"FirstRoutineSpreadMinutes\":500}", 120)] [InlineData("{\"FirstRoutineSpreadMinutes\":\"x\"}", 60)]
    public void TheSettingDefaultsAndClamps(string json, int expected)
        => Assert.Equal(expected, JsonConvert.DeserializeObject<PrototypeSettings>(json)!.FirstRoutineSpreadMinutes);
}
