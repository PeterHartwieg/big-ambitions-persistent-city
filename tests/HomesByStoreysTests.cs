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
        Assert.Equal(0, WorkplaceCapacityPolicy.Work(100, true, 1000, 10));
        Assert.Equal(0, WorkplaceCapacityPolicy.Work(0, false, 1000, 10));
    }

    [Fact]
    public void RegisteredFactoriesAndWarehousesScaleByFootprintAndStoreys()
    {
        int band = WorkplaceCapacityPolicy.Work(100, false);
        Assert.Equal(60, WorkplaceCapacityPolicy.Work(100, false, 2000, 2, WorkforceKind.Factory));
        Assert.Equal(22, WorkplaceCapacityPolicy.Work(100, false, 1500, 1, WorkforceKind.Factory));
        Assert.Equal(band, WorkplaceCapacityPolicy.Work(100, false, 50, 1, WorkforceKind.Factory));
        Assert.Equal(WorkplaceCapacityPolicy.MaximumFactoryJobs, WorkplaceCapacityPolicy.Work(100, false, 1e6, 10, WorkforceKind.Factory));
        Assert.Equal(0, WorkplaceCapacityPolicy.Work(100, true, 2000, 2, WorkforceKind.Factory));

        Assert.Equal(30, WorkplaceCapacityPolicy.Work(100, false, 2000, 2, WorkforceKind.Warehouse));
        Assert.Equal(7, WorkplaceCapacityPolicy.Work(100, false, 1000, 1, WorkforceKind.Warehouse));
        Assert.Equal(band, WorkplaceCapacityPolicy.Work(100, false, 50, 1, WorkforceKind.Warehouse));
        Assert.Equal(WorkplaceCapacityPolicy.MaximumWarehouseJobs, WorkplaceCapacityPolicy.Work(100, false, 1e6, 10, WorkforceKind.Warehouse));
        Assert.Equal(0, WorkplaceCapacityPolicy.Work(100, true, 2000, 2, WorkforceKind.Warehouse));
        Assert.Equal(band, WorkplaceCapacityPolicy.Work(100, false, 2000, 5, WorkforceKind.None));
    }

    [Fact]
    public void BuildingClassificationAndUnrentableWorkplaceCapacityAreBoundedAndTallied()
    {
        Assert.Equal(WorkforceKind.Office, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_office"));
        Assert.Equal(WorkforceKind.Office, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_commercial"));
        Assert.Equal(WorkforceKind.Office, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_skyscraper"));
        Assert.Equal(WorkforceKind.Office, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_headquarters"));
        Assert.Equal(WorkforceKind.Factory, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_factory"));
        Assert.Equal(WorkforceKind.Factory, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_industrial"));
        Assert.Equal(WorkforceKind.Warehouse, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_warehouse"));
        Assert.Equal(WorkforceKind.None, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_retail"));
        Assert.Equal(WorkforceKind.None, WorkplaceCapacityPolicy.BuildingWorkforceKind("ba:buildingtype_residential"));
        Assert.Equal(WorkforceKind.None, WorkplaceCapacityPolicy.BuildingWorkforceKind(null));

        Assert.Equal(WorkforceKind.Factory, WorkplaceCapacityPolicy.WorkforceKindFor("ba:buildingtype_warehouse", "ba:businesstype_factory"));
        Assert.Equal(WorkforceKind.Warehouse, WorkplaceCapacityPolicy.WorkforceKindFor("ba:buildingtype_retail", "ba:businesstype_importexport"));
        Assert.Equal(WorkforceKind.Office, WorkplaceCapacityPolicy.WorkforceKindFor("ba:buildingtype_office", "ba:businesstype_clothingstore"));
        Assert.Equal(WorkforceKind.None, WorkplaceCapacityPolicy.WorkforceKindFor("ba:buildingtype_retail", "ba:businesstype_clothingstore"));

        var tally = new UnrentableWorkplaceTally();
        Assert.Equal(600, tally.Add(1000, 20, WorkforceKind.Office));
        Assert.Equal(WorkplaceCapacityPolicy.MaximumOfficeJobs, tally.Add(5000, 40, WorkforceKind.Office));
        Assert.Equal(60, tally.Add(2000, 2, WorkforceKind.Factory));
        Assert.Equal(30, tally.Add(2000, 2, WorkforceKind.Warehouse));
        Assert.Equal(4, tally.Staffed);
        Assert.Equal(600 + WorkplaceCapacityPolicy.MaximumOfficeJobs + 60 + 30, tally.Jobs);

        Assert.Equal(0, tally.Add(10, 1, WorkforceKind.Warehouse));
        Assert.Equal(0, tally.Add(1000, 0.5, WorkforceKind.Office));
        Assert.Equal(2, tally.Empty);

        Assert.Equal(0, tally.Add(double.NaN, 5, WorkforceKind.Office));
        Assert.Equal(0, tally.Add(1000, -1, WorkforceKind.Factory));
        Assert.Equal(0, tally.Add(0, 5, WorkforceKind.Office));
        Assert.Equal(0, tally.Add(1000, 5, WorkforceKind.None));
        Assert.Equal(0, tally.Add(double.MaxValue, double.MaxValue, WorkforceKind.Office));
        Assert.Equal(5, tally.Unreadable);
        Assert.Contains("staffed=4", tally.Summary());
        Assert.Contains("unreadable=5", tally.Summary());
        Assert.Contains("empty=2", tally.Summary());
    }

    [Fact]
    public void UnrentableWorkplacesHaveWeekdayHoursStaffWorkersAndStayBoundedInCensus()
    {
        var officeHours = WorkplaceCapacityPolicy.UnrentableWeeklyHours(WorkforceKind.Office);
        Assert.Equal(5, officeHours.Count);
        Assert.All(officeHours, h => Assert.Equal((WorkplaceCapacityPolicy.OfficeOpenMinute, WorkplaceCapacityPolicy.OfficeCloseMinute), (h.FromMinute, h.ToMinute)));
        var factoryHours = WorkplaceCapacityPolicy.UnrentableWeeklyHours(WorkforceKind.Factory);
        Assert.Equal(5, factoryHours.Count);
        Assert.All(factoryHours, h => Assert.Equal((WorkplaceCapacityPolicy.IndustrialOpenMinute, WorkplaceCapacityPolicy.IndustrialCloseMinute), (h.FromMinute, h.ToMinute)));
        Assert.Empty(WorkplaceCapacityPolicy.UnrentableWeeklyHours(WorkforceKind.None));

        Assert.Equal(WorkforceKind.Office, WorkplaceStaffing.KindOf(WorkplaceCapacityPolicy.UnrentableBusinessType(WorkforceKind.Office)));
        Assert.Equal(WorkforceKind.Factory, WorkplaceStaffing.KindOf(WorkplaceCapacityPolicy.UnrentableBusinessType(WorkforceKind.Factory)));
        Assert.Equal(WorkforceKind.Warehouse, WorkplaceStaffing.KindOf(WorkplaceCapacityPolicy.UnrentableBusinessType(WorkforceKind.Warehouse)));

        Assert.True(WorkplaceCapacityPolicy.TryUnrentableCapacity(1000, 20, WorkforceKind.Office, out int officeJobs));
        Assert.True(WorkplaceCapacityPolicy.TryUnrentableCapacity(2000, 2, WorkforceKind.Factory, out int factoryJobs));
        var skyscraper = new Place
        {
            Id = "address:Midtown%20Ave:1:work", Name = "Midtown Ave 1", District = "Midtown", Kind = PlaceKind.Work,
            Capacity = officeJobs, Position = new Position(300, 0, 0),
            BusinessType = WorkplaceCapacityPolicy.UnrentableBusinessType(WorkforceKind.Office),
            EvidenceSource = WorkplaceCapacityPolicy.UnrentableEvidence,
            WeeklyHours = officeHours
        };
        var factory = new Place
        {
            Id = "address:Industry%20Rd:10:work", Name = "Industry Rd 10", District = "Industry City", Kind = PlaceKind.Work,
            Capacity = factoryJobs, Position = new Position(-300, 0, 0),
            BusinessType = WorkplaceCapacityPolicy.UnrentableBusinessType(WorkforceKind.Factory),
            EvidenceSource = WorkplaceCapacityPolicy.UnrentableEvidence,
            WeeklyHours = factoryHours
        };
        Assert.True(WorkplaceStaffing.Staffs(skyscraper, 1));
        Assert.False(WorkplaceStaffing.Staffs(skyscraper, 6));
        Assert.True(WorkplaceStaffing.Staffs(factory, 1));
        Assert.False(WorkplaceStaffing.Staffs(factory, 6));

        var places = Enumerable.Range(0, 8).Select(i => new Place
        {
            Id = "home:" + i, Name = "Home " + i, Kind = PlaceKind.Home, Capacity = 10,
            ResidentialAreaSquareMetres = 160, Position = new Position(i * 20, 0, 0)
        }).ToList();
        places.Add(skyscraper);
        places.Add(factory);
        places.Add(new Place { Id = "shop:0", Name = "Shop", Kind = PlaceKind.Shop, Capacity = 16, Position = new Position(50, 0, 50) });
        places.Add(new Place { Id = "leisure:0", Name = "Park", Kind = PlaceKind.Leisure, Capacity = 32, Position = new Position(50, 0, -50) });

        var donors = Enumerable.Range(0, 12).Select(i => new CitizenIdentity
        {
            Id = "d" + i, Name = "Donor " + i, Age = 30 + i, Persona = i % 2 == 0 ? Persona.Commuter : Persona.Foodie
        }).ToArray();
        var state = Population.CreateFromHousing(donors, places, "unrentable-workplaces", "0.41.1", 7, 1440);
        PortalPlaces.Add(state, VisitorRoutineTests.Stations);
        Assert.Contains(state.Citizens, c => c.DayPlaceId == skyscraper.Id);
        Assert.Contains(state.Citizens, c => c.DayPlaceId == factory.Id);

        var census = PopulationCensus.Compute(new PopulationCensusInput
        {
            Places = PopulationCensusInput.CapturePlaces(state.Places),
            Workplaces = new[]
            {
                new CensusWorkplace { WorkPlaceId = skyscraper.Id, Jobs = officeJobs },
                new CensusWorkplace { WorkPlaceId = factory.Id, Jobs = factoryJobs },
            },
            Residents = PopulationCensusInput.CaptureResidents(state.Citizens),
            StationIds = state.Portals,
        });
        Assert.False(census.Refused, census.RefusalReason);
        Assert.Equal(0, census.UnmatchedWorkplaces);
        Assert.Equal(0, census.OverCapacityWorkplaces);
        Assert.True(census.JobsWithinCapacity);
        Assert.Equal(officeJobs + factoryJobs, census.WorkplaceCapacity);
        Assert.True(census.CommuterTarget <= census.VisitorCapacity);
        Assert.True(census.PersistedPersons <= PopulationCensusPolicy.MaximumPersons);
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
