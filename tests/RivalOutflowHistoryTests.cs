using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RivalOutflowHistoryTests
{
    static ResidentMeal Meal() => new() { ResidentId = "consumer", Status = MealStatus.Serving,
        External = "10" + RivalFoodTerms.Fingerprint(RivalOutflowTests.Observation()),
        Price = Money.FromNative(1.2345f), Allowance = Money.FromCents(100000) };
    static void Reopen(ResidentMeal meal)
    {
        meal.Status = MealStatus.Serving; meal.DayAllowanceUsed = Money.Zero;
        meal.External = "10" + RivalFoodTerms.Fingerprint(RivalOutflowTests.Observation());
    }
    [Fact]
    public void FourteenDaysReconcileIncludingLateRepeatedOutcomesAndExpiredReplay()
    {
        var meal = Meal(); var food = new FoodCommerceState(); food.Residents.Add(meal);
        var history = RivalOutflowHistory.Begin(food, 1440);
        for (int day = 1; day <= 30; day++)
        {
            Reopen(meal); meal.Day = day - 1;
            Assert.True(ExternalFoodSettlement.TryPay(meal, history, day * 1440));
            string paid = history.ToWire();
            for (int repeat = 0; repeat < 4; repeat++)
            {
                Assert.False(ExternalFoodSettlement.TryPay(meal, history, day * 1440));
                MealOutcomes.Record(meal, day * 1440 + repeat, true);
                Assert.Equal(paid, history.ToWire());
            }
            Assert.True(history.Reconciles(food));
            Assert.Equal(Math.Min(day, 14) + 1, history.RecordCount);
            history = RivalOutflowHistory.FromWire(history.ToWire());
        }
        var view = history.Capture(30);
        Assert.Equal(Enumerable.Range(17, 14), view.Days.Select(d => d.Day));
        Assert.Equal(14, view.Count); Assert.Equal((BigInteger)meal.Price.Units * 14, view.Units);
        history.Advance(60);
        Assert.Equal(1, history.RecordCount); Assert.Equal(BigInteger.Zero, history.Capture(60).Count);
        Assert.True(history.Reconciles(food));
        Assert.False(ExternalFoodSettlement.TryPay(meal, history, 60 * 1440));
        Reopen(meal);
        Assert.True(ExternalFoodSettlement.TryPay(meal, history, 10 * 1440));
        Assert.False(ExternalFoodSettlement.TryPay(meal, history, 10 * 1440));
        Assert.Equal(1, history.RecordCount); Assert.Equal(BigInteger.Zero, history.Capture(60).Count);
        Assert.True(history.Reconciles(food));
    }
    [Fact]
    public void UnknownPartialAndKnownZeroAreDifferentAndAmountsRemainExact()
    {
        var meal = Meal(); var food = new FoodCommerceState(); food.Residents.Add(meal);
        food.Outflow = RivalOutflowHistory.Begin(food, 10 * 1440 + 9);
        Assert.True(ExternalFoodSettlement.TryPay(meal, food.Outflow, 10 * 1440 + 20));
        var view = food.Outflow.Capture(12);
        Assert.False(view.Days.Single(d => d.Day == 9).Known);
        Assert.True(view.Days.Single(d => d.Day == 10).Partial);
        var zero = view.Days.Single(d => d.Day == 11);
        Assert.True(zero.Known); Assert.False(zero.Partial); Assert.Equal(BigInteger.Zero, zero.Count);
        Assert.Contains("unknown (history not recorded)", view.Text());
        Assert.Contains("partial day", view.Text());
        Assert.Contains("Day 11: $0.00 · 0 purchases", view.Text());
        Assert.Contains("Day 10: $1.23 · 1 purchases", view.Text());
        Assert.Equal((BigInteger)Money.FromNative(1.2345f).Units, view.Units);
        Assert.Equal("123.450005054473876953125", Money.CentsText(view.Units));
    }
    [Fact]
    public void SummaryAndDailyRowShowTwoDecimalDollarsForRecurringFloats()
    {
        var meal = Meal(); meal.Price = Money.FromNative(48.57f);
        var food = new FoodCommerceState(); food.Residents.Add(meal);
        food.Outflow = RivalOutflowHistory.Begin(food, 10 * 1440);
        Assert.True(ExternalFoodSettlement.TryPay(meal, food.Outflow, 10 * 1440 + 20));
        string text = food.Outflow.Capture(10).Text();
        Assert.Contains("last 14 days including today: $48.57 in 1 recorded purchases", text);
        Assert.Contains("Day 10: $48.57 · 1 purchases", text);
        Assert.Contains("Day 9: unknown (history not recorded)", text);
        foreach (System.Text.RegularExpressions.Match amount in System.Text.RegularExpressions.Regex.Matches(text, @"\$[0-9.]+"))
            Assert.Matches(@"^\$\d+\.\d{2}$", amount.Value);
    }
    [Theory]
    [InlineData(0L, "$0.00")]
    [InlineData(4857L, "$48.57")]
    [InlineData(-310L, "-$3.10")]
    [InlineData(100000L, "$1000.00")]
    public void DollarsTextRoundsToCents(long cents, string expected)
        => Assert.Equal(expected, Money.DollarsText(Money.FromCents(cents).Units));
    [Fact]
    public void DollarsTextRoundsHalfCentsAwayFromZeroAndNeverShowsNegativeZero()
    {
        Assert.Equal("$48.57", Money.DollarsText(Money.FromNative(48.57f).Units));
        Assert.Equal("$0.01", Money.DollarsText(Money.UnitsPerCent / 2));
        Assert.Equal("$0.00", Money.DollarsText(Money.UnitsPerCent / 2 - 1));
        Assert.Equal("-$0.01", Money.DollarsText(-Money.UnitsPerCent / 2));
        Assert.Equal("$0.00", Money.DollarsText(-(Money.UnitsPerCent / 2 - 1)));
        Assert.Equal("$12.35", Money.DollarsText(Money.FromNative(12.345f).Units));
    }
    [Fact]
    public void FreeProjectionCannotContainANamedAggregateOrMarketShare()
    {
        var meal = Meal(); meal.BusinessId = "SECRET RIVAL"; meal.PlaceId = "SECRET ADDRESS";
        var food = new FoodCommerceState(); food.Residents.Add(meal);
        var history = RivalOutflowHistory.Begin(food, 0);
        Assert.True(ExternalFoodSettlement.TryPay(meal, history, 1));
        var view = history.Capture(0);
        string json = JsonConvert.SerializeObject(view);
        Assert.DoesNotContain("SECRET", view.Text() + json + history.ToWire());
        Assert.Equal(new[] { "Count", "Days", "Units" }, typeof(RivalOutflowView).GetProperties().Select(p => p.Name).OrderBy(x => x));
        Assert.Equal(new[] { "Count", "Day", "Known", "Partial", "Units" }, typeof(RivalOutflowDay).GetProperties().Select(p => p.Name).OrderBy(x => x));
        Assert.DoesNotContain("share", json, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public void RealD2ReloadWorksWithInactiveMemoryAndAbsentCampaigns()
    {
        var (prepared, market, paths) = RivalOutflowTests.Ready();
        var city = new CitySimulator(prepared.State, paths);
        var food = city.State.Food!;
        city.AttachFoodMarket(market, memorySettings: new FoodMemorySettings { FoodMemoryWeight = 0 });
        double end = food.Residents.Max(m => m.DesiredAt) + 60;
        while (!city.AdvanceTo(end, 1).CaughtUp) { }
        Assert.Equal(1, food.Residents.Sum(m => m.Purchases));
        Assert.Empty(food.Campaigns);
        Assert.All(food.Residents, m => Assert.Empty(m.Memory.Entries));
        var outflows = city.FreeRivalOutflow()!.Count;
        Assert.True(food.Outflow!.Reconciles(food)); Assert.True(outflows > 0);
        Assert.Equal(0, market.NativeBuys);
        string before = DevelopmentChain.Write(city.State);
        var read = DevelopmentChain.Read(before); Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
        var resumed = new CitySimulator(read.State!, paths);
        resumed.AttachFoodMarket(market, memorySettings: new FoodMemorySettings { FoodMemoryWeight = 0 });
        while (!resumed.AdvanceTo(end + 5, 1).CaughtUp) { }
        Assert.Equal(city.FreeRivalOutflow()!.Units, resumed.FreeRivalOutflow()!.Units);
        Assert.Equal(outflows, resumed.FreeRivalOutflow()!.Count); Assert.Equal(0, market.NativeBuys);
        Assert.True(resumed.State.Food!.Outflow!.Reconciles(resumed.State.Food));
        var counts = DevelopmentChain.CountRecords(resumed.State, DevelopmentChain.Write(resumed.State));
        Assert.Equal(counts.Semantic, counts.Streaming);
    }
    [Theory]
    [InlineData("0|0|0|0|0|0|0,1,0")]
    [InlineData("0|0|0|0|0|0|0,01,1")]
    [InlineData("0|0|0|0|0|0|0,1,1|0,1,1")]
    [InlineData("0|0|15|0|0|0|0,1,1")]
    [InlineData("0|0|0|0|1|1")]
    public void CorruptHistoryRefuses(string wire)
        => Assert.Throws<FormatException>(() => RivalOutflowHistory.FromWire(wire));
    [Fact]
    public void MissingForgedForeignAndFutureHistoryRefuseWithoutChangingInput()
    {
        var (city, _, _) = RivalOutflowTests.Ready();
        string source = DevelopmentChain.Write(city.State);
        foreach (var value in new JToken?[] { null, JValue.CreateNull(), new JValue("1|0|1|1|0|0"), new JValue(new string('1', 1025)) })
        {
            var json = SaveWire.Parse(source);
            if (value == null) ((JObject)json["Food"]!).Remove("Outflow"); else json["Food"]!["Outflow"] = value;
            string bad = json.ToString(Formatting.None), original = bad;
            Assert.Equal(SaveReadStatus.Invalid, DevelopmentChain.Read(bad).Status); Assert.Equal(original, bad);
            var store = new Dictionary<string, string> { [SaveStore.StateKey] = bad };
            Assert.False(SaveStore.WriteTo(store, city.State).Success);
            Assert.False(SaveSession.Open(store, city.State.PopulationKey).WriteTo(store, city.State).Success);
            Assert.Same(original, store[SaveStore.StateKey]);
        }
        var other = SaveWire.Parse(source); other["Schema"] = CityState.CurrentSchema + 1;
        Assert.Equal(SaveReadStatus.DevelopmentSchema, DevelopmentChain.Read(other.ToString()).Status);
        var foreign = SaveWire.Parse(source); foreign["Schema"] = 23;
        Assert.Equal(SaveReadStatus.DevelopmentSchema, DevelopmentChain.Read(foreign.ToString()).Status);
    }
    [Fact]
    public void CachedFreeViewInvalidatesOnSettlementAndRolloverWithoutChangingPriorSnapshot()
    {
        var meal = Meal(); var food = new FoodCommerceState(); food.Residents.Add(meal);
        var history = RivalOutflowHistory.Begin(food, 0);
        var zero = history.Capture(0); Assert.Same(zero, history.Capture(0));
        string text = zero.Text(); Assert.Same(text, zero.Text());
        Assert.True(ExternalFoodSettlement.TryPay(meal, history, 1));
        var paid = history.Capture(0); Assert.NotSame(zero, paid); Assert.Equal(1, paid.Count);
        Assert.Equal(BigInteger.Zero, zero.Count); Assert.Same(text, zero.Text());
        history.Advance(14); Assert.Equal(BigInteger.Zero, history.Capture(14).Count);
        Assert.Equal(1, paid.Count); Assert.True(history.Reconciles(food));
    }
    [Fact]
    public void ExistingUndatedLedgerAtMidnightCannotInventAFullZeroDay()
    {
        var meal = Meal(); var food = new FoodCommerceState(); food.Residents.Add(meal);
        Assert.True(ExternalFoodSettlement.TryPay(meal));
        var history = RivalOutflowHistory.Begin(food, 1440);
        var day = history.Capture(1).Days.Single(d => d.Day == 1);
        Assert.True(day.Known); Assert.True(day.Partial); Assert.Equal(BigInteger.Zero, day.Units);
        Assert.Contains("earlier spending unknown", history.Capture(1).Text());
        Assert.True(history.Reconciles(food));
    }
}

