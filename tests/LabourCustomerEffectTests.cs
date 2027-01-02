using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class LabourCustomerEffectTests
{
    private sealed class RetailMarket : IPurchaseMarket, IShopOffers
    {
        internal readonly HashSet<string> Connected = new(StringComparer.Ordinal);
        internal ShopOffer[] Goods = { new("item-1", Money.FromCents(1000), Money.FromCents(1000), 100) };

        public bool Serves(string venueId) => Connected.Contains(venueId);
        public IReadOnlyList<string> Venues => new List<string>(Connected);
        public IDictionary<string, string> Receipts { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public void Guarded(Action unit) => unit();
        public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason)
        {
            refusal = PurchaseRefusal.VenueNotReady;
            reason = "";
            return null;
        }
        public IReadOnlyList<ShopOffer> Offers(string venueId) => Goods;
        public int ServicePercent(string venueId) => 50;
        public double Load(string venueId) => 0;
        public int Seats(string venueId) => 100;
        public double AdStrength(string venueId) => 0;
        public bool LeftToGame(string venueId) => false;
    }

    private sealed class FoodPlanner : IRoutePlanner, IFoodWalkingPace
    {
        public double WalkingMetresPerMinute => 120;
        public Route? Plan(Place a, Place b, double at, TravelPreferences p)
            => new() { Legs = new List<RouteLeg> { new() { From = a.Position, To = b.Position, Mode = TravelMode.Walk, Minutes = 1 } } };
    }

    private sealed class PlayerAndRivalFoodMarket : IFoodMarket, IFoodCandidateMarket, IFoodAwarenessRevision, IRivalFoodMarket, IFoodBusinessAuthority
    {
        private sealed class Batch : IDisposable { public void Dispose() { } }
        public Dictionary<string, FoodScope> Rivals = new(StringComparer.Ordinal);
        public Dictionary<string, FoodAlternativeObservation> Observations = new(StringComparer.Ordinal);
        public FoodBusiness[] Players = Array.Empty<FoodBusiness>();
        public long AwarenessRevision => 0;
        public long RivalRevision => 0;
        public double EarliestMinute => 0;
        public void CloseRivals() { }
        public IDisposable BeginCapture(double minute) => new Batch();
        public bool IsCandidate(FoodScope scope) => Players.Any(p => p.Id == scope.BusinessId);
        public FoodBusiness? CaptureBusiness(string id, double minute) => Players.SingleOrDefault(p => p.Id == id);
        public bool CanServe(string id) => Players.Any(p => p.Id == id);
        public IReadOnlyList<FoodBusiness> Read(double minute) => Players;
        public FoodSale Buy(ResidentMeal meal, double minute) => new(true, "Confirmed");
        public bool NeedsRivalRefresh(double minute) => false;
        public void ContinueRivalRefresh(double minute) { }
        public IEnumerable<FoodScope> RivalScopes => Rivals.Values;
        public bool IsRivalCandidate(FoodScope scope)
            => Observations.TryGetValue(scope.BusinessId, out var o) && o.Kind == FoodAlternativeKind.Rival;
        public bool RivalAtPlace(string place) => Rivals.Values.Any(s => s.PlaceId == place);
        public FoodAlternativeObservation? ReadRival(string id) => Observations.GetValueOrDefault(id);
    }

    private static CitizenState MakeResident(string id, string homeId, int baseIncomeCents = 20000, bool visitor = false)
        => new()
        {
            Identity = new CitizenIdentity { Id = id, Name = id, District = "Midtown", Age = 32, Persona = Persona.Foodie },
            HomeId = homeId,
            Visitor = visitor ? new VisitorPerson() : null,
            Wallet = new ResidentBudget { BaseIncomeCents = baseIncomeCents, DailyIncomeCents = baseIncomeCents }
        };

    private static Place MakeShop(string id, string businessType, double x = 100)
        => new()
        {
            Id = id,
            Name = id,
            Kind = PlaceKind.Shop,
            BusinessType = businessType,
            District = "Midtown",
            Position = new Position(x, 0, 0),
            Capacity = 50,
            OpenMinute = 0,
            CloseMinute = 1440
        };

    private static CityState MakeEmptyCity() => new() { Seed = 7 };

    [Fact]
    public void EmptyOrNeutralLabourReturnsExactOne()
    {
        var wealthy = MakeResident("r-wealthy", "home-1", 50000);
        var budget = MakeResident("r-budget", "home-1", 10000);
        var visitor = MakeResident("v-1", "home-1", 50000, visitor: true);
        double highIncome = ShoppingRules.IncomeLevel(50000);
        double lowIncome = ShoppingRules.IncomeLevel(10000);

        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference((CityState?)null, wealthy, 5, highIncome));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference((LabourMarketState?)null, wealthy, 5, highIncome));

        var city = MakeEmptyCity();
        Assert.Equal(0, city.Labour.Records);
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(city, wealthy, 5, highIncome));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(city, budget, 5, lowIncome));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(city, visitor, 5, highIncome));

        city.Labour.GetOrCreateSkill("r-worker", "CustomerService", 30.0, 1);
        Assert.True(city.Labour.Records > 0);
        Assert.Equal(EmployerRating.NeutralRating, city.Labour.Employer.CurrentRating(5));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(city, wealthy, 5, highIncome));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(city, budget, 5, lowIncome));

        Assert.Equal(2.5, LabourCustomerEffect.ApplyToFoodWeight(2.5, FoodAlternativeKind.Player, city, wealthy, 5, highIncome));
        Assert.Equal(2.5, LabourCustomerEffect.ApplyToShopWeight(2.5, true, city.Labour, wealthy, 5, highIncome));
        Assert.Equal(-1.2, LabourCustomerEffect.ApplyToShopUtility(-1.2, true, city.Labour, wealthy, 5, highIncome));
    }

    [Fact]
    public void WealthyCustomerRespondsToEmployerRatingWhileBudgetCustomerIsUnaffected()
    {
        double wealthyIncome = ShoppingRules.IncomeLevel(50000);
        double budgetIncome = ShoppingRules.IncomeLevel(12000);
        Assert.True(wealthyIncome > 0.0);
        Assert.True(budgetIncome <= 0.0);

        var wealthy = MakeResident("r-wealthy", "home-1", 50000);
        var budget = MakeResident("r-budget", "home-1", 12000);

        var highCity = MakeEmptyCity();
        highCity.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        highCity.Labour.Employer.RecordBonus(1, 2.0);
        highCity.Labour.Employer.RecordBonus(1, 2.0);
        Assert.True(highCity.Labour.Employer.CurrentRating(1) >= 80.0);

        double highWealthy = LabourCustomerEffect.PlayerShopPreference(highCity, wealthy, 1, wealthyIncome);
        double highBudget = LabourCustomerEffect.PlayerShopPreference(highCity, budget, 1, budgetIncome);
        Assert.True(highWealthy > 1.04);
        Assert.Equal(1.0, highBudget);

        var lowCity = MakeEmptyCity();
        lowCity.Labour.Employer.RecordFiring(1);
        lowCity.Labour.Employer.RecordFiring(1);
        lowCity.Labour.Employer.RecordFiring(1);
        lowCity.Labour.Employer.RecordFiring(1);
        Assert.True(lowCity.Labour.Employer.CurrentRating(1) <= 20.0);

        double lowWealthy = LabourCustomerEffect.PlayerShopPreference(lowCity, wealthy, 1, wealthyIncome);
        double lowBudget = LabourCustomerEffect.PlayerShopPreference(lowCity, budget, 1, budgetIncome);
        Assert.True(lowWealthy < 0.96);
        Assert.Equal(1.0, lowBudget);

        Assert.Equal(3.0, LabourCustomerEffect.ApplyToFoodWeight(3.0, FoodAlternativeKind.Rival, highCity, wealthy, 1, wealthyIncome));
        Assert.Equal(3.0, LabourCustomerEffect.ApplyToFoodWeight(3.0, FoodAlternativeKind.Rival, lowCity, wealthy, 1, wealthyIncome));
        Assert.Equal(3.0, LabourCustomerEffect.ApplyToShopWeight(3.0, false, highCity.Labour, wealthy, 1, wealthyIncome));
        Assert.Equal(-0.75, LabourCustomerEffect.ApplyToShopUtility(-0.75, false, lowCity.Labour, wealthy, 1, wealthyIncome));
    }

    [Fact]
    public void HouseholdWordOfMouthAffectsHousematesAndClampsWithinBounds()
    {
        var housemate = MakeResident("r-mate", "home-A", 20000);
        var outsider = MakeResident("r-other", "home-B", 20000);
        var visitor = MakeResident("v-guest", "home-A", 20000, visitor: true);

        var happyCity = MakeEmptyCity();
        happyCity.Labour.RecordHouseholdSentiment("home-A", 1.0, 2);

        Assert.Equal(1.25, LabourCustomerEffect.PlayerShopPreference(happyCity, housemate, 2, 0.0), 6);
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(happyCity, outsider, 2, 0.0));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(happyCity, visitor, 2, 0.0));
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(happyCity, housemate, 40, 0.0));

        var souredCity = MakeEmptyCity();
        souredCity.Labour.RecordHouseholdSentiment("home-A", -1.0, 2);
        Assert.Equal(0.70, LabourCustomerEffect.PlayerShopPreference(souredCity, housemate, 2, 0.0), 6);
        Assert.Equal(1.0, LabourCustomerEffect.PlayerShopPreference(souredCity, outsider, 2, 0.0));

        happyCity.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        for (int i = 0; i < 6; i++) happyCity.Labour.Employer.RecordBonus(2, 3.0);
        double maxCombined = LabourCustomerEffect.PlayerShopPreference(happyCity, housemate, 2, 3.0);
        Assert.InRange(maxCombined, LabourCustomerEffect.MinPreferenceMultiplier, LabourCustomerEffect.MaxPreferenceMultiplier);

        for (int i = 0; i < 8; i++) souredCity.Labour.Employer.RecordFiring(2);
        double minCombined = LabourCustomerEffect.PlayerShopPreference(souredCity, housemate, 2, 3.0);
        Assert.InRange(minCombined, LabourCustomerEffect.MinPreferenceMultiplier, LabourCustomerEffect.MaxPreferenceMultiplier);
    }

    [Fact]
    public void RetailShoppingChoiceReflectsEmployerRatingAndHouseholdSentimentForPlayerOnly()
    {
        var playerShop = MakeShop("shop-player", ShoppingRules.Clothing, 100);
        var rivalShop = MakeShop("shop-rival", ShoppingRules.Clothing, 100);
        var places = new[] { playerShop, rivalShop };
        var offers = new RetailMarket();
        offers.Connected.Add(playerShop.Id);
        var profile = ShoppingRules.For(ShoppingRules.Clothing)!;
        var origin = new Position(0, 0, 0);

        int CountPlayerPicks(LabourMarketState? labour, CitizenState person, double incomeLevel, int trials = 400)
        {
            var market = new ShoppingMarket(places, offers, 80, 1, null, 11, labour);
            int picks = 0;
            for (int i = 0; i < trials; i++)
            {
                var chosen = market.Choose(profile, origin, double.PositiveInfinity, 1.0, "", "shopper-" + i, 5, 100 + i, _ => true, null, incomeLevel, person);
                if (chosen != null && chosen.Place.Id == playerShop.Id) picks++;
            }
            return picks;
        }

        double wealthyLevel = ShoppingRules.IncomeLevel(50000);
        double budgetLevel = ShoppingRules.IncomeLevel(12000);
        var wealthyMate = MakeResident("r-w", "home-1", 50000);
        var budgetMate = MakeResident("r-b", "home-1", 12000);
        var otherHome = MakeResident("r-o", "home-2", 20000);

        var emptyLabour = new LabourMarketState();
        int nullPicks = CountPlayerPicks(null, wealthyMate, wealthyLevel);
        int emptyPicks = CountPlayerPicks(emptyLabour, wealthyMate, wealthyLevel);
        Assert.Equal(nullPicks, emptyPicks);

        var highRating = new LabourMarketState();
        highRating.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        highRating.Employer.RecordBonus(5, 3.0);
        highRating.Employer.RecordBonus(5, 3.0);

        var lowRating = new LabourMarketState();
        for (int i = 0; i < 6; i++) lowRating.Employer.RecordFiring(5);

        int highWealthyPicks = CountPlayerPicks(highRating, wealthyMate, wealthyLevel);
        int lowWealthyPicks = CountPlayerPicks(lowRating, wealthyMate, wealthyLevel);
        Assert.True(highWealthyPicks > emptyPicks);
        Assert.True(lowWealthyPicks < emptyPicks);

        int budgetNeutral = CountPlayerPicks(emptyLabour, budgetMate, budgetLevel);
        Assert.Equal(budgetNeutral, CountPlayerPicks(highRating, budgetMate, budgetLevel));
        Assert.Equal(budgetNeutral, CountPlayerPicks(lowRating, budgetMate, budgetLevel));

        var happyHome = new LabourMarketState();
        happyHome.RecordHouseholdSentiment("home-1", 1.0, 5);
        var souredHome = new LabourMarketState();
        souredHome.RecordHouseholdSentiment("home-1", -1.0, 5);

        int happyPicks = CountPlayerPicks(happyHome, budgetMate, budgetLevel);
        int souredPicks = CountPlayerPicks(souredHome, budgetMate, budgetLevel);
        Assert.True(happyPicks > budgetNeutral + 10);
        Assert.True(souredPicks < budgetNeutral - 10);

        int otherNeutral = CountPlayerPicks(emptyLabour, otherHome, 0.0);
        Assert.Equal(otherNeutral, CountPlayerPicks(happyHome, otherHome, 0.0));
        Assert.Equal(otherNeutral, CountPlayerPicks(souredHome, otherHome, 0.0));
    }

    [Fact]
    public void FoodChoiceReflectsEmployerRatingAndHouseholdSentimentForPlayerOnly()
    {
        int CountPlayerFoodPicks(Action<LabourMarketState>? configureLabour, int baseIncomeCents, string homeId = "home-1", int trials = 160)
        {
            int playerPicks = 0;
            for (int seed = 1; seed <= trials; seed++)
            {
                var places = new List<Place>
                {
                    new() { Id = homeId, Name = homeId, Kind = PlaceKind.Home, District = "Midtown", Capacity = 2, Position = new Position(0, 0, 0) },
                    new() { Id = "p-player", Name = "Player Bakery", Kind = PlaceKind.Shop, District = "Midtown", Position = new Position(20, 0, 0), OpenMinute = 0, CloseMinute = 1440 },
                    new() { Id = "p-rival", Name = "Rival Bakery", Kind = PlaceKind.Shop, District = "Midtown", Position = new Position(20, 0, 0), OpenMinute = 0, CloseMinute = 1440 }
                };
                var state = Population.Create(new[] { new CitizenIdentity { Id = "r1", Name = "Resident", Age = 30, Persona = Persona.Foodie } }, places, "labour-food", "0.40.4", seed, 1440);
                var person = state.Citizens.Single();
                person.HomeId = homeId;
                person.PlaceId = homeId;
                person.NextEventMinute = person.ActivityUntilMinute = 2870;
                person.Preferences.WalkingToleranceMetres = 500;
                person.Wallet = new ResidentBudget
                {
                    BaseIncomeCents = baseIncomeCents,
                    DailyIncomeCents = baseIncomeCents,
                    Balance = Money.FromCents(100000),
                    HomeFoodFundedDay = -1,
                    LastPostedDay = 1,
                    NextPostingMinute = 2880
                };
                configureLabour?.Invoke(state.Labour);

                state.Food = new FoodCommerceState
                {
                    MealRhythmVersion = 0,
                    ChoiceStartsDay = 1,
                    AwarenessStartsDay = 1,
                    RivalStartsDay = 1,
                    Shops = new List<FoodScope>
                    {
                        new() { AlternativeKind = FoodAlternativeKind.Player, PlaceId = "p-player", BusinessId = "b-player", ProductId = FoodProducts.Croissant }
                    }
                };

                var market = new PlayerAndRivalFoodMarket
                {
                    Players = new[]
                    {
                        new FoodBusiness
                        {
                            Id = "b-player",
                            PlaceId = "p-player",
                            Name = "Player Bakery",
                            MealsPerHour = 60,
                            Hours = Enumerable.Range(0, 7).Select(d => new OpeningWindow { Day = d, FromMinute = 0, ToMinute = 1440 }).ToList(),
                            Offers = new List<FoodOffer> { new() { ProductId = FoodProducts.Croissant, Price = Money.FromCents(500), Units = 100 } }
                        }
                    }
                };
                market.Rivals.Add("b-rival", new FoodScope { AlternativeKind = FoodAlternativeKind.Rival, PlaceId = "p-rival", BusinessId = "b-rival", ProductId = FoodProducts.Croissant });
                market.Observations.Add("b-rival", new FoodAlternativeObservation(
                    "b-rival", "p-rival", "street", 1, 1, "food", "rival-owner", FoodAlternativeKind.Rival, true, true, false, null, 0,
                    new[] { new FoodAdvertisedOffer(FoodProducts.Croissant, Money.FromCents(500)) },
                    Enumerable.Range(0, 7).Select(d => new FoodAdvertisedHours(d, 0, 1440))));

                var planner = new FoodPlanner();
                var city = new CitySimulator(state, planner);
                city.AttachFoodMarket(market, LegacyFoodChoice.Settings(), rivalSettings: new RivalFoodSettings { RivalChoiceWeight = 1.0 });
                var meal = state.Food.Residents.Single();
                meal.Budget = person.Wallet;
                while (!city.AdvanceTo(meal.DesiredAt, 1).CaughtUp) { }
                if (meal.BusinessId == "b-player") playerPicks++;
            }
            return playerPicks;
        }

        int neutralBudget = CountPlayerFoodPicks(null, 12000);
        int happyHomePicks = CountPlayerFoodPicks(l => l.RecordHouseholdSentiment("home-1", 1.0, 1), 12000);
        int souredHomePicks = CountPlayerFoodPicks(l => l.RecordHouseholdSentiment("home-1", -1.0, 1), 12000);
        int unrelatedHomePicks = CountPlayerFoodPicks(l => l.RecordHouseholdSentiment("home-other", 1.0, 1), 12000);

        Assert.True(happyHomePicks > neutralBudget);
        Assert.True(souredHomePicks < neutralBudget);
        Assert.Equal(neutralBudget, unrelatedHomePicks);

        int neutralWealthy = CountPlayerFoodPicks(null, 50000);
        int highRatingWealthy = CountPlayerFoodPicks(l =>
        {
            l.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
            l.Employer.RecordBonus(1, 3.0);
            l.Employer.RecordBonus(1, 3.0);
        }, 50000);
        int lowRatingWealthy = CountPlayerFoodPicks(l =>
        {
            for (int i = 0; i < 6; i++) l.Employer.RecordFiring(1);
        }, 50000);

        Assert.True(highRatingWealthy > lowRatingWealthy);
        Assert.True(highRatingWealthy >= neutralWealthy);
        Assert.True(lowRatingWealthy <= neutralWealthy);
    }
}
