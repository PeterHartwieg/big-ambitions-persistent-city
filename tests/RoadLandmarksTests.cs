using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RoadLandmarksTests
{
    private static TrafficNetworkNode[] City(Random random, int side, int districts)
    {
        var nodes = new List<TrafficNetworkNode>();
        for (int district = 0; district < districts; district++)
            for (int i = 0; i < side * side; i++)
            {
                int offset = district * side * side, x = i % side, z = i / side;
                var next = new List<int>();
                if (x + 1 < side && random.Next(5) != 0) next.Add(offset + i + 1);
                if (x > 0 && random.Next(5) != 0) next.Add(offset + i - 1);
                if (z + 1 < side && random.Next(5) != 0) next.Add(offset + i + side);
                if (z > 0 && random.Next(5) != 0) next.Add(offset + i - side);
                nodes.Add(new TrafficNetworkNode
                {
                    Id = offset + i, Position = new Position(x * 20 + random.NextDouble() * 8 + district * 5000, 0, z * 20 + random.NextDouble() * 8),
                    KilometresPerHour = new[] { 10.0, 20, 30, 50 }[random.Next(4)], AllowsCar = random.Next(20) != 0,
                    StructuralContract = "road", Successors = next.ToArray()
                });
            }
        return nodes.ToArray();
    }

    private static TransportRoadNode[] Graph(TrafficNetworkNode[] nodes) => nodes.Select(node => new TransportRoadNode
    { Position = node.Position, AllowsCar = node.AllowsCar, KilometresPerHour = node.KilometresPerHour, Successors = node.Successors }).ToArray();

    private static (Route? Route, int Expanded) Search(TransportRoadGraph graph, int from, int to, Func<int, int, double> extra,
        double ceiling, RoadLandmarks? landmarks)
    {
        using var search = graph.BeginSearch(from, to, node => node % 23 == 7, (_, _) => true, extraMinutes: extra,
            maximumEstimatedMinutes: ceiling, landmarks: landmarks);
        while (!search.Advance(16)) { }
        return (search.Result, search.Expanded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(.25)]
    [InlineData(3)]
    public void GuidedSearchFindsTheSameFastestTripAsTheUnguidedOne(double rate)
    {
        int found = 0; long guided = 0, unguided = 0;
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed + 300);
            var nodes = City(random, 14, 2);
            var landmarks = new TrafficNetwork("native", nodes, rate).Landmarks;
            var graph = new TransportRoadGraph(Graph(nodes), rate);
            double Extra(int a, int b) => (a * 31 + b * 17 + seed) % 11 == 0 ? (a + b) % 5 * rate : 0;
            for (int trip = 0; trip < 40; trip++)
            {
                int from = random.Next(nodes.Length), to = random.Next(nodes.Length);
                double ceiling = trip % 3 == 0 ? random.NextDouble() * 120 * rate : double.PositiveInfinity;
                var plain = Search(graph, from, to, Extra, ceiling, null);
                var quick = Search(graph, from, to, Extra, ceiling, landmarks);
                Assert.Equal(plain.Route == null, quick.Route == null);
                if (plain.Route != null) { found++; Assert.Equal(plain.Route.EstimatedMinutes, quick.Route!.EstimatedMinutes, 9); }
                guided += quick.Expanded; unguided += plain.Expanded;
            }
        }
        Assert.True(found > 50);
        Assert.True(guided * 2 < unguided, $"{guided} of {unguided}");
    }

    [Fact]
    public void TripsToADistrictWithoutARoadAreRefusedWithoutSearching()
    {
        var nodes = City(new Random(4), 30, 2);
        var landmarks = new TrafficNetwork("native", nodes, 1).Landmarks!;
        var graph = new TransportRoadGraph(Graph(nodes));
        int refused = 0, tried = 0;
        for (int i = 0; i < 200; i++)
        {
            int from = i * 4 + 1, to = 900 + i * 4 + 1;
            if (from % 23 == 7 || to % 23 == 7 || !nodes[from].AllowsCar || !nodes[to].AllowsCar) continue;
            tried++;
            var result = Search(graph, from, to, (_, _) => 0, double.PositiveInfinity, landmarks);
            Assert.Null(result.Route);
            if (result.Expanded == 0) refused++;
        }
        Assert.Equal(8, landmarks.Count);
        Assert.True(refused > tried * 9 / 10, $"{refused} of {tried}");
        Assert.NotNull(Search(graph, 31, 840, (_, _) => 0, double.PositiveInfinity, landmarks).Route);
    }

    [Fact]
    public void AChangedClockRateKeepsTheSameLandmarks()
    {
        var network = new TrafficNetwork("native", City(new Random(4), 8, 1), 1);
        Assert.Same(network.Landmarks, network.Rerated(2, _ => null).Landmarks);
    }
}
