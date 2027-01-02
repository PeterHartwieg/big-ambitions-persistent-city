using System;
using System.Collections.Generic;
using Buildings;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;
using UnityEngine;
using UnityEngine.AI;
using Xunit;

namespace PersistentCity.Tests;

[Collection(StreetFoodHooks.Collection)]
public sealed class DoorEntryTests
{
    private const double Now = 1440 + 600;
    private static readonly Position Home = new(40, 0, 0);
    private static readonly Position HomeDoor = new(40, 0, -1.5);
    private static readonly Position Work = new(100, 0, 0);
    private static readonly Position WorkDoor = new(100, 0, -1.5);

    private sealed class Walk : IRoutePlanner
    {
        public Route Plan(Place a, Place b, double at, TravelPreferences p) => PhysicalWalkerFollowTests.Legs(a.Position, b.Position);
    }

    private sealed class DoorFixture : IDisposable
    {
        internal readonly CitySimulator City, Plain;
        internal readonly PhysicalPopulation Bodies;
        internal readonly DwellSpots Spots;
        internal readonly long FirstSequence = PhysicalPopulation.Telemetry.LastSequence;
        internal PhysicalPedestrians Pool => PhysicalPedestrians.Last!;
        internal CitizenState W => City.State.Citizens[0];

        internal DoorFixture(bool withBuildingDoor = true, bool waitingForOpening = false, bool withHomeDoor = false)
        {
            StreetFoodHooks.Reset();
            NavMesh.Reset();
            AmbientPedestrians.Reserved.Clear();
            PhysicalPedestrianBody.Unreachable = null;
            PhysicalPedestrians.VisiblePoint = null;
            PhysicalPedestrians.AppearOnScreen = false;
            CityManager.Instance = null;
            if (withBuildingDoor || withHomeDoor)
            {
                var manager = new CityManager();
                if (withBuildingDoor)
                {
                    var controller = new CityBuildingController();
                    var door = new Door();
                    door.doorTransform.position = PhysicalPedestrianBody.Vector(WorkDoor);
                    door.doorTransform.forward = new Vector3(0, 0, 1);
                    controller.entranceDoors.Add(door);
                    manager.cityBuildingControllers.Add(controller);
                }
                if (withHomeDoor)
                {
                    var homeController = new CityBuildingController();
                    var homeDoor = new Door();
                    homeDoor.doorTransform.position = PhysicalPedestrianBody.Vector(HomeDoor);
                    homeDoor.doorTransform.forward = new Vector3(0, 0, 1);
                    homeController.entranceDoors.Add(homeDoor);
                    manager.cityBuildingControllers.Add(homeController);
                }
                CityManager.Instance = manager;
            }
            NativeTravelPace.Focus = Work;
            Time.Next(3);
            City = new CitySimulator(Build(waitingForOpening), new Walk());
            Plain = new CitySimulator(Build(waitingForOpening), new Walk());
            Spots = new DwellSpots();
            Bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, City, new MultimodalRoutes(),
                typeof(DoorFixture).Assembly, new VendorBodyTests.Log(), 8, 3, 100, Spots);
        }

        private static CityState Build(bool waitingForOpening)
        {
            var ids = new List<CitizenIdentity> { new() { Id = "w", Name = "W", Age = 30, AppearanceSeed = 5 } };
            var work = new Place
            {
                Id = "work", Name = "Work", Kind = waitingForOpening ? PlaceKind.Shop : PlaceKind.Work, Capacity = 2, Position = Work,
                OpenMinute = waitingForOpening ? 631 : 0, CloseMinute = 1440
            };
            var state = Population.Create(ids, new[]
            {
                new Place { Id = "home", Name = "Home", Kind = PlaceKind.Home, Capacity = 2, Position = Home },
                work
            }, "door", "0.40.4", 5, Now);
            var c = state.Citizens[0];
            c.HomeId = "home";
            c.DayPlaceId = waitingForOpening ? "" : "work";
            c.MealOuting = null;
            c.PlaceId = "home";
            c.Phase = CitizenPhase.Travelling;
            c.DestinationId = "work";
            c.DestinationActivity = waitingForOpening ? Activity.Shop : Activity.Work;
            c.Journey = PhysicalWalkerFollowTests.Legs(Home, Work);
            c.DepartureMinute = Now;
            c.NextEventMinute = Now + c.Journey.Minutes;
            c.ActivityUntilMinute = Now + 300;
            return state;
        }

        internal void Tick(float seconds = 0.2f) { Time.Next(seconds); Bodies.Update(); }
        internal void Run(float seconds = 0.2f) { Advance(City.State.Minute + 0.0001); Tick(seconds); }
        internal void Advance(double minute) { City.AdvanceTo(minute); Plain.AdvanceTo(minute); }
        internal PhysicalPedestrianBody Body => Pool.Active["w"];
        internal bool Bound => Pool.Active.ContainsKey("w");
        internal void Place(Position at) => Body.Character.transform.position = PhysicalPedestrianBody.Vector(at);

