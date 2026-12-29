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
    public void NobodyPaysFiveTimesTheNormalPrice()
    {
        var plan = new Plan { Days = 2, WarmupDays = 0, Seeds = new() { 0 }, Variants = { new Variant { Name = "5x", OwnPricePercent = 500 } } };
        var results = BalanceSweep.Run(City(), Config, plan, 2);
        Assert.True(results.Single(r => r.Name == BalanceSweep.BaseName).Mean["OwnRevenuePerDay"] > 0);
        Assert.Equal(0, results.Single(r => r.Name == "5x").Mean["OwnRevenuePerDay"]);
    }

    [Fact]
    public void AnOverpricedExtraIsLeftOffTheTicket()
    {
        var city = City();
        double ExtrasPerDay(int donutCents)
        {
            var shops = city.Shops.Select(s => s.Copy()).ToList();
            foreach (var shop in shops) shop.PricesCents = new() { [FoodProducts.Burger] = 1250, ["ba:itemname_donut"] = donutCents };
            var metrics = Run(BalanceCity.Create(Small, shops), 0, 2).Metrics;
            Assert.True(metrics["OwnMealsPerDay"] > 0);
            return metrics["OwnItemsPerDay"] - metrics["OwnMealsPerDay"];
        }
        Assert.True(ExtrasPerDay(380) > 0);
        Assert.Equal(0, ExtrasPerDay(1900));
    }

    [Fact]
    public void ASavedCityCanRunWithOtherShopsInItsPlaces()
    {
        var origin = City();
        var (start, _, _) = RecordedCity(origin);
        var saved = SaveCodec.Read(start).State!;
        new FoodChangeJournal(saved.Food!, saved.Economy).ObserveSupply(origin.Shops[0].BusinessId, origin.Shops[0].PlaceId, (int)saved.Minute,
            new[] { new ShopObservedOffer { ProductId = FoodProducts.Burger, PriceUnits = Money.FromCents(1250).Units, Stock = 5 } }, 1, 1);
        Assert.NotEmpty(saved.Economy.Shops);
        start = SaveCodec.Write(saved);
        var shop = origin.Shops[0].Copy(); shop.BusinessId = "other"; shop.PlaceId = origin.Shops[1].PlaceId;
        shop.Hours = Enumerable.Range(0, 7).Select(d => new HoursSpec { Day = d, From = 600, To = 1300 }).ToList();
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "save.json"), start);
            var file = new CityFile { Save = "save.json", ReplaceShops = true, Shops = new() { shop }, NormalPricesCents = new() { [FoodProducts.Burger] = 100 } };
            File.WriteAllText(Path.Combine(folder, "city.json"), JObject.FromObject(file).ToString());
            var city = BalanceCity.FromFile(Path.Combine(folder, "city.json"));
            Assert.Equal(100, city.NormalPricesCents[FoodProducts.Burger]);
            var state = city.NewState(0);
            Assert.All(state.Places.Single(p => p.Id == shop.PlaceId).WeeklyHours, h => Assert.Equal((600, 1300), (h.FromMinute, h.ToMinute)));
            Assert.Empty(state.Economy.Shops);
            var run = Run(city, 0, 2);
            Assert.Equal("other", Assert.Single(run.Shops).Key);
            Assert.True(run.Metrics["OwnMealsPerDay"] > 0);
        }
        finally { Directory.Delete(folder, true); }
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

        Assert.DoesNotContain(compared.Notes, n => n.Contains("changed price or staff"));
        string Staffed(params int[] counters)
        {
            var state = SaveCodec.Read(later).State!;
            var journal = new FoodChangeJournal(state.Food!, state.Economy);
            for (int i = 0; i < counters.Length; i++)
                journal.ObserveSupply(origin.Shops[0].BusinessId, origin.Shops[0].PlaceId, (int)state.Minute - 600 + i * 60,
                    new[] { new ShopObservedOffer { ProductId = FoodProducts.Burger, PriceUnits = Money.FromCents(1250).Units, Stock = 5 } }, 1, counters[i]);
            return SaveCodec.Write(state);
        }
        Assert.DoesNotContain(BalanceCompare.Run(city, Staffed(0, 1, 0), Settings(), 4).Notes, n => n.Contains("changed price or staff"));
        Assert.Contains(BalanceCompare.Run(city, Staffed(1, 2), Settings(), 4).Notes, n => n.Contains("changed price or staff"));

        var dearer = BalanceCity.FromPayload(start, BalanceSweep.Scale(origin.Shops, 300, 100), origin.Rivals.ToList(), origin.Travel);
        Assert.False(BalanceCompare.Run(dearer, later, Settings(), 4).Total.Within(15));
        Assert.Throws<HarnessInputException>(() => BalanceCompare.Run(city, start, Settings(), 1));
    }

    [Fact]
    public void ComparisonsLongerThanTheKeptShopHistoryAreRefused()
    {
        Assert.Equal((2, 15), BalanceCompare.Window(2 * 1440 - 10, 15 * 1440 + 10));
        Assert.Throws<HarnessInputException>(() => BalanceCompare.Window(2 * 1440 - 10, 16 * 1440 + 10));
    }

    [Fact]
    public void ARunFromMidnightCountsOnlyItsOwnUnfedDays()
    {
        var origin = City();
        string midnight = "";
        Run(origin, 0, 1, city =>
        {
            while (city.State.Minute % 1440 != 0)
            {
                double next = city.State.Minute + 1;
                while (!city.AdvanceTo(AccountingClock.PreviousEpochTarget(next)).CaughtUp) { }
                Assert.True(city.BeginAccountingObservations(next));
            }
            foreach (var meal in city.State.Food!.Residents) if (meal.Budget != null) meal.Budget.DaysWithoutHomeFood += 1;
            midnight = SaveCodec.Write(city.State);
        });
        var result = Run(BalanceCity.FromPayload(midnight, origin.Shops.ToList(), origin.Rivals.ToList(), origin.Travel), 0, 1);
        Assert.InRange(result.Metrics["UnfedPercent"], 0, 50);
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
        journal.ObserveSupply(shop.BusinessId, shop.PlaceId, (int)state.Minute - 60, new[] {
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

        journal.ObserveSupply(shop.BusinessId, shop.PlaceId, (int)state.Minute, new[] {
            new ShopObservedOffer { ProductId = FoodProducts.Burger, PriceUnits = Money.FromCents(1111).Units, Stock = 5 } }, 1, 0);
        Assert.Equal(60, Assert.Single(BalanceCity.FromPayload(SaveCodec.Write(state)).Shops).MealsPerHour);
    }

    [Fact]
    public void ShopsSellProductsOutsideTheOriginalThree()
    {
        const string donut = "ba:itemname_donut";
        var shops = City().Shops.Select(s => s.Copy()).ToList();
        foreach (var shop in shops) shop.PricesCents = new(StringComparer.Ordinal) { [FoodProducts.Croissant] = 500, [donut] = 400 };
        CityState state = null!;
        Assert.True(Run(BalanceCity.Create(Small, shops), 0, 2, city => state = city.State).Metrics["OwnMealsPerDay"] > 0);
        Assert.Contains(state.Food!.History.SelectMany(h => h.ProductSales), p => p.ProductId == donut && p.Purchases > 0);
        shops[0].PricesCents["bad\\name"] = 100;
        Assert.Contains("invalid product name", Assert.Throws<HarnessInputException>(() => Run(BalanceCity.Create(Small, shops), 0, 1)).Message);
    }

    [Fact]
    public void AShopOpenOneWeekdaySellsOnThatDayOnly()
    {
        var shops = City().Shops.Select(s => s.Copy()).ToList();
        foreach (var shop in shops) shop.Hours.RemoveAll(h => h.Day != 2);
        var result = Run(BalanceCity.Create(Small, shops), 0, 3);
        Assert.Equal(2, result.FirstDay);
        Assert.Equal(new[] { false, true, false }, Enumerable.Range(0, 3).Select(d => result.Shops.Values.Sum(s => s.DailyMeals[d]) > 0));
    }

    [Fact]
    public void DecimalsWrittenByTheGameRuntimeAreAccepted()
    {
        var origin = City();
        string payload = "";
        Run(origin, 0, 1, city => payload = SaveCodec.Write(city.State));
        int rewritten = 0;
        string game = System.Text.RegularExpressions.Regex.Replace(payload, @"(?<=[|,])\d+\.\d{8,}(?=[|,])", m =>
        {
            string wide = double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture).ToString("G17", System.Globalization.CultureInfo.InvariantCulture);
            if (wide != m.Value) rewritten++;
            return wide;
        });
        Assert.True(rewritten > 0);
        Assert.NotEqual(SaveReadStatus.Loaded, SaveCodec.Read(game).Status);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, new JObject { [BalanceCity.StateKey] = game }.ToString());
            Assert.Equal(payload, SaveCodec.Write(SaveCodec.Read(BalanceCity.ReadPayload(path)).State!));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OtherSeedsRunOnACityThatSkippedVisitors()
    {
        var origin = City();
        string payload = "";
        for (int seed = 0; payload.Length == 0 && seed < 40; seed++)
            Run(origin, seed, 1, ran =>
            {
                var state = ran.State;
                if (IdentityPolicy.V1(state.SourceIdentities).PersonaOf(state.Seed, PersonIds.Visitor(state.NextVisitorSequence)) is not (Persona.Student or Persona.Retiree)) return;
                state.NextVisitorSequence++;
                payload = SaveCodec.Write(state);
            });
        Assert.NotEmpty(payload);
        var city = BalanceCity.FromPayload(payload, origin.Shops.ToList(), origin.Rivals.ToList(), origin.Travel);
        var seeds = Enumerable.Range(1, 8).Where(s => Record.Exception(() => SaveCodec.Write(city.NewState(s))) != null).Take(2).ToArray();
        Assert.NotEmpty(seeds);
        Assert.All(seeds, s => Assert.True(Run(city, s, 1).Metrics["OwnMealsPerDay"] > 0));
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
