using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PersistentCity.BalanceHarness;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class BalanceExplorerTests
{
    private static readonly Building Corner = new("p", "1 test", "midtown", 75, 70, 1);
    private static readonly GameDifficulty Hard = GameDifficulty.Find("hard"), Normal = GameDifficulty.Find("normal");
    private static DaySales Burgers(long sold) => new(sold, sold, sold * 12.5, new Dictionary<string, long> { ["ba:itemname_burger"] = sold });
    private static JObject Config()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "config", "persistent-city.json"))) at = at.Parent!;
        return BalanceConfig.Read(Path.Combine(at.FullName, "config", "persistent-city.json"));
    }

    [Fact]
    public void FoodMemorySettingsAreReadTheSameOnAGermanComputer()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(1.7, new JObject { ["FoodMemoryCuriousNoveltyMultiplier"] = 1.7 }.ToObject<Runtime.PrototypeSettings>()!.FoodMemoryCuriousNoveltyMultiplier);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void RentWagesAndLoanFollowTheGame()
    {
        Assert.Equal(100, BalanceEconomy.Rent(Corner));
        Assert.Equal(6280, BalanceEconomy.Deposit(100));
        Assert.Equal(16.16, BalanceEconomy.Hourly(16, 0), 2);
        Assert.Equal((100, 27), BalanceEconomy.Ads(new[] { "small internet" }, 75));
        Assert.Equal(67 + 129, BalanceEconomy.LoanPayment(15500, Hard));
        double staff = 4 * BalanceEconomy.Hourly(16, 50) + 2 * BalanceEconomy.Hourly(12, 50);
        Assert.Equal(100 + staff, BalanceEconomy.FixedCosts(Corner, new Choice(), Hard), 6);
        Assert.Equal(100 + .7 * staff, BalanceEconomy.FixedCosts(Corner, new Choice(), Normal), 6);
    }

    [Fact]
    public void TheSameSalesEarnMoreOnNormalThanOnHard()
    {
        var type = ShopType.Find("fastfoodrestaurant");
        var hard = BalanceEconomy.Profit(type, Corner, new Choice(), Hard, new[] { Burgers(50) }, 15500);
        var normal = BalanceEconomy.Profit(type, Corner, new Choice(), Normal, new[] { Burgers(50) }, 15500);
        Assert.Equal(50 * 4.75 * 1.3, hard.Goods, 6);
        Assert.Equal(.7 * (hard.Revenue - hard.Goods - hard.FixedCosts), hard.Profit, 6);
        Assert.True(normal.Profit > hard.Profit && normal.LowestCash > hard.LowestCash);
        Assert.Equal(0, BalanceEconomy.Profit(type, Corner with { SquareMetres = 1000 }, new Choice(), Hard, new[] { Burgers(0) }, 0).OutOfMoneyDay);
    }

    private static ExploreRow Row(int number, double hard, double customers, string choice = "sensible", bool careless = false) => new()
    {
        ShopType = "giftshop", At = new("p" + number, number + " test", "midtown", 75, number * 10, number), Choice = choice, Careless = careless, LocationValue = number, CustomersPerDay = customers,
        Results = new() { ["hard"] = Result("hard", hard), ["normal"] = Result("normal", hard + 50) },
    };
    private static ProfitResult Result(string name, double profit) => new(name, 0, 0, 0, profit, profit, 0, 0, null, null);

    [Fact]
    public void OddWinnersAndDearDudsAreReported()
    {
        var rows = Enumerable.Range(1, 8).Select(n => Row(n, 100 - 20 * n, 50 - n)).ToList();
        var trials = new[] { Row(1, 80, 9), Row(2, 60, 9), Row(1, 200, 9, "dirty", true), Row(2, 200, 9, "dirty", true), Row(1, 90, 9, "ads"), Row(2, 50, 9, "ads") };
        var kinds = BalanceExplorer.Judge(rows, trials, "sensible").Select(w => w.Kind).ToList();
        Assert.Equal(new[] { "hidden winner", "expensive dud", "bad locations pay", "rent does not follow customers", "careless choice wins" }, kinds);
    }

    [Fact]
    public void AHealthyBalanceRaisesNoWarning()
    {
        var rows = Enumerable.Range(1, 8).Select(n => Row(n, 20 * n - 90, 10 * n)).ToList();
        var trials = new[] { Row(1, -70, 9), Row(8, 70, 9), Row(1, -200, 1, "dirty", true), Row(8, -5, 1, "dirty", true) };
        Assert.Empty(BalanceExplorer.Judge(rows, trials, "sensible"));
    }

    [Fact]
    public void AShopIsTriedAtEveryAddressOfANewCityAndItsSalesAddUp()
    {
        var spec = new SyntheticSpec { Homes = 40, Workplaces = 8, SpreadMetres = 400, Areas = true, NonFoodRivalsPerType = 1 };
        static ShopSpec Empty(int n) { var shop = SyntheticCity.DefaultShops()[0]; shop.BusinessId = "b" + n; shop.PlaceId = "address:ba%3Astreet_test:" + n + ":shop"; return shop; }
        var state = BalanceCity.Create(spec, Enumerable.Range(1, 4).Select(Empty).ToList(), new()).NewState(1);
        var city = BalanceCity.FreshFrom(state, new CityFile { Fresh = true, Residents = 300, Rivals = { new ShopSpec { BusinessId = "r", PlaceId = Empty(4).PlaceId, PricesCents = new() { ["ba:itemname_burger"] = 1250 }, Hours = SyntheticCity.Daily(480, 1200) } } });
        string folder = Path.Combine(Path.GetTempPath(), "explorer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "b.json"), "[" + string.Join(",", Enumerable.Range(1, 3).Select(n => "{\"s\":\"ba:street_test\",\"n\":" + n + ",\"h\":\"midtown\",\"m\":75,\"x\":" + n * 20 + "}")) + "]");
            var plan = new ExplorePlan { Buildings = "b.json", ShopTypes = { "fastfoodrestaurant", "giftshop" }, Seeds = new() { 1 }, WarmupDays = 0, Days = 2, ShopsPerType = 1, ChoiceAddresses = 1, Choices = { new Choice { Name = "sensible" }, new Choice { Name = "doubled", PricePercent = 200 } } };
            var report = BalanceExplorer.Run(city, Config(), plan, folder, 2);
            var again = BalanceExplorer.Run(city, Config(), plan, folder, 1);
            Assert.Equal(report.Rows.Select(r => (r.ShopType, r.At.PlaceId, r.Choice, r.Hard)), again.Rows.Select(r => (r.ShopType, r.At.PlaceId, r.Choice, r.Hard)));
            Assert.Equal(new[] { 3, 3 }, report.Rows.GroupBy(r => r.ShopType).Select(g => g.Select(r => r.At).Distinct().Count()));
            Assert.Equal(new[] { "sensible", "sensible", "doubled", "doubled" }, report.Trials.Select(r => r.Choice));
            Assert.Contains(report.Notes, n => n.StartsWith("1 addresses are left out", StringComparison.Ordinal));
            Assert.All(report.Rows.GroupBy(r => r.ShopType), g => Assert.True(g.Max(r => r.Results["hard"].Revenue) > 0));

            var gift = GoodsCatalogue.Shop(ShoppingRules.Gifts, 0, false); gift.PlaceId = Empty(1).PlaceId;
            var food = Empty(4); food.PricesCents = new() { ["ba:itemname_burger"] = 1250, ["ba:itemname_sodacan"] = 300 };
            var taken = city.With(new[] { food }, new[] { gift });
            Assert.Empty(taken.Rivals);
            var sold = BalanceRun.Run(taken, BalanceConfig.Build(Config(), new Dictionary<string, JToken>()), taken.Shops, taken.Rivals, 1, 0, 2).Sold;
            Assert.Equal(new[] { food.BusinessId, gift.BusinessId }, sold.Keys);
            foreach (var day in sold.Values.SelectMany(d => d)) Assert.Equal(day.Units.Sum(u => u.Value * BalanceEconomy.NormalPricesCents[u.Key] / 100.0), day.Revenue, 6);
            Assert.All(sold.Values, days => Assert.True(days.Sum(d => d.Customers) > 0));
        }
        finally { Directory.Delete(folder, true); }
    }
}
