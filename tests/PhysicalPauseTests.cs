using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Runtime;
using UnityEngine;
using UnityEngine.AI;
using Xunit;

namespace PersistentCity.Tests;

[Collection(StreetFoodHooks.Collection)]
public sealed class PhysicalPauseTests
{
    private const string Native = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
    private const double Now = 1440 + 600;

    private sealed class Walk : IRoutePlanner
    {
        public Route Plan(Place a, Place b, double at, TravelPreferences p) => new Route
        {
            Legs = new()
            {
                new RouteLeg { From = a.Position, To = b.Position, Mode = TravelMode.Walk, Minutes = Math.Max(1, Position.Distance(a.Position, b.Position) / 2) }
            }
        };
    }

    private sealed class Roads : IRoutePlanner, ITrafficRoutePlanner
    {
        public Roads() => TrafficNetwork = new TrafficNetwork(Native, Enumerable.Range(0, 7).Select(i =>
            new TrafficNetworkNode
            {
                Id = i, Position = new Position(40 + 12 * i, 0, 0), KilometresPerHour = 36, AllowsCar = true, Boundary = true,
                Successors = i < 6 ? new[] { i + 1 } : Array.Empty<int>()
            }).ToList(), 1);
        public TrafficNetwork? TrafficNetwork { get; set; }
        public void SetTrafficForecast(Func<int, double, TrafficLinkForecast>? forecast) { }
        public bool IsTrafficLinkClosed(int id) => false;
        public Route? Plan(Place from, Place to, double minute, TravelPreferences preferences) => null;
    }

    private static CitySimulator Walkers(int count, double now)
    {
        var ids = Enumerable.Range(0, count).Select(i => new CitizenIdentity { Id = "p" + i.ToString("D2"), Name = "P" + i, Age = 30, AppearanceSeed = i + 1 }).ToList();
        var places = new List<Place> { new Place { Id = "work", Name = "Work", Kind = PlaceKind.Work, Capacity = count, Position = new Position(100, 0, 0) } };
        for (int i = 0; i < count; i++)
            places.Add(new Place
            {
                Id = "home" + i, Name = "Home", Kind = PlaceKind.Home, Capacity = 1,
                Position = new Position(100 + 60 * Math.Cos(i * 0.2), 0, 60 * Math.Sin(i * 0.2))
            });
        var state = Population.Create(ids, places, "physical-pause", "0.40.4", 3, now);
        var walk = new Walk();
        for (int i = 0; i < count; i++)
        {
            var c = state.Citizens[i];
            c.HomeId = c.PlaceId = "home" + i; c.DayPlaceId = "work"; c.MealOuting = null;
            c.Phase = CitizenPhase.Travelling; c.DestinationId = "work"; c.DestinationActivity = Activity.Work;
            c.Journey = walk.Plan(places[i + 1], places[0], now, c.Preferences);
            c.DepartureMinute = now; c.NextEventMinute = now + c.Journey.Minutes; c.ActivityUntilMinute = now + 600;
            if (i == 0)
            {
                c.Preferences.OwnsCar = true;
                c.Car = new CarState { Id = "parked-car", ParkedPosition = new Position(105, 0, 0) };
            }
        }
        return new CitySimulator(state, walk);
    }

    private static CitySimulator Cars(int count, double now)
    {
        var ids = Enumerable.Range(0, count).Select(i => new CitizenIdentity { Id = "v" + i.ToString("D2"), Name = "V" + i, Age = 30, AppearanceSeed = i + 101 }).ToList();
        var state = Population.Create(ids, new[]
        {
            new Place { Id = "home", Name = "Home", Kind = PlaceKind.Home, Capacity = count, Position = new Position(40, 0, 0) },
            new Place { Id = "work", Name = "Work", Kind = PlaceKind.Work, Capacity = count, Position = new Position(120, 0, 0) }
        }, "physical-pause-cars", "0.40.4", 5, now);
        for (int index = 0; index < state.Citizens.Count; index++)
        {
            var c = state.Citizens[index];
            var route = new Route { Legs = new() };
            for (int i = 0; i < 6; i++)
                route.Legs.Add(new RouteLeg
                {
                    From = new Position(40 + 12 * i, 0, 0), To = new Position(40 + 12 * (i + 1), 0, 0),
                    Minutes = 1.2, Mode = TravelMode.Car, ServiceId = "native:road:v1:" + Native + ":" + i + ":" + (i + 1)
                });
            route.Legs.Add(new RouteLeg { From = new Position(112, 0, 0), To = new Position(120, 0, 0), Minutes = 5, Mode = TravelMode.Walk });
            c.HomeId = c.PlaceId = "home"; c.DayPlaceId = c.DestinationId = "work"; c.MealOuting = null;
            c.Phase = CitizenPhase.Travelling; c.DestinationActivity = Activity.Work; c.Preferences.OwnsCar = true;
            c.Car = new CarState { Id = c.Identity.Id + ":car", ParkedPosition = new Position(40, 0, 0) };
            c.Journey = route;
            double departure = now - index * 0.5;
            c.DepartureMinute = departure; c.NextEventMinute = departure + route.Minutes; c.ActivityUntilMinute = now + 600;
        }
        return new CitySimulator(state, new Roads());
    }

