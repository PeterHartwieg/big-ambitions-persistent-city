using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ParkingSpotMapTests
{
    private static ParkingSpotMap Lane(double x, double y = 0) =>
        new(Enumerable.Range(0, 8).Select(i => new ParkingSpot(new Position(x, y, -20 + i * 5), 0, 0)));

    [Fact]
    public void ARoadWithoutAParkingLaneBesideItOffersNoSpot()
    {
        var map = Lane(5);
        Assert.Equal(5, map.Nearest(new Position(0, 0, 4), 8));
        Assert.Equal(-1, map.Nearest(new Position(-4, 0, 4), 8));
        Assert.Equal(-1, new ParkingSpotMap(Enumerable.Empty<ParkingSpot>()).Nearest(new Position(0, 0, 0), 8));
    }

    [Fact]
    public void ASpotOnAnotherLevelIsNotOffered()
    {
        Assert.Equal(-1, Lane(5, y: 4).Nearest(new Position(0, 0, 0), 8));
    }

    [Fact]
    public void SpotsAreTriedNearestFirstAcrossNegativeCoordinates()
    {
        var map = Lane(-1);
        var found = new List<int> { 99 };
        map.Within(new Position(-1, 0, -1), 11, found);
        Assert.Equal(new[] { 4, 3, 5, 2, 6 }, found);
        Assert.Equal(found[0], map.Nearest(new Position(-1, 0, -1), 11));
    }
}
