using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class HomesByStoreysTests
{
    [Fact]
    public void ABuildingHoldsAsManyApartmentsAsItsStoreysAllow()
    {
        Assert.Equal(1, HousingPolicy.Apartments(50, 200, 1));
        Assert.Equal(12, HousingPolicy.Apartments(50, 200, 5));
        Assert.Equal(12 * HousingPolicy.Capacity(50), HousingPolicy.BuildingCapacity(50, 200, 5));
        Assert.Equal(1, HousingPolicy.Apartments(50, double.NaN, 5));
        Assert.Equal(1, HousingPolicy.Apartments(50, 200, double.NaN));
        Assert.True(HousingPolicy.BuildingCapacity(50, 1e9, 1e3) <= HousingPolicy.MaximumResidents);
    }

    [Fact]
    public void ATallOfficeHoldsMoreWorkersThanItsRentableFloorAndNeverFewer()
    {
        int band = WorkplaceCapacityPolicy.Work(100, false);
        Assert.Equal(300, WorkplaceCapacityPolicy.Work(100, false, 1000, 10));
        Assert.Equal(band, WorkplaceCapacityPolicy.Work(100, false, 1000, 1));
        Assert.Equal(band, WorkplaceCapacityPolicy.Work(100, false, 20, 2));
        Assert.Equal(WorkplaceCapacityPolicy.MaximumOfficeJobs, WorkplaceCapacityPolicy.Work(100, false, 1e6, 100));
    }

    [Fact]
    public void NeighboursInOneBuildingLiveInSeparateHouseholds()
    {
        var home = new Place { Id = "home", Kind = PlaceKind.Home, ResidentialAreaSquareMetres = 50, Capacity = 40 };
        List<CitizenState> People() => Enumerable.Range(0, 40).Select(i => new CitizenState { HomeId = "home", Identity = new CitizenIdentity { Id = "p" + i.ToString("00") } }).ToList();
        int largest = HousingPolicy.LargestHousehold(home);
        var households = Neighbours.Split(home, People());
        Assert.True(households.Count >= 40 / largest);
        Assert.All(households, h => Assert.InRange(h.Count, 1, largest));
        Assert.Equal(40, households.SelectMany(h => h).Select(p => p.Identity.Id).Distinct().Count());
        var shuffled = People(); shuffled.Reverse();
        Assert.Equal(households.Select(h => string.Join(",", h.Select(p => p.Identity.Id))), Neighbours.Split(home, shuffled).Select(h => string.Join(",", h.Select(p => p.Identity.Id))));
        home.Capacity = largest;
        Assert.Single(Neighbours.Split(home, People().Take(largest).ToList()));
        Assert.Equal("home", Neighbours.Key("home", 0)); Assert.NotEqual(Neighbours.Key("home", 1), Neighbours.Key("home", 2));
    }

    [Fact]
    public void ANewCityOpensWithItsFirstVisitors()
    {
        var (state, market) = F5gPopulationFillTests.City(12, 1);
        var fill = F5gPopulationFillTests.Catalogue(12, F5gPopulationFillTests.Base, F5gPopulationFillTests.Since(3));
        var city = F5gPopulationFillTests.Start(state, market, fill);
        city.FillFreshCity(3);
        Assert.Equal(3, city.State.Visitors.Count(v => v.Stay.Pattern != VisitorPattern.DayVisit));
        int opened = city.State.Visitors.Count;
        city.FillFreshCity(6);
        Assert.Equal(opened, city.State.Visitors.Count);
    }
}
