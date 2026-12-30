using System;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class EstimatedRoutesTests
{
    private static readonly Position A = new(0, 0, 0), B = new(300, 0, 0), Corner = new(0, 0, 100);

    private sealed class EstimatePlanner : IRoutePlanner
    {
        public bool WorkIsFar;
        public int Further;
        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
        {
            bool far = WorkIsFar && (to.Id == "work" || from.Id == "work");
            if (far && preferences.WalkingToleranceMetres < CitySimulator.FurtherWalkingMetres) return null;
            if (far) Further++;
            return EstimatedRoutes.Walk(from.Position, to.Position, 6, 100000);
        }
    }

    private static CityState City(int count) => Population.Create(Enumerable.Range(0, count).Select(i => new CitizenIdentity
        { Id = "rlo:flare:c" + i, Name = "Citizen " + i, Age = 30, District = "a", Persona = Persona.Commuter, AppearanceSeed = i + 1 }), new[]
        {
            new Place { Id = "home", Name = "Home", District = "a", Kind = PlaceKind.Home, Capacity = count, Position = A },
            new Place { Id = "work", Name = "Work", District = "a", Kind = PlaceKind.Work, Capacity = count, Position = B },
            new Place { Id = "shop", Name = "Shop", District = "a", Kind = PlaceKind.Shop, Position = new Position(200, 0, 80) },
            new Place { Id = "leisure", Name = "Leisure", District = "a", Kind = PlaceKind.Leisure, Position = new Position(10, 0, 90) }
        }, "rlo-test-city", "0.40.4", 7, 1440);

    private static Route Around(Position from, Position to) => new()
    {
        Legs = new() { new RouteLeg { From = from, To = Corner, Minutes = 10, Mode = TravelMode.Walk },
            new RouteLeg { From = Corner, To = to, Minutes = 30, Mode = TravelMode.Walk } }
    };

    [Fact]
    public void AnEstimatedWalkIsLongerThanTheStraightLineAndKeepsTheWalkingLimit()
    {
        var route = EstimatedRoutes.Walk(A, B, 6, 1200)!;
        Assert.Equal(300 * EstimatedRoutes.WalkDetour / 6, route.Minutes, 9);
        Assert.True(EstimatedRoutes.IsWalk(Assert.Single(route.Legs)));
        Assert.Null(EstimatedRoutes.Walk(A, B, 6, 350));
        Assert.True(EstimatedRoutes.Walk(A, A, 6, 1200)!.Minutes > 0);
    }

    [Fact]
    public void AnEstimatedDriveJoinsWithItsWalksIntoAValidCarTrip()
    {
        var preferences = new TravelPreferences { OwnsCar = true, WalkingToleranceMetres = 1200 };
        var end = Enumerable.Range(0, 40).Select(i => new Position(B.X + i, 0, 0)).First(p => EstimatedRoutes.Drive(Corner, p, 1.0 / 3) != null);
        var drive = EstimatedRoutes.Drive(Corner, end, 1.0 / 3)!;
        var joined = TransportComposition.Join(EstimatedRoutes.Walk(A, Corner, 6, 1200), drive, EstimatedRoutes.Walk(end, new Position(end.X + 10, 0, 0), 6, 1200))!;
        Assert.True(TransportComposition.Valid(joined, A, new Position(end.X + 10, 0, 0), preferences, Corner));
        Assert.InRange(drive.Minutes, Position.Distance(Corner, end) / 31.5, 60);
        Assert.Equal(drive.Minutes, EstimatedRoutes.Drive(Corner, end, 1.0 / 3)!.Minutes);
        int drivable = Enumerable.Range(0, 2000).Count(i => EstimatedRoutes.Drive(new Position(i, 0, 3 * i), new Position(700 - i, 0, 90), 1.0 / 3) != null);
        Assert.InRange(drivable, 800, 1000);
        Assert.Null(EstimatedRoutes.Drive(B, B, 1.0 / 3));
    }

    [Fact]
    public void RealWalksReplaceEstimatesWithoutMovingTheArrival()
    {
        var estimate = EstimatedRoutes.Walk(A, B, 6, 1200)!;
        var real = EstimatedRoutes.WithRealWalks(estimate, Around)!;
        Assert.Equal(estimate.Minutes, real.Minutes, 9);
        Assert.Equal(2, real.Legs.Count);
        Assert.DoesNotContain(real.Legs, EstimatedRoutes.IsWalk);
        Assert.Equal(estimate.Minutes / 4, real.Legs[0].Minutes, 9);
        Assert.Equal((A, Corner, B), (real.Legs[0].From, real.Legs[0].To, real.Legs[1].To));
        Assert.Null(EstimatedRoutes.WithRealWalks(estimate, (_, _) => null));
    }

    [Fact]
    public void WalkersUnderWayGetRealPathsArriveOnTimeAndSave()
    {
        var a = new CitySimulator(City(40), new EstimatePlanner());
        var b = new CitySimulator(City(40), new EstimatePlanner());
        int changed = 0;
        for (double minute = 1440; minute <= 1440 * 3; minute += 7)
        {
            a.AdvanceTo(minute); b.AdvanceTo(minute);
            foreach (var person in b.State.Citizens.Where(c => c.Journey?.Legs.Any(EstimatedRoutes.IsWalk) == true).ToArray())
            {
                double arrives = person.NextEventMinute;
                Assert.True(b.GiveRealWalks(person, Around)); changed++;
                Assert.Equal(arrives, person.NextEventMinute);
                Assert.Equal(arrives, person.DepartureMinute + person.Journey!.Minutes, 6);
            }
            Assert.True(b.ActiveJourneyIndexMatchesState());
        }
        Assert.True(changed > 40);
        Assert.Equal(a.State.Citizens.Select(c => (c.PlaceId, c.Phase, c.CompletedJourneys, c.NextEventMinute)),
            b.State.Citizens.Select(c => (c.PlaceId, c.Phase, c.CompletedJourneys, c.NextEventMinute)));
        Assert.Equal(SaveReadStatus.Loaded, SaveWire.Read(SaveCodec.Write(b.State)).Status);
        Assert.False(b.GiveRealWalks(b.State.Citizens.First(c => c.Phase == CitizenPhase.AtPlace), Around));
    }

    [Fact]
    public void WhoeverWorksFarFromTheSubwayWalksFurtherToGetThere()
    {
        var planner = new EstimatePlanner { WorkIsFar = true };
        var state = City(40);
        foreach (var person in state.Citizens) person.Preferences = new TravelPreferences { AllowTransit = true, WalkingToleranceMetres = 700 };
        var engine = new CitySimulator(state, planner);
        int working = 0;
        for (double minute = 1440; minute <= 1440 * 4; minute += 10)
        {
            engine.AdvanceTo(minute);
            Assert.DoesNotContain(engine.State.Citizens, c => c.Phase == CitizenPhase.WaitingForRoute);
            working += engine.State.Citizens.Count(c => c.Phase == CitizenPhase.AtPlace && c.Activity == Activity.Work);
        }
        Assert.True(planner.Further > 40 && working > 1000);
        Assert.All(engine.State.Citizens, c => Assert.Equal(700, c.Preferences.WalkingToleranceMetres));
    }

    private sealed class RealPlanner : IResumableRoutePlanner
    {
        public bool UsualWay = true, AnyWay = true;
        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
            => !AnyWay || !UsualWay && preferences.WalkingToleranceMetres < CitySimulator.FurtherWalkingMetres ? null : Around(from.Position, to.Position);
        public IRoutePlanningJob Begin(RouteRequest request) => new Job(this, request);
        private sealed class Job : IRoutePlanningJob
        {
            private readonly RealPlanner owner; private readonly RouteRequest request; private int slices;
            public Job(RealPlanner owner, RouteRequest request) { this.owner = owner; this.request = request; }
            public bool Continue(double budgetMilliseconds) => ++slices > 2;
            public Route? Result => owner.Plan(request.From, request.To, request.DepartureMinute, request.Preferences);
            public void Dispose() { }
        }
    }

    [Theory]
    [InlineData(true, true, 5)] [InlineData(false, true, 5)] [InlineData(true, true, 45)] [InlineData(false, false, 5)]
    public void ACancelledSkipGivesEverybodyUnderWayARealTrip(bool usual, bool any, int after)
    {
        var state = City(30);
        var engine = new CitySimulator(state, new EstimatePlanner());
        double now = 1440;
        while (!state.Citizens.Any(c => c.Phase == CitizenPhase.Travelling)) engine.AdvanceTo(++now);
        engine.AdvanceTo(now += after);
        var travelling = state.Citizens.Where(c => c.Phase == CitizenPhase.Travelling).ToArray();
        Assert.NotEmpty(travelling);
        foreach (var person in travelling)
        {
            person.Preferences.WalkingToleranceMetres = 700;
            person.Journey = new Route { Legs = new() { new RouteLeg { From = person.Journey!.Legs[0].From, To = person.Journey.Legs[0].To,
                Mode = person == travelling[0] ? TravelMode.Car : TravelMode.Walk, Minutes = person.Journey.Minutes, ServiceId = EstimatedRoutes.Service } } };
        }
        var driver = travelling[0];
        driver.Preferences.OwnsCar = true;
        driver.Car = new CarState { Id = driver.Identity.Id + ":car", ParkedPosition = driver.Journey!.Legs[0].From };
        var refit = new EstimatedTripRefit(); var planner = new RealPlanner { UsualWay = usual, AnyWay = any };
        int frames = 0;
        while (!refit.Continue(engine, planner, (_, _) => null, A, 0)) Assert.True(++frames < 2000);
        Assert.Equal(any ? travelling.Length : 0, refit.Replaced); Assert.Equal(any ? 0 : travelling.Length, refit.Unreachable);
        foreach (var person in travelling)
        {
            Assert.Equal(!any, person.Journey!.Legs.Any(l => l.ServiceId == EstimatedRoutes.Service));
            Assert.Equal(person.NextEventMinute, person.DepartureMinute + person.Journey.Minutes, 6);
            Assert.True(person.NextEventMinute > engine.State.Minute);
        }
        if (any) Assert.True(engine.ActiveJourneyIndexMatchesState());
        if (any) Assert.Equal(SaveReadStatus.Loaded, SaveWire.Read(SaveCodec.Write(state)).Status);
        engine.AdvanceTo(now + 60);
        Assert.All(travelling, c => Assert.True(c.CompletedJourneys > 0));
    }

    [Fact]
    public void ATripThatChangesOrStartsWhileTheOthersAreReplacedIsNotForgotten()
    {
        var state = City(30);
        var engine = new CitySimulator(state, new EstimatePlanner());
        double now = 1440;
        while (state.Citizens.Count(c => c.Phase == CitizenPhase.Travelling) < 2) engine.AdvanceTo(++now);
        var changed = state.Citizens.First(c => c.Phase == CitizenPhase.Travelling);
        var refit = new EstimatedTripRefit(); var planner = new RealPlanner();
        Assert.False(refit.Continue(engine, planner, (_, _) => null, changed.Journey!.Legs[0].From, 0));
        foreach (var person in state.Citizens.Where(c => c.Phase == CitizenPhase.Travelling))
        {
            var leg = person.Journey!.Legs[0];
            person.Journey = new Route { Legs = new() { new RouteLeg { From = leg.From, To = leg.To, Mode = leg.Mode, Minutes = leg.Minutes, ServiceId = leg.ServiceId } } };
        }
        int before = state.Citizens.Count(c => c.Phase == CitizenPhase.Travelling);
        while (state.Citizens.Count(c => c.Phase == CitizenPhase.Travelling) <= before) engine.AdvanceTo(++now);
        int frames = 0;
        while (!refit.Continue(engine, planner, (_, _) => null, A, 0)) Assert.True(++frames < 2000);
        Assert.DoesNotContain(state.Citizens, c => c.Journey != null && EstimatedRoutes.Has(c.Journey));
    }
}
