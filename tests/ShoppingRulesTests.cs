using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.BalanceHarness;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ShoppingRulesTests
{
    private const int Seed = 7;
    private static readonly string ConfigPath = Path.Combine(Root(), "config", "persistent-city.json");
    private static readonly JObject Config = BalanceConfig.Read(ConfigPath);
    private static readonly SyntheticSpec AllTypes = new() { Homes = 30, Workplaces = 40, SpreadMetres = 700, Stations = 5, Areas = true, NonFoodShopsPerType = 2, NonFoodRivalsPerType = 1 };
    private static readonly Lazy<Dictionary<string, RunResult>> Sweep = new(RunSweep);

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "config", "persistent-city.json"))) at = at.Parent!;
        return at.FullName;
    }

    private static SortedDictionary<string, JToken> On() => new(StringComparer.Ordinal)
    {
        ["ShoppingRulesEnabled"] = true, ["SpendingRulesEnabled"] = true, ["VisitorAreasEnabled"] = true,
        ["VisitorAreas"] = JObject.Parse("{\"ba:neighborhood_midtown\":{\"Commuters\":80,\"Tourists\":120},\"ba:neighborhood_thehamptons\":{\"Commuters\":0,\"Tourists\":30}}"),
    };

    private static Dictionary<string, RunResult> RunSweep()
    {
        var plan = new Plan
        {
            Days = 5, WarmupDays = 5, Seeds = new() { 0 },
            Variants = { new Variant { Name = "on", Config = On() }, new Variant { Name = "again", Config = On() }, new Variant { Name = "3x", NonFoodPricePercent = 300, Config = On() },
                new Variant { Name = "off", Config = { ["ShoppingRulesEnabled"] = false } } },
        };
        return BalanceSweep.Run(BalanceCity.Create(AllTypes), Config, plan, 3).ToDictionary(r => r.Name, r => r.Runs[0]);
    }

    private static CitizenState Person(int number) => new() { Identity = new CitizenIdentity { Id = "p" + number, Name = "P", District = "d", Age = 35 } };
    private static ShopOffer Offer(string id, int cents, double ratio = 1, bool entry = false)
        => new(id, Money.FromCents((long)(cents * ratio)), Money.FromCents(cents), 100, entry);
    private static ShoppingProfile Profile(string type) => ShoppingRules.For(type)!;
    private static Place Shop(string id, string type, double x) => new()
    { Id = id, Name = id, Kind = PlaceKind.Shop, BusinessType = type, District = "d", Position = new(x, 0, 0), Capacity = 10, OpenMinute = 0, CloseMinute = 1440 };
    private static double Items(string type, double ratio, double level, int cents = 600)
        => Enumerable.Range(0, 400).Average(n => (double)ShoppingRules.Basket(Profile(type), new[] { Offer("a", cents, ratio), Offer("b", cents, ratio) }, "p" + n, level, false, Money.FromCents(100000000), 3, Seed).Count);

    [Fact]
    public void ShippedSettingsTurnEverythingOnAndListManhattan()
    {
        var shipped = JsonConvert.DeserializeObject<PrototypeSettings>(File.ReadAllText(ConfigPath))!;
        foreach (var settings in new[] { shipped, new PrototypeSettings() })
        {
            Assert.True(settings.ShoppingRulesEnabled);
            Assert.NotNull(settings.Areas());
            Assert.NotNull(settings.Spending());
        }
        var areas = shipped.Areas()!;
        Assert.Equal(VisitorAreas.Manhattan().Areas.Select(a => (a.District, a.Commuters, a.Tourists)), areas.Areas.Select(a => (a.District, a.Commuters, a.Tourists)));
        Assert.Equal((5000, 3360), (areas.Commuters, areas.Tourists));
    }

    [Fact]
    public void BrokenAreaSettingsAreClampedInsteadOfStoppingTheMod()
    {
        var settings = JsonConvert.DeserializeObject<PrototypeSettings>("{\"VisitorAreasEnabled\":true,\"TouristWeekendPercent\":9999,\"TouristReactionDays\":\"x\",\"VisitorAreas\":{\"a\":{\"Commuters\":-5,\"Tourists\":\"40\"},\"b\":3,\"c\":{\"Commuters\":\"no\"}}}")!;
        var areas = settings.Areas()!;
        Assert.Equal(300, areas.WeekendPercent);
        Assert.Equal(14, areas.ReactionDays);
        Assert.Equal(new[] { ("a", 0, 40), ("c", 0, 0) }, areas.Areas.Select(a => (a.District, a.Commuters, a.Tourists)));
    }

    [Fact]
    public void HighPricesHurtGroceriesMostAndRichBuyersLeast()
    {
        double groceries = Items(ShoppingRules.Supermarket, 1, 0);
        Assert.InRange(Items(ShoppingRules.Supermarket, 3, 0) / groceries, 0, .02);
        Assert.True(Items(ShoppingRules.Supermarket, .8, 0) > groceries * 1.1);
        double Kept(string type, double level) => Items(type, 1.5, level) / Items(type, 1, level);
        Assert.True(Kept(ShoppingRules.Jewelry, 0) > Kept(ShoppingRules.Supermarket, 0));
        Assert.True(Kept(ShoppingRules.Supermarket, 1) > Kept(ShoppingRules.Supermarket, -1));
    }

    [Fact]
    public void ARefusedTicketMeansNoSnacksAndThePurseIsTheLimit()
    {
        var tickets = new[] { Offer("ticket", 1600, 6, true), Offer("popcorn", 850) };
        Assert.All(Enumerable.Range(0, 50), n => Assert.Empty(ShoppingRules.Basket(Profile(ShoppingRules.Cinema), tickets, "p" + n, 0, false, Money.FromCents(100000), 1, Seed)));
        var fair = new[] { Offer("ticket", 1600, 1, true), Offer("popcorn", 850) };
        var basket = ShoppingRules.Basket(Profile(ShoppingRules.Cinema), fair, "p", 0, false, Money.FromCents(2000), 1, Seed);
        Assert.Equal("ticket", Assert.Single(basket).ItemId);
    }

    [Fact]
    public void LuxuryShopsHelpEachOtherAndEverydayShopsDoNot()
    {
        ShoppingMarket Market(params Place[] places) => new(places, null, 80, 1);
        var alone = Market(Shop("j1", ShoppingRules.Jewelry, 0), Shop("j2", ShoppingRules.Jewelry, 5000));
        var together = Market(Shop("j1", ShoppingRules.Jewelry, 0), Shop("j2", ShoppingRules.Jewelry, 100), Shop("s1", ShoppingRules.Supermarket, 10), Shop("s2", ShoppingRules.Supermarket, 20));
        Assert.Equal(0, alone.Find("j1")!.LuxuryStreet);
        Assert.InRange(together.Find("j1")!.LuxuryStreet, .2, 1);
        Assert.Equal(0, together.Find("s1")!.LuxuryStreet);
        int Buyers(double street) => Enumerable.Range(0, 20000).Count(n => ShoppingRules.VisitorWants(Profile(ShoppingRules.Clothing), Person(n), 0, street, 1, Seed));
        Assert.True(Buyers(1) > Buyers(0));
    }

    [Fact]
    public void WellRunCinemasWithMoreScreensAndFairPricesStandOut()
    {
        var cinema = Profile(ShoppingRules.Cinema);
        double well = ShoppingRules.Stars(cinema, 80, 1, 125), small = ShoppingRules.Stars(cinema, 80, 1, 50), bad = ShoppingRules.Stars(cinema, 20, 1.5, 125);
        Assert.True(well > small && small > bad && bad < 0 && well > 0);
        Assert.True(ShoppingRules.Stars(cinema, 80, .7, 125) > well);
        Assert.Equal(0, ShoppingRules.Stars(Profile(ShoppingRules.Supermarket), 90, 1, 125));
        int Visitors(double gain) => Enumerable.Range(0, 20000).Count(n => ShoppingRules.VisitorWants(cinema, Person(n), 0, gain, 1, Seed));
        Assert.True(Visitors(1) > Visitors(0) * 1.5);
    }

    [Fact]
    public void FriendsBuyTheirOwnTicketsAndSnacksAndFillSeats()
    {
        Money C(int cents) => Money.FromCents(cents);
        var offers = new[] { new ShopOffer("cinematicket", C(1600), C(1600), 1, true), new ShopOffer("popcorn", C(850), C(850), 100), new ShopOffer("soda", C(300), C(300), 100) };
        double guests = 0, spent = 0;
        for (int n = 0; n < 2000; n++)
        {
            var basket = ShoppingRules.PartyBasket(Profile(ShoppingRules.Cinema), offers, "p" + n, 0, false, C(5000), 1, Seed, out var companions);
            var total = Money.Sum(basket.Select(l => l.Price));
            Assert.InRange(PurchaseContract.Guests(basket), 1, 4);
            Assert.True(total - companions <= C(5000) && companions >= Money.Zero);
            Assert.Equal(PurchaseContract.Guests(basket) == 1, companions == Money.Zero);
            guests += PurchaseContract.Guests(basket); spent += (double)total.Units / C(100).Units;
        }
        Assert.InRange(guests / 2000, 2.3, 2.7);
        Assert.InRange(spent / guests, 20, 30);
    }

    [Fact]
    public void ANarrowRangeSellsFewerBaskets()
    {
        ShopOffer Offer(int n) => new("book" + n, Money.FromCents(2500), Money.FromCents(2500), 100);
        int Items(int range) => Enumerable.Range(0, 4000).Sum(n => ShoppingRules.Basket(Profile(ShoppingRules.Books), Enumerable.Range(0, range).Select(Offer).ToArray(), "p" + n, 0, false, Money.FromCents(50000), 1, Seed).Count);
        int one = Items(1), two = Items(2), full = Items(4);
        Assert.True(one < two && two < full);
        Assert.InRange((double)full / Items(6), .95, 1.05);
    }

    [Fact]
    public void ClubGuestsEachPayTheCoverAndTakeASeat()
    {
        var offers = new[] { new ShopOffer("nightclubweekdaycovercharge", Money.FromCents(1500), Money.FromCents(1500), 1, true), new ShopOffer("beer", Money.FromCents(1200), Money.FromCents(1200), 100) };
        Assert.Contains(Enumerable.Range(0, 50), n => PurchaseContract.Guests(ShoppingRules.PartyBasket(Profile(ShoppingRules.Nightclub), offers, "p" + n, 0, false, Money.FromCents(9000), 1, Seed, out _)) > 2);
    }

    [Fact]
    public void MoreAndCheaperLeisureDrawsTouristsSlowlyUpToALimit()
    {
        var areas = new VisitorAreas(new[] { new VisitorArea("a", 0, 100), new VisitorArea("b", 0, 100) });
        var memory = new Dictionary<string, string>(StringComparer.Ordinal);
        var crowd = new VisitorCrowd(areas, 1, memory);
        crowd.Roll(new[] { 1.0, 1.0 });
        Assert.Equal(1, crowd.Appeal("a"));
        crowd.Roll(new[] { 5.0, 1.0 }); crowd.Roll(new[] { 5.0, 1.0 });
        double early = crowd.Appeal("a");
        Assert.InRange(early, 1.001, 1.05);
        for (int i = 0; i < 90; i++) crowd.Roll(new[] { 5.0, 1.0 });
        double late = crowd.Appeal("a");
        Assert.InRange(late, 1.2, 1.5);
        Assert.InRange(crowd.Appeal("b"), 1.01, late);
        var reloaded = new VisitorCrowd(areas, crowd.Day, memory);
        crowd.Roll(new[] { 5.0, 1.0 }); reloaded.Roll(new[] { 5.0, 1.0 });
        Assert.Equal((crowd.Appeal("a"), crowd.Appeal("b")), (reloaded.Appeal("a"), reloaded.Appeal("b")));
        Assert.Equal(1.5, TourismPolicy.Appeal(1000, 150), 3);
        Assert.True(TourismPolicy.PriceFactor(.8) > 1 && TourismPolicy.PriceFactor(1.5) < 1);
    }

    [Fact]
    public void AreasFindTheirDistrictUnderAnotherModsName()
    {
        Place At(string id, string district) { var place = Shop(id, ShoppingRules.Gifts, 0); place.District = district; return place; }
        var areas = VisitorAreas.Manhattan().In(new[] { At("a", "reallife_neighborhood_uptown"), At("b", "ba:neighborhood_midtown"), At("c", "reallife_neighborhood_midtown") });
        var names = areas.Areas.Select(a => a.District).ToArray();
        Assert.Contains("reallife_neighborhood_uptown", names);
        Assert.DoesNotContain("ba:neighborhood_uptown", names);
        Assert.Contains("ba:neighborhood_midtown", names);
        Assert.DoesNotContain("reallife_neighborhood_midtown", names);
        Assert.Equal((5000L, 3360L), (areas.Commuters, areas.Tourists));
    }

    [Fact]
    public void HigherIncomesGetMoreAndTheLowestIncomesStayAsTheyAre()
    {
        var spending = new CitySpending();
        Assert.Equal(12000, spending.Income(12000));
        Assert.Equal(27000, spending.Income(21000));
        Assert.Equal(65000, spending.Income(40000));
    }

    [Fact]
    public void ResidentsHaveMoreToSpendThanCommutersAndBothVisitorGroupsShop()
    {
        var on = Sweep.Value["on"].Metrics;
        Assert.True(on["MoneyPerResident"] > on["MoneyPerCommuter"]);
        Assert.True(on["CommutersPerDay"] > 0 && on["TouristsPerDay"] > 0);
        Assert.True(on["NonFoodResidentsPerDay"] > 0 && on["NonFoodCommutersPerDay"] > 0 && on["NonFoodTouristsPerDay"] > 0);
        Assert.True(on["StoresPerShoppingTrip"] > 1.1);
    }

    [Fact]
    public void TriplePricesLeaveAlmostNoSalesAndRunsRepeat()
    {
        var runs = Sweep.Value;
        Assert.Equal(runs["on"].FinalStateSha256, runs["again"].FinalStateSha256);
        Assert.True(runs["on"].Metrics["NonFoodOwnRevenuePerDay"] > 0);
        Assert.True(runs["3x"].Metrics["NonFoodOwnRevenuePerDay"] < .15 * runs["on"].Metrics["NonFoodOwnRevenuePerDay"]);
        Assert.Equal(0, runs["off"].Metrics["NonFoodOwnRevenuePerDay"]);
    }

    [Fact]
    public void ACityWithShoppersSavesAndLoadsUnchanged()
    {
        var city = BalanceCity.Create(AllTypes);
        string saved = "";
        int shoppers = 0;
        BalanceRun.Run(city, BalanceConfig.Build(Config, On()), city.Shops, city.Rivals, 0, 0, 3, simulator =>
        {
            shoppers = simulator.State.Citizens.Count(c => c.Needs?.Find(ShoppingRules.Supermarket) != null);
            saved = SaveCodec.Write(simulator.State);
        }, city.Goods);
        Assert.True(shoppers > 0);
        Assert.Equal(saved, SaveCodec.Write(SaveCodec.Read(saved).State!));
    }

    [Fact]
    public void LeisureVenuesInFormerShopsGetVisitorsAndTheCityStillSaves()
    {
        var city = BalanceCity.Create(AllTypes);
        foreach (var shop in city.Goods) shop.FormerShop = Profile(shop.BusinessType).Kind == PlaceKind.Leisure;
        string saved = "";
        var types = new Dictionary<string, PlaceKind>(StringComparer.Ordinal);
        var run = BalanceRun.Run(city, BalanceConfig.Build(Config, On()), city.Shops, city.Rivals, 0, 1, 6, simulator =>
        {
            foreach (var place in simulator.State.Places) if (ShoppingRules.For(place.BusinessType)?.Kind == PlaceKind.Leisure) types[place.BusinessType] = place.Kind;
            saved = SaveCodec.Write(simulator.State);
        }, city.Goods);
        Assert.All(types.Values, kind => Assert.Equal(PlaceKind.Shop, kind));
        Assert.True(run.NonFood[ShoppingRules.Gym].SalesPerDay > 0);
        Assert.True(run.NonFood[ShoppingRules.Cinema].SalesPerDay > 0);
        Assert.Equal(saved, SaveCodec.Write(SaveCodec.Read(saved).State!));
    }
}
