using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class WalkPathCacheTests
{
    private static WalkPathKey Key(int n) => new WalkPathKey(new Position(n, 0, 0), new Position(0, 0, n));

    [Fact]
    public void AKnownPathSurvivesTheHalfMinuteRefreshAndIsDueAgainAfterTen()
    {
        var cache = new WalkPathCache<string>();
        cache.Put(Key(1), "path", true);
        for (int i = 0; i < WalkPathCache<string>.RefreshEpochs - 1; i++) cache.BeginEpoch();
        Assert.False(cache.NeedsWork(Key(1)));
        cache.BeginEpoch();
        Assert.True(cache.NeedsWork(Key(1)));
        Assert.True(cache.TryGet(Key(1), out var path));
        Assert.Equal("path", path);
        for (int i = WalkPathCache<string>.RefreshEpochs; i < WalkPathCache<string>.MaximumEpochs; i++) cache.BeginEpoch();
        Assert.False(cache.TryGet(Key(1), out _));
    }

    [Fact]
    public void APlaceWithoutAPathIsTriedAgainAfterEveryRefresh()
    {
        var cache = new WalkPathCache<string>();
        cache.Put(Key(1), "none", false);
        Assert.True(cache.TryGet(Key(1), out _));
        cache.BeginEpoch();
        Assert.False(cache.TryGet(Key(1), out _));
        Assert.True(cache.NeedsWork(Key(1)));
    }

    [Fact]
    public void ChangedGroundMakesEveryPathDueAndASecondChangeDropsThem()
    {
        var cache = new WalkPathCache<string>();
        cache.Put(Key(1), "path", true);
        cache.Distrust();
        Assert.True(cache.NeedsWork(Key(1)));
        Assert.True(cache.TryGet(Key(1), out _));
        cache.Distrust();
        Assert.False(cache.TryGet(Key(1), out _));
        cache.Put(Key(1), "new", true);
        Assert.False(cache.NeedsWork(Key(1)));
    }

    [Fact]
    public void AFullCacheKeepsThePathsPeopleUse()
    {
        var cache = new WalkPathCache<string>(3);
        for (int i = 1; i <= 3; i++) cache.Put(Key(i), "p" + i, true);
        Assert.True(cache.TryGet(Key(1), out _));
        cache.Put(Key(4), "p4", true);
        Assert.Equal(3, cache.Count);
        Assert.True(cache.TryGet(Key(1), out _));
        Assert.False(cache.TryGet(Key(2), out _));
        cache.Put(Key(5), "p5", true);
        Assert.Equal(3, cache.Count);
        Assert.Equal(2, cache.Evictions);
    }

    [Fact]
    public void OnlyALongHoldRaisesTheBudgetAndOnlyALightFrameWarmsAPath()
    {
        var budget = new UpdateCityBudget();
        Assert.Equal(3, budget.HeldAdvance(3, 1, 0));
        Assert.Equal(3, budget.HeldAdvance(3, 1, UpdateCityBudget.HeldAfterSeconds));
        Assert.Equal(7, budget.HeldAdvance(3, 1, .3));
        Assert.Equal(16, budget.HeldAdvance(3, 1, .3, .085));
        Assert.Equal(20, budget.HeldAdvance(3, 0, .3, .5));
        Assert.Equal(8.5, budget.Retime(1.5));
        Assert.Equal(4, budget.Retime(9));
        Assert.Equal(41, budget.HeldAdvance(2, 9, 60));
        Assert.Equal(20, budget.HeldAdvance(3, 0, 3.9, .5));
        Assert.Equal(50, budget.HeldAdvance(3, 0, 4.1, .5));
        Assert.Equal(2, budget.HeldAdvance(2, 60, 60));
        var usual = new PopulationFrameBudget(.022, false);
        var behind = new PopulationFrameBudget(.022, false, behind: true);
        Assert.Equal(22, usual.CitizenEvents);
        Assert.Equal(PopulationFrameBudget.BehindCitizenEvents, behind.CitizenEvents);
        Assert.Equal(usual.Milliseconds, behind.Milliseconds);
        var skip = new PopulationFrameBudget(.022, true);
        Assert.Equal((PopulationFrameBudget.BehindUnits, PopulationFrameBudget.BehindCitizenEvents, PopulationFrameBudget.SkipMilliseconds),
            (skip.Units, skip.CitizenEvents, skip.Milliseconds));
        Assert.Equal(3, budget.HeldAdvance(3, 1, 0, .02, fastForward: true));
        Assert.Equal(15, budget.HeldAdvance(3, 1, .01, .02, fastForward: true));
        Assert.Equal(16, budget.HeldAdvance(3, 0, 3.9, .02, fastForward: true));
        Assert.Equal(50, budget.HeldAdvance(3, 0, 4.1, .02, fastForward: true));
        Assert.True(budget.AdmitsWarmPath(1.5, 1.5));
        Assert.False(budget.AdmitsWarmPath(1.6, 1.5));
    }

    [Fact]
    public void UpcomingTripsNameEveryWalkBetweenHomeWorkStationAndLeisureAndLeaveTheCityAlone()
    {
        var walked = new List<(string From, string To)>();
        var city = VisitorRoutineTests.Running(2, 30);
        var market = new VisitorRoutineTests.Market { Shops = F5gPopulationFillTests.Shops(city.State) };
        var again = VisitorRoutineTests.Start(city.State, market, new Recorder(walked));
        int hits = 0, total = 0;
        for (int step = 0; step < 96; step++)
        {
            string before = SaveCodec.Write(again.State);
            var trips = new List<UpcomingTrip>();
            int people = again.State.Citizens.Count + again.State.VisitorRoutines.Count;
            for (int seen = 0; seen < people;) seen += again.CollectUpcomingTrips(64, trips);
            Assert.Equal(before, SaveCodec.Write(again.State));
            var known = trips.Select(t => (t.From.Id, t.To.Id)).ToHashSet();
            walked.Clear();
            F5gPopulationFillTests.Advance(again, again.State.Minute + 30);
            walked.RemoveAll(w => w.From.StartsWith("shop:") || w.To.StartsWith("shop:"));
            total += walked.Count;
            hits += walked.Count(w => known.Contains(w));
        }
        Assert.True(total >= 10, "too few walks: " + total);
        Assert.Equal(total, hits);
    }

    private sealed class Recorder : IRoutePlanner
    {
        private readonly FreshCityTraceTests.Walk inner = new();
        private readonly List<(string, string)> walked;
        public Recorder(List<(string, string)> walked) => this.walked = walked;
        public Route? Plan(Place from, Place to, double at, TravelPreferences preferences)
        {
            walked.Add((from.Id, to.Id));
            return inner.Plan(from, to, at, preferences);
        }
    }
}