        internal List<WalkerCorrection> Corrections()
        {
            var list = new List<WalkerCorrection>();
            PhysicalPopulation.Telemetry.Since(FirstSequence, list, out bool gap);
            Assert.False(gap);
            return list;
        }

        internal void AssertSameAsBodiesOff()
        {
            Bodies.BeforeSave();
            Plain.RefreshOptionalStops();
            Assert.Equal(SaveCodec.Write(Plain.State), SaveCodec.Write(City.State));
        }

        public void Dispose()
        {
            CityManager.Instance = null;
            NavMesh.Reset();
            PhysicalPedestrianBody.Unreachable = null;
            PhysicalPedestrians.VisiblePoint = null;
            PhysicalPedestrians.AppearOnScreen = false;
            Bodies.Dispose();
        }
    }

    [Fact]
    public void StateMachineWalksToApproachOpensDoorAndFadesOut()
    {
        var state = new DoorEntryState();
        var door = new Position(10, 0, 0);
        var approach = new Position(10, 0, 0.35);
        var start = new Position(10, 0, 2.0);

        bool immediate = state.Begin(door, approach, start, hasPath: true);
        Assert.False(immediate);
        Assert.Equal(DoorEntryPhase.Approaching, state.Phase);
        Assert.True(state.Active);
        Assert.False(state.NeedsPose);

        Assert.True(state.Advance(new Position(10, 0, 1.0), 0.2, hasPath: true, canFade: true, out bool entered, out float alpha));
        Assert.False(entered);
        Assert.Equal(1f, alpha);
        Assert.Equal(DoorEntryPhase.Approaching, state.Phase);

        Assert.True(state.Advance(new Position(10, 0, 0.45), 0.2, hasPath: true, canFade: true, out entered, out alpha));
        Assert.True(entered);
        Assert.Equal(DoorEntryPhase.Opening, state.Phase);
        Assert.True(state.NeedsPose);

        Assert.True(state.Advance(approach, 0.3, hasPath: false, canFade: true, out entered, out alpha));
        Assert.False(entered);
        Assert.Equal(DoorEntryPhase.Opening, state.Phase);
        Assert.True(state.CurrentPose().Active);
        Assert.True(state.CurrentPose().ArmPitchDegrees > 0);

        Assert.True(state.Advance(approach, DoorEntry.OpenSeconds, hasPath: false, canFade: true, out _, out alpha));
        Assert.Equal(DoorEntryPhase.Fading, state.Phase);
        Assert.Equal(1f, alpha);

        Assert.True(state.Advance(approach, DoorEntry.FadeSeconds * 0.5, hasPath: false, canFade: true, out _, out alpha));
        Assert.Equal(DoorEntryPhase.Fading, state.Phase);
        Assert.InRange(alpha, 0.45f, 0.55f);
        Assert.True(state.CurrentPose().Active);

        Assert.False(state.Advance(approach, DoorEntry.FadeSeconds, hasPath: false, canFade: true, out _, out alpha));
        Assert.Equal(DoorEntryPhase.Done, state.Phase);
        Assert.Equal(0f, alpha);
        Assert.False(state.Active);
        Assert.False(state.NeedsPose);
    }

    [Fact]
    public void StateMachineStartsOpeningWhenNearDoorAndSkipsOpeningWhenUnreachableFarAway()
    {
        var door = new Position(10, 0, 0);
        var approach = new Position(10, 0, 0.35);

        var close = new DoorEntryState();
        Assert.True(close.Begin(door, approach, new Position(10, 0, 0.4), hasPath: true));
        Assert.Equal(DoorEntryPhase.Opening, close.Phase);

        var nearBlocked = new DoorEntryState();
        Assert.True(nearBlocked.Begin(door, approach, new Position(10, 0, 1.0), hasPath: false));
        Assert.Equal(DoorEntryPhase.Opening, nearBlocked.Phase);
        Assert.False(nearBlocked.Advance(new Position(10, 0, 1.0), DoorEntry.OpenSeconds, hasPath: false, canFade: false, out _, out float alpha));
        Assert.Equal(DoorEntryPhase.Done, nearBlocked.Phase);
        Assert.Equal(0f, alpha);

        var distantFallback = new DoorEntryState();
        var fallbackAt = new Position(10, 0, 2.0);
        Assert.False(distantFallback.Begin(door, fallbackAt, fallbackAt, hasPath: false, canFade: true));
        Assert.Equal(DoorEntryPhase.Fading, distantFallback.Phase);
        Assert.False(distantFallback.NeedsPose);

        var farBlocked = new DoorEntryState();
        Assert.False(farBlocked.Begin(door, approach, new Position(10, 0, 3.0), hasPath: false, canFade: true));
        Assert.Equal(DoorEntryPhase.Fading, farBlocked.Phase);
        Assert.False(farBlocked.NeedsPose);
        Assert.False(farBlocked.CurrentPose().Active);

        var farOpaque = new DoorEntryState();
        Assert.False(farOpaque.Begin(door, approach, new Position(10, 0, 3.0), hasPath: false, canFade: false));
        Assert.Equal(DoorEntryPhase.Done, farOpaque.Phase);
        Assert.False(farOpaque.Active);
    }

    [Fact]
    public void StateMachineSkipsOpeningWhenFarApproachTimesOutOrLosesPathAndIgnoresInvalidDelta()
    {
        var door = new Position(10, 0, 0);
        var approach = new Position(10, 0, 0.35);
        var far = new Position(10, 0, 3.0);

        var timedOut = new DoorEntryState();
        timedOut.Begin(door, approach, far, hasPath: true);
        Assert.True(timedOut.Advance(far, double.NaN, hasPath: true, canFade: true, out bool entered, out _));
        Assert.False(entered);
        Assert.Equal(0, timedOut.ElapsedSeconds);
        Assert.True(timedOut.Advance(far, -1, hasPath: true, canFade: true, out entered, out _));
        Assert.False(entered);
        Assert.Equal(0, timedOut.ElapsedSeconds);
        Assert.True(timedOut.Advance(far, DoorEntry.ApproachTimeoutSeconds, hasPath: true, canFade: true, out entered, out _));
        Assert.False(entered);
        Assert.Equal(DoorEntryPhase.Fading, timedOut.Phase);
        Assert.False(timedOut.NeedsPose);

        var lostPath = new DoorEntryState();
        lostPath.Begin(door, approach, far, hasPath: true);
        Assert.True(lostPath.Advance(far, 0.1, hasPath: false, canFade: true, out entered, out _));
        Assert.False(entered);
        Assert.Equal(DoorEntryPhase.Fading, lostPath.Phase);
        Assert.False(lostPath.NeedsPose);

        var nearTimeout = new DoorEntryState();
        nearTimeout.Begin(door, approach, far, hasPath: true);
        Assert.True(nearTimeout.Advance(new Position(10, 0, 0.9), DoorEntry.ApproachTimeoutSeconds, hasPath: true, canFade: true, out entered, out _));
        Assert.True(entered);
        Assert.Equal(DoorEntryPhase.Opening, nearTimeout.Phase);
    }

    [Fact]
    public void OpeningAndFadingPosesAndBuildingFilterStayBounded()
    {
        Assert.False(DoorEntry.OpeningPose(0).Active);
        Assert.False(DoorEntry.OpeningPose(double.NaN).Active);
        var mid = DoorEntry.OpeningPose(DoorEntry.OpenSeconds * 0.55);
        Assert.True(mid.Active);
        Assert.InRange(mid.ArmPitchDegrees, 35, 65);
        Assert.InRange(mid.ArmInwardDegrees, 10, 25);
        Assert.InRange(mid.ForearmBendDegrees, 20, 45);
        Assert.InRange(mid.SpineLeanDegrees, 5, 10);

        var fadeStart = DoorEntry.FadingPose(0);
        var fadeMid = DoorEntry.FadingPose(DoorEntry.FadeSeconds * 0.5);
        var fadeEnd = DoorEntry.FadingPose(DoorEntry.FadeSeconds);
        Assert.True(fadeStart.ArmPitchDegrees > fadeMid.ArmPitchDegrees);
        Assert.True(fadeMid.ArmPitchDegrees > 0);
        Assert.False(fadeEnd.Active);

        Assert.Equal(1f, DoorEntry.FadeAlpha(0));
        Assert.InRange(DoorEntry.FadeAlpha(DoorEntry.FadeSeconds * 0.5), 0.49f, 0.51f);
        Assert.Equal(0f, DoorEntry.FadeAlpha(DoorEntry.FadeSeconds));
        Assert.Equal(0f, DoorEntry.FadeAlpha(double.NaN));

        Assert.True(DoorEntry.IsBuildingPlace(new Place { Id = "address:Main:1:home", Kind = PlaceKind.Home }));
        Assert.False(DoorEntry.IsBuildingPlace(null));
        Assert.False(DoorEntry.IsBuildingPlace(new Place { Id = "scene-park", Kind = PlaceKind.Leisure }));
        Assert.False(DoorEntry.IsBuildingPlace(new Place { Id = VendorNames.PlacePrefix + "v1", Kind = PlaceKind.Shop }));
    }

    [Fact]
    public void VisibleWalkerWalksToBuildingDoorFacesItPlaysOpenPoseAndFadesOut()
    {
        using var f = new DoorFixture(withBuildingDoor: true);
        f.Tick();
        Assert.True(f.Bound);
        var body = f.Body;
        body.OnScreen = true;

        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        Assert.True(f.Bound);
        for (int i = 0; i < 3 && Position.Distance(body.Target, new Position(100, 0, -1.15)) > 0.05; i++) f.Run(0.1f);

        Position expectedApproach = new(100, 0, -1.15);
        Assert.True(Position.Distance(body.Target, expectedApproach) < 0.05, "target " + body.Target);
        Assert.Equal(0, body.DoorOpenStarts);

        f.Place(expectedApproach);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(1, body.DoorOpenStarts);
        Assert.Equal(0, body.Speed);
        Assert.True(Position.Distance(body.Facing, WorkDoor) < 0.05);

        f.Run(0.3f);
        Assert.True(f.Bound);
        Assert.True(body.DoorPose.Active);
        f.Bodies.ApplyDoorPoses();
        Assert.True(body.DoorPoseApplies > 0);
        Assert.Equal(1f, body.Alpha);

        f.Run(0.4f);
        Assert.True(f.Bound);
        f.Run(0.25f);
        Assert.True(f.Bound);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);

        for (int i = 0; i < 4 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.Equal(0f, body.Alpha);
        Assert.True(body.DoorOpenEnds >= 1);
        Assert.Empty(f.Corrections());
        f.AssertSameAsBodiesOff();
    }

    [Fact]
    public void OffScreenWalkerSkipsDoorEntryAndReleasesImmediately()
    {
        using var f = new DoorFixture(withBuildingDoor: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = false;
        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        Assert.False(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Empty(f.Corrections());
        f.AssertSameAsBodiesOff();
    }

    [Fact]
    public void WalkerGoingOffScreenDuringDoorEntryReleasesCleanly()
    {
        using var f = new DoorFixture(withBuildingDoor: false);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(1, f.Bodies.DoorEntryBindings);

        body.OnScreen = false;
        f.Run(0.1f);
        Assert.False(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.True(body.DoorOpenEnds >= 1);
        Assert.Empty(f.Corrections());
    }

    [Fact]
    public void NewJourneyFromDoorCancelsDoorEntryAndRestoresFade()
    {
        using var f = new DoorFixture(withBuildingDoor: false);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        f.Run(0.2f);
        Assert.True(f.Bound);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);

        var next = PhysicalWalkerFollowTests.Legs(Work, Home);
        f.W.Phase = CitizenPhase.Travelling;
        f.W.Journey = next;
        f.W.DepartureMinute = f.City.State.Minute;
        f.W.NextEventMinute = f.City.State.Minute + next.Minutes;
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.Equal(1f, body.Alpha);
        Assert.True(body.DoorOpenEnds >= 1);
        Assert.Equal(next.Legs[0].To, body.Target);
    }

    [Fact]
    public void QueuedResidentWalksToDoorApproachAndPlaysDoorEntryWhenBuildingOpens()
    {
        using var f = new DoorFixture(withBuildingDoor: true, waitingForOpening: true);
        f.Tick();
        Assert.True(f.Bound);
        var body = f.Body;
        body.OnScreen = true;

        f.Advance(Now + 30);
        Assert.Equal(CitizenPhase.WaitingForOpening, f.W.Phase);
        f.Place(Work);
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) f.Run(0.2f);
        f.Run(0.2f);
        Assert.True(f.Spots.TryQueue(f.City.FindPlace("work"), out var line));
        Assert.True(f.Bound);
        Assert.Contains(body.Target, line!.Spots);

        f.Place(body.Target);
        f.Run(0.2f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);

        f.Advance(Now + 32);
        f.Run(0.2f);
        Assert.True(f.Bound);
        Position expectedApproach = new(100, 0, -1.15);
        Assert.True(Position.Distance(body.Target, expectedApproach) < 0.05, "queue entry target " + body.Target);

        f.Place(expectedApproach);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(1, body.DoorOpenStarts);
        Assert.True(Position.Distance(body.Facing, WorkDoor) < 0.05);

        for (int i = 0; i < 8 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.Equal(0f, body.Alpha);
        Assert.Empty(f.Corrections());
        f.AssertSameAsBodiesOff();
    }

    [Fact]
    public void ClosedBuildingArrivalWithoutQueueDoesNotPlayDoorEntry()
    {
        using var f = new DoorFixture(withBuildingDoor: false, waitingForOpening: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        Assert.Equal(CitizenPhase.WaitingForOpening, f.W.Phase);
        f.Place(Work);
        f.Run(0.1f);
        Assert.False(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void QueueEntryCancelsWhenCitizenStartsANewJourney()
    {
        using var f = new DoorFixture(withBuildingDoor: true, waitingForOpening: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) f.Run(0.2f);
        f.Run(0.2f);
        f.Place(body.Target);
        f.Run(0.2f);
        f.Advance(Now + 32);
        f.Run(0.2f);
        Assert.True(f.Bound);

        var next = PhysicalWalkerFollowTests.Legs(Work, Home);
        f.W.Phase = CitizenPhase.Travelling;
        f.W.Journey = next;
        f.W.DepartureMinute = f.City.State.Minute;
        f.W.NextEventMinute = f.City.State.Minute + next.Minutes;
        f.Run(0.2f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(Work, body.Target);

        f.Place(Work);
        f.Advance(f.City.State.Minute + 0.5);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.Equal(next.Legs[0].To, body.Target);
        for (int i = 0; i < 6; i++)
        {
            Time.Next(0.25f);
            f.Pool.BeforeNavigation?.Invoke();
            if (!body.Agent.isStopped)
            {
                double d = Position.Distance(body.Position, body.Target), step = body.Speed * 0.25;
                f.Place(d <= step ? body.Target : Position.Lerp(body.Position, body.Target, step / d));
            }
            f.Bodies.Update();
        }
        Assert.True(body.Position.X >= f.City.PositionOf(f.W).X - WalkerFollow.AheadToleranceMetres, "outran logical pose after queue cancel at " + body.Position.X);
    }

    [Fact]
    public void DoorApproachRejectsPointsBehindTheWallAndDistantFallbackSkipsOpening()
    {
        using var f = new DoorFixture(withBuildingDoor: true);
        NavMesh.Sample = p => new Vector3(p.x, p.y, (float)WorkDoor.Z - 0.5f);
        var work = f.City.FindPlace("work");
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); Assert.False(f.Spots.TryDoorEntrance(work, out _)); }
        Time.Next(0.1f);
        Assert.True(f.Spots.TryDoorEntrance(work, out var entrance));
        Assert.Equal(Work, entrance.Approach);
        Assert.True(Position.Distance(entrance.Door, WorkDoor) < 0.01);

        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.False(body.DoorPose.Active);
        f.Run(0.25f);
        Assert.True(f.Bound);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);
        for (int i = 0; i < 4 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void FailedQueueEntryFadesOutVisiblyWithoutPlayingOpeningPose()
    {
        using var f = new DoorFixture(withBuildingDoor: true, waitingForOpening: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) f.Run(0.2f);
        f.Run(0.2f);
        f.Place(body.Target);
        f.Run(0.2f);

        PhysicalPedestrianBody.Unreachable = _ => true;
        f.Advance(Now + 32);
        for (int i = 0; i < 30; i++) f.Run(0.05f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        f.Run(0.25f);
        Assert.True(f.Bound);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);
        for (int i = 0; i < 4 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void DwellSpotsCachesDoorEntranceAndRespectsFrameSamplingCap()
    {
        using var f = new DoorFixture(withBuildingDoor: true);
        var work = f.City.FindPlace("work");
        var home = f.City.FindPlace("home");
        Time.Next(0.1f);
        Assert.False(f.Spots.TryDoorEntrance(work, out _));
        Assert.True(f.Spots.Deferred(work));
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); Assert.False(f.Spots.TryDoorEntrance(work, out _)); }

        Time.Next(0.1f);
        Assert.True(f.Spots.TryDoorEntrance(work, out var entrance));
        Assert.True(Position.Distance(entrance.Door, WorkDoor) < 0.01);
        Assert.True(Position.Distance(entrance.Approach, new Position(100, 0, -1.15)) < 0.01);
        long searches = f.Spots.DoorSearches;

        Assert.True(f.Spots.TryDoorEntrance(work, out var cached));
        Assert.Equal(entrance.Door, cached.Door);
        Assert.Equal(entrance.Approach, cached.Approach);
        Assert.Equal(searches, f.Spots.DoorSearches);

        Assert.False(f.Spots.TryDoorEntrance(home, out _));
        Assert.Equal(searches, f.Spots.DoorSearches);
    }

    [Fact]
    public void DoorEntryFadeOutIsNotOverwrittenByInitialFadeIn()
    {
        using var f = new DoorFixture(withBuildingDoor: false);
        PhysicalPedestrians.AppearOnScreen = true;
        f.Tick(0.05f);
        Assert.True(f.Bound);
        var body = f.Body;
        f.Run(0.25f);
        float beforeFadeOut = body.Alpha;
        Assert.InRange(beforeFadeOut, 0.25f, 0.45f);

        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.05f);
        Assert.True(f.Bound);
        Assert.True(body.Alpha <= beforeFadeOut + 0.08f, "expected no flash to full opacity, got " + body.Alpha);
        float atTransition = body.Alpha;

        f.Run(0.016f);
        Assert.True(f.Bound);
        Assert.True(body.Alpha <= atTransition, "expected no upward jump on first fade tick, got " + body.Alpha + " after " + atTransition);
        float firstTick = body.Alpha;

        f.Run(0.15f);
        Assert.True(body.Alpha < firstTick, "expected monotonic fade out, got " + body.Alpha + " after " + firstTick);
    }

    [Fact]
    public void QueueEntryTimeoutFadesOutVisiblyWithoutPlayingOpeningPose()
    {
        using var f = new DoorFixture(withBuildingDoor: true, waitingForOpening: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) f.Run(0.2f);
        f.Run(0.2f);
        f.Place(body.Target);
        f.Run(0.2f);

        f.Advance(Now + 32);
        f.Run(0.2f);
        Assert.True(f.Bound);
        f.Run(21f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        f.Run(0.25f);
        Assert.True(f.Bound);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);
        for (int i = 0; i < 4 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void UnresolvedDoorLookupTimeoutFadesOutWithoutPlayingOpeningPose()
    {
        using var f = new DoorFixture(withBuildingDoor: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Spots.ForgetDoors();
        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);

        f.Spots.ForgetDoors();
        f.Advance(Now + 31);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.False(body.DoorPose.Active);
        f.Run(0.25f);
        Assert.True(f.Bound);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);
        for (int i = 0; i < 4 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void ExitStateMachinePlaysOpeningPoseAndCompletesAfterOpenSeconds()
    {
        var door = new Position(40, 0, -1.5);
        var approach = new Position(40, 0, -1.15);
        var facing = DoorEntry.ExitFacing(door, approach);
        Assert.True(facing.Z > approach.Z);

        var state = new DoorEntryState();
        state.BeginExit(door, approach, Home);
        Assert.Equal(DoorEntryPhase.Exiting, state.Phase);
        Assert.True(state.Active);
        Assert.True(state.NeedsPose);

        Assert.True(state.Advance(approach, 0.3, hasPath: false, canFade: true, out bool stepOut, out float alpha));
        Assert.False(stepOut);
        Assert.Equal(1f, alpha);
        Assert.Equal(DoorEntryPhase.Exiting, state.Phase);
        Assert.True(state.CurrentPose().Active);

        Assert.True(state.Advance(approach, DoorEntry.OpenSeconds, hasPath: false, canFade: true, out stepOut, out _));
        Assert.True(stepOut);
        Assert.Equal(DoorEntryPhase.SteppingOut, state.Phase);
        Assert.True(state.Active);
        Assert.False(state.NeedsPose);

        Assert.False(state.Advance(Home, 0.2, hasPath: true, canFade: true, out _, out _));
        Assert.Equal(DoorEntryPhase.Done, state.Phase);
        Assert.False(state.Active);
        Assert.False(state.NeedsPose);

        var homePlace = new Place { Id = "address:Main:1:home", Kind = PlaceKind.Home, Position = Home };
        var route = PhysicalWalkerFollowTests.Legs(Home, Work);
        Assert.True(DoorEntry.CanExitFromDoor(homePlace, WalkerFollow.Sample(route, 0.5)));
        Assert.False(DoorEntry.CanExitFromDoor(homePlace, WalkerFollow.Sample(route, 5)));
        Assert.False(DoorEntry.CanExitFromDoor(new Place { Id = "scene-park", Kind = PlaceKind.Leisure, Position = Home }, WalkerFollow.Sample(route, 0)));
    }

    [Fact]
    public void VisibleWalkerExitingBuildingSpawnsAtDoorPlaysOpenPoseFadesInAndWalksOut()
    {
        using var f = new DoorFixture(withBuildingDoor: false, withHomeDoor: true);
        var home = f.City.FindPlace("home");
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); f.Spots.TryDoorEntrance(home, out _); }
        Time.Next(0.1f);
        Assert.True(f.Spots.TryDoorEntrance(home, out _));

        PhysicalPedestrians.AppearOnScreen = true;
        PhysicalPedestrians.VisiblePoint = _ => true;
        f.Run(0.1f);
        Assert.True(f.Bound);
        var body = f.Body;
        Position expectedApproach = new(40, 0, -1.15);
        Assert.True(Position.Distance(body.Position, expectedApproach) < 0.05, "spawned at " + body.Position);
        Assert.Equal(1, body.DoorOpenStarts);
        Assert.Equal(1, f.Bodies.DoorEntryBindings);
        Assert.Equal(0f, body.Alpha);
        Assert.Equal(0, body.Speed);
        Assert.True(body.Facing.Z > expectedApproach.Z);

        f.Run(0.3f);
        Assert.True(f.Bound);
        Assert.True(body.DoorPose.Active);
        f.Bodies.ApplyDoorPoses();
        Assert.True(body.DoorPoseApplies > 0);
        Assert.InRange(body.Alpha, 0.1f, 0.9f);

        f.Advance(Now + 1);
        f.Run(0.4f);
        Assert.True(f.Bound);
        Assert.Equal(1, f.Bodies.DoorEntryBindings);
        Assert.True(body.DoorOpenEnds >= 1);
        Assert.Equal(Home, body.Target);

        f.Place(Home);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.Equal(new Position(70, 0, 0), body.Target);
        Assert.True(body.Speed > 0);

        for (int i = 0; i < 6; i++)
        {
            Time.Next(0.25f);
            f.Pool.BeforeNavigation?.Invoke();
            if (!body.Agent.isStopped)
            {
                double d = Position.Distance(body.Position, body.Target), step = body.Speed * 0.25;
                f.Place(d <= step ? body.Target : Position.Lerp(body.Position, body.Target, step / d));
            }
            f.Bodies.Update();
        }
        Assert.True(body.Position.X <= f.City.PositionOf(f.W).X + WalkerFollow.AheadToleranceMetres, "outran logical pose at " + body.Position.X);
        Assert.Empty(f.Corrections());
        f.AssertSameAsBodiesOff();
    }

    [Fact]
    public void OffScreenExitSpawnsOnRouteAndMidExitOffScreenContinuesWalking()
    {
        using (var f = new DoorFixture(withBuildingDoor: false, withHomeDoor: true))
        {
            var home = f.City.FindPlace("home");
            for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); f.Spots.TryDoorEntrance(home, out _); }
            Time.Next(0.1f);
            Assert.True(f.Spots.TryDoorEntrance(home, out _));

            PhysicalPedestrians.AppearOnScreen = false;
            PhysicalPedestrians.VisiblePoint = _ => false;
            f.Advance(Now + 0.5);
            f.Run(0.1f);
            Assert.True(f.Bound);
            Assert.True(Position.Distance(f.Body.Position, new Position(41, 0, 0)) < 0.05);
            Assert.Equal(0, f.Body.DoorOpenStarts);
            Assert.Equal(0, f.Bodies.DoorEntryBindings);
            Assert.Equal(new Position(70, 0, 0), f.Body.Target);
        }

        using (var f = new DoorFixture(withBuildingDoor: false, withHomeDoor: true))
        {
            var home = f.City.FindPlace("home");
            for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); f.Spots.TryDoorEntrance(home, out _); }
            Time.Next(0.1f);
            Assert.True(f.Spots.TryDoorEntrance(home, out _));

            PhysicalPedestrians.AppearOnScreen = true;
            PhysicalPedestrians.VisiblePoint = _ => true;
            f.Run(0.1f);
            Assert.True(f.Bound);
            Assert.Equal(1, f.Bodies.DoorEntryBindings);

            f.Body.OnScreen = false;
            f.Advance(Now + 1);
            f.Run(0.1f);
            Assert.True(f.Bound);
            Assert.Equal(0, f.Bodies.DoorEntryBindings);
            Assert.Equal(Home, f.Body.Position);
            Assert.Equal(new Position(70, 0, 0), f.Body.Target);
            Assert.True(f.Body.Speed > 0);
            for (int i = 0; i < 6; i++)
            {
                Time.Next(0.25f);
                f.Pool.BeforeNavigation?.Invoke();
                if (!f.Body.Agent.isStopped)
                {
                    double d = Position.Distance(f.Body.Position, f.Body.Target), step = f.Body.Speed * 0.25;
                    f.Place(d <= step ? f.Body.Target : Position.Lerp(f.Body.Position, f.Body.Target, step / d));
                }
                f.Bodies.Update();
            }
            Assert.True(f.Body.Position.X <= f.City.PositionOf(f.W).X + WalkerFollow.AheadToleranceMetres, "outran logical pose off-screen at " + f.Body.Position.X);
        }
    }

    [Fact]
    public void MidJourneySpawnFarFromOriginDoesNotSnapBackToBuildingDoor()
    {
        using var f = new DoorFixture(withBuildingDoor: false, withHomeDoor: true);
        var home = f.City.FindPlace("home");
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); f.Spots.TryDoorEntrance(home, out _); }
        Time.Next(0.1f);
        Assert.True(f.Spots.TryDoorEntrance(home, out _));

        PhysicalPedestrians.AppearOnScreen = true;
        f.Advance(Now + 10);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.True(Position.Distance(f.Body.Position, new Position(60, 0, 0)) < 0.05);
        Assert.Equal(0, f.Body.DoorOpenStarts);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void VisibleExitDefersWhileDoorLookupWarmsAndThenSpawnsAtDoor()
    {
        using var f = new DoorFixture(withBuildingDoor: false, withHomeDoor: true);
        PhysicalPedestrians.AppearOnScreen = true;
        PhysicalPedestrians.VisiblePoint = _ => true;
        f.Run(0.3f);
        Assert.False(f.Bound);

        for (int i = 0; i < 6 && !f.Bound; i++) f.Run(0.3f);
        Assert.True(f.Bound);
        Assert.True(Position.Distance(f.Body.Position, new Position(40, 0, -1.15)) < 0.05);
        Assert.Equal(1, f.Body.DoorOpenStarts);
        Assert.Equal(1, f.Bodies.DoorEntryBindings);
    }

    [Fact]
    public void OptionalStopExitTransitionsToNewlyCommittedJourney()
    {
        using var f = new DoorFixture(withBuildingDoor: false, withHomeDoor: true);
        var home = f.City.FindPlace("home");
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) { Time.Next(0.1f); f.Spots.TryDoorEntrance(home, out _); }
        Time.Next(0.1f);
        Assert.True(f.Spots.TryDoorEntrance(home, out _));

        f.W.Phase = CitizenPhase.AtPlace;
        f.W.PlaceId = "home";
        f.W.Journey = null;
        f.W.OptionalStop = new OptionalStopState
        {
            Kind = DwellKind.Break, PlaceId = "home", SpotId = "solo:w", TargetId = "front:w",
            Position = new Position(43, 0, 0), Facing = new Position(43, 0, 1), ReturnPosition = Home,
            StartMinute = Now - 1, EndMinute = Now + 5, VisitMinute = Now - 1, ResumeEventMinute = Now + 10
        };
        f.City.ActiveJourneys.File(f.W);

        PhysicalPedestrians.AppearOnScreen = true;
        PhysicalPedestrians.VisiblePoint = _ => true;
        f.Run(0.1f);
        Assert.True(f.Bound);
        var body = f.Body;
        Assert.Equal(1, body.DoorOpenStarts);
        Assert.Equal(1, f.Bodies.DoorEntryBindings);

        var next = PhysicalWalkerFollowTests.Legs(Home, Work);
        f.W.OptionalStop = null;
        f.W.Phase = CitizenPhase.Travelling;
        f.W.Journey = next;
        f.W.DepartureMinute = f.City.State.Minute;
        f.W.NextEventMinute = f.City.State.Minute + next.Minutes;
        f.Run(0.7f);
        Assert.True(f.Bound);
        Assert.Equal(Home, body.Target);

        f.Place(Home);
        f.Advance(f.City.State.Minute + 0.5);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.True(body.DoorOpenEnds >= 1);
        Assert.Equal(next.Legs[0].To, body.Target);
        for (int i = 0; i < 6; i++)
        {
            Time.Next(0.25f);
            f.Pool.BeforeNavigation?.Invoke();
            if (!body.Agent.isStopped)
            {
                double d = Position.Distance(body.Position, body.Target), step = body.Speed * 0.25;
                f.Place(d <= step ? body.Target : Position.Lerp(body.Position, body.Target, step / d));
            }
            f.Bodies.Update();
        }
        Assert.True(body.Position.X <= f.City.PositionOf(f.W).X + WalkerFollow.AheadToleranceMetres, "outran logical pose after optional exit at " + body.Position.X);
    }

    [Fact]
    public void NewJourneyDuringDeferredArrivalLookupHandsOffWithoutReleasing()
    {
        using var f = new DoorFixture(withBuildingDoor: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Spots.ForgetDoors();
        f.Advance(Now + 30);
        f.Place(Work);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, body.DoorOpenStarts);

        var next = PhysicalWalkerFollowTests.Legs(Work, Home);
        f.W.Phase = CitizenPhase.Travelling;
        f.W.Journey = next;
        f.W.DepartureMinute = f.City.State.Minute;
        f.W.NextEventMinute = f.City.State.Minute + next.Minutes;
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
        Assert.Equal(next.Legs[0].To, body.Target);
    }

    [Fact]
    public void QueueFallbackToEntranceCompletesEvenWhenHasPathRemainsTrue()
    {
        using var f = new DoorFixture(withBuildingDoor: true, waitingForOpening: true);
        f.Tick();
        var body = f.Body;
        body.OnScreen = true;
        f.Advance(Now + 30);
        f.Place(Work);
        for (int i = 0; i < 6 && f.Spots.IndexPending(); i++) f.Run(0.2f);
        f.Run(0.2f);
        f.Place(body.Target);
        f.Run(0.2f);

        Position approach = new(100, 0, -1.15);
        PhysicalPedestrianBody.Unreachable = p => Position.Distance(p, approach) < 0.1;
        f.Advance(Now + 32);
        f.Run(0.2f);
        Assert.True(f.Bound);
        Assert.Equal(Work, body.Target);
        Assert.True(body.HasPath);

        f.Place(Work);
        f.Run(0.1f);
        Assert.True(f.Bound);
        Assert.Equal(1, f.Bodies.DoorEntryBindings);
        Assert.Equal(0, body.DoorOpenStarts);
        for (int i = 0; i < 4 && f.Bound; i++) f.Run(0.25f);
        Assert.False(f.Bound);
        Assert.Equal(0, f.Bodies.DoorEntryBindings);
    }
}
