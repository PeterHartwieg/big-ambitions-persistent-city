using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RoadStretchesTests
{
    private static TrafficNetworkNode[] City(Random random, int side, int longest)
    {
        var at = new List<Position>(); var speed = new List<double>(); var next = new List<List<int>>();
        int Add(Position position, double kilometresPerHour) { at.Add(position); speed.Add(kilometresPerHour); next.Add(new List<int>()); return at.Count - 1; }
        for (int z = 0; z < side; z++) for (int x = 0; x < side; x++) Add(new Position(x * 200 + random.NextDouble() * 40, 0, z * 200 + random.NextDouble() * 40), 30);
        void Road(int from, int to)
        {
            if (random.Next(6) == 0) return;
            double pace = new[] { 10.0, 20, 30, 50 }[random.Next(4)];
            int pieces = 5 + random.Next(longest), last = from;
            for (int i = 1; i < pieces; i++) { int point = Add(Position.Lerp(at[from], at[to], i / (double)pieces), pace); next[last].Add(point); last = point; }
            next[last].Add(to);
        }
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int i = z * side + x;
                if (x + 1 < side) { Road(i, i + 1); Road(i + 1, i); }
                if (z + 1 < side) { Road(i, i + side); Road(i + side, i); }
            }
        int ring = at.Count;
        for (int i = 0; i < 9; i++) Add(new Position(-500 + 30 * Math.Cos(i * .69), 0, 30 * Math.Sin(i * .69)), 30);
        for (int i = 0; i < 9; i++) next[ring + i].Add(ring + (i + 1) % 9);
        return at.Select((position, i) => new TrafficNetworkNode
        { Id = i, Position = position, KilometresPerHour = speed[i], AllowsCar = true, StructuralContract = "road", Successors = next[i].ToArray() }).ToArray();
    }

    private sealed class Trips
    {
        internal readonly TrafficNetworkNode[] Nodes;
        internal readonly TrafficNetwork Network;
        internal readonly TransportRoadGraph Graph;
        internal readonly RoadStretchPrices Prices;
        internal readonly HashSet<int> Closed = new HashSet<int>();
        internal Func<int, double> Delay = _ => 0;
        internal double Pace = 1;

        internal Trips(TrafficNetworkNode[] nodes, double rate = 1)
        {
            Nodes = nodes; Network = new TrafficNetwork("native", nodes, rate);
            Graph = new TransportRoadGraph(nodes.Select(node => new TransportRoadNode
            { Position = node.Position, AllowsCar = node.AllowsCar, KilometresPerHour = node.KilometresPerHour, Successors = node.Successors }).ToArray(), rate);
            Prices = new RoadStretchPrices(Network.Stretches!);
        }

        internal TransportRoadGraph.RoadSearch Search(int from, int to, bool stretches, double ceiling = double.PositiveInfinity, int slice = 16)
        {
            double Extra(int a, int b)
            {
                if (!Network.TryGetEdge(a, b, out var edge)) return 1e15;
                double delay = Delay(edge.LinkId);
                return double.IsInfinity(delay) ? 1e15 : delay * (edge.EndLinkFraction - edge.StartLinkFraction) + (a == from ? .01 : 0);
            }
            var search = Graph.BeginSearch(from, to, Closed.Contains, (_, _) => true, (_, _, baseline) => baseline * Pace, extraMinutes: Extra,
                maximumEstimatedMinutes: ceiling, landmarks: Network.Landmarks, stretches: stretches ? Prices : null, linkDelay: stretches ? Delay : null);
            while (!search.Advance(slice)) { }
            return search;
        }
    }

    private static void Same(TrafficNetworkNode[] nodes, Route? expected, Route? actual)
    {
        Assert.Equal(expected == null || expected.EstimatedMinutes > 1e14, actual == null);
        if (actual == null) return;
        Assert.Equal(expected!.EstimatedMinutes, actual.EstimatedMinutes, 8);
        Assert.Equal(expected.Legs[0].From, actual.Legs[0].From);
        Assert.Equal(expected.Legs[expected.Legs.Count - 1].To, actual.Legs[actual.Legs.Count - 1].To);
        for (int i = 1; i < actual.Legs.Count; i++) Assert.Equal(actual.Legs[i - 1].To, actual.Legs[i].From);
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(.25, 30)]
    [InlineData(3, 150)]
    public void SearchingWholeStretchesFindsTheSameFastestTripAsSearchingEveryRoadPoint(double rate, int longest)
    {
        int found = 0; long few = 0, many = 0;
        for (int seed = 0; seed < 6; seed++)
        {
            var random = new Random(seed + 70);
            var trips = new Trips(City(random, 6, longest), rate);
            for (int i = 0; i < 8; i++) trips.Closed.Add(random.Next(trips.Nodes.Length));
            trips.Delay = link => link % 37 == 5 ? double.PositiveInfinity : link % 7 == 0 ? link % 5 * rate : 0;
            trips.Pace = 1 + seed % 2 * .5;
            for (int trip = 0; trip < 60; trip++)
            {
                int from = random.Next(trips.Nodes.Length), to = trip % 5 == 0 ? Math.Max(0, from - random.Next(6)) : random.Next(trips.Nodes.Length);
                double ceiling = trip % 3 == 0 ? random.NextDouble() * 40 * rate : double.PositiveInfinity;
                using var every = trips.Search(from, to, false, ceiling);
                using var whole = trips.Search(from, to, true, ceiling, 1 + trip % 20);
                Same(trips.Nodes, every.Result, whole.Result);
                Assert.False(whole.Outdated);
                if (whole.Result != null) found++;
                few += whole.Expanded; many += every.Expanded;
            }
        }
        Assert.True(found > 60, $"{found}");
        Assert.True(few * 5 < many, $"{few} of {many}");
    }

    [Fact]
    public void ACarOnARingWithoutJunctionsStillFindsItsWayRound()
    {
        var trips = new Trips(City(new Random(1), 3, 10));
        int ring = trips.Nodes.Length - 9;
        for (int from = 0; from < 9; from++)
            for (int to = 0; to < 9; to++)
                if (from != to)
                {
                    using var search = trips.Search(ring + from, ring + to, true);
                    Assert.Equal((to - from + 9) % 9, search.Result!.Legs.Count);
                }
    }

    [Fact]
    public void ARoadClosedAfterItWasPricedIsReportedAndThenAvoided()
    {
        var trips = new Trips(City(new Random(2), 5, 12));
        using var open = trips.Search(0, 24, true);
        var middle = open.Result!.Legs[open.Result.Legs.Count / 2].From;
        int blocked = Array.FindIndex(trips.Nodes, node => node.Position.Equals(middle));
        trips.Closed.Add(blocked);
        using var outdated = trips.Search(0, 24, true);
        Assert.Null(outdated.Result);
        Assert.True(outdated.Outdated);
        using var around = trips.Search(0, 24, true);
        using var every = trips.Search(0, 24, false);
        Assert.False(around.Outdated);
        Same(trips.Nodes, every.Result, around.Result);
        Assert.DoesNotContain(around.Result!.Legs, leg => leg.To.Equals(middle));
    }

    [Fact]
    public void AReopenedRoadIsUsedAgainOnceBlockedRoadsAreCheckedAgain()
    {
        var trips = new Trips(City(new Random(2), 5, 12));
        using var open = trips.Search(0, 24, true);
        int blocked = Array.FindIndex(trips.Nodes, node => node.Position.Equals(open.Result!.Legs[open.Result.Legs.Count / 2].From));
        trips.Closed.Add(blocked);
        trips.Prices.Expire();
        long before = trips.Prices.Priced;
        using var around = trips.Search(0, 24, true);
        Assert.True(around.Result!.EstimatedMinutes > open.Result!.EstimatedMinutes);
        trips.Closed.Clear();
        long priced = trips.Prices.Priced;
        trips.Prices.ExpireBlocked();
        using var again = trips.Search(0, 24, true);
        Assert.Equal(open.Result.EstimatedMinutes, again.Result!.EstimatedMinutes, 9);
        Assert.InRange(trips.Prices.Priced - priced, 1, (priced - before) / 2);
    }

    [Fact]
    public void PricesAreKeptBetweenTripsUntilTheyExpire()
    {
        var trips = new Trips(City(new Random(3), 5, 12));
        trips.Search(0, 24, true).Dispose();
        long first = trips.Prices.Priced;
        trips.Search(0, 24, true).Dispose();
        Assert.True(first > 0);
        Assert.Equal(first, trips.Prices.Priced);
        trips.Prices.Expire();
        trips.Search(0, 24, true).Dispose();
        Assert.Equal(first * 2, trips.Prices.Priced);
        Assert.Same(trips.Network.Stretches, trips.Network.Rerated(2, _ => null).Stretches);
    }

    [Theory]
    [InlineData("native:road:v1:abc:12:3045", 12, 3045)]
    [InlineData("native:road:v1:abc:0:9", 0, 9)]
    [InlineData("native:road:v1:a:b:12:3045", 12, 3045)]
    [InlineData("native:road:v1::12:3045", 12, 3045)]
    [InlineData("native:road:fragment1:abc:12:3045", 12, 3045)]
    [InlineData("ferry", 12, 3045)]
    [InlineData("", 1, 2)]
    public void ARoadPieceMadeFromKnownPointsReadsTheSameAsItsName(string name, int from, int to)
    {
        var made = RouteLeg.Road(default, new Position(1, 0, 0), 1, name, from, to).RoadTag;
        var read = new RouteLeg { ServiceId = name }.RoadTag;
        Assert.Equal((read.Kind, read.TopologyLength, read.From, read.To), (made.Kind, made.TopologyLength, made.From, made.To));
    }

    [Fact]
    public void EveryRoadPieceKeepsOneNameAcrossClockRates()
    {
        var network = new TrafficNetwork("native", City(new Random(3), 3, 8), 1);
        network.NameRoads();
        int from = network.NativeNodes(0)[0], to = network.NativeNodes(0)[1];
        Assert.Equal($"native:road:v1:native:{from}:{to}", network.RoadName(from, to));
        Assert.Same(network.RoadName(from, to), network.Rerated(2, _ => null).RoadName(from, to));
        Assert.Null(network.RoadName(from, from));
    }
}
