using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class StoreManagerAndAllShopsTests
{
    private const int Seed = 42;

    private sealed class DirectRoutes : IRoutePlanner
    {
        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
        {
            double metres = Position.Distance(from.Position, to.Position);
            double minutes = Math.Max(2, Math.Ceiling(metres / 80.0));
            return new Route { Legs = new RouteLegs { new RouteLeg { From = from.Position, To = to.Position, Mode = TravelMode.Walk, Minutes = minutes } } };
        }
    }

    private sealed class DirectCommuteRoutes : ICommuteTimingPlanner
    {
        private readonly DirectRoutes inner = new();
        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
            => inner.Plan(from, to, departureMinute, preferences);
    }

    private sealed class EmptyFoodMarket : IFoodMarket
    {
        public double EarliestMinute => 0;
        public IReadOnlyList<FoodBusiness> Read(double minute) => Array.Empty<FoodBusiness>();
        public FoodSale Buy(ResidentMeal meal, double minute) => new(false, "none");
    }

    private static CitizenState MakeResident(string id, string homeId, string workId, int age = 35, Persona persona = Persona.Commuter, int incomeCents = 22000, double startMinute = 1440, bool withWallet = true) => new()
    {
        Identity = new CitizenIdentity { Id = id, Name = "Resident " + id, District = "d", Age = age, Persona = persona },
        HomeId = homeId, DayPlaceId = workId, PlaceId = homeId, Activity = Activity.Home, Phase = CitizenPhase.AtPlace,
        NextEventMinute = startMinute, ActivityUntilMinute = startMinute,
        Preferences = new TravelPreferences { WalkingToleranceMetres = 5000, AllowTransit = true },
        Wallet = withWallet ? new ResidentBudget { BaseIncomeCents = incomeCents, Balance = Money.FromCents(500000), DailyHousingCents = 4000, DailyEssentialsCents = 2000, DailyHomeFoodCents = 1500, OpeningBalance = Money.FromCents(500000) } : null,
        Traits = ResidentTraits.Generate(Seed, id),
    };

    private static VisitorRoutine MakeVisitor(string id, string portalId, string workId, VisitorPattern pattern, int age = 35, int incomeCents = 22000, double startMinute = 1440, bool withWallet = true)
    {
        var routine = new VisitorRoutine
        {
            Identity = new CitizenIdentity { Id = id, Name = "Visitor " + id, District = "d", Age = age, Persona = Persona.Commuter },
            HomeId = portalId, DayPlaceId = workId, PlaceId = portalId, Activity = Activity.Home, Phase = CitizenPhase.AtPlace,
            NextEventMinute = startMinute, ActivityUntilMinute = startMinute,
            Preferences = new TravelPreferences { WalkingToleranceMetres = 5000, AllowTransit = true },
            Wallet = withWallet ? new ResidentBudget { BaseIncomeCents = incomeCents, Balance = Money.FromCents(500000), DailyHousingCents = 4000, DailyEssentialsCents = 2000, DailyHomeFoodCents = 1500, OpeningBalance = Money.FromCents(500000) } : null,
            Traits = ResidentTraits.Generate(Seed, id),
        };
        var person = new VisitorPerson { Id = id, Stay = new VisitorStay { OriginPortalId = portalId, Pattern = pattern, Presence = VisitorPresence.Dormant, NextStayStart = startMinute } };
        VisitorSchedules.Link(person, routine);
        return routine;
    }

    private static Place MakePlace(string id, PlaceKind kind, string businessType, double x, int open = 480, int close = 1320, int capacity = 16) => new()
    {
        Id = id, Name = id, District = "d", Kind = kind, BusinessType = businessType,
        Position = new Position(x, 0, 0), Capacity = capacity, OpenMinute = open, CloseMinute = close,
    };

    private static CityState MakeCity(List<Place> places, List<CitizenState> citizens, List<VisitorRoutine>? visitors = null, List<string>? portals = null, double minute = 1440)
    {
        places.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        var city = new CityState
        {
            Seed = Seed, Minute = minute, PopulationKey = "test-city", RloVersion = "none",
            Places = places,
            Portals = portals ?? new(),
            Citizens = citizens,
            SourceIdentities = citizens.Select(c => Population.CloneIdentity(c.Identity)).ToList(),
            PopulationTarget = citizens.Count,
            InitialImportedResidents = citizens.Count,
            NextResidentSequence = 1,
        };
        if (visitors != null)
        {
            city.Visitors = visitors.Select(v => v.Person!).ToList();
            city.VisitorRoutines = visitors;
            city.NextVisitorSequence = visitors.Count + 1;
            VisitorSchedules.Order(city);
        }
        return city;
    }

    [Fact]
    public void DesignatesExactlyOneDeterministicStoreManagerPerStaffedBusinessLocation()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 20);
        var portal = new Place { Id = "portal:1", Name = "Station", District = "d", Kind = PlaceKind.Home, Capacity = 0, Position = new Position(-100, 0, 0), EvidenceSource = PortalPlaces.Evidence, OpenMinute = 0, CloseMinute = 1440 };
        var shop = MakePlace("address:Main:1:work", PlaceKind.Work, ShoppingRules.Clothing, 100);
        var office = MakePlace("address:Main:2:work", PlaceKind.Work, "ba:businesstype_lawfirm", 200);
        var school = MakePlace("address:Main:3:work", PlaceKind.Work, WorkSchedules.School, 300);
        var commuterShop = MakePlace("address:Main:4:work", PlaceKind.Work, ShoppingRules.Supermarket, 400);

        var r1 = MakeResident("r-1", home.Id, shop.Id, withWallet: false);
        var r2 = MakeResident("r-2", home.Id, shop.Id, withWallet: false);
        var r3 = MakeResident("r-3", home.Id, office.Id, withWallet: false);
        var r4 = MakeResident("r-4", home.Id, school.Id, withWallet: false);
        var v1 = MakeVisitor(PersonIds.Visitor(1), portal.Id, shop.Id, VisitorPattern.Commuter, withWallet: false);
        var v2 = MakeVisitor(PersonIds.Visitor(2), portal.Id, commuterShop.Id, VisitorPattern.Commuter, withWallet: false);
        var v3 = MakeVisitor(PersonIds.Visitor(3), portal.Id, commuterShop.Id, VisitorPattern.Commuter, withWallet: false);

        var city = MakeCity(
            new() { home, portal, shop, office, school, commuterShop },
            new() { r1, r2, r3, r4 },
            new() { v1, v2, v3 },
            new() { portal.Id });
        city.Food = new FoodCommerceState();
        var sim = new CitySimulator(city, new DirectRoutes());
        sim.AttachFoodMarket(new EmptyFoodMarket());
        sim.EnableHouseholdFinances();
        sim.AdvanceTo(1440);

        string? shopManager = sim.StoreManagerFor(shop.Id);
        Assert.NotNull(shopManager);
        Assert.Contains(shopManager, new[] { r1.Identity.Id, r2.Identity.Id });
        Assert.NotEqual(v1.Identity.Id, shopManager);
        Assert.Equal(1, new[] { r1, r2, v1 }.Count(p => sim.IsStoreManager(p)));

        Assert.Equal(r3.Identity.Id, sim.StoreManagerFor(office.Id));
        Assert.True(sim.IsStoreManager(r3));

        Assert.Null(sim.StoreManagerFor(school.Id));
        Assert.False(sim.IsStoreManager(r4));

        string? commuterManager = sim.StoreManagerFor(commuterShop.Id);
        Assert.NotNull(commuterManager);
        Assert.Contains(commuterManager, new[] { v2.Identity.Id, v3.Identity.Id });
        Assert.Equal(1, new[] { v2, v3 }.Count(p => sim.IsStoreManager(p)));

        Assert.Equal(shopManager, StoreManagers.ManagerIdFor(city, shop.Id));
        string saved = SaveCodec.Write(city);
        var reloaded = SaveCodec.Read(saved).State!;
        var reloadedSim = new CitySimulator(reloaded, new DirectRoutes());
        Assert.Equal(shopManager, reloadedSim.StoreManagerFor(shop.Id));
        Assert.Equal(r3.Identity.Id, reloadedSim.StoreManagerFor(office.Id));
        Assert.Equal(commuterManager, reloadedSim.StoreManagerFor(commuterShop.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoreManagerTakesWeekdayErrandAndReturnsToWorkWithoutDrainingPersonalWallet(bool commuteTiming)
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 20);
        var shopWork = MakePlace("address:Shop:1:work", PlaceKind.Work, ShoppingRules.Supermarket, 120, 480, 1200);
        var wholesaler = MakePlace("address:Wholesale:1:shop", PlaceKind.Shop, StoreManagers.ImportExport, 240, 480, 1200);
        var ika = MakePlace("address:Ika:1:shop", PlaceKind.Shop, ShoppingRules.Furniture, 300, 480, 1320);
        var bank = MakePlace("address:Bank:1:shop", PlaceKind.Shop, ShoppingRules.Bank, 360, 480, 1200);
        var officeSupply = MakePlace("address:OfficeSup:1:shop", PlaceKind.Shop, ShoppingRules.OfficeSupply, 420, 480, 1200);

        var manager = MakeResident("mgr-1", home.Id, shopWork.Id);
        var coworker = MakeResident("coworker-1", home.Id, shopWork.Id);
        var city = MakeCity(new() { home, shopWork, wholesaler, ika, bank, officeSupply }, new() { manager, coworker });
        IRoutePlanner routes = commuteTiming ? new DirectCommuteRoutes() : new DirectRoutes();
        var sim = new CitySimulator(city, routes);
        sim.AttachShoppingRules();

        string designated = sim.StoreManagerFor(shopWork.Id)!;
        var chosenManager = designated == manager.Identity.Id ? manager : coworker;
        var nonManager = designated == manager.Identity.Id ? coworker : manager;

        var visits = new List<ShoppingVisit>();
        sim.ShoppingObserver = visits.Add;
        var errandDays = new HashSet<int>();
        bool returnedToWorkAfterErrand = false;

        for (int day = 1; day <= 15; day++)
        {
            if (DayPlanner.Weekend(day))
            {
                sim.AdvanceTo((day + 1) * 1440.0);
                continue;
            }
            Money walletBeforeShift = chosenManager.Wallet!.Balance;
            int visitsBefore = visits.Count;
            sim.AdvanceTo(day * 1440.0 + 960);
            var dayVisits = visits.Skip(visitsBefore).Where(v => v.PersonId == chosenManager.Identity.Id && v.VenueId == wholesaler.Id).ToList();
            if (dayVisits.Count > 0)
            {
                errandDays.Add(day);
                Assert.All(dayVisits, v => Assert.Equal(Money.Zero, v.Paid));
                Assert.Equal(walletBeforeShift, chosenManager.Wallet.Balance);
                bool workedAfter = chosenManager.RecentVisits.Any(r => r.PlaceId == shopWork.Id && r.Activity == Activity.Work && r.AtMinute > dayVisits[0].Minute);
                if (workedAfter) returnedToWorkAfterErrand = true;
            }
            sim.AdvanceTo((day + 1) * 1440.0);
        }

        Assert.NotEmpty(errandDays);
        Assert.True(returnedToWorkAfterErrand);
        Assert.DoesNotContain(visits, v => v.PersonId == nonManager.Identity.Id && v.VenueId == wholesaler.Id);
    }

    [Fact]
    public void WholesalersGetZeroTouristsAndZeroOrdinaryHouseholdShoppers()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 20);
        var portal = new Place { Id = "portal:1", Name = "Station", District = "d", Kind = PlaceKind.Home, Capacity = 0, Position = new Position(-50, 0, 0), EvidenceSource = PortalPlaces.Evidence, OpenMinute = 0, CloseMinute = 1440 };
        var wholesaler = MakePlace("address:Wholesale:1:shop", PlaceKind.Shop, StoreManagers.ImportExport, 100, 480, 1200);
        var residents = Enumerable.Range(1, 20).Select(i => MakeResident("r-" + i, home.Id, "")).ToList();
        var tourists = Enumerable.Range(1, 20).Select(i => MakeVisitor(PersonIds.Visitor(i), portal.Id, "", VisitorPattern.DayVisit)).ToList();

        var city = MakeCity(new() { home, portal, wholesaler }, residents, tourists, new() { portal.Id });
        var sim = new CitySimulator(city, new DirectRoutes());
        sim.AttachShoppingRules();
        var visits = new List<ShoppingVisit>();
        sim.ShoppingObserver = visits.Add;

        sim.AdvanceTo(10 * 1440.0);

        Assert.Null(ShoppingRules.For(StoreManagers.ImportExport));
        Assert.Null(ShoppingRules.For(StoreManagers.Wholesaler));
        Assert.DoesNotContain(visits, v => v.VenueId == wholesaler.Id);
    }

    [Fact]
    public void FurnitureAndApplianceDemandFavoursResidentsLargerHouseholdsHigherIncomeAndZeroTourists()
    {
        var furniture = ShoppingRules.For(ShoppingRules.Furniture)!;
        var appliances = ShoppingRules.For(ShoppingRules.Appliances)!;
        Assert.InRange(furniture.Need.IntervalDays, 30, 60);
        Assert.InRange(appliances.Need.IntervalDays, 30, 60);
        Assert.Equal(0, furniture.TouristBasisPoints);
        Assert.Equal(0, appliances.TouristBasisPoints);
        Assert.True(furniture.PreferEveningOrWeekend);
        Assert.True(appliances.PreferEveningOrWeekend);

        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 10);
        var portal = new Place { Id = "portal:1", Name = "Station", District = "d", Kind = PlaceKind.Home, Capacity = 0, Position = new Position(-50, 0, 0), EvidenceSource = PortalPlaces.Evidence };

        int soloTakes = Enumerable.Range(0, 2000).Count(i => ShoppingRules.Takes(furniture, MakeResident("s-" + i, home.Id, ""), 0, Seed, householdSize: 1));
        int familyTakes = Enumerable.Range(0, 2000).Count(i => ShoppingRules.Takes(furniture, MakeResident("s-" + i, home.Id, ""), 0, Seed, householdSize: 4));
        Assert.True(familyTakes > soloTakes * 1.3);

        int lowIncomeTakes = Enumerable.Range(0, 2000).Count(i => ShoppingRules.Takes(furniture, MakeResident("inc-" + i, home.Id, ""), -0.8, Seed, householdSize: 2));
        int highIncomeTakes = Enumerable.Range(0, 2000).Count(i => ShoppingRules.Takes(furniture, MakeResident("inc-" + i, home.Id, ""), 0.8, Seed, householdSize: 2));
        Assert.True(highIncomeTakes > lowIncomeTakes * 1.5);

        int touristWants = Enumerable.Range(0, 2000).Count(i =>
            ShoppingRules.VisitorWants(furniture, MakeVisitor("t-" + i, portal.Id, "", VisitorPattern.DayVisit), 0.5, 0, 2, Seed)
            || ShoppingRules.VisitorWants(appliances, MakeVisitor("t-" + i, portal.Id, "", VisitorPattern.DayVisit), 0.5, 0, 2, Seed));
        Assert.Equal(0, touristWants);
    }

    [Fact]
    public void FurnitureVisitsPreferEveningsOnWeekdays()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 10);
        var ika = MakePlace("address:Ika:1:shop", PlaceKind.Shop, ShoppingRules.Furniture, 100, 480, 1320);
        var market = new ShoppingMarket(new[] { home, ika }, null, 80, 1);
        var places = new Dictionary<string, Place>(StringComparer.Ordinal) { [home.Id] = home, [ika.Id] = ika };

        int weekday = 1;
        Assert.False(DayPlanner.Weekend(weekday));
        var person = MakeResident("r-eve", home.Id, "");
        person.Needs = new PersonNeeds();
        person.Needs.Add(new NeedState(ShoppingRules.Furniture, weekday, "", 0));

        var stops = ShoppingTrips.Plan(person, weekday, Seed, market, home, places, PlaceKind.Shop, weekday * 1440.0 + 660, null, Array.Empty<PlanItem>(), 1);
        Assert.NotNull(stops);
        double minuteOfDay = stops![0].EarliestStart - weekday * 1440.0;
        Assert.True(minuteOfDay >= 1020, "Expected evening start (>= 17:00) on weekday, got " + minuteOfDay);
    }

    [Fact]
    public void RivalAndSpecialShopsReceiveVisitsByGroupCharacteristicsAndSaveRoundTrips()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 60);
        var portal = new Place { Id = "portal:1", Name = "Station", District = "d", Kind = PlaceKind.Home, Capacity = 0, Position = new Position(-50, 0, 0), EvidenceSource = PortalPlaces.Evidence, OpenMinute = 0, CloseMinute = 1440 };
        var rivalClothing = MakePlace("address:RivalCloth:1:shop", PlaceKind.Shop, ShoppingRules.Clothing, 80, 480, 1320);
        var ika = MakePlace("address:Ika:1:shop", PlaceKind.Shop, ShoppingRules.Furniture, 120, 480, 1320);
        var appliances = MakePlace("address:App:1:shop", PlaceKind.Shop, ShoppingRules.Appliances, 140, 480, 1320);
        var toys = MakePlace("address:Toys:1:shop", PlaceKind.Shop, ShoppingRules.Toys, 160, 480, 1320);
        var bank = MakePlace("address:Bank:1:shop", PlaceKind.Shop, ShoppingRules.Bank, 180, 480, 1320);
        var clinic = MakePlace("address:Clinic:1:shop", PlaceKind.Shop, ShoppingRules.Clinic, 200, 480, 1320);
        var casino = MakePlace("address:Casino:1:leisure", PlaceKind.Leisure, ShoppingRules.Casino, 220, 1080, 1440);

        var residents = Enumerable.Range(1, 30).Select(i => MakeResident("r-" + i, home.Id, "", age: 25 + i % 30, incomeCents: 28000, withWallet: false)).ToList();
        var tourists = Enumerable.Range(1, 20).Select(i => MakeVisitor(PersonIds.Visitor(i), portal.Id, "", VisitorPattern.DayVisit, age: 30, withWallet: false)).ToList();

        var city = MakeCity(new() { home, portal, rivalClothing, ika, appliances, toys, bank, clinic, casino }, residents, tourists, new() { portal.Id });
        city.Food = new FoodCommerceState();
        var sim = new CitySimulator(city, new DirectRoutes());
        sim.AttachFoodMarket(new EmptyFoodMarket());
        sim.EnableHouseholdFinances();
        sim.AttachShoppingRules();
        var visits = new List<ShoppingVisit>();
        sim.ShoppingObserver = visits.Add;

        sim.AdvanceTo(30 * 1440.0);

        Assert.Contains(visits, v => v.VenueId == rivalClothing.Id && !v.Served && v.Bought);
        Assert.Contains(visits, v => v.VenueId == ika.Id && !v.Served && v.Bought);
        Assert.Contains(visits, v => v.VenueId == appliances.Id && !v.Served && v.Bought);
        Assert.Contains(visits, v => v.VenueId == toys.Id && !v.Served && v.Bought);
        Assert.Contains(visits, v => v.VenueId == bank.Id && !v.Served && v.Bought);
        Assert.Contains(visits, v => v.VenueId == clinic.Id && !v.Served && v.Bought);
        Assert.Contains(visits, v => v.VenueId == casino.Id && !v.Served && v.Bought);
        Assert.DoesNotContain(visits, v => v.VenueId == ika.Id && v.PersonId.StartsWith("pc:visitor:", StringComparison.Ordinal));
        Assert.DoesNotContain(visits, v => v.VenueId == bank.Id && v.PersonId.StartsWith("pc:visitor:", StringComparison.Ordinal));

        string saved = SaveCodec.Write(city);
        Assert.Equal(saved, SaveCodec.Write(SaveCodec.Read(saved).State!));
        Assert.Equal(1, CityState.CurrentSchema);
    }

    [Fact]
    public void ResidentInsightShowsStoreManagerRoleAndActiveBusinessErrandConcisely()
    {
        var home = MakePlace("address:Maple%20Street:12:home", PlaceKind.Home, "", 0, 0, 1440, 10);
        var work = MakePlace("address:Market%20Lane:5:work", PlaceKind.Work, ShoppingRules.Supermarket, 100, 480, 1200);
        work.Name = "Corner Market";
        var wholesaler = MakePlace("address:Port%20Road:9:shop", PlaceKind.Shop, StoreManagers.ImportExport, 250, 480, 1200);
        wholesaler.Name = "Metro Wholesalers";

        var manager = MakeResident("r-1", home.Id, work.Id);
        var coworker = MakeResident("r-2", home.Id, work.Id);
        var city = new CityState
        {
            Seed = Seed, Minute = 1440 + 660,
            Places = new() { home, work, wholesaler },
            Citizens = new() { manager, coworker },
        };
        var places = city.Places.ToDictionary(p => p.Id, StringComparer.Ordinal);
        string designated = StoreManagers.ManagerIdFor(city, work.Id)!;
        var mgr = designated == manager.Identity.Id ? manager : coworker;
        var other = designated == manager.Identity.Id ? coworker : manager;

        mgr.Plan = new DayPlan(1, 1, ShiftType.Day, DayPlanner.DefaultDaysOff, work.Id, new[]
        {
            new PlanItem(PlanItemKind.Work, Activity.Work, work.Id, 1440 + 510, 1440 + 990, 1440 + 990, PlanPriority.Fixed),
            new PlanItem(PlanItemKind.Need, Activity.Shop, wholesaler.Id, 1440 + 650, 1440 + 690, 1440 + 690, PlanPriority.Optional),
        });
        mgr.Phase = CitizenPhase.Travelling;
        mgr.DestinationId = wholesaler.Id;
        mgr.DestinationActivity = Activity.Shop;
        mgr.ActivityUntilMinute = 1440 + 690;
        mgr.NextEventMinute = 1440 + 665;

        var mgrInsight = ResidentInsight.Capture(city, mgr, null, id => places.TryGetValue(id, out var p) ? p : null);
        Assert.True(mgrInsight.IsStoreManager);
        Assert.Equal("Store manager at", mgrInsight.WorkRole);
        Assert.Equal(StoreManagerErrandKind.WholesalerRestock, mgrInsight.ManagerErrand);
        Assert.Contains("Store manager at Corner Market", mgrInsight.Story);
        Assert.Contains("on a supplier restock run", mgrInsight.HeadingReason);

        var otherInsight = ResidentInsight.Capture(city, other, null, id => places.TryGetValue(id, out var p) ? p : null);
        Assert.False(otherInsight.IsStoreManager);
        Assert.Equal("Works at", otherInsight.WorkRole);
        Assert.Equal(StoreManagerErrandKind.None, otherInsight.ManagerErrand);
    }

    [Fact]
    public void PersonNeedsSupportsMoreThanSixteenShopTypesAndRoundTripsInSave()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 10);
        var person = MakeResident("r-many", home.Id, "", withWallet: false);
        person.Needs = new PersonNeeds();
        for (int i = 0; i < ShoppingRules.Profiles.Count; i++)
            Assert.True(person.Needs.Add(new NeedState(ShoppingRules.Profiles[i].Type, 5 + i, "", 0)));
        Assert.Equal(ShoppingRules.Profiles.Count, person.Needs.Needs.Count);
        Assert.True(person.Needs.Needs.Count > 16);

        var city = MakeCity(new() { home }, new() { person });
        string saved = SaveCodec.Write(city);
        var loaded = SaveCodec.Read(saved).State!;
        Assert.Equal(ShoppingRules.Profiles.Count, loaded.Citizens[0].Needs!.Needs.Count);
    }

    [Fact]
    public void DestinationChoiceExcludesWholesalersAndFurnitureFromOrdinaryFallback()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 10);
        var wholesaler = MakePlace("address:Wholesale:1:shop", PlaceKind.Shop, StoreManagers.ImportExport, 50, 480, 1200);
        var ika = MakePlace("address:Ika:1:shop", PlaceKind.Shop, ShoppingRules.Furniture, 60, 480, 1320);
        var appliances = MakePlace("address:App:1:shop", PlaceKind.Shop, ShoppingRules.Appliances, 70, 480, 1320);
        var clothing = MakePlace("address:Cloth:1:shop", PlaceKind.Shop, ShoppingRules.Clothing, 300, 480, 1320);
        var all = new[] { home, wholesaler, ika, appliances, clothing };

        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(clothing.Id, DestinationChoice.Choose(all, home, PlaceKind.Shop, "p-" + i, Seed));
            Assert.Equal(clothing.Id, DestinationChoice.Choose(all, home, PlaceKind.Shop, "v-" + i, Seed, VisitorTable.GroupOf("v-" + i, Seed)));
        }
        var shortlist = DestinationChoice.Shortlist(all, home, PlaceKind.Shop, "fallback", Seed);
        Assert.Single(shortlist);
        Assert.Equal(clothing.Id, shortlist[0].Id);
    }

    [Fact]
    public void FurnitureAndApplianceIntervalsStayWithinThirtyToSixtyDaysAndEmployedPreferEvenings()
    {
        var furniture = ShoppingRules.For(ShoppingRules.Furniture)!;
        var appliances = ShoppingRules.For(ShoppingRules.Appliances)!;
        Assert.InRange(furniture.Need.IntervalDays - furniture.Need.SpreadDays, 30, 60);
        Assert.InRange(furniture.Need.IntervalDays + furniture.Need.SpreadDays, 30, 60);
        Assert.InRange(appliances.Need.IntervalDays - appliances.Need.SpreadDays, 30, 60);
        Assert.InRange(appliances.Need.IntervalDays + appliances.Need.SpreadDays, 30, 60);

        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 10);
        var work = MakePlace("address:Work:1:work", PlaceKind.Work, ShoppingRules.Clothing, 100, 420, 1200);
        var ika = MakePlace("address:Ika:1:shop", PlaceKind.Shop, ShoppingRules.Furniture, 120, 480, 1320);
        var market = new ShoppingMarket(new[] { home, work, ika }, null, 80, 1);
        var places = new Dictionary<string, Place>(StringComparer.Ordinal) { [home.Id] = home, [work.Id] = work, [ika.Id] = ika };

        int weekday = 1;
        var earlyWorker = MakeResident("r-early", home.Id, work.Id, persona: Persona.Parent);
        earlyWorker.Needs = new PersonNeeds();
        earlyWorker.Needs.Add(new NeedState(ShoppingRules.Furniture, weekday, "", 0));
        var earlyShift = new WorkWindow(work.Id, Activity.Work, weekday * 1440.0 + 465, weekday * 1440.0 + 945);

        var stops = ShoppingTrips.Plan(earlyWorker, weekday, Seed, market, home, places, PlaceKind.Shop, 0, earlyShift, Array.Empty<PlanItem>(), 1);
        Assert.NotNull(stops);
        double minuteOfDay = stops![0].EarliestStart - weekday * 1440.0;
        Assert.True(minuteOfDay >= 1020, "Expected evening start (>= 17:00) for early-shift worker, got " + minuteOfDay);
    }

    [Fact]
    public void SaveReloadReplaysStoreManagerErrandsDeterministically()
    {
        CityState BuildCity()
        {
            var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 20);
            var shopWork = MakePlace("address:Shop:1:work", PlaceKind.Work, ShoppingRules.Supermarket, 120, 480, 1200);
            var wholesaler = MakePlace("address:Wholesale:1:shop", PlaceKind.Shop, StoreManagers.ImportExport, 240, 480, 1200);
            var bank = MakePlace("address:Bank:1:shop", PlaceKind.Shop, ShoppingRules.Bank, 300, 480, 1200);
            var manager = MakeResident("mgr-1", home.Id, shopWork.Id, withWallet: false);
            var coworker = MakeResident("coworker-1", home.Id, shopWork.Id, withWallet: false);
            var city = MakeCity(new() { home, shopWork, wholesaler, bank }, new() { manager, coworker });
            city.Food = new FoodCommerceState();
            return city;
        }

        var continuous = BuildCity();
        var simContinuous = new CitySimulator(continuous, new DirectRoutes());
        simContinuous.AttachFoodMarket(new EmptyFoodMarket());
        simContinuous.EnableHouseholdFinances();
        simContinuous.AttachShoppingRules();
        simContinuous.AdvanceTo(3 * 1440.0 + 700);
        string checkpoint = SaveCodec.Write(continuous);
        simContinuous.AdvanceTo(8 * 1440.0);

        var reloaded = SaveCodec.Read(checkpoint).State!;
        var simReloaded = new CitySimulator(reloaded, new DirectRoutes());
        simReloaded.AttachFoodMarket(new EmptyFoodMarket());
        simReloaded.AttachShoppingRules();
        simReloaded.AdvanceTo(8 * 1440.0);

        Assert.Equal(SaveCodec.Write(continuous), SaveCodec.Write(reloaded));
    }

    [Fact]
    public void WorkplaceOnlyWholesalerReceivesErrandsAndFailedErrandKeepsManagerAtWork()
    {
        var home = MakePlace("address:Home:1:home", PlaceKind.Home, "", 0, 0, 1440, 20);
        var shopWork = MakePlace("address:Shop:1:work", PlaceKind.Work, ShoppingRules.Supermarket, 100, 480, 1200);
        var workOnlyWholesaler = MakePlace("address:Wholesale:1:work", PlaceKind.Work, StoreManagers.ImportExport, 220, 480, 1200);
        var manager = MakeResident("mgr-work-only", home.Id, shopWork.Id);
        var city = MakeCity(new() { home, shopWork, workOnlyWholesaler }, new() { manager });
        var sim = new CitySimulator(city, new DirectRoutes());
        sim.AttachShoppingRules();
        var visits = new List<ShoppingVisit>();
        sim.ShoppingObserver = visits.Add;

        sim.AdvanceTo(15 * 1440.0);
        Assert.Contains(visits, v => v.PersonId == manager.Identity.Id && v.VenueId == workOnlyWholesaler.Id);

        var closedIka = MakePlace("address:Ika:1:shop", PlaceKind.Shop, ShoppingRules.Furniture, 220, 480, 1320);
        var manager2 = MakeResident("mgr-closed", home.Id, shopWork.Id);
        manager2.Needs = new PersonNeeds();
        var personalNeed = new NeedState(ShoppingRules.Furniture, 1, "", 0);
        manager2.Needs.Add(personalNeed);
        var city2 = MakeCity(new() { home, shopWork, closedIka }, new() { manager2 });
        var sim2 = new CitySimulator(city2, new DirectRoutes());
        sim2.AttachShoppingRules();
        manager2.Plan = new DayPlan(1, 1, ShiftType.Day, DayPlanner.DefaultDaysOff, shopWork.Id, new[]
        {
            new PlanItem(PlanItemKind.Work, Activity.Work, shopWork.Id, 1440 + 510, 1440 + 990, 1440 + 990, PlanPriority.Fixed),
            new PlanItem(PlanItemKind.Need, Activity.Shop, closedIka.Id, 1440 + 660, 1440 + 700, 1440 + 700, PlanPriority.Optional),
        });
        closedIka.OpenMinute = 0; closedIka.CloseMinute = 0;
        sim2.AdvanceTo(1440 + 680);
        Assert.Equal(shopWork.Id, manager2.PlaceId);
        Assert.Equal(Activity.Work, manager2.Activity);
        Assert.Equal(0, manager2.Needs!.Find(ShoppingRules.Furniture)!.Deferrals);
    }
}
