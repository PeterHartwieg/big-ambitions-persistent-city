using System;
using System.Collections.Generic;
using PersistentCity.Core;
using PersistentCity.Runtime;
using UnityEngine;
using UnityEngine.AI;
using Xunit;

namespace PersistentCity.Tests;

[Collection(StreetFoodHooks.Collection)]
public sealed class WalkerCrowdYieldTests
{
    private const double Now = 1440 + 480;
    private static readonly Position East = new(1, 0, 0), West = new(-1, 0, 0), North = new(0, 0, 1);

    [Fact]
    public void AvoidancePriorityIsDeterministicAndInRange()
    {
        Assert.Equal(50, WalkerCrowdYield.AvoidancePriority(""));
        var seen = new HashSet<int>();
        for (int i = 0; i < 100; i++)
        {
            string id = "resident-" + i;
            int priority = WalkerCrowdYield.AvoidancePriority(id);
            Assert.InRange(priority, WalkerCrowdYield.MinimumAvoidancePriority, WalkerCrowdYield.MaximumAvoidancePriority);
            Assert.Equal(priority, WalkerCrowdYield.AvoidancePriority(id));
            seen.Add(priority);
        }
        Assert.True(seen.Count > 15);
    }

    [Fact]
    public void TieBreakIsAntisymmetricAndAlignedWithAvoidancePriority()
    {
        string[] ids = { "alice", "bob", "charlie", "dana", "evan", "fiona" };
        for (int i = 0; i < ids.Length; i++)
            for (int j = i + 1; j < ids.Length; j++)
            {
                bool aYields = WalkerCrowdYield.ShouldYieldTieBreak(ids[i], ids[j]);
                bool bYields = WalkerCrowdYield.ShouldYieldTieBreak(ids[j], ids[i]);
                Assert.NotEqual(aYields, bYields);
                int pa = WalkerCrowdYield.AvoidancePriority(ids[i]);
                int pb = WalkerCrowdYield.AvoidancePriority(ids[j]);
                if (pa != pb) Assert.Equal(pa > pb, aYields);
            }
    }

    [Fact]
    public void IsReversingDetectsSharpBackwardVelocityOnlyAboveSpeedThreshold()
    {
        Assert.False(WalkerCrowdYield.IsReversing(East, new Position(1.4, 0, 0)));
        Assert.False(WalkerCrowdYield.IsReversing(East, new Position(0, 0, 1.4)));
        Assert.False(WalkerCrowdYield.IsReversing(East, new Position(-0.15, 0, 0)));
        Assert.True(WalkerCrowdYield.IsReversing(East, new Position(-0.5, 0, 0)));
        Assert.True(WalkerCrowdYield.IsReversing(East, new Position(-0.4, 0, 0.5)));
        Assert.False(WalkerCrowdYield.IsReversing(East, new Position(double.NaN, 0, 0)));
    }

    [Fact]
    public void HeadOnEncounterYieldsExactlyOneWalkerWithNoDeadlock()
    {
        var a = new CrowdWalker("walker-a", new Position(10, 0, 0), East, true, false);
        var b = new CrowdWalker("walker-b", new Position(11, 0, 0.1), West, true, false);
        var list = new List<CrowdWalker> { a, b };
        var stateA = default(WalkerYieldState);
        var stateB = default(WalkerYieldState);
        bool aYields = WalkerCrowdYield.Evaluate(ref stateA, a.Id, a.Position, a.Direction, default, list, 10.0);
        bool bYields = WalkerCrowdYield.Evaluate(ref stateB, b.Id, b.Position, b.Direction, default, list, 10.0);
        Assert.NotEqual(aYields, bYields);
        Assert.Equal(WalkerCrowdYield.ShouldYieldTieBreak(a.Id, b.Id), aYields);
    }

    [Fact]
    public void ApproachingWalkerDoesNotYieldToAlreadyYieldingOrStationaryBlocker()
    {
        var yieldingOther = new List<CrowdWalker>
        {
            new("walker-b", new Position(11, 0, 0), West, false, true)
        };
        var stationaryOther = new List<CrowdWalker>
        {
            new("walker-b", new Position(11, 0, 0), default, false, false)
        };
        Assert.False(WalkerCrowdYield.HasBlocker("walker-a", new Position(10, 0, 0), East, default, yieldingOther));
        Assert.False(WalkerCrowdYield.HasBlocker("walker-a", new Position(10, 0, 0), East, default, stationaryOther));
    }

