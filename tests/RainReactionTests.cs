using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RainReactionTests
{
    private const int Day = 5;
    private const double Morning = Day * 1440 + 300, Midnight = (Day + 1) * 1440;

    private sealed class Sky : IWeatherSource
    {
        public Func<WeatherSample> Now = () => WeatherSample.Dry; public int Reads;
        public WeatherSample ReadWeather() { Reads++; return Now(); }
    }

    private const double Speed1 = 1.0 / 3, WalkMetresPerSecond = 2;

    private sealed class CommuterWalk : Walk, ICommuteTimingPlanner { }

    private class Walk : IRoutePlanner
    {
        public Func<Place, bool> Fails = _ => false; public int Calls; public double MetresPerMinute = 80;
        public Route Plan(Place from, Place to, double at, TravelPreferences preferences)
        {
            Calls++;
            if (Fails(to)) throw new InvalidOperationException("interrupted");
            return new Route { Legs = new() { new RouteLeg { From = from.Position, To = to.Position, Mode = TravelMode.Walk,
                Minutes = Math.Max(1, Position.Distance(from.Position, to.Position) / MetresPerMinute) } } };
        }
    }

    private sealed class Benches : IOptionalStopEnvironment
    {
        public Func<bool> Rain = () => false;
        public bool Raining => Rain();
        public IReadOnlyList<OptionalStopSpot> Spots(Place place, DwellKind kind) => kind != DwellKind.Resting || place.Id != "scene-park:a" ? Array.Empty<OptionalStopSpot>()
            : Enumerable.Range(0, 40).Select(i => new OptionalStopSpot { Id = "bench" + i.ToString("00"), TargetId = "edge" + i, Position = new(place.Position.X + i, 0, place.Position.Z + 5), Facing = place.Position }).ToArray();
        public OptionalStopAvailability Available(OptionalStopState stop) => OptionalStopAvailability.Ready;
    }

    private sealed class Diner : IFoodMarket
    {
        public double EarliestMinute => 0; public int Orders;
        public IReadOnlyList<FoodBusiness> Read(double at) => new[] { new FoodBusiness { Id = "diner", PlaceId = "shop", Name = "Diner", MealsPerHour = 600,
            Hours = Enumerable.Range(0, 7).Select(d => new OpeningWindow { Day = d, FromMinute = 0, ToMinute = 1440 }).ToList(),
            Offers = new() { new FoodOffer { ProductId = FoodProducts.Croissant, Price = Money.FromCents(100), Units = 100000 } } } };
        public FoodSale Buy(ResidentMeal meal, double at) { Orders++; return new FoodSale(true, ""); }
    }

    private static CityState BusyPeople()
    {
        var state = People(90, 3);
        state.Places.Add(new Place { Id = "shop", Name = "Diner", Kind = PlaceKind.Shop, Capacity = 100, Position = new(180, 0, 260) });
        state.Places.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        PortalPlaces.Add(state, new[] { new PortalStation("portal:one", new(150, 0, 150)) });
        var factory = new VisitorFactory(state, _ => false, _ => { });
        for (int i = 0; i < 120; i++)
        {
            var (visitor, routine) = factory.Create(state.NextVisitorSequence++, VisitorPattern.DayVisit, state.Minute);
            state.Visitors.Add(visitor); state.VisitorRoutines.Add(routine);
        }
        VisitorSchedules.Order(state);
        state.Food = new FoodCommerceState { Shops = new() { new FoodScope { BusinessId = "diner", PlaceId = "shop", ProductId = FoodProducts.Croissant } } };
        return state;
    }

    private static Town BusyTown(CityState state, Func<double, WeatherSample> weather)
    {
        var town = new Town(state, weather, outings: true); town.City.AttachFoodMarket(new Diner());
        town.City.AttachOptionalStops(new Benches { Rain = () => weather(state.Minute) == WeatherSample.Rain }, 100);
        return town;
    }

    private sealed class Town
    {
        public readonly CityState State; public CitySimulator City; public readonly Sky Sky = new(); public Walk Walk;
        public Town(CityState state, Func<double, WeatherSample> weather, WeatherSettings? settings = null, bool outings = false, Walk? walk = null)
        {
            Walk = walk ?? new Walk(); State = state; City = new CitySimulator(state, Walk) { HouseholdOutingsEnabled = outings };
            Sky.Now = () => weather(State.Minute);
            City.AttachWeather(Sky, settings ?? new WeatherSettings { RainOutdoorShare = 0 });
        }
        public void Run(double until, double step = 1, int budget = 10000)
        {
            while (State.Minute < until)
            {
                double target = Math.Min(until, State.Minute + step);
                City.RefreshOptionalStops();
                while (!City.AdvanceFrameSlice(target, budget).CaughtUp) { }
            }
        }
        public void Retime(double rate)
        {
            var driver = new ClockRetimeDriver(); ClockRetimeOutcome outcome;
            do outcome = driver.Update(State, rate, false, WalkMetresPerSecond, ClockRetimeStages.SliceMilliseconds);
            while (outcome != ClockRetimeOutcome.Committed && outcome != ClockRetimeOutcome.None);
            Assert.Equal(ClockRetimeOutcome.Committed, outcome);
            Walk = new Walk { MetresPerMinute = TravelTiming.WalkingMetresPerMinute(WalkMetresPerSecond, rate) };
            var rebuild = City.BeginRebuildRoutes(Walk, driver.TakeRetimedTraffic());
            while (!rebuild.Step(0)) { }
            City = rebuild.Result!;
        }
        public Dictionary<string, double> Saying(string words) => State.Citizens.Where(p => RainWords.For(p, State.Minute) == words)
            .ToDictionary(p => p.Identity.Id, p => p.ActivityUntilMinute);
        public IEnumerable<CitizenState> Outdoors => State.Citizens.Where(p => p.Phase == CitizenPhase.AtPlace && p.Activity == Activity.Leisure && OutdoorVenues.IsId(p.PlaceId));
    }

    private static CityState People(int count = 120, int perHome = 2, int seed = 11, bool indoorVenues = true)
    {
        var places = new List<Place>();
        for (int i = 0; i < (count + perHome - 1) / perHome; i++)
            places.Add(new Place { Id = "home" + i.ToString("000"), Name = "Home", Kind = PlaceKind.Home, Capacity = perHome, Position = new(i % 10 * 40, 0, i / 10 * 40) });
        places.Add(new Place { Id = "scene-park:a", Name = "Park", Kind = PlaceKind.Leisure, Capacity = 400, AttractionWeight = 4, Position = new(200, 0, 300) });
        places.Add(new Place { Id = "scene-beach:b", Name = "Beach", Kind = PlaceKind.Leisure, Capacity = 400, AttractionWeight = 3, Position = new(-200, 0, 300) });
        if (indoorVenues)
        {
            places.Add(new Place { Id = "cinema", Name = "Cinema", Kind = PlaceKind.Leisure, Capacity = 400, Position = new(300, 0, 200) });
            places.Add(new Place { Id = "gym", Name = "Gym", Kind = PlaceKind.Leisure, Capacity = 400, Position = new(100, 0, 400) });
        }
        var state = Population.Create(Enumerable.Range(0, count).Select(i => new CitizenIdentity { Id = "p" + i.ToString("000"), Name = "Person " + i, Age = 30,
            Persona = Persona.Sporty }).ToArray(), places.ToArray(), "rain-test", "0.40.4", seed, Morning);
        return state;
    }

    private static CityState Reload(CityState state)
    {
        var read = DevelopmentChain.Read(DevelopmentChain.Write(state));
        Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
        return read.State!;
    }

    private static WeatherSample Dry(double _) => WeatherSample.Dry;
    private static Func<double, WeatherSample> RainBetween(double from, double until) => at => at >= from && at < until ? WeatherSample.Rain : WeatherSample.Dry;
    private static double Busiest()
    {
        var town = new Town(People(), Dry); double best = 0; int most = 0;
        for (double at = Morning; at < Midnight; at += 5) { town.Run(at + 5); int now = town.Outdoors.Count(); if (now > most) { most = now; best = town.State.Minute; } }
        Assert.InRange(most, 20, 120);
        return best;
    }

    [Fact]
    public void PeopleChooseIndoorVenuesWhileItRainsUnlessTheyDoNotMind()
    {
        HashSet<string> Visited(Func<double, WeatherSample> weather, double share, out RainTally tally)
        {
            var town = new Town(People(), weather, new WeatherSettings { RainOutdoorShare = share, RainOptionalOutingMultiplier = 1 });
            town.Run(Midnight); tally = town.City.Rain;
            return town.State.Citizens.SelectMany(p => p.RecentVisits).Where(v => v.Activity == Activity.Leisure).Select(v => v.PlaceId).ToHashSet();
        }
        Assert.Contains("scene-park:a", Visited(Dry, 0, out var dry)); Assert.Equal(0, dry.Total);
        var wet = Visited(_ => WeatherSample.Rain, 0, out var rain);
        Assert.DoesNotContain(wet, OutdoorVenues.IsId); Assert.Contains("cinema", wet); Assert.True(rain.ChoseIndoors > 10);
        Assert.Contains("scene-park:a", Visited(_ => WeatherSample.Rain, 1, out var hardy)); Assert.Equal(0, hardy.Total);
    }

    [Fact]
    public void RainEmptiesParksGraduallyAndLeavingIsNotAMissedActivity()
    {
        double start = Busiest();
        var town = new Town(People(), RainBetween(start, start + 1000)); town.Run(start);
        var there = town.Outdoors.ToArray(); int missed = town.State.Citizens.Sum(p => p.MissedActivities);
        town.Run(start + 1);
        var waiting = there.Where(p => p.W!.Kind == WeatherCaptureKind.Shelter && p.W.Awaiting).ToArray();
        Assert.True(waiting.Length > 10); Assert.True(waiting.Select(p => p.NextEventMinute).Distinct().Count() > waiting.Length / 2);
        Assert.All(waiting, p => Assert.InRange(p.NextEventMinute, start, start + 36));
        Assert.All(waiting, p => Assert.Equal(RainWords.LeavingSoon, RainWords.For(p, town.State.Minute)));
        town.Run(start + 11); int early = town.Outdoors.Count(); town.Run(start + 22); int middle = town.Outdoors.Count();
        Assert.InRange(middle, 1, early - 1);
        town.Run(start + 60);
        Assert.Empty(town.Outdoors);
        Assert.True(town.City.Rain.ShelteredIndoors > 0); Assert.True(town.City.Rain.WentHome > 0);
        Assert.Equal(missed, town.State.Citizens.Sum(p => p.MissedActivities));
        Assert.All(waiting, p => Assert.Contains(Enumerable.Range(0, p.Plan!.Items.Count), i => p.Plan.Items[i].Activity == Activity.Leisure && p.Plan.StateOf(i) == PlanItemState.Done));
    }

    [Fact]
    public void AShowerThatPassesBeforePeopleReactLeavesThemWhereTheyAre()
    {
        double start = Busiest();
        var town = new Town(People(), RainBetween(start, start + 5)); town.Run(start);
        var there = town.Outdoors.Where(p => p.ActivityUntilMinute > start + 45).ToArray(); Assert.NotEmpty(there);
        town.Run(start + 44);
        Assert.All(there, p => Assert.True(OutdoorVenues.IsId(p.PlaceId))); Assert.Equal(0, town.City.Rain.WentHome + town.City.Rain.ShelteredIndoors);
    }

    [Fact]
    public void PeopleCaughtOnTheWayTurnBackSoonAfterArriving()
    {
        double start = Busiest(); Town town; CitizenState[] walking;
        do
        {
            start -= 1; double from = start;
            town = new Town(People(), RainBetween(from, from + 1000)); town.Run(from);
            walking = town.State.Citizens.Where(p => p.Phase == CitizenPhase.Travelling && OutdoorVenues.IsId(p.DestinationId)).ToArray();
        } while (walking.Length == 0);
        town.Run(start + 30);
        Assert.All(walking, p => Assert.False(OutdoorVenues.IsId(p.PlaceId)));
    }

    [Fact]
    public void CalledOffOutingsResumeOnceTheRainStopsWhenEnoughTimeIsLeft()
    {
        double busiest = Busiest(), stops = busiest - 20; var settings = new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = 0 };
        var town = new Town(People(), at => at < stops ? WeatherSample.Rain : WeatherSample.Dry, settings); town.Run(stops);
        var home = town.State.Citizens.Where(p => p.W?.RainedOff == true && RainWords.For(p, town.State.Minute) == RainWords.StayedIn).ToArray();
        Assert.True(home.Length > 10); Assert.Empty(town.Outdoors);
        town.Run(stops + 1);
        Assert.Contains(home, p => RainWords.For(p, town.State.Minute) == RainWords.GoingOutSoon);
        town.Run(stops + 40);
        Assert.True(town.City.Rain.WentOutAfterRain > 10); Assert.NotEmpty(town.Outdoors);
        Assert.Contains(home, p => Enumerable.Range(0, p.Plan!.Items.Count).Any(i => p.Plan.Items[i].Activity == Activity.Leisure && p.Plan.StateOf(i) == PlanItemState.Active));
        long resumed = town.City.Rain.WentOutAfterRain; Assert.True(resumed <= home.Length);
        var never = new Town(People(), _ => WeatherSample.Rain, settings); never.Run(Midnight);
        Assert.Equal(0, never.City.Rain.WentOutAfterRain); Assert.True(never.City.Rain.StayedIn > 0);
    }

    [Fact]
    public void WithNoIndoorVenuesAnOutingIsCalledOffWithoutCountingAsMissed()
    {
        var town = new Town(People(indoorVenues: false), _ => WeatherSample.Rain, new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = 1 });
        town.Run(Midnight);
        Assert.True(town.City.Rain.StayedIn > 10); Assert.Equal(0, town.State.Citizens.Sum(p => p.MissedActivities));
        Assert.Contains(town.State.Citizens, p => p.W!.RainedOff);
    }

    [Fact]
    public void ReloadsAtAnyPointOfAShowerContinueIdentically()
    {
        double start = Busiest() - 15; var weather = RainBetween(start, start + 45);
        var whole = new Town(People(), weather); whole.Run(Midnight); string expected = DevelopmentChain.Write(whole.State);
        bool shelter = false, resume = false;
        for (double cut = start - 2; cut < start + 75; cut += 3)
        {
            var before = new Town(People(), weather); before.Run(cut);
            shelter |= before.State.Citizens.Any(p => p.W?.Kind == WeatherCaptureKind.Shelter && p.W.Awaiting);
            resume |= before.State.Citizens.Any(p => p.W?.Kind == WeatherCaptureKind.Resume && p.W.Awaiting);
            var after = new Town(Reload(before.State), weather); after.Run(Midnight);
            Assert.Equal(expected, DevelopmentChain.Write(after.State));
        }
        Assert.True(shelter); Assert.True(resume);
    }

    [Fact]
    public void EventBudgetsDoNotChangeWhoLeavesOrReturns()
    {
        double start = Busiest() - 15; var weather = RainBetween(start, start + 45);
        var one = new Town(People(), weather); one.Run(Midnight, budget: 1);
        var many = new Town(People(), weather); many.Run(Midnight);
        Assert.Equal(DevelopmentChain.Write(one.State), DevelopmentChain.Write(many.State));
        Assert.Equal(one.City.Rain, many.City.Rain);
    }

    [Fact]
    public void ABusyTownWithVisitorsMealsStopsAndOutingsReactsAndReplaysAcrossReloads()
    {
        double start = Day * 1440 + 865; var weather = RainBetween(start, start + 45);
        var whole = BusyTown(BusyPeople(), weather); whole.Run(start);
        bool bench = whole.State.Citizens.Any(p => p.OptionalStop?.ActiveAt(start) == true);
        bool visitor = whole.State.VisitorRoutines.Any(p => p.Phase == CitizenPhase.AtPlace && OutdoorVenues.IsId(p.PlaceId));
        Assert.True(bench, "Nobody was resting when the rain began."); Assert.True(visitor, "No visitor was outdoors when the rain began.");
        whole.Run(start + 40);
        Assert.DoesNotContain(whole.State.VisitorRoutines, p => p.Phase == CitizenPhase.AtPlace && OutdoorVenues.IsId(p.PlaceId) && p.ActivityUntilMinute > start + 50);
        Assert.True(whole.City.OptionalStopIndexesMatchState());
        whole.Run(Midnight); string expected = DevelopmentChain.Write(whole.State);
        Assert.Contains(whole.State.Food!.Residents, m => m.Today != null);
        for (double cut = start - 1; cut < start + 70; cut += 7)
        {
            var before = BusyTown(BusyPeople(), weather); before.Run(cut, budget: 1);
            var after = BusyTown(Reload(before.State), weather); after.Run(Midnight);
            Assert.Equal(expected, DevelopmentChain.Write(after.State));
        }
    }

    [Fact]
    public void ALargeReactionIsSplitIntoUnitsThatHoldTheClockAndSurviveAReload()
    {
        double start = Busiest(); var weather = RainBetween(start, start + 1000);
        var whole = new Town(People(), weather); whole.Run(start); whole.Run(Midnight); string expected = DevelopmentChain.Write(whole.State);
        var town = new Town(People(), weather); town.Run(start);
        int most = 0, units = 0, before = town.State.Citizens.Count(p => p.W?.Awaiting == true);
        while (true)
        {
            var step = town.City.AdvanceFrameSlice(start + 1, 1); units++;
            int now = town.State.Citizens.Count(p => p.W?.Awaiting == true); most = Math.Max(most, now - before); before = now;
            if (step.CaughtUp || town.City.SettledWeather == WeatherSample.Rain) break;
            Assert.Equal(start, town.State.Minute); Assert.False(town.City.IsCaughtUpTo(start + 1)); Assert.Equal(1, step.CitizenEvents);
            var reloaded = new Town(Reload(town.State), weather); reloaded.Run(Midnight); Assert.Equal(expected, DevelopmentChain.Write(reloaded.State));
        }
        Assert.True(units >= 2); Assert.InRange(most, 1, CitySimulator.ReactionsPerUnit);
        town.Run(Midnight, budget: 1); Assert.Equal(expected, DevelopmentChain.Write(town.State));
    }

    private static WeatherCaptureKind WaitingKind(bool rainEnds) => rainEnds ? WeatherCaptureKind.Resume : WeatherCaptureKind.Shelter;
    private static int Waiting(Town town, bool rainEnds) => town.State.Citizens.Count(p => p.W?.Awaiting == true && p.W.Kind == WaitingKind(rainEnds));
    private static Town AtWeatherChange(bool rainEnds, int people, double change)
    {
        var settings = new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = rainEnds ? 0 : 1 };
        var town = new Town(People(people), at => at >= change == rainEnds ? WeatherSample.Dry : WeatherSample.Rain, settings);
        town.Run(Math.Ceiling(change) - 1);
        return town;
    }

    [Theory] [InlineData(false, 133, 99)] [InlineData(false, 298, 230)] [InlineData(true, 167, 99)] [InlineData(true, 376, 230)]
    public void AWeatherChangeSpreadOverFramesKeepsTheAccountingEpoch(bool rainEnds, int people, int reactions)
    {
        double change = Busiest() - (rainEnds ? 20 : 0), end = change + 60;
        var town = AtWeatherChange(rainEnds, people, change); var city = town.City; Assert.Equal(0, Waiting(town, rainEnds));
        double native = Math.Floor(change) - .5; int hour = (int)(native / 60); float minute = (float)(native % 60);
        var after = rainEnds ? WeatherSample.Dry : WeatherSample.Rain; var waiting = new List<int>(); int partial = 0;
        while (town.State.Minute < end)
        {
            minute += AccountingClock.Limit(city.IsCaughtUpTo(AccountingClock.Target(native)), native, .25f);
            if (minute >= 60) { minute -= 60; hour++; }
            native = hour * 60.0 + minute;
            Assert.True(city.BeginAccountingObservations(native), "Accounting input epoch was lost with " + Waiting(town, rainEnds) + " of " + reactions + " reactions planned.");
            bool scanning = native >= change && city.SettledWeather != after; int before = Waiting(town, rainEnds);
            city.AdvanceFrameSlice(Math.Max(town.State.Minute, AccountingClock.Target(native)), 1);
            if (!scanning) continue;
            waiting.Add(Waiting(town, rainEnds)); Assert.InRange(waiting[^1] - before, 0, CitySimulator.ReactionsPerUnit);
            if (city.SettledWeather == after) continue;
            partial++; Assert.Equal(change, town.State.Minute); Assert.False(city.IsCaughtUpTo(AccountingClock.Target(native)));
        }
        Assert.Equal(reactions / CitySimulator.ReactionsPerUnit, partial); Assert.Equal(reactions, waiting[^1]);
        Assert.Equal(0, Waiting(town, rainEnds)); Assert.Equal(after, city.SettledWeather);
        if (rainEnds) Assert.InRange(city.Rain.WentOutAfterRain, CitySimulator.ReactionsPerUnit + 1, reactions);
        else Assert.InRange(city.Rain.ShelteredIndoors + city.Rain.WentHome, CitySimulator.ReactionsPerUnit + 1, long.MaxValue);
        var whole = AtWeatherChange(rainEnds, people, change); whole.Run(Midnight); town.Run(Midnight);
        Assert.Equal(whole.City.Rain, city.Rain); Assert.Equal(DevelopmentChain.Write(whole.State), DevelopmentChain.Write(town.State));
    }

    [Theory] [InlineData(false, 133)] [InlineData(true, 167)]
    public void AnUnfinishedWeatherScanStillLosesTheEpochWhenItsMinuteEnds(bool rainEnds, int people)
    {
        double change = Busiest() - (rainEnds ? 20 : 0), last = AccountingClock.PreviousEpochTarget(change + 1), fence = change + 1 - 1.0 / 262144;
        Assert.Equal(last, AccountingClock.Target(fence));
        foreach (double at in new[] { change, change + .5, last })
        {
            var town = AtWeatherChange(rainEnds, people, at); while (town.State.Minute < at) town.City.AdvanceFrameSlice(at, 1);
            while (Waiting(town, rainEnds) == 0) town.City.AdvanceFrameSlice(at, 1);
            Assert.Equal(CitySimulator.ReactionsPerUnit, Waiting(town, rainEnds)); Assert.Equal(at, town.State.Minute);
            Assert.True(town.City.IsAccountingEpochDrained(change)); Assert.True(town.City.BeginAccountingObservations(fence));
            Assert.False(town.City.IsAccountingEpochDrained(change + 1)); Assert.False(town.City.BeginAccountingObservations(change + 1));
            while (!town.City.AdvanceFrameSlice(last, 1).CaughtUp) { }
            Assert.True(town.City.BeginAccountingObservations(change + 1));
        }
    }

    private static Town AtClockSpeed(double rate, double stops, int people = 240)
    {
        var state = People(people); TravelTiming.Apply(state, WalkMetresPerSecond, rate);
        return new Town(state, at => at < stops ? WeatherSample.Rain : WeatherSample.Dry, new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = 0 },
            walk: new Walk { MetresPerMinute = TravelTiming.WalkingMetresPerMinute(WalkMetresPerSecond, rate) });
    }

    [Theory] [InlineData(1, 1, 20)] [InlineData(33, 20, 1)] [InlineData(33, 1, 20, 1)]
    public void AClockSpeedChangeWhileItRainsKeepsCalledOffOutings(int leastResumed, params int[] speeds)
    {
        const double stops = Day * 1440 + 862;
        var town = AtClockSpeed(speeds[0] * Speed1, stops); town.Run(stops - 5);
        var home = town.Saying(RainWords.StayedIn); Assert.True(home.Count > 100, home.Count + " outings were called off.");
        for (int i = 1; i < speeds.Length; i++)
        {
            town.Retime(speeds[i] * Speed1); town.Run(town.State.Minute + 2);
            var kept = town.Saying(RainWords.StayedIn);
            Assert.True(kept.Count == home.Count, "StayedInNow went from " + home.Count + " to " + kept.Count + " after " + speeds[i - 1] + "x to " + speeds[i] + "x.");
            Assert.Equal(home, kept);
        }
        Assert.Equal(0, town.City.Rain.WentOutAfterRain);
        town.Run(stops + 1); Assert.Equal(home, town.Saying(RainWords.GoingOutSoon));
        town.Run(stops + 25);
        Assert.Empty(town.Saying(RainWords.GoingOutSoon));
        Assert.True(town.City.Rain.WentOutAfterRain >= leastResumed, "WentOutAfterRain is " + town.City.Rain.WentOutAfterRain + ".");
        Assert.Equal(home.Count, town.City.Rain.WentOutAfterRain + town.City.Rain.MissedAfterRain);
    }

    [Theory] [InlineData(1, 20, 1)] [InlineData(20, 1, 33)]
    public void AClockSpeedChangeAfterTheRainKeepsPeopleWhoAreAboutToGoOut(int from, int to, int leastResumed)
    {
        const double stops = Day * 1440 + 862;
        var town = AtClockSpeed(from * Speed1, stops); town.Run(stops + 1);
        var leaving = town.State.Citizens.Where(p => p.W?.Kind == WeatherCaptureKind.Resume && p.W.Awaiting).ToDictionary(p => p.Identity.Id, p => p.W!.Boundary);
        Assert.True(leaving.Count > 100); town.Retime(to * Speed1); town.Run(stops + 1.5);
        foreach (var person in town.State.Citizens.Where(p => leaving.TryGetValue(p.Identity.Id, out double at) && at > stops + 2.5))
            Assert.Equal(leaving[person.Identity.Id], person.NextEventMinute);
        town.Run(stops + 25);
        Assert.Equal(leaving.Count, town.City.Rain.WentOutAfterRain + town.City.Rain.MissedAfterRain);
        Assert.True(town.City.Rain.WentOutAfterRain >= leastResumed);
    }

    [Fact]
    public void ASecondShowerBeforePeopleLeaveKeepsTheirOutingsForTheNextDrySpell()
    {
        const double first = Day * 1440 + 856;
        var settings = new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = 0 };
        var town = new Town(People(240), at => at < first || at >= first + 1.5 && at < first + 25 ? WeatherSample.Rain : WeatherSample.Dry, settings);
        town.Run(first - 1); var home = town.Saying(RainWords.StayedIn); Assert.True(home.Count > 100);
        town.Run(first + 1); Assert.Equal(home, town.Saying(RainWords.GoingOutSoon));
        town.Run(first + 24); Assert.Equal(home, town.Saying(RainWords.StayedIn)); Assert.Equal(0, town.City.Rain.WentOutAfterRain);
        town.Run(first + 50); Assert.True(town.City.Rain.WentOutAfterRain > 100);
    }

    [Fact]
    public void PlanningTomorrowsCommuteDuringTheRainKeepsACalledOffOuting()
    {
        const double evening = 8 * 1440 + 1000;
        var state = People(240);
        for (int i = 0; i < 12; i++) state.Places.Add(new Place { Id = "work" + i.ToString("00"), Name = "Work", Kind = PlaceKind.Work, Capacity = 20, Position = new(i * 30, 0, 100) });
        for (int i = 0; i < state.Citizens.Count; i++) state.Citizens[i].DayPlaceId = "work" + (i / 20).ToString("00");
        var town = new Town(state, at => at >= evening ? WeatherSample.Rain : WeatherSample.Dry, new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = 0 }, walk: new CommuterWalk());
        town.Run(evening);
        var waiting = new Dictionary<string, (double Until, string Preparation)>(); int prepared = 0;
        string Preparation(CitizenState p) => p.CommutePreparation.PlaceId + p.CommutePreparation.WorkStartsAt;
        for (double at = evening + 1; at < 9 * 1440 - 60; at++)
        {
            town.Run(at);
            foreach (var person in state.Citizens)
            {
                bool stays = RainWords.For(person, at) == RainWords.StayedIn;
                if (waiting.TryGetValue(person.Identity.Id, out var known) && at < known.Until)
                {
                    Assert.True(stays, person.Identity.Id + " lost the outing that ends at " + known.Until + " by " + at + ".");
                    if (Preparation(person) != known.Preparation) { prepared++; waiting[person.Identity.Id] = (known.Until, Preparation(person)); }
                }
                else if (stays) waiting[person.Identity.Id] = (person.ActivityUntilMinute, Preparation(person));
            }
        }
        Assert.True(waiting.Count > CitySimulator.ReactionsPerUnit); Assert.True(prepared > 0, "Nobody prepared a commute while staying in.");
    }

    [Fact]
    public void AfterTheRainEveryoneAboutToGoEitherGoesOrHasNoVenueInReach()
    {
        const double stops = Day * 1440 + 880;
        var slow = AtClockSpeed(Speed1, stops); var quick = AtClockSpeed(Speed1, stops); quick.Walk.MetresPerMinute = 80; var seen = new List<RoutineDiagnostic>();
        slow.Run(stops + 1); quick.Run(stops + 1);
        int leaving = slow.Saying(RainWords.GoingOutSoon).Count; Assert.True(leaving > 100); Assert.Equal(leaving, quick.Saying(RainWords.GoingOutSoon).Count);
        slow.City.RoutineObserved += seen.Add; slow.Run(stops + 25); quick.Run(stops + 25);
        var late = seen.Where(d => d.Outcome == "missed").Select(d => d.CitizenId).ToHashSet();
        Assert.Equal(leaving, slow.City.Rain.WentOutAfterRain + slow.City.Rain.MissedAfterRain); Assert.Equal(late.Count, slow.City.Rain.MissedAfterRain);
        Assert.InRange(slow.City.Rain.MissedAfterRain, 10, leaving - 10);
        Assert.All(late, id => Assert.Contains(seen, d => d.CitizenId == id && d.Outcome == "route-rejected" && d.Reason == "arrival-no-useful-opening"));
        Assert.Equal((long)leaving, quick.City.Rain.WentOutAfterRain); Assert.Equal(0, quick.City.Rain.MissedAfterRain);
    }

    [Fact]
    public void ARouteRebuildMidShowerKeepsPendingReactionsAndCounts()
    {
        double start = Busiest(); var weather = RainBetween(start, start + 1000);
        var town = new Town(People(), weather); town.Run(start + 15);
        var pending = town.State.Citizens.Where(p => p.W?.Awaiting == true).ToDictionary(p => p.Identity.Id, p => p.NextEventMinute); Assert.NotEmpty(pending);
        string wire = DevelopmentChain.Write(town.State); var tally = town.City.Rain;
        var rebuilt = town.City.RebuildRoutes(new Walk());
        Assert.Equal(wire, DevelopmentChain.Write(rebuilt.State)); Assert.Equal(tally, rebuilt.Rain); Assert.Equal(WeatherSample.Rain, rebuilt.SettledWeather);
        while (!rebuilt.AdvanceFrameSlice(start + 40, 100).CaughtUp) { }
        Assert.All(rebuilt.State.Citizens.Where(p => pending.ContainsKey(p.Identity.Id)), p => Assert.NotEqual(true, p.W?.Awaiting));
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void AnInterruptedReactionKeepsItsCapturedWeather(bool shelter)
    {
        double start = Busiest() - (shelter ? 0 : 20);
        var settings = new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = shelter ? .7 : 0 };
        var town = new Town(People(), at => at >= start == shelter ? WeatherSample.Rain : WeatherSample.Dry, settings); town.Run(start);
        var kind = shelter ? WeatherCaptureKind.Shelter : WeatherCaptureKind.Resume;
        town.Walk.Fails = _ => town.State.Citizens.Any(p => p.W?.Kind == kind && !p.W.Awaiting && p.W.Boundary == town.State.Minute);
        Assert.Throws<InvalidOperationException>(() => town.Run(start + 60));
        var person = town.State.Citizens.Single(p => p.W?.Kind == kind && !p.W.Awaiting && p.W.Boundary == town.State.Minute);
        var resumed = Reload(town.State); string id = person.Identity.Id; double at = resumed.Minute;
        var next = new Town(resumed, _ => shelter ? WeatherSample.Dry : WeatherSample.Rain, new WeatherSettings { RainOutdoorShare = 1, RainOptionalOutingMultiplier = 0 });
        next.City.AdvanceTo(at);
        var moved = resumed.Citizens.Single(p => p.Identity.Id == id);
        Assert.Equal(CitizenPhase.Travelling, moved.Phase); Assert.Equal(at, moved.DepartureMinute);
        Assert.Equal(shelter ? RainWords.GettingOut : RainWords.RainStopped, RainWords.For(moved, at));
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void AReactionInterruptedMidPlanningReplaysIdenticallyWhenTheWeatherHolds(bool shelter)
    {
        double start = Busiest() - (shelter ? 0 : 20);
        Func<double, WeatherSample> weather = at => at >= start == shelter ? WeatherSample.Rain : WeatherSample.Dry;
        WeatherSettings Settings() => shelter ? new WeatherSettings() : new WeatherSettings { RainOptionalOutingMultiplier = 0 };
        var whole = new Town(People(), weather, Settings()); whole.Run(Midnight); string expected = DevelopmentChain.Write(whole.State);
        var town = new Town(People(), weather, Settings()); town.Run(start);
        var kind = shelter ? WeatherCaptureKind.Shelter : WeatherCaptureKind.Resume;
        bool Committed(CitizenState p) => p.W?.Kind == kind && !p.W.Awaiting && p.W.Boundary == town.State.Minute;
        town.Walk.Fails = _ => town.State.Citizens.Any(Committed);
        Assert.Throws<InvalidOperationException>(() => town.Run(start + 60));
        var person = town.State.Citizens.Single(Committed); double at = town.State.Minute;
        var next = new Town(Reload(town.State), weather, Settings()); next.City.AdvanceTo(at);
        var moved = next.State.Citizens.Single(p => p.Identity.Id == person.Identity.Id);
        Assert.Equal(CitizenPhase.Travelling, moved.Phase); Assert.Equal(at, moved.DepartureMinute);
        next.Run(Midnight); Assert.Equal(expected, DevelopmentChain.Write(next.State));
    }

    [Fact]
    public void AnOutingCalledOffAwayFromHomeResumesOnArrivalWhetherOrNotTheCityIsReloaded()
    {
        const double window = Day * 1440 + 870, stops = window + 8;
        Func<double, WeatherSample> weather = at => at < stops ? WeatherSample.Rain : WeatherSample.Dry;
        var settings = new WeatherSettings { RainOutdoorShare = 0, RainOptionalOutingMultiplier = 0 };
        CityState Away()
        {
            var state = People(2, 2);
            state.Places.Add(new Place { Id = "shop", Name = "Shop", Kind = PlaceKind.Shop, Capacity = 10, Position = new(1600, 0, 0) });
            var early = new Town(state, weather, settings); early.Run(Day * 1440 + 800);
            var person = state.Citizens[0]; Assert.True(ResidentLifecycle.IsSafelyHome(person));
            person.PlaceId = "shop"; person.Activity = Activity.Shop; person.NextEventMinute = person.ActivityUntilMinute = window;
            return Reload(state);
        }
        var whole = new Town(Away(), weather, settings); whole.Run(stops + 1);
        var walking = whole.State.Citizens[0];
        Assert.Equal(CitizenPhase.Travelling, walking.Phase); Assert.True(walking.W!.RainedOff); double home = walking.NextEventMinute;
        whole.Run(home + 1); Assert.Equal(RainWords.GoingOutSoon, RainWords.For(walking, whole.State.Minute));
        whole.Run(home + 30); Assert.Contains(walking.RecentVisits, v => v.Activity == Activity.Leisure && v.AtMinute > home);
        whole.Run(Midnight); string expected = DevelopmentChain.Write(whole.State);
        for (double cut = window - 1; cut < home + 30; cut += 3)
        {
            var before = new Town(Away(), weather, settings); before.Run(cut);
            var after = new Town(Reload(before.State), weather, settings); after.Run(Midnight);
            Assert.Equal(expected, DevelopmentChain.Write(after.State));
        }
    }

    [Fact]
    public void DisabledOrUnknownWeatherChangesNothing()
    {
        string Run(WeatherSettings settings, WeatherSample sample, out int reads)
        {
            var town = new Town(People(), _ => sample, settings); town.Run(Midnight); reads = town.Sky.Reads; Assert.Equal(0, town.City.Rain.Total);
            foreach (var p in town.State.Citizens) p.W = null;
            return DevelopmentChain.Write(town.State);
        }
        string off = Run(new WeatherSettings { Enabled = false }, WeatherSample.Rain, out int none); Assert.Equal(0, none);
        Assert.Equal(off, Run(new WeatherSettings(), WeatherSample.Unknown, out _));
        Assert.Equal(off, Run(new WeatherSettings(), WeatherSample.Dry, out _));
    }

    [Fact]
    public void AHouseholdOutingMovesIndoorsTogetherAndStillCounts()
    {
        int moved = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            var dry = new Town(People(60, 3, seed), Dry, outings: true); dry.Run(Midnight - 1);
            var planned = dry.State.Citizens.Where(p => Outing(p) is { } o && OutdoorVenues.IsId(o.VenueId)).Select(p => p.HomeId).ToHashSet();
            var wet = new Town(People(60, 3, seed), _ => WeatherSample.Rain, new WeatherSettings { RainOutdoorShare = 0 }, outings: true); wet.Run(Midnight - 1);
            foreach (var family in wet.State.Citizens.Where(p => planned.Contains(p.HomeId) && Outing(p) != null).GroupBy(p => p.HomeId))
            {
                var venues = family.Select(p => Outing(p)!.VenueId).Distinct().ToArray(); Assert.Single(venues);
                var home = new Household(family.Key, wet.State.Citizens.Where(p => p.HomeId == family.Key).ToArray());
                bool indoors = !OutdoorVenues.IsId(venues[0]); if (indoors) moved++;
                Assert.Equal(indoors ? OutingOutcome.Held : OutingOutcome.Cancelled, HouseholdOutings.Outcome(home, Day));
            }
        }
        Assert.True(moved > 0);
        static PlanItem? Outing(CitizenState p) => p.Plan!.Items.FirstOrDefault(i => i.Kind == PlanItemKind.Outing);
    }

    [Fact]
    public void ReactionCapturesRoundTripAndRejectDamage()
    {
        var state = People(2); double now = state.Minute; var person = state.Citizens[0];
        foreach (var capture in new[] { WeatherCommitment.Shelter(now + 20), WeatherCommitment.Shelter(now, WeatherCommitment.SeeksIndoors), WeatherCommitment.Shelter(now, WeatherCommitment.HeadsHome),
            WeatherCommitment.Resume(now + 5), WeatherCommitment.Resume(now, WeatherCommitment.GoesOutAgain), WeatherCommitment.IndoorOuting(now) })
        {
            person.W = capture; Assert.Equal(15, capture.ToWire().Length);
            var read = Reload(state).Citizens[0].W!;
            Assert.Equal((capture.Kind, capture.Boundary, capture.Weather, capture.Value), (read.Kind, read.Boundary, read.Weather, read.Value));
        }
        foreach (var capture in new[] { WeatherCommitment.Shelter(now + 61), WeatherCommitment.Shelter(now + 1, WeatherCommitment.HeadsHome), WeatherCommitment.IndoorOuting(now + 1) })
        {
            person.W = capture; Assert.NotNull(capture.Fault(now, now + 500));
            Assert.ThrowsAny<Exception>(() => { if (DevelopmentChain.Read(DevelopmentChain.Write(state)).Status != SaveReadStatus.Loaded) throw new Exception(); });
        }
        string wire = WeatherCommitment.Shelter(now).ToWire();
        foreach (string damage in new[] { "1S1" + wire.Substring(3), "1S20" + wire.Substring(4), "1S24" + wire.Substring(4), "1R21" + wire.Substring(4), "1R13" + wire.Substring(4), "1X21" + wire.Substring(4) })
            Assert.Throws<FormatException>(() => WeatherCommitment.Parse(damage));
    }

    [Fact]
    public void InspectorExplainsRainAndTheOutdoorShareIsConfigurable()
    {
        double start = Busiest(); var town = new Town(People(), RainBetween(start, start + 1000)); town.Run(start + 1);
        var leaving = town.State.Citizens.First(p => p.W?.Awaiting == true);
        Assert.Contains(RainWords.LeavingSoon, town.City.Inspect(leaving.Identity.Id)!.HeadingReason);
        town.Run(leaving.NextEventMinute);
        Assert.Contains(RainWords.GettingOut, town.City.Inspect(leaving.Identity.Id)!.HeadingReason);
        Assert.Contains("left for home", town.City.Rain.Text()); Assert.Equal("", default(RainTally).Text());
        var logs = new List<string>(); var settings = JsonConvert.DeserializeObject<PrototypeSettings>("{\"WeatherRainOutdoorShare\":3}")!;
        settings.Weather.Clamp(logs.Add); Assert.Equal(1, settings.WeatherRainOutdoorShare); Assert.Single(logs);
        Assert.Equal(.1, new PrototypeSettings().WeatherRainOutdoorShare);
    }
}