    private static void Reset()
    {
        StreetFoodHooks.Reset();
        NavMesh.Reset();
        AmbientPedestrians.Reserved.Clear();
        PhysicalPedestrianBody.Unreachable = null;
        PhysicalPedestrians.VisiblePoint = null;
        PhysicalPedestrians.AppearOnScreen = false;
        PhysicalPedestrians.Defer = null;
        MultimodalRoutes.CarSamples = false;
        NativeTravelPace.HiddenTravel = false;
        NativeTravelPace.Paused = false;
        UpdateCityClock.Reset();
    }

    [Fact]
    public void PauseFreezesPedestrianAcquisitionsParkedScansAndHoldsBoundBodiesStoppedAndPickable()
    {
        Reset();
        var city = Walkers(24, Now);
        NativeTravelPace.Focus = new Position(100, 0, 0);
        Time.Next(3);
        try
        {
            using var bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, city, new MultimodalRoutes(),
                typeof(PhysicalPauseTests).Assembly, new VendorBodyTests.Log(), 96, 8, 120, new DwellSpots());
            var pool = PhysicalPedestrians.Last!;
            double minute = Now;
            for (int i = 0; i < 8 && bodies.BoundBodies == 0; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.True(bodies.BoundBodies > 0 && bodies.BoundBodies < 24, bodies.Diagnostics);
            minute += 0.2; city.AdvanceTo(minute); Time.Next(0.1f);
            UpdateCityClock.Begin();
            bodies.Update();
            var boundBody = pool.Active.Values.First();
            Assert.False(boundBody.Agent.isStopped);

            int acquireCalls = pool.AcquireCalls;
            int parkedScans = bodies.ParkedScans;
            int boundCount = bodies.BoundBodies;
            int trims = pool.TrimCalls;

            NativeTravelPace.Paused = true;
            for (int i = 0; i < 25; i++)
            {
                Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }

            Assert.Equal(acquireCalls, pool.AcquireCalls);
            Assert.Equal(parkedScans, bodies.ParkedScans);
            Assert.Equal(boundCount, bodies.BoundBodies);
            Assert.Equal(trims, pool.TrimCalls);
            foreach (var person in pool.Active.Values) Assert.True(person.Agent.isStopped);

            var camera = new Camera();
            boundBody.Character.transform.position = new Vector3(100, 100, 10);
            Assert.True(bodies.TryWalkerRect(camera, boundBody.IdentityId, boundBody.Generation, out _));
            var picked = new PersistentCity.Runtime.ResidentPickAccumulator();
            bodies.PickWalker(camera, 100, Screen.height - 101f, ref picked);
            Assert.True(picked.Found);
            Assert.Equal(boundBody.IdentityId, picked.Id);
            Assert.Equal(boundBody.Generation, picked.Generation);

            NativeTravelPace.Paused = false;
            int unpausedAcquireCalls = acquireCalls;
            for (int i = 0; i < 4 && pool.AcquireCalls == unpausedAcquireCalls; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }

            Assert.True(pool.AcquireCalls > acquireCalls, "selection resumes after unpause: " + bodies.Diagnostics);
            Assert.True(pool.AcquireCalls - acquireCalls <= 4, "resuming does not burst-spawn: " + bodies.Diagnostics);
            Assert.False(boundBody.Agent.isStopped);
        }
        finally { Reset(); }
    }

