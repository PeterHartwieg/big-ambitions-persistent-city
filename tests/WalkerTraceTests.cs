using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class WalkerTraceTests
{
    private static WalkerStep Step(double x, bool minute = true, double speed = 2, bool red = false, bool path = true, double player = 20)
        => new WalkerStep(new Position(x, 0, 0), minute, speed, false, red, path, player, .2);

    private static List<string> Walk(WalkerStep last, WalkerStep after, bool touching = false)
    {
        var lines = new List<string>(); var trace = new WalkerTrace { Write = lines.Add };
        trace.Detail(true);
        for (int i = 0; i < 4; i++) { trace.Begin(i, i * .02); trace.Observe("a", i == 3 ? last : Step(i * .04), .02, i * .02, (_, _) => touching); }
        trace.Begin(4, .08); trace.Observe("a", after, .02, .08, (_, _) => touching);
        return lines;
    }

    [Theory]
    [InlineData(false, 0, false, true, 20, false, WalkerStopCause.ClockHeld)]
    [InlineData(true, 0, false, true, 20, false, WalkerStopCause.CaughtUp)]
    [InlineData(true, 2, true, true, 20, false, WalkerStopCause.RedLight)]
    [InlineData(true, 2, false, false, 20, false, WalkerStopCause.NoPath)]
    [InlineData(true, 2, false, true, .8, false, WalkerStopCause.Player)]
    [InlineData(true, 2, false, true, 20, true, WalkerStopCause.OtherPerson)]
    [InlineData(true, 2, false, true, 20, false, WalkerStopCause.Unknown)]
    public void AStopNamesItsCause(bool minute, double speed, bool red, bool path, double player, bool touching, WalkerStopCause cause)
    {
        var at = Step(.12, minute, speed, red, path, player);
        Assert.Contains("cause=" + cause, Assert.Single(Walk(at, at, touching)));
    }

    [Fact]
    public void TheMinuteSummaryCountsStopsPathsAndJumps()
    {
        var lines = new List<string>(); var trace = new WalkerTrace { Write = lines.Add };
        double x = 0;
        for (int i = 0; i < 100; i++)
        {
            trace.Begin(i, i * .02);
            if (i == 30) trace.Path("b", default, WalkerPathCause.NextCorner, true, i * .02);
            if (i < 40 || i > 44) x += .04;
            trace.Observe("a", Step(x, i < 39 || i > 43, i < 39 || i > 43 ? 2 : 0), .02, i * .02);
        }
        trace.Jump("a", default, new Position(3, 0, 0), "faded out");
        trace.Begin(100, 61);
        string line = Assert.Single(lines);
        Assert.Contains("people=1 ", line); Assert.Contains("stops=1 under_half_a_second=1 causes=[ClockHeld=1]", line);
        Assert.Contains("new_paths=1 [NextCorner=1]", line); Assert.Contains("stops_after_someone_elses=1", line); Assert.Contains("jumps=1", line);
    }

    private static Route Walk(TravelMode second) => new Route { Legs = new()
    {
        new RouteLeg { From = new Position(0, 0, 0), To = new Position(12, 0, 0), Minutes = 2, Mode = TravelMode.Walk },
        new RouteLeg { From = new Position(12, 0, 0), To = new Position(18, 0, 0), Minutes = 1, Mode = TravelMode.Walk },
        new RouteLeg { From = new Position(18, 0, 0), To = new Position(30, 0, 0), Minutes = 2, Mode = second }
    } };

    [Theory]
    [InlineData(TravelMode.Walk, 1.8, .5, 2.3)]
    [InlineData(TravelMode.Walk, 4.8, .5, 5)]
    [InlineData(TravelMode.Walk, 1.8, 0, 1.8)]
    [InlineData(TravelMode.Walk, 1.8, double.NaN, 1.8)]
    [InlineData(TravelMode.Subway, 1.8, .5, 2.3)]
    [InlineData(TravelMode.Subway, 2.8, .5, 3 - WalkerFollow.TransferMarginMinutes)]
    [InlineData(TravelMode.Subway, 3.5, .5, 3.5)]
    public void PeopleWalkOnPastTheirPlanButNotIntoARide(TravelMode second, double plan, double lead, double expected)
    {
        var route = Walk(second);
        double at = WalkerFollow.WalkOn(route, WalkerFollow.Sample(route, plan), lead);
        Assert.Equal(expected, at, 9);
        if (plan < 3) Assert.Equal(TravelMode.Walk, WalkerFollow.Sample(route, at).Mode);
    }

    [Fact]
    public void SomeoneJustOutOfADoorDoesNotStopWhileTheCityTakesMostOfASecondOverANewMinute()
    {
        const double frame = 1.0 / 60, pace = 2, minutes = 1.0 / 180;
        var route = new Route { Legs = new() { new RouteLeg { From = new Position(0, 0, 0), To = new Position(600, 0, 0), Minutes = 100, Mode = TravelMode.Walk } } };
        double clock = 0, plan = 0, body = 0, x = 0, slowest = pace;
        for (int i = 0; i < 1800; i++)
        {
            clock += minutes;
            if ((i + 150) % 180 >= 50) plan = clock;
            double goal = WalkerFollow.WalkOn(route, WalkerFollow.Sample(route, plan), clock - plan);
            body = WalkerFollow.Advance(route, body, goal, new Position(x, 0, 0));
            double lag = WalkerFollow.RouteMetres(route, body, goal), speed = WalkerFollow.CommandSpeed(pace * WalkerFollow.PaceFactor(lag), lag, frame);
            double before = speed; x += speed * frame;
            Assert.True(x <= clock * 6 + 1e-6);
            if (i > 20) slowest = System.Math.Min(slowest, before);
            if (i > 120) Assert.InRange(before, 1.5, pace);
        }
        Assert.True(slowest > WalkerTrace.StoppedMetresPerSecond);
    }

    [Theory]
    [InlineData(TravelMode.Walk, 1.0, 1.0, 1.0 + 1.0 / 3)]
    [InlineData(TravelMode.Walk, 1.9, 1.9, 1.9 + 1.0 / 3)]
    [InlineData(TravelMode.Walk, 1.0, 2.5, 2.5)]
    [InlineData(TravelMode.Subway, 1.0, 1.0, 1.0 + 1.0 / 3)]
    [InlineData(TravelMode.Subway, 2.9, 2.9, 3 - WalkerFollow.TransferMarginMinutes)]
    [InlineData(TravelMode.Car, 3.5, 3.5, 3.5)]
    public void ClearRoadKeepsWalkersMovingAcrossTheRoadWithoutEnteringARide(TravelMode second, double body, double goal, double expected)
    {
        var route = Walk(second);
        double at = WalkerFollow.ClearRoad(route, body, goal);
        Assert.Equal(expected, at, 6);
        if (body < 3) Assert.Equal(TravelMode.Walk, WalkerFollow.Sample(route, at).Mode);
    }

    private sealed class CrossingLight { public bool HasLight = true, RedForCars; }

    [Fact]
    public void CrossingHoldStopsAtSidewalkEntryAndPermitsPlacedOrWarpedCrossings()
    {
        var hold = new CrossingHold<string, CrossingLight>();
        var light = new CrossingLight { RedForCars = false };
        hold.BeginPlacement(keepActive: false);
        hold.EndPlacement();
        hold.Enter("c1", light);
        Assert.True(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        Assert.True(hold.Held);
        Assert.True(hold.Active);

        hold.BeginPlacement(keepActive: true);
        hold.EndPlacement();
        Assert.True(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        Assert.True(hold.Held);
        Assert.True(hold.Active);

        hold.BeginPlacement(keepActive: true);
        hold.NotePlaced("c1");
        hold.EndPlacement();
        Assert.False(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        Assert.False(hold.Held);
        Assert.True(hold.Active);

        hold.Exit("c1");
        Assert.False(hold.Active);

        hold.BeginPlacement(keepActive: false);
        hold.NotePlaced("c2");
        hold.EndPlacement();
        Assert.False(hold.Active);
        hold.Enter("c2", light);
        Assert.False(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        Assert.False(hold.Held);
        Assert.True(hold.Active);

        hold.Clear();
        hold.Enter("c1", null);
        Assert.False(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        Assert.False(hold.Held);
        Assert.True(hold.Active);

        hold.Exit("c1");
        Assert.False(hold.Active);
    }

    [Fact]
    public void CrossingHoldPermitsSidewalkEntryOnceTrafficLightTurnsRedForCars()
    {
        var hold = new CrossingHold<string, CrossingLight>();
        var light = new CrossingLight { RedForCars = false };
        hold.Enter("c1", light);
        Assert.True(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        light.RedForCars = true;
        Assert.False(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
        light.RedForCars = false;
        Assert.False(hold.Evaluate(_ => true, l => l.HasLight, l => l.RedForCars));
    }
}
