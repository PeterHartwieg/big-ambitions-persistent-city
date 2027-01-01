using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class LateGamePerformanceTests
{
    [Fact]
    public void ShoppingMarketSpatialGridMatchesBruteForceNeighborsAndLuxuryStreet()
    {
        var places = new List<Place>();
        var profiles = ShoppingRules.Profiles;
        int id = 0;
        double[] coords = { -510, -251, -250, -249, 0, 120, 249.5, 250.5, 500 };
        for (int xi = 0; xi < coords.Length; xi++)
            for (int zi = 0; zi < coords.Length; zi++)
            {
                var profile = profiles[id % profiles.Count];
                places.Add(new Place
                {
                    Id = "shop-" + id.ToString(CultureInfo.InvariantCulture),
                    Kind = profile.Kind,
                    BusinessType = profile.Type,
                    Capacity = 10,
                    Position = new Position(coords[xi], 0, coords[zi]),
                });
                id++;
            }

        var market = new ShoppingMarket(places, null, 80, 1);
        var views = new List<ShopView>();
        foreach (var place in places)
            if (market.Find(place.Id) is ShopView view) views.Add(view);
        Assert.NotEmpty(views);

        foreach (var view in views)
        {
            int expectedMask = 0;
            for (int i = 0; i < profiles.Count; i++)
                if (market.AnyNear(profiles[i].Type, view.Place.Position, ShoppingRules.NearbyMetres))
                    expectedMask |= 1 << profiles[i].Index;
            Assert.Equal(expectedMask, view.NearbyTypesMask);

            int luxuryNeighbors = 0;
            foreach (var other in views)
                if (other.Luxury && !ReferenceEquals(other, view)
                    && Position.Distance(other.Place.Position, view.Place.Position) <= ShoppingRules.LuxuryStreetMetres)
                    luxuryNeighbors++;
            double expectedLuxuryStreet = view.Luxury ? 1 - Math.Pow(2, -luxuryNeighbors / 2.0) : 0;
            Assert.Equal(expectedLuxuryStreet, view.LuxuryStreet, 12);
        }
    }

    [Fact]
    public void MenuFocusShopMenuSummaryMatchesScalarHelpers()
    {
        var coffeeBarMenu = new List<FoodDecisionOffer>
        {
            new FoodDecisionOffer { ProductId = "ba:itemname_cupofcoffee", Price = Money.FromCents(450) },
            new FoodDecisionOffer { ProductId = "ba:itemname_cupoftea", Price = Money.FromCents(400) },
            new FoodDecisionOffer { ProductId = FoodProducts.Croissant, Price = Money.FromCents(350) },
            new FoodDecisionOffer { ProductId = "ba:itemname_pizza", Price = Money.FromCents(600) },
        };
        var singleDrinkMenu = new List<FoodDecisionOffer>
        {
            new FoodDecisionOffer { ProductId = "ba:itemname_cupofcoffee", Price = Money.FromCents(450) },
            new FoodDecisionOffer { ProductId = FoodProducts.Croissant, Price = Money.FromCents(350) },
            new FoodDecisionOffer { ProductId = "ba:itemname_pizza", Price = Money.FromCents(600) },
        };
        var americanMenu = new List<FoodDecisionOffer>
        {
            new FoodDecisionOffer { ProductId = FoodProducts.Burger, Price = Money.FromCents(1200) },
            new FoodDecisionOffer { ProductId = FoodProducts.HotDog, Price = Money.FromCents(700) },
            new FoodDecisionOffer { ProductId = "ba:itemname_frenchfries", Price = Money.FromCents(400) },
            new FoodDecisionOffer { ProductId = "ba:itemname_soda", Price = Money.FromCents(300) },
            new FoodDecisionOffer { ProductId = "mod:custom_dish", Price = Money.FromCents(1400) },
        };
        var menus = new[] { coffeeBarMenu, singleDrinkMenu, americanMenu };
        string?[] shopTypes = { null, "ba:businesstype_coffeeshop", "ba:businesstype_fastfoodrestaurant", "ba:businesstype_supermarket" };
        Cuisine[] cuisines = (Cuisine[])Enum.GetValues(typeof(Cuisine));
        double maxDevotion = 0;

        foreach (var offers in menus)
            foreach (var shopType in shopTypes)
                foreach (MealKind kind in new[] { MealKind.Breakfast, MealKind.Lunch, MealKind.Dinner, MealKind.Coffee })
                {
                    var summary = new MenuFocus.ShopMenuSummary(offers, kind, shopType);
                    bool expectedServesMeals = false;
                    foreach (var o in offers) if (FoodChoicePolicy.Filling(o.ProductId, kind) == 1) { expectedServesMeals = true; break; }
                    Assert.Equal(expectedServesMeals, summary.ServesMeals);
                    Assert.Equal(CoffeeRuns.Focus(offers), summary.CoffeeFocus, 12);
                    foreach (var favourite in cuisines)
                    {
                        Assert.Equal(MenuFocus.Breadth(favourite, offers, kind, expectedServesMeals, shopType), summary.Breadth(favourite), 12);
                        foreach (var offer in offers)
                            for (int taste = 0; taste <= ResidentTraits.MaximumBand; taste++)
                            {
                                double expected = MenuFocus.Devotion(favourite, offer.ProductId, taste, offers, shopType);
                                double actual = summary.Devotion(favourite, offer.ProductId, taste);
                                Assert.Equal(expected, actual, 12);
                                if (actual > maxDevotion) maxDevotion = actual;
                            }
                    }
                    foreach (var offer in offers)
                        for (int qualityBand = 0; qualityBand <= ResidentTraits.MaximumBand; qualityBand++)
                            Assert.Equal(MenuFocus.Trust(offer.ProductId, offers, qualityBand, shopType), summary.Trust(offer.ProductId, qualityBand), 12);
                }

        Assert.True(maxDevotion > 0);
        var coffeeBarSummary = new MenuFocus.ShopMenuSummary(coffeeBarMenu, MealKind.Lunch, "ba:businesstype_coffeeshop");
        var singleDrinkSummary = new MenuFocus.ShopMenuSummary(singleDrinkMenu, MealKind.Lunch, "ba:businesstype_coffeeshop");
        Assert.True(coffeeBarSummary.Bar >= 2);
        Assert.True(coffeeBarSummary.Trust(FoodProducts.Croissant, 2) > singleDrinkSummary.Trust(FoodProducts.Croissant, 2));
    }

    [Fact]
    public void TrafficKernelActiveLinksAndCaptureSharedMatchExactExclude()
    {
        var network = new[]
        {
            new TrafficLinkDefinition { Id = 1, FreeFlowMinutes = 0.5, HeadwayMinutes = 0.2, Capacity = 2 },
            new TrafficLinkDefinition { Id = 2, FreeFlowMinutes = 0.5, HeadwayMinutes = 0.2, Capacity = 2 },
            new TrafficLinkDefinition { Id = 3, FreeFlowMinutes = 0.5, HeadwayMinutes = 0.2, Capacity = 2 },
        };
        var kernel = new TrafficKernel(network, 0);
        var routeA = new[]
        {
            new TrafficRouteLeg { LinkId = 1, StartNominalMinutes = 0, EndNominalMinutes = 0.5 },
            new TrafficRouteLeg { LinkId = 2, StartNominalMinutes = 0.5, EndNominalMinutes = 1.0 },
            new TrafficRouteLeg { LinkId = 3, StartNominalMinutes = 1.0, EndNominalMinutes = 1.5 },
        };
        var routeB = new[]
        {
            new TrafficRouteLeg { LinkId = 2, StartNominalMinutes = 0, EndNominalMinutes = 0.5 },
            new TrafficRouteLeg { LinkId = 3, StartNominalMinutes = 0.5, EndNominalMinutes = 1.0 },
        };
        kernel.Enqueue("through:car-0", routeA);
        kernel.Enqueue("car-1", routeA);
        kernel.Enqueue("car-2", routeB);

        var relevant = new List<int>();
        kernel.CopyRelevantLinkIds(relevant);
        Assert.Equal(new[] { 1, 2 }, relevant);

        kernel.AdvanceTo(0.3, 100);
        kernel.CopyRelevantLinkIds(relevant);
        Assert.Equal(new[] { 1, 2, 3 }, relevant);
        Func<string, bool> excludeThrough = id => id.StartsWith("through:", StringComparison.Ordinal);
        Func<string, bool> excludeNone = _ => false;

        var fullExcluded = kernel.Capture(excludeThrough);
        var sharedExcluded = kernel.CaptureShared(excludeThrough);
        AssertSameTrafficState(fullExcluded, sharedExcluded);
        Assert.DoesNotContain(sharedExcluded.Vehicles, v => v.VehicleId == "through:car-0");
        Assert.Equal(2, sharedExcluded.Vehicles.Count);
        var baselineShared = kernel.CaptureShared();
        for (int i = 0; i < network.Length; i++)
            Assert.Same(baselineShared.Definitions[i], sharedExcluded.Definitions[i]);

        var followerState = sharedExcluded.Vehicles.Single(v => v.VehicleId == "car-1");
        Assert.Equal(0.1, followerState.MotionStartFraction, 12);
        Assert.Equal(0.3, followerState.MotionStartedAt, 12);
        Assert.Equal(0.75, followerState.ReadyAt, 12);

        var followerBefore = kernel.GetPermission("car-1");
        var restoredShared = TrafficKernel.Restore(sharedExcluded);
        var restoredFull = TrafficKernel.Restore(fullExcluded);
        var followerAfter = restoredShared.GetPermission("car-1");
        Assert.Equal(followerBefore.LinkId, followerAfter.LinkId);
        Assert.Equal(followerBefore.NominalMinutes, followerAfter.NominalMinutes, 9);
        Assert.Equal(new[] { "car-1" }, sharedExcluded.Links.Single(l => l.LinkId == 1).Vehicles);

        restoredShared.AdvanceTo(0.749, 100);
        Assert.Equal(1, restoredShared.GetPermission("car-1").LinkId);
        restoredShared.AdvanceTo(0.751, 100);
        Assert.Equal(2, restoredShared.GetPermission("car-1").LinkId);

        restoredShared.AdvanceTo(3.0, 1000);
        restoredFull.AdvanceTo(3.0, 1000);
        AssertSameTrafficState(restoredFull.Capture(), restoredShared.Capture());
        Assert.True(restoredShared.GetPermission("car-1").IsCompleted);
        Assert.True(restoredShared.GetPermission("car-2").IsCompleted);

        var fullUnfiltered = kernel.Capture(excludeNone);
        var sharedUnfiltered = kernel.CaptureShared(excludeNone);
        AssertSameTrafficState(fullUnfiltered, sharedUnfiltered);
        Assert.Equal(3, sharedUnfiltered.Vehicles.Count);

        kernel.AdvanceTo(0.8, 100);
        kernel.CopyRelevantLinkIds(relevant);
        Assert.DoesNotContain(1, relevant);
        Assert.Contains(2, relevant);

        kernel.AdvanceTo(5.0, 1000);
        kernel.CopyRelevantLinkIds(relevant);
        Assert.Empty(relevant);
        var drained = kernel.CaptureShared(excludeThrough);
        Assert.All(drained.Links, l => Assert.Empty(l.Vehicles));
    }

    private static void AssertSameTrafficState(TrafficKernelState a, TrafficKernelState b)
    {
        Assert.Equal(a.Clock, b.Clock);
        Assert.Equal(a.RequestedTime, b.RequestedTime);
        Assert.Equal(a.NextEventOrder, b.NextEventOrder);
        Assert.Equal(a.NextVehicleOrder, b.NextVehicleOrder);
        Assert.Equal(a.Vehicles.Count, b.Vehicles.Count);
        for (int i = 0; i < a.Vehicles.Count; i++)
        {
            Assert.Equal(a.Vehicles[i].VehicleId, b.Vehicles[i].VehicleId);
            Assert.Equal(a.Vehicles[i].RouteIndex, b.Vehicles[i].RouteIndex);
            Assert.Equal(a.Vehicles[i].Order, b.Vehicles[i].Order);
            Assert.Equal(a.Vehicles[i].ReadyAt, b.Vehicles[i].ReadyAt, 12);
            Assert.Equal(a.Vehicles[i].MotionStartedAt, b.Vehicles[i].MotionStartedAt, 12);
            Assert.Equal(a.Vehicles[i].MotionStartFraction, b.Vehicles[i].MotionStartFraction, 12);
            Assert.Equal(a.Vehicles[i].Completed, b.Vehicles[i].Completed);
        }
        Assert.Equal(a.Links.Count, b.Links.Count);
        for (int i = 0; i < a.Links.Count; i++)
        {
            Assert.Equal(a.Links[i].LinkId, b.Links[i].LinkId);
            Assert.Equal(a.Links[i].NextDischargeAt, b.Links[i].NextDischargeAt, 12);
            Assert.Equal(a.Links[i].Vehicles, b.Links[i].Vehicles);
            Assert.Equal(a.Links[i].WaitingSources, b.Links[i].WaitingSources);
            Assert.Equal(a.Links[i].IncomingLinks, b.Links[i].IncomingLinks);
        }
        Assert.Equal(a.Events.Count, b.Events.Count);
        for (int i = 0; i < a.Events.Count; i++)
        {
            Assert.Equal(a.Events[i].LinkId, b.Events[i].LinkId);
            Assert.Equal(a.Events[i].At, b.Events[i].At, 12);
            Assert.Equal(a.Events[i].Order, b.Events[i].Order);
        }
    }

    [Fact]
    public void VendorTablePlaceIndexStaysConsistentAcrossAdmitMoveRemoveAndSnapshot()
    {
        var table = new VendorTable();
        Assert.Null(table.FindPlace("vendor:missing"));
        Assert.Null(table.FindPlace(null!));

        var a = table.Admit("cart/one #1", "cart");
        var b = table.Admit("truck-two", "truck");
        Assert.Same(a, table.FindPlace(a.PlaceId));
        Assert.Same(b, table.FindPlace(b.PlaceId));

        table.Move(a, VendorRowState.Retired);
        Assert.Same(a, table.FindPlace(a.PlaceId));
        table.Move(a, VendorRowState.Tombstone);
        Assert.Same(a, table.FindPlace(a.PlaceId));
        table.Move(a, VendorRowState.Live);
        Assert.Same(a, table.FindPlace(a.PlaceId));

        var state = TestCity.Minimal("pop-vendor", "0.40.4", 1500, "resident");
        var liveRow = state.Vendors.Admit("cart-snap", "cart");
        var snapshot = SaveSnapshot.Capture(state);
        state.Vendors.Remove(liveRow);
        Assert.Null(state.Vendors.FindPlace(liveRow.PlaceId));
        var snapRow = snapshot.Wire.Vendors.FindPlace(liveRow.PlaceId);
        Assert.NotNull(snapRow);
        Assert.NotSame(liveRow, snapRow);
        Assert.Equal("cart-snap", snapRow!.VehicleId);

        table.Remove(a);
        Assert.Null(table.FindPlace(a.PlaceId));
        Assert.Same(b, table.FindPlace(b.PlaceId));
    }

    [Fact]
    public void FoodSaleReceiptsPruneHandlesEdgeCasesAndFastPath()
    {
        string p = FoodSaleReceipts.Prefix;
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [p + "food:res1:lunch:1"] = "paid|1200|biz_1|burger",
            [p + "food:res2:2"] = "paid|950|biz%20two|hot%20dog|300:soda%20can",
            [p + "food:res3:dinner:8"] = "paid|1500|biz_1|pizza",
            [p + "food:res4:lunch:1"] = "paid|1200|biz_1|burger",
            [p + "food:res5:coffee:1"] = "pending|400|biz_1|coffee",
            [p + "food:res6:lunch:01"] = "paid|1200|biz_1|burger",
            [p + "food:res7:snack:1"] = "paid|1200|biz_1|burger",
            [p + "food::lunch:1"] = "paid|1200|biz_1|burger",
            [p + "food:res8:lunch:extra:1"] = "paid|1200|biz_1|burger",
            [p + "food:res9:lunch:1"] = "paid|1200|biz%2ftwo|burger",
            ["unrelated:key"] = "value",
        };

        FoodSaleReceipts.Prune(data, nativeDay: 10, unresolvedIntentIds: new[] { "food:res4:lunch:1" });

        Assert.False(data.ContainsKey(p + "food:res1:lunch:1"));
        Assert.False(data.ContainsKey(p + "food:res2:2"));
        Assert.False(data.ContainsKey(p + "food:res3:dinner:8"));
        Assert.True(data.ContainsKey(p + "food:res4:lunch:1"));
        Assert.True(data.ContainsKey(p + "food:res5:coffee:1"));
        Assert.True(data.ContainsKey(p + "food:res6:lunch:01"));
        Assert.True(data.ContainsKey(p + "food:res7:snack:1"));
        Assert.True(data.ContainsKey(p + "food::lunch:1"));
        Assert.True(data.ContainsKey(p + "food:res8:lunch:extra:1"));
        Assert.True(data.ContainsKey(p + "food:res9:lunch:1"));
        Assert.True(data.ContainsKey("unrelated:key"));
    }

    [Fact]
    public void PendingSaveReleasesSnapshotReferenceAfterEncoding()
    {
        var state = TestCity.Minimal("pop-test", "0.40.4", 1500, "resident");
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        var session = SaveSession.Open(data, state.PopulationKey);
        var writer = new SaveHandOffWriter("LateGamePerformanceTests");
        var begin = session.BeginWrite(data, state, writer, null, null, out var pending);
        Assert.True(begin.Success);
        Assert.NotNull(pending);
        pending!.Sequence = 1;
        pending.Write(null);
        pending.Release();
        Assert.True(pending.Succeeded, pending.Error);
        Assert.Equal(1500, pending.Minute);
        Assert.Equal("pop-test", pending.PopulationKey);
        var snapshotField = typeof(PendingSave).GetField("snapshot", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Null(snapshotField.GetValue(pending));
    }

    [Fact]
    public void CitySimulatorCopyOnWriteNeedsIsolatesAbortedEventMutations()
    {
        var profile = ShoppingRules.Profiles[0];
        var otherProfile = ShoppingRules.Profiles[1];
        var place = new Place { Id = "shop-1", Kind = profile.Kind, BusinessType = profile.Type, Capacity = 10 };
        var market = new ShoppingMarket(new[] { place }, null, 80, 1);
        var live = new CitizenState
        {
            Identity = new CitizenIdentity { Id = "res-cow", Age = 30 },
            Wallet = new ResidentBudget { Balance = Money.FromCents(200000) },
            Needs = new PersonNeeds(),
        };
        NeedModel.Ensure(live, otherProfile.Need, 1, 7);
        int liveCountBefore = live.Needs.Needs.Count;

        var working = CitySimulator.CopyForEvent(live, new CitizenState());
        Assert.Same(live.Needs, working.Needs);

        for (int seed = 1; seed <= 200; seed++)
        {
            ShoppingTrips.EnsureNeeds(working, market, 1, seed);
            if (!ReferenceEquals(live.Needs, working.Needs)) break;
        }
        Assert.NotSame(live.Needs, working.Needs);
        Assert.Equal(liveCountBefore, live.Needs.Needs.Count);
        Assert.True(working.Needs!.Needs.Count > liveCountBefore);
    }

    [Fact]
    public void FoodMealExtrasDeduplicationKeepsFirstPriceAndDeterministicOrder()
    {
        var firstPrices = new Dictionary<string, Money>(StringComparer.Ordinal)
        {
            ["ba:itemname_soda"] = Money.FromCents(200),
            ["ba:itemname_frenchfries"] = Money.FromCents(250),
            ["ba:itemname_cupofcoffee"] = Money.FromCents(300),
            [FoodProducts.Croissant] = Money.FromCents(350),
            ["ba:itemname_cupcake"] = Money.FromCents(400),
        };
        var offers = new List<FoodExtraOffer>();
        foreach (var pair in firstPrices)
            offers.Add(new FoodExtraOffer(pair.Key, pair.Value, 10, ResidentTraits.MaximumBand));
        foreach (var pair in firstPrices)
            offers.Add(new FoodExtraOffer(pair.Key, pair.Value + Money.FromCents(500), 10, ResidentTraits.MaximumBand));

        var main = new FoodTicketLine(FoodProducts.Burger, Money.FromCents(1200));
        FoodMealTicket? picked = null;
        int chosenSeed = -1;
        for (int seed = 1; seed <= 50; seed++)
        {
            var candidate = FoodMealExtras.Plan(seed, "res-1", 5, MealKind.Lunch, "biz-1", main, offers, Money.FromCents(5000));
            if (candidate.Extras.Count >= 2) { picked = candidate; chosenSeed = seed; break; }
        }
        Assert.NotNull(picked);
        var uniqueMenu = firstPrices.Select(p => new FoodExtraOffer(p.Key, p.Value, 10, ResidentTraits.MaximumBand)).ToList();
        var reference = FoodMealExtras.Plan(chosenSeed, "res-1", 5, MealKind.Lunch, "biz-1", main, uniqueMenu, Money.FromCents(5000));

        Assert.Equal(reference.Total, picked!.Total);
        Assert.Equal(reference.Extras.Count, picked.Extras.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < picked.Extras.Count; i++)
        {
            Assert.Equal(reference.Extras[i].ProductId, picked.Extras[i].ProductId);
            Assert.Equal(reference.Extras[i].Price, picked.Extras[i].Price);
            Assert.Equal(firstPrices[picked.Extras[i].ProductId], picked.Extras[i].Price);
            Assert.True(seen.Add(picked.Extras[i].ProductId));
        }
    }

    [Fact]
    public void EstimatedTripsOrderIsDeterministicAcrossBodyCandidateSwapRemoval()
    {
        var state = TestCity.Minimal("pop-est", "0.40.4", 600, "resident");
        var home = state.Places[0];
        var work = new Place { Id = "work-1", Kind = PlaceKind.Work, Capacity = 20, Position = new Position(home.Position.X + 400, 0, home.Position.Z) };
        state.Places.Add(work);
        var route = new Route
        {
            Legs =
            {
                new RouteLeg { From = home.Position, To = work.Position, Mode = TravelMode.Walk, Minutes = 20, ServiceId = EstimatedRoutes.Service }
            }
        }.Commit();
        state.Citizens.Clear();
        for (int i = 0; i < 4; i++)
        {
            state.Citizens.Add(new CitizenState
            {
                Identity = new CitizenIdentity { Id = "res-" + i.ToString(CultureInfo.InvariantCulture), Age = 30 },
                HomeId = home.Id,
                DayPlaceId = work.Id,
                PlaceId = home.Id,
                DestinationId = work.Id,
                Phase = CitizenPhase.Travelling,
                Journey = route,
                DepartureMinute = 595,
                NextEventMinute = 615,
                ActivityUntilMinute = 700,
            });
        }
        var planner = new DirectWalkPlanner();
        var city = new CitySimulator(state, planner);
        var first = state.Citizens[0];
        first.Phase = CitizenPhase.AtPlace;
        city.ActiveJourneys.File(first);
        first.Phase = CitizenPhase.Travelling;
        city.ActiveJourneys.File(first);

        var rebuilt = new CitySimulator(state, planner);
        var orderScrambled = new List<CitizenState>();
        var orderRebuilt = new List<CitizenState>();
        city.EstimatedTrips(home.Position, orderScrambled);
        rebuilt.EstimatedTrips(home.Position, orderRebuilt);

        Assert.Equal(4, orderScrambled.Count);
        Assert.Equal(orderRebuilt.Select(c => c.Identity.Id), orderScrambled.Select(c => c.Identity.Id));
    }

    [Fact]
    public void CommitFoodDecisionReevaluatesWhenWalletDebitedBeforeCommit()
    {
        var (city, market, planner) = WeightedFoodChoiceTests.Ready(7, shops: 2, active: true);
        var state = city.State;
        state.Food!.HouseholdFinanceVersion = HouseholdFinance.PolicyVersion;
        var person = state.Citizens.Single();
        var meal = state.Food.Residents.Single();
        var wallet = new ResidentBudget
        {
            IncomeSource = ResidentIncomeSource.ExternalSupport,
            OpeningBalance = Money.FromCents(10000),
            Balance = Money.FromCents(10000),
            BaseIncomeCents = 5000,
            DailyIncomeCents = 5000,
            DailyHousingCents = 1000,
            DailyEssentialsCents = 500,
            DailyHomeFoodCents = 500,
            LastPostedDay = 1,
            NextPostingMinute = 2880,
        };
        person.Wallet = wallet;
        meal.Budget = wallet;
        var foodField = typeof(CitySimulator).GetField("food", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var food = (FoodCommerce)foodField.GetValue(city)!;

        for (int step = 0; step < 128 && (meal.Decision == null || meal.Decision.Result == FoodDecisionResult.Evaluating); step++)
            city.AdvanceTo(meal.DesiredAt, 1);

        Assert.NotNull(meal.Decision);
        Assert.Equal(FoodDecisionResult.Selected, meal.Decision!.Result);

        var spendable = HouseholdFinance.SpendingLimit(wallet);
        Assert.True(spendable > Money.Zero);
        Assert.True(HouseholdFinance.HoldPurchase(wallet, spendable));
        HouseholdFinance.ConfirmPurchase(wallet);

        var reloaded = SaveCodec.Read(SaveCodec.Write(state)).State!;
        var restoredCity = new CitySimulator(reloaded, planner);
        restoredCity.AttachFoodMarket(market, LegacyFoodChoice.Settings());
        var restoredFood = (FoodCommerce)foodField.GetValue(restoredCity)!;

        while (food.HasPendingDecision) city.AdvanceTo(state.Minute, 1);
        while (restoredFood.HasPendingDecision) restoredCity.AdvanceTo(reloaded.Minute, 1);

        var restoredMeal = reloaded.Food!.Residents.Single();
        Assert.Equal(restoredMeal.Status, meal.Status);
        Assert.NotEqual(MealStatus.Travelling, meal.Status);
        Assert.NotEmpty(SaveCodec.Write(state));
    }

    [Fact]
    public void CompetitorsNearUpdatesAfterHourlyBusinessTypeRefresh()
    {
        var state = TestCity.Minimal("pop-comp", "0.40.4", 600, "resident");
        var player = new Place { Id = "address:Main:1:shop", Kind = PlaceKind.Shop, BusinessType = "ba:businesstype_coffeeshop", Capacity = 10, Position = new Position(0, 0, 0) };
        var emptyUnit = new Place { Id = "address:Main:2:shop", Kind = PlaceKind.Shop, BusinessType = "", Capacity = 10, Position = new Position(200, 0, 0) };
        var existingCafe = new Place { Id = "address:Main:3:shop", Kind = PlaceKind.Shop, BusinessType = "ba:businesstype_coffeeshop", Capacity = 10, Position = new Position(300, 0, 0) };
        var workCafe = new Place { Id = "address:Main:4:work", Kind = PlaceKind.Work, BusinessType = "ba:businesstype_coffeeshop", Capacity = 10, Position = new Position(400, 0, 0) };
        var farCafe = new Place { Id = "address:Main:5:shop", Kind = PlaceKind.Shop, BusinessType = "ba:businesstype_coffeeshop", Capacity = 10, Position = new Position(1500, 0, 0) };
        state.Places.AddRange(new[] { player, emptyUnit, existingCafe, workCafe, farCafe });

        var city = new CitySimulator(state, new DirectWalkPlanner());
        int BruteForce(Place here) => state.Places.Count(p => p.BusinessType == here.BusinessType && p.Id != here.Id
            && Position.Distance(p.Position, here.Position) <= CitySimulator.CompetitorMetres && p.Id != player.Id);

        Assert.Equal(2, city.CompetitorsNear(player, p => p.Id == player.Id));
        Assert.Equal(BruteForce(player), city.CompetitorsNear(player, p => p.Id == player.Id));

        var live = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["address:Main:1"] = "ba:businesstype_coffeeshop",
            ["address:Main:2"] = "ba:businesstype_coffeeshop",
            ["address:Main:3"] = "ba:businesstype_florist",
            ["address:Main:4"] = "",
            ["address:Main:5"] = "ba:businesstype_florist",
        };
        var changes = BusinessTypeRefresh.Apply(state.Places, live);
        Assert.True(changes.Any);

        Assert.Equal(1, city.CompetitorsNear(player, p => p.Id == player.Id));
        Assert.Equal(BruteForce(player), city.CompetitorsNear(player, p => p.Id == player.Id));
        Assert.Equal(0, city.CompetitorsNear(existingCafe, p => p.Id == player.Id));
        Assert.Equal(BruteForce(existingCafe), city.CompetitorsNear(existingCafe, p => p.Id == player.Id));

        live["address:Main:2"] = "ba:businesstype_florist";
        BusinessTypeRefresh.Apply(state.Places, live);
        Assert.Equal(0, city.CompetitorsNear(player, p => p.Id == player.Id));
        Assert.Equal(1, city.CompetitorsNear(existingCafe, p => p.Id == player.Id));
        Assert.Equal(BruteForce(existingCafe), city.CompetitorsNear(existingCafe, p => p.Id == player.Id));
    }

    [Fact]
    public void CommitFoodDecisionReevaluatesWhenNormalPriceBecomesAvailableBeforeCommit()
    {
        var (prepared, innerMarket, planner) = WeightedFoodChoiceTests.Ready(7, shops: 1, active: true);
        var state = prepared.State;
        innerMarket.Shops[0].Offers[0].Price = Money.FromCents(1500);
        var market = new DynamicNormalPriceMarket(innerMarket);
        var city = new CitySimulator(state, planner);
        city.AttachFoodMarket(market, LegacyFoodChoice.Settings());

        var meal = state.Food!.Residents.Single();
        var foodField = typeof(CitySimulator).GetField("food", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var food = (FoodCommerce)foodField.GetValue(city)!;

        for (int step = 0; step < 128 && (meal.Decision == null || meal.Decision.Result == FoodDecisionResult.Evaluating); step++)
            city.AdvanceTo(meal.DesiredAt, 1);

        Assert.NotNull(meal.Decision);
        Assert.Equal(FoodDecisionResult.Selected, meal.Decision!.Result);

        market.CurrentNormalPrice = Money.FromCents(100);

        var reloaded = SaveCodec.Read(SaveCodec.Write(state)).State!;
        var restoredCity = new CitySimulator(reloaded, planner);
        restoredCity.AttachFoodMarket(market, LegacyFoodChoice.Settings());
        var restoredFood = (FoodCommerce)foodField.GetValue(restoredCity)!;

        while (food.HasPendingDecision) city.AdvanceTo(state.Minute, 1);
        while (restoredFood.HasPendingDecision) restoredCity.AdvanceTo(reloaded.Minute, 1);

        var restoredMeal = reloaded.Food!.Residents.Single();
        Assert.Equal(restoredMeal.Status, meal.Status);
        Assert.NotEqual(MealStatus.Travelling, meal.Status);
    }

    private sealed class DynamicNormalPriceMarket : IFoodMarket, IFoodNormalPrices
    {
        private readonly IFoodMarket inner;
        public Money? CurrentNormalPrice { get; set; }
        public DynamicNormalPriceMarket(IFoodMarket inner) { this.inner = inner; }
        public double EarliestMinute => inner.EarliestMinute;
        public IReadOnlyList<FoodBusiness> Read(double minute) => inner.Read(minute);
        public FoodSale Buy(ResidentMeal meal, double minute) => inner.Buy(meal, minute);
        public Money? NormalPrice(string productId) => CurrentNormalPrice;
    }

    private sealed class DirectWalkPlanner : IRoutePlanner
    {
        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
        {
            double minutes = Math.Max(0.5, Position.Distance(from.Position, to.Position) / 80.0);
            return new Route
            {
                Legs = { new RouteLeg { From = from.Position, To = to.Position, Mode = TravelMode.Walk, Minutes = minutes } }
            };
        }
    }
}