    [Fact]
    public void CrossingAndSameDirectionAndHeightRulesBehaveCleanly()
    {
        var crossing = new List<CrowdWalker> { new("cross", new Position(11, 0, -0.3), North, true, false) };
        Assert.True(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 0), East, default, crossing));

        var sameClose = new List<CrowdWalker> { new("lead", new Position(10.7, 0, 0.1), East, true, false) };
        var sameFar = new List<CrowdWalker> { new("lead", new Position(11.1, 0, 0.1), East, true, false) };
        Assert.True(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 0), East, default, sameClose));
        Assert.False(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 0), East, default, sameFar));

        var otherFloor = new List<CrowdWalker> { new("above", new Position(11, 2.5, 0), West, true, false) };
        Assert.False(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 0), East, default, otherFloor));

        double inv = 1.0 / Math.Sqrt(2);
        var diagDir = new Position(inv, 0, inv);
        var diagOther = new Position(10 + 1.35 * inv - 0.6 * inv, 0, 10 + 1.35 * inv + 0.6 * inv);
        var diagonalBlocker = new List<CrowdWalker> { new("diag", diagOther, new Position(-inv, 0, inv), true, false) };
        Assert.True(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 10), diagDir, default, diagonalBlocker));
    }

    [Fact]
    public void YieldHoldsForMinimumResumesEarlyWhenClearAndEnforcesMaximumAndCooldown()
    {
        var blocker = new List<CrowdWalker> { new("cross", new Position(11, 0, 0), North, true, false) };
        var empty = new List<CrowdWalker>();
        var state = default(WalkerYieldState);

        Assert.True(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, blocker, 5.0));
        Assert.True(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, empty, 5.2));
        Assert.False(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, empty, 5.4));
        Assert.False(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, blocker, 6.0));
        Assert.True(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, blocker, 7.5));
        Assert.True(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, blocker, 8.2));
        Assert.False(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, blocker, 8.6));
        Assert.False(WalkerCrowdYield.Evaluate(ref state, "self", new Position(10, 0, 0), East, default, blocker, 9.5));
    }

    [Fact]
    public void ReversalInCrowdTriggersYieldEvenWhenOtherIsBesideOrBehind()
    {
        var beside = new List<CrowdWalker> { new("neighbor", new Position(9.5, 0, 0.8), West, false, false) };
        var far = new List<CrowdWalker> { new("far", new Position(15, 0, 0), West, false, false) };
        Assert.True(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 0), East, new Position(-0.6, 0, 0), beside));
        Assert.False(WalkerCrowdYield.HasBlocker("self", new Position(10, 0, 0), East, new Position(-0.6, 0, 0), far));
    }

    [Fact]
    public void IsBehindOnLegAndDeflectedIntermediateCornerPreventOneEightyTurnarounds()
    {
        var from = new Position(0, 0, 0);
        var corner = new Position(10, 0, 0);
        var next = new Position(20, 0, 0);
        Assert.True(WalkerFollow.IsBehindOnLeg(from, corner, new Position(5.3, 0, 0.2), new Position(5.0, 0, 0)));
        Assert.False(WalkerFollow.IsBehindOnLeg(from, corner, new Position(5.1, 0, 0.2), new Position(5.0, 0, 0)));
        Assert.False(WalkerFollow.IsBehindOnLeg(from, corner, new Position(4.5, 0, 0.2), new Position(5.0, 0, 0)));

        var walkRoute = new Route
        {
            Legs = new()
            {
                new RouteLeg { From = from, To = corner, Minutes = 10, Mode = TravelMode.Walk },
                new RouteLeg { From = corner, To = next, Minutes = 10, Mode = TravelMode.Walk }
            }
        };
        var deflected = new Position(10.5, 0, 0.7);
        Assert.Equal(9.0, WalkerFollow.Advance(walkRoute, 9.0, 9.8, deflected), 9);
        Assert.True(WalkerFollow.ShouldHoldPastIntermediateCorner(walkRoute, WalkerFollow.Sample(walkRoute, 9.0), deflected));
        Assert.Equal(10.0, WalkerFollow.Advance(walkRoute, 9.0, 12.0, deflected), 9);
        Assert.Equal(1, WalkerFollow.Sample(walkRoute, 10.0).LegIndex);

        Assert.Equal(9.0, WalkerFollow.Advance(walkRoute, 9.0, 12.0, new Position(10.5, 0, 2.0)), 9);
        Assert.False(WalkerFollow.ShouldHoldPastIntermediateCorner(walkRoute, WalkerFollow.Sample(walkRoute, 9.0), new Position(10.5, 0, 2.0)));
        Assert.Equal(9.0, WalkerFollow.Advance(walkRoute, 9.0, 12.0, new Position(13.0, 0, 0.7)), 9);

        var transferRoute = new Route
        {
            Legs = new()
            {
                new RouteLeg { From = from, To = corner, Minutes = 10, Mode = TravelMode.Walk },
                new RouteLeg { From = corner, To = next, Minutes = 5, Mode = TravelMode.Subway }
            }
        };
        Assert.Equal(9.0, WalkerFollow.Advance(transferRoute, 9.0, 12.0, deflected), 9);
        Assert.False(WalkerFollow.ShouldHoldPastIntermediateCorner(transferRoute, WalkerFollow.Sample(transferRoute, 9.0), deflected));
    }

    [Fact]
    public void WalkerTraceClassifiesYieldStopAsOtherPerson()
    {
        var lines = new List<string>();
        var trace = new WalkerTrace { Write = lines.Add };
        trace.Detail(true);
        for (int i = 0; i < 4; i++)
        {
            trace.Begin(i, i * 0.02);
            var step = i == 3
                ? new WalkerStep(new Position(0.12, 0, 0), true, 0, false, false, true, 20, 0.5, yielding: true)
                : new WalkerStep(new Position(i * 0.04, 0, 0), true, 1.4, false, false, true, 20, 0.5);
            trace.Observe("a", step, 0.02, i * 0.02);
        }
        trace.Begin(4, 0.08);
        trace.Observe("a", new WalkerStep(new Position(0.12, 0, 0), true, 0, false, false, true, 20, 0.5, yielding: true), 0.02, 0.08);
        Assert.Contains("cause=OtherPerson", Assert.Single(lines));
    }

    private sealed class FixedWalk : IRoutePlanner
    {
        public Route Plan(Place a, Place b, double at, TravelPreferences p) => PhysicalWalkerFollowTests.Legs(a.Position, b.Position);
    }

    private sealed class CrowdFixture : IDisposable
    {
        internal readonly CitySimulator City;
        internal readonly PhysicalPopulation Bodies;
        internal PhysicalPedestrians Pool => PhysicalPedestrians.Last!;

        internal CrowdFixture(params (string Id, Position From, Position To)[] walkers)
        {
            StreetFoodHooks.Reset(); NavMesh.Reset(); AmbientPedestrians.Reserved.Clear(); PhysicalPedestrianBody.Unreachable = null;
            PhysicalPedestrians.VisiblePoint = null; PhysicalPedestrians.AppearOnScreen = false;
            NativeTravelPace.Focus = new Position(70, 0, 0); Time.Next(3);
            var ids = new List<CitizenIdentity>();
            var places = new List<Place>();
            for (int i = 0; i < walkers.Length; i++)
            {
                ids.Add(new CitizenIdentity { Id = walkers[i].Id, Name = walkers[i].Id, Age = 30, AppearanceSeed = i + 3 });
                places.Add(new Place { Id = "from-" + i, Name = "From " + i, Kind = PlaceKind.Home, Capacity = 4, Position = walkers[i].From });
                places.Add(new Place { Id = "to-" + i, Name = "To " + i, Kind = PlaceKind.Work, Capacity = 4, Position = walkers[i].To });
            }
            var state = Population.Create(ids, places, "crowd", "0.40.4", 3, Now);
            for (int i = 0; i < walkers.Length; i++)
            {
                var c = state.Citizens[i];
                c.HomeId = "from-" + i; c.DayPlaceId = "to-" + i; c.MealOuting = null;
                c.PlaceId = "from-" + i; c.Phase = CitizenPhase.Travelling; c.DestinationId = "to-" + i; c.DestinationActivity = Activity.Work;
                c.Journey = PhysicalWalkerFollowTests.Legs(walkers[i].From, walkers[i].To);
                c.DepartureMinute = Now; c.NextEventMinute = Now + c.Journey.Minutes; c.ActivityUntilMinute = Now + 300;
            }
            City = new CitySimulator(state, new FixedWalk());
            Bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, City, new MultimodalRoutes(),
                typeof(CrowdFixture).Assembly, new VendorBodyTests.Log(), 16, 4, 150, new DwellSpots());
        }

        internal void Run(float seconds = 0.2f, double minutes = 0.2)
        {
            City.AdvanceTo(City.State.Minute + minutes);
            Time.Next(seconds);
            Bodies.Update();
        }

        internal PhysicalPedestrianBody Body(string id) => Pool.Active[id];
        internal void Place(string id, Position at) => Body(id).Character.transform.position = PhysicalPedestrianBody.Vector(at);
        public void Dispose()
        {
            PhysicalPedestrianBody.Unreachable = null;
            NavMesh.Reset();
            PhysicalPedestrians.VisiblePoint = null;
            PhysicalPedestrians.AppearOnScreen = false;
            Bodies.Dispose();
        }
    }

    [Fact]
    public void PhysicalPopulationHeadOnWalkersYieldOneAndResumeOncePassed()
    {
        using var f = new CrowdFixture(
            ("a", new Position(40, 0, 0), new Position(100, 0, 0)),
            ("b", new Position(100, 0, 0), new Position(40, 0, 0)));
        f.Run(0.3f, 0.5);
        f.Run(0.3f, 0.5);
        Assert.True(f.Pool.Active.ContainsKey("a"));
        Assert.True(f.Pool.Active.ContainsKey("b"));
        f.Body("a").OnScreen = true;
        f.Body("b").OnScreen = true;
        f.Place("a", new Position(69.5, 0, 0));
        f.Place("b", new Position(70.4, 0, 0.1));
        f.City.AdvanceTo(Now + 15.5);
        Time.Next(0.2f);
        f.Bodies.Update();

        string yielder = WalkerCrowdYield.ShouldYieldTieBreak("a", "b") ? "a" : "b";
        string mover = yielder == "a" ? "b" : "a";
        Assert.Equal(0, f.Body(yielder).Speed);
        Assert.True(f.Body(mover).Speed > 0);

        int yielderTargetsBefore = f.Body(yielder).SetTargets;
        f.Place(mover, mover == "b" ? new Position(67.5, 0, 0.1) : new Position(72.5, 0, 0));
        f.Run(0.2f, 0.1);
        Assert.Equal(0, f.Body(yielder).Speed);
        f.Run(0.25f, 0.1);
        Assert.True(f.Body(yielder).Speed > 0);
        Assert.Equal(yielderTargetsBefore, f.Body(yielder).SetTargets);
    }

    [Fact]
    public void PhysicalPopulationReversingVelocityInCrowdPausesInsteadOfSpinning()
    {
        using var f = new CrowdFixture(
            ("a", new Position(40, 0, 0), new Position(100, 0, 0)),
            ("b", new Position(100, 0, 0), new Position(40, 0, 0)));
        f.Run(0.3f, 0.5);
        f.Run(0.3f, 0.5);
        f.Body("a").OnScreen = true;
        f.Body("b").OnScreen = true;
        f.Place("a", new Position(69.5, 0, 0));
        f.Place("b", new Position(68.9, 0, 0.7));
        f.Body("a").Agent.velocity = new Vector3(-0.8f, 0, 0);
        f.City.AdvanceTo(Now + 15.5);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.Equal(0, f.Body("a").Speed);
    }

    [Fact]
    public void PhysicalPopulationDeflectedPastIntermediateCornerHoldsThenAdvancesWithoutTurningBack()
    {
        using var f = new CrowdFixture(("a", new Position(40, 0, 0), new Position(100, 0, 0)));
        f.Run(0.3f, 0.5);
        f.Body("a").OnScreen = true;
        Assert.Equal(new Position(70, 0, 0), f.Body("a").Target);
        f.Place("a", new Position(68, 0, 0));
        f.City.AdvanceTo(Now + 14.5);
        Time.Next(0.2f);
        f.Bodies.Update();
        f.Place("a", new Position(70.4, 0, 0.6));
        f.Run(0.2f, 0.1);
        Assert.Equal(0, f.Body("a").Speed);
        Assert.Equal(new Position(70, 0, 0), f.Body("a").Target);

        f.City.AdvanceTo(Now + 16.0);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.Equal(new Position(100, 0, 0), f.Body("a").Target);
        Assert.True(f.Body("a").Speed > 0);
    }

    [Fact]
    public void PhysicalPopulationDeflectedPastCornerWithUnreachableNextLegDoesNotWalkBack()
    {
        using var f = new CrowdFixture(("a", new Position(40, 0, 0), new Position(100, 0, 0)));
        f.Run(0.3f, 0.5);
        f.Body("a").OnScreen = true;
        f.Place("a", new Position(68, 0, 0));
        f.City.AdvanceTo(Now + 14.5);
        Time.Next(0.2f);
        f.Bodies.Update();
        f.Place("a", new Position(70.4, 0, 0.6));
        PhysicalPedestrianBody.Unreachable = _ => true;
        f.City.AdvanceTo(Now + 16.0);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.Equal(0, f.Body("a").Speed);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.Equal(0, f.Body("a").Speed);
    }

    [Fact]
    public void PhysicalPopulationDoesNotAimAtBackwardProjectedPose()
    {
        using var f = new CrowdFixture(("a", new Position(40, 0, 0), new Position(100, 0, 0)));
        f.Run(0.3f, 0.5);
        f.Body("a").OnScreen = true;
        f.Place("a", new Position(43.8, 0, 0.2));
        PhysicalPedestrianBody.Unreachable = p => p.X >= 69.9;
        NavMesh.Sample = p => new Vector3(p.x - 0.5f, p.y, p.z);
        f.Body("a").Agent.hasPath = false;
        f.City.AdvanceTo(Now + 2.0);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.True(f.Body("a").Target.X >= 43.8, "target " + f.Body("a").Target);
    }

    [Fact]
    public void PhysicalPopulationDoesNotWalkBackToStalePoseTargetWhenLogicalIsBarelyAhead()
    {
        using var f = new CrowdFixture(("a", new Position(40, 0, 0), new Position(100, 0, 0)));
        f.Run(0.3f, 0.5);
        f.Body("a").OnScreen = true;
        PhysicalPedestrianBody.Unreachable = p => p.X >= 69.9;
        f.Body("a").Agent.hasPath = false;
        f.City.AdvanceTo(Now + 2.0);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.True(Math.Abs(f.Body("a").Target.X - 44.0) < 0.01);

        f.Place("a", new Position(44.25, 0, 0.4));
        f.City.AdvanceTo(Now + 2.15);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.True(f.Body("a").Target.X >= 44.25, "target " + f.Body("a").Target);
    }

    [Fact]
    public void PhysicalPopulationDoesNotRetargetToPoseBehindWalker()
    {
        using var f = new CrowdFixture(("a", new Position(40, 0, 0), new Position(100, 0, 0)));
        f.Run(0.3f, 0.5);
        PhysicalPedestrianBody.Unreachable = p => p.X >= 69.9;
        f.Body("a").Agent.hasPath = false;
        f.City.AdvanceTo(Now + 2.0);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.True(f.Body("a").Target.X < 69.9);

        int targetsBefore = f.Body("a").SetTargets;
        f.Place("a", new Position(46.0, 0, 0.5));
        f.City.AdvanceTo(Now + 2.5);
        Time.Next(0.2f);
        f.Bodies.Update();
        Assert.Equal(targetsBefore, f.Body("a").SetTargets);
        Assert.Equal(0, f.Body("a").Speed);
    }
}