    [Fact]
    public void PauseFreezesVehicleAcquisitionsAndHoldsBoundCars()
    {
        Reset();
        MultimodalRoutes.CarSamples = true;
        var city = Cars(10, Now);
        NativeTravelPace.Focus = new Position(80, 0, 0);
        Time.Next(3);
        try
        {
            double minute = Now + 0.01; city.AdvanceTo(minute);
            using var bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, city, new MultimodalRoutes(),
                typeof(PhysicalPauseTests).Assembly, new VendorBodyTests.Log(), 16, 10, 120, new DwellSpots());
            var cars = PhysicalVehicles.Last!;
            for (int i = 0; i < 8 && cars.Acquisitions == 0; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.True(cars.Acquisitions > 0 && cars.Acquisitions < 10, bodies.Diagnostics);
            int beforeAcquisitions = cars.Acquisitions;
            int beforeBound = bodies.CarFollowers;

            NativeTravelPace.Paused = true;
            for (int i = 0; i < 15; i++)
            {
                Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
                cars.Drive(0.1f, 5);
                foreach (var car in cars.Active.Values) Assert.Equal(0, car.Moved);
            }
            Assert.Equal(beforeAcquisitions, cars.Acquisitions);
            Assert.Equal(beforeBound, bodies.CarFollowers);

            NativeTravelPace.Paused = false;
            for (int i = 0; i < 4 && cars.Acquisitions == beforeAcquisitions; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.True(cars.Acquisitions > beforeAcquisitions, "car acquisition resumes after unpause: " + bodies.Diagnostics);
            Assert.True(cars.Acquisitions - beforeAcquisitions <= 4, "resuming cars does not burst-spawn: " + bodies.Diagnostics);
        }
        finally { Reset(); }
    }

    [Fact]
    public void PauseFreezesInProgressFadeInAndResumesSmoothly()
    {
        Reset();
        PhysicalPedestrians.AppearOnScreen = true;
        var city = Walkers(4, Now);
        NativeTravelPace.Focus = new Position(100, 0, 0);
        Time.Next(3);
        try
        {
            using var bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, city, new MultimodalRoutes(),
                typeof(PhysicalPauseTests).Assembly, new VendorBodyTests.Log(), 16, 4, 120, new DwellSpots());
            var pool = PhysicalPedestrians.Last!;
            double minute = Now;
            for (int i = 0; i < 8 && pool.Active.Count == 0; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.NotEmpty(pool.Active);
            var walker = pool.Active.Values.First();
            Assert.Equal(0f, walker.Alpha);

            minute += 0.25 / 60; city.AdvanceTo(minute);
            Time.Next(0.25f); UpdateCityClock.Begin(); bodies.Update();
            float partialAlpha = walker.Alpha;
            Assert.True(partialAlpha > 0f && partialAlpha < 1f, "alpha=" + partialAlpha);
            int fadeCallsBeforePause = walker.Fades.Count;

            NativeTravelPace.Paused = true;
            for (int i = 0; i < 10; i++)
            {
                Time.Next(1.0f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.Equal(partialAlpha, walker.Alpha);
            Assert.Equal(fadeCallsBeforePause, walker.Fades.Count);

            NativeTravelPace.Paused = false;
            for (int i = 0; i < 5 && walker.Alpha < 1f; i++)
            {
                minute += 0.25 / 60; city.AdvanceTo(minute);
                Time.Next(0.25f); UpdateCityClock.Begin(); bodies.Update();
            }
            Assert.Equal(1f, walker.Alpha);
        }
        finally { Reset(); }
    }

    [Fact]
    public void PauseFreezesLeavingFadeOutAndResumesWithoutPrematureRelease()
    {
        Reset();
        var ids = new List<CitizenIdentity> { new() { Id = "h0", Name = "H0", Age = 30, AppearanceSeed = 7 } };
        var places = new List<Place>
        {
            new() { Id = "home", Name = "Home", Kind = PlaceKind.Home, Capacity = 1, Position = new Position(100, 0, 0) },
            new() { Id = "work", Name = "Work", Kind = PlaceKind.Work, Capacity = 1, Position = new Position(140, 0, 0) }
        };
        var state = Population.Create(ids, places, "physical-pause-fadeout", "0.40.4", 9, Now);
        var citizen = state.Citizens[0];
        citizen.HomeId = citizen.PlaceId = "home"; citizen.DayPlaceId = citizen.DestinationId = "work"; citizen.MealOuting = null;
        citizen.Phase = CitizenPhase.Travelling; citizen.DestinationActivity = Activity.Work;
        citizen.Journey = new Route
        {
            Legs = new()
            {
                new RouteLeg { From = new Position(100, 0, 0), To = new Position(102, 0, 0), Mode = TravelMode.Walk, Minutes = 0.05 },
                new RouteLeg { From = new Position(102, 0, 0), To = new Position(140, 0, 0), Mode = TravelMode.Subway, Minutes = 5 }
            }
        };
        citizen.DepartureMinute = Now; citizen.NextEventMinute = Now + 5.05; citizen.ActivityUntilMinute = Now + 600;
        var city = new CitySimulator(state, new Walk());
        NativeTravelPace.Focus = new Position(100, 0, 0);
        Time.Next(3);
        try
        {
            using var bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, city, new MultimodalRoutes(),
                typeof(PhysicalPauseTests).Assembly, new VendorBodyTests.Log(), 8, 4, 120, new DwellSpots());
            var pool = PhysicalPedestrians.Last!;
            double minute = Now;
            for (int i = 0; i < 8 && pool.Active.Count == 0; i++)
            {
                minute += 0.005; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.Single(pool.Active);
            var walker = pool.Active.Values.First();
            walker.OnScreen = true;
            walker.Character.transform.position = PhysicalPedestrianBody.Vector(new Position(102, 0, 0));

            minute = Now + 0.1; city.AdvanceTo(minute);
            Time.Next(0.1f); UpdateCityClock.Begin(); bodies.Update();
            Assert.Equal(0, bodies.BoundBodies);
            Assert.Single(pool.Active);
            Assert.True(walker.Valid);

            minute += 0.01; city.AdvanceTo(minute);
            Time.Next(0.2f); UpdateCityClock.Begin(); bodies.Update();
            float partialAlpha = walker.Alpha;
            Assert.True(partialAlpha > 0f && partialAlpha < 1f, "alpha=" + partialAlpha);
            int fadesBeforePause = walker.Fades.Count;

            NativeTravelPace.Paused = true;
            for (int i = 0; i < 10; i++)
            {
                Time.Next(1.0f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.True(walker.Valid);
            Assert.Single(pool.Active);
            Assert.Equal(partialAlpha, walker.Alpha);
            Assert.Equal(fadesBeforePause, walker.Fades.Count);

            NativeTravelPace.Paused = false;
            for (int i = 0; i < 10 && walker.Valid; i++)
            {
                minute += 0.01; city.AdvanceTo(minute);
                Time.Next(0.25f); UpdateCityClock.Begin(); bodies.Update();
            }
            Assert.False(walker.Valid);
            Assert.Empty(pool.Active);
        }
        finally { Reset(); }
    }

    [Fact]
    public void LongPausePreservesSelectionCadenceAndDoesNotInflateDeferralWait()
    {
        Reset();
        var city = Walkers(24, Now);
        NativeTravelPace.Focus = new Position(100, 0, 0);
        Time.Next(3);
        try
        {
            using var bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, city, new MultimodalRoutes(),
                typeof(PhysicalPauseTests).Assembly, new VendorBodyTests.Log(), 96, 8, 120, new DwellSpots());
            var pool = PhysicalPedestrians.Last!;
            int preflight = pool.AcquireCalls;
            double minute = Now;
            for (int i = 0; i < 8 && pool.AcquireCalls == preflight; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            int afterFirstTick = pool.AcquireCalls;
            Assert.True(afterFirstTick > preflight, bodies.Diagnostics);

            NativeTravelPace.Paused = true;
            Time.Next(0.05f);
            UpdateCityClock.Begin();
            bodies.Update();
            for (int i = 0; i < 120; i++)
            {
                Time.Next(1.0f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.Equal(afterFirstTick, pool.AcquireCalls);

            NativeTravelPace.Paused = false;
            minute += 0.05 / 60; city.AdvanceTo(minute);
            Time.Next(0.05f); UpdateCityClock.Begin(); bodies.Update();
            Assert.Equal(afterFirstTick, pool.AcquireCalls);

            for (int i = 0; i < 4 && pool.AcquireCalls == afterFirstTick; i++)
            {
                minute += 0.25 / 60; city.AdvanceTo(minute); Time.Next(0.25f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.True(pool.AcquireCalls > afterFirstTick, bodies.Diagnostics);

            var deferral = new FrameDeferral();
            Assert.False(deferral.Allows(FrameDeferral.DefaultFrameMilliseconds + 1, 10));
            deferral.ResetWait();
            Assert.False(deferral.Allows(FrameDeferral.DefaultFrameMilliseconds + 1, 130));
            Assert.Equal(0, deferral.LongestWaitSeconds);
        }
        finally { Reset(); }
    }

    [Fact]
    public void HiddenTravelStillSuspendsWhilePaused()
    {
        Reset();
        var city = Walkers(8, Now);
        NativeTravelPace.Focus = new Position(100, 0, 0);
        Time.Next(3);
        try
        {
            using var bodies = new PhysicalPopulation(new Transform { Component = new PopulationRuntime() }, city, new MultimodalRoutes(),
                typeof(PhysicalPauseTests).Assembly, new VendorBodyTests.Log(), 16, 4, 120, new DwellSpots());
            double minute = Now;
            for (int i = 0; i < 8 && bodies.BoundBodies == 0; i++)
            {
                minute += 0.3 / 60; city.AdvanceTo(minute); Time.Next(0.3f);
                UpdateCityClock.Begin();
                bodies.Update();
            }
            Assert.True(bodies.BoundBodies > 0);

            NativeTravelPace.Paused = true;
            NativeTravelPace.HiddenTravel = true;
            Time.Next(0.3f); UpdateCityClock.Begin(); bodies.Update();
            Assert.Equal(0, bodies.BoundBodies);
        }
        finally { Reset(); }
    }
}
