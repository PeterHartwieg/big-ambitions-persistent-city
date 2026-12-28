using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PersistentCity.BalanceHarness;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class BalanceHarnessTests
{
    private static readonly SyntheticSpec Small = new() { Homes = 25, Workplaces = 8, SpreadMetres = 400 };
    private static readonly JObject Config = BalanceConfig.Read(Path.Combine(RepoRoot(), "config", "persistent-city.json"));
    private static string RepoRoot()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "config", "persistent-city.json"))) at = at.Parent!;
        return at.FullName;
    }
    private static Runtime.PrototypeSettings Settings(params (string Key, JToken Value)[] changes)
        => BalanceConfig.Build(Config, changes.ToDictionary(c => c.Key, c => c.Value));
    private static BalanceCity City() => BalanceCity.Create(Small);
    private static RunResult Run(BalanceCity city, int seed, int days, Action<CitySimulator>? finished = null)
        => BalanceRun.Run(city, Settings(), city.Shops, city.Rivals, seed, 0, days, finished);

    private static (string Start, string Later, RunResult Recorded) RecordedCity(BalanceCity origin)
    {
        string start = "", later = "";
        Run(origin, 0, 1, city => { while (!city.AdvanceTo(city.State.Minute + .4).CaughtUp) { } start = SaveCodec.Write(city.State); });
        var recorded = Run(BalanceCity.FromPayload(start, origin.Shops.ToList(), origin.Rivals.ToList(), origin.Travel), 0, 2, city => later = SaveCodec.Write(city.State));
        return (start, later, recorded);
    }

    [Fact]
    public void RunsAreRepeatableAlsoInParallel()
    {
        var plan = new Plan { Days = 2, WarmupDays = 0, Seeds = new() { 0, 3 }, Variants = { new Variant { Name = "same" } } };
        var results = BalanceSweep.Run(City(), Config, plan, 4);
        var baseRuns = results.Single(r => r.Name == BalanceSweep.BaseName).Runs;
        Assert.Equal(baseRuns.Select(r => r.FinalStateSha256), results.Single(r => r.Name == "same").Runs.Select(r => r.FinalStateSha256));
        Assert.NotEqual(baseRuns[0].FinalStateSha256, baseRuns[1].FinalStateSha256);
        Assert.All(baseRuns, r => Assert.True(r.Metrics["OwnMealsPerDay"] > 0));
    }

    [Fact]
    public void ASavedCityReplaysItsOwnLaterDaysExactly()
    {
        var origin = City();
        var (start, later, recorded) = RecordedCity(origin);
        var city = BalanceCity.FromPayload(start, origin.Shops.ToList(), origin.Rivals.ToList(), origin.Travel);
        var compared = BalanceCompare.Run(city, later, Settings(), 4);
        Assert.Equal(2, compared.Days);
        Assert.True(compared.Total.GameItems > 0);
        Assert.Equal(recorded.Metrics["OwnItemsPerDay"], compared.Total.GameItems, 9);
        Assert.All(compared.Shops.Append(compared.Total), r => { Assert.Equal(r.GameItems, r.HarnessItems, 9); Assert.Equal(r.GameRevenue, r.HarnessRevenue, 6); });
        Assert.True(compared.Total.HighestSeedItems > compared.Total.LowestSeedItems);

        var dearer = BalanceCity.FromPayload(start, BalanceSweep.Scale(origin.Shops, 300, 100), origin.Rivals.ToList(), origin.Travel);
        Assert.False(BalanceCompare.Run(dearer, later, Settings(), 4).Total.Within(15));
        Assert.Throws<HarnessInputException>(() => BalanceCompare.Run(city, start, Settings(), 1));
    }

    [Fact]
    public void PricesCapacityAndWalkingPaceMoveSalesTheRightWay()
    {
        var plan = new Plan { Days = 3, WarmupDays = 1, Seeds = new() { 0 }, Variants = {
            new Variant { Name = "dear", OwnPricePercent = 200 }, new Variant { Name = "unstaffed", OwnCapacityPercent = 0 },
            new Variant { Name = "slow clock", Config = { ["GameClockFactor"] = 0.05 } } } };
        var results = BalanceSweep.Run(City(), Config, plan, 4).ToDictionary(r => r.Name, r => r.Mean["OwnMealsPerDay"]);
        Assert.True(results["dear"] < results["base"]);
        Assert.Equal(0, results["unstaffed"]);
        Assert.True(results["slow clock"] > results["base"]);
    }

    [Fact]
    public void DailyStockLimitsSalesAndRefillsEachDay()
    {
        var shops = City().Shops.Select(s => s.Copy()).ToList();
        foreach (var shop in shops) foreach (string product in shop.PricesCents.Keys) shop.DailyStock[product] = 1;
        var city = BalanceCity.Create(Small, shops);
        var result = Run(city, 0, 3);
        Assert.All(result.Shops.Values, s => Assert.All(s.DailyMeals, m => Assert.InRange(m, 0, 3)));
        Assert.All(Enumerable.Range(0, 3), day => Assert.True(result.Shops.Values.Sum(s => s.DailyMeals[day]) > 0));
    }

    [Fact]
    public void ShopsAreReadFromTheSaveAndRestCannotBeGuessed()
    {
        var origin = City();
        CityState state = null!;
        Run(origin, 0, 1, city => state = SaveCodec.Read(SaveCodec.Write(city.State)).State!);
        var journal = new FoodChangeJournal(state.Food!, state.Economy);
        var shop = origin.Shops[0];
        journal.ObserveSupply(shop.BusinessId, shop.PlaceId, (int)state.Minute, new[] {
            new ShopObservedOffer { ProductId = FoodProducts.Burger, PriceUnits = Money.FromCents(1111).Units, Stock = 5 },
            new ShopObservedOffer { ProductId = FoodProducts.HotDog, PriceUnits = Money.FromCents(777).Units, Stock = 0 } }, 2, 2);
        journal.ObserveHours(shop.BusinessId, shop.PlaceId, (int)state.Minute, new[] { new OpeningWindow { Day = 2, FromMinute = 480, ToMinute = 1200 } });
        var city = BalanceCity.FromPayload(SaveCodec.Write(state));
        var read = Assert.Single(city.Shops);
        Assert.Equal(shop.PlaceId, read.PlaceId);
        Assert.Equal(new[] { 1111, 777 }, read.PricesCents.Values);
        Assert.Equal(60, read.MealsPerHour);
        Assert.Equal(0, read.DailyStock[FoodProducts.HotDog]);
        Assert.Equal((2, 480, 1200), (read.Hours.Single().Day, read.Hours.Single().From, read.Hours.Single().To));
        Assert.Contains(city.Notes, n => n.StartsWith("No rivals", StringComparison.Ordinal));
        Assert.Contains(city.Notes, n => n.StartsWith("Walking detour 1.3 assumed", StringComparison.Ordinal));
        Assert.Equal(2, city.Notes.Count(n => n.Contains("is left out")));
    }

    [Fact]
    public void RivalMenusReadFromARunningCityComeBackAsTheSameRivals()
    {
        var origin = City();
        string path = Path.GetTempFileName();
        try
        {
            Run(origin, 0, 1, city => File.WriteAllText(path, new JObject { ["value"] = JObject.FromObject(city.DumpRivalMenus()!) }.ToString()));
            Assert.Equal(Newtonsoft.Json.JsonConvert.SerializeObject(origin.Rivals), Newtonsoft.Json.JsonConvert.SerializeObject(BalanceCity.ReadRivals(path)));
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"Listed\": 3", "\"Listed\": 4"));
            Assert.Contains("cut off", Assert.Throws<HarnessInputException>(() => BalanceCity.ReadRivals(path)).Message);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("FoodChoicePriceWait", "1", "no setting")]
    [InlineData("MaximumPedestrians", "10", "no effect")]
    [InlineData("FoodChoicePriceWeight", "99", "would change")]
    [InlineData("OrdinaryRetailVisitCents", "0", "would change")]
    [InlineData("RivalServiceLanes", "50", "would change")]
    public void SettingsTheRunWouldIgnoreAreRefused(string key, string value, string reason)
        => Assert.Contains(reason, Assert.Throws<HarnessInputException>(() => Settings((key, JToken.Parse(value)))).Message);

    [Fact]
    public void EverySettingTheHarnessVariesExistsInTheMod()
    {
        var known = typeof(Runtime.PrototypeSettings).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.All(BalanceConfig.SupportedKeys, key => Assert.Contains(key, known));
    }

    [Fact]
    public void GridCoversEveryCombinationAndTheBaseStaysIn()
    {
        var plan = new Plan { Grid = { ["FoodChoicePriceWeight"] = new() { 1, 2 }, ["OwnPricePercent"] = new() { 90, 100, 110 } } };
        var variants = BalanceSweep.Expand(plan);
        Assert.Equal(7, variants.Count);
        Assert.Equal(BalanceSweep.BaseName, variants[0].Name);
        Assert.Contains(variants, v => v.OwnPricePercent == 110 && (int)v.Config["FoodChoicePriceWeight"] == 2);
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(6, .5)]
    [InlineData(18, 1)]
    public void ScoreIsTheWeightedRelativeDistanceOutsideTheBand(double value, double expected)
        => Assert.Equal(expected, BalanceSweep.Distance(value, new Target { Metric = "m", Min = 8, Max = 12, Weight = 2 }), 9);
}
