using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;

namespace PersistentCity.BalanceHarness;

public sealed class ShopResult
{
    public double MealsPerDay { get; set; }
    public double ItemsPerDay { get; set; }
    public double RevenuePerDay { get; set; }
    public double PeakHourUsePercent { get; set; }
    public List<long> DailyMeals { get; set; } = new();
    public List<double> DailyRevenue { get; set; } = new();
}

public sealed class RunResult
{
    public int Seed { get; set; }
    public int People { get; set; }
    public int FirstDay { get; set; }
    public int Days { get; set; }
    public SortedDictionary<string, double> Metrics { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, ShopResult> Shops { get; set; } = new(StringComparer.Ordinal);
    public string FinalStateSha256 { get; set; } = "";
}

internal static class BalanceRun
{
    internal const int OutcomeMinute = 180;
    internal static readonly string[] MetricNames =
    {
        "OwnMealsPerDay", "OwnItemsPerDay", "OwnRevenuePerDay", "RevenuePerMeal", "OwnSharePercent", "RivalSharePercent", "HomeSharePercent", "SkippedSharePercent",
        "ArrearsPercent", "UnfedPercent", "MedianWallet", "LowWallet", "PeakHourUsePercent",
    };

    internal static RunResult Run(BalanceCity input, PrototypeSettings settings, IReadOnlyList<ShopSpec> shops, IReadOnlyList<ShopSpec> rivals, int seed, int warmupDays, int days,
        Action<CitySimulator>? finished = null)
    {
        if (days < 1 || warmupDays < 0) throw new HarnessInputException("a run needs at least one measured day and no negative warm-up");
        var state = input.NewState(seed);
        TravelTiming.Apply(state, BalanceRoutes.NativeWalkMetresPerSecond, settings.GameClockFactor);
        var market = new BalanceMarket(shops, rivals, state, settings.FoodProductOverrides.Resolver, input.NormalPricesCents);
        var city = new CitySimulator(state, new BalanceRoutes(state, input.Travel, settings.GameClockFactor));
        city.AttachWorkplaceAvailability(market);
        city.AttachOrdinaryExchanges(new OutsideVisits(state, shops), new OrdinaryVisitPrices(settings.OrdinaryRetailVisitCents, settings.OrdinaryLeisureVisitCents));
        city.HouseholdOutingsEnabled = settings.HouseholdOutingsEnabled;
        city.AttachFirstRoutineSpread(settings.FirstRoutineSpreadMinutes);
        city.AttachFoodMarket(market, settings.FoodChoice, settings.FoodMemory, settings.Awareness, rivalSettings: settings.Rivals);
        if (input.Fill() is { } fill) city.AttachPopulationFill(fill);

        double start = state.Minute;
        long epoch = (long)Math.Floor(start);
        int first = (int)Math.Ceiling(start / 1440) + warmupDays, last = first + days - 1;
        long end = (last + 1) * 1440L + OutcomeMinute;
        market.Enter(epoch);
        if (!city.IsAccountingEpochDrained(start)) Drain(city, AccountingClock.PreviousEpochTarget(start));
        Begin(city, start);
        var measured = new Measures();
        if (epoch == first * 1440L) measured.UnfedBefore = Unfed(city.State);
        while (++epoch <= end)
        {
            Drain(city, AccountingClock.PreviousEpochTarget(epoch));
            int day = (int)(epoch / 1440), minute = (int)(epoch % 1440);
            if (minute == 0 && day == first) measured.UnfedBefore = Unfed(city.State);
            if (minute == 0 && day > first && day - 1 <= last) measured.Wallets(city.State);
            if (minute == 0 && day == last + 1) measured.UnfedAfter = Unfed(city.State);
            if (minute == OutcomeMinute && day > first && day - 1 <= last) measured.Outcomes(city.State, day - 1);
            market.Enter(epoch);
            Begin(city, epoch);
        }
        if (market.DuplicateOrders > 0) throw new InvalidOperationException("A meal was sold twice; the results cannot be trusted.");
        var result = Summarise(city.State, market, shops, measured, seed, first, days, hash: !input.FromSave || seed == 0);
        finished?.Invoke(city);
        return result;
    }

    private static void Begin(CitySimulator city, double minute)
    { if (!city.BeginAccountingObservations(minute)) throw new InvalidOperationException("The city did not accept game minute " + minute + "."); }
    private static void Drain(CitySimulator city, double target)
    {
        int guard = 0;
        while (!city.AdvanceTo(target).CaughtUp) if (++guard > 100000) throw new InvalidOperationException("The city stopped making progress before minute " + target + ".");
    }
    private static long Unfed(CityState state) => state.Food!.Residents.Sum(m => (long)(m.Budget?.DaysWithoutHomeFood ?? 0));

    private sealed class Measures
    {
        internal long Own, Rival, Home, Skipped, UnfedBefore, UnfedAfter, PersonDays, ArrearsDays;
        internal readonly List<double> Median = new(), Low = new();
        internal void Wallets(CityState state)
        {
            var balances = new List<long>();
            foreach (var meal in state.Food!.Residents)
                if (meal.Budget is { } budget) { balances.Add(budget.Balance.Units); if (budget.Arrears > Money.Zero) ArrearsDays++; }
            PersonDays += balances.Count;
            if (balances.Count == 0) return;
            balances.Sort();
            Median.Add(Dollars(balances[balances.Count / 2])); Low.Add(Dollars(balances[balances.Count / 10]));
        }
        internal void Outcomes(CityState state, int day)
        {
            foreach (var meal in state.Food!.Residents)
            {
                if (meal.Today == null || meal.Today.Day != day) continue;
                foreach (var outcome in meal.Today.Meals)
                    if (outcome.Status == MealOutcomeStatus.Bought) { if (outcome.TargetKind == FoodAlternativeKind.Rival) Rival++; else Own++; }
                    else if (outcome.Status == MealOutcomeStatus.ChoseAlternative) Home++;
                    else if (outcome.Status == MealOutcomeStatus.Skipped) Skipped++;
            }
        }
    }

    internal static double Dollars(long units) => (double)units / Money.UnitsPerCent / 100;
    private static RunResult Summarise(CityState state, BalanceMarket market, IReadOnlyList<ShopSpec> shops, Measures m, int seed, int first, int days, bool hash)
    {
        var result = new RunResult { Seed = seed, People = state.Citizens.Count + state.Visitors.Count, FirstDay = first, Days = days };
        long meals = 0, items = 0, revenue = 0; double peak = 0;
        foreach (var shop in shops)
        {
            var row = new ShopResult(); var hours = new long[24]; long shopMeals = 0, shopItems = 0, shopRevenue = 0;
            for (int day = first; day < first + days; day++)
            {
                market.Sales.TryGetValue((day, shop.BusinessId), out var tally);
                row.DailyMeals.Add(tally?.Meals ?? 0); row.DailyRevenue.Add(Dollars(tally?.RevenueUnits ?? 0));
                if (tally == null) continue;
                shopMeals += tally.Meals; shopItems += tally.Items; shopRevenue += tally.RevenueUnits;
                for (int h = 0; h < 24; h++) hours[h] += tally.Hours[h];
            }
            row.MealsPerDay = (double)shopMeals / days; row.ItemsPerDay = (double)shopItems / days; row.RevenuePerDay = Dollars(shopRevenue) / days;
            row.PeakHourUsePercent = shop.MealsPerHour == 0 ? 0 : 100.0 * hours.Max() / days / shop.MealsPerHour;
            peak = Math.Max(peak, row.PeakHourUsePercent); meals += shopMeals; items += shopItems; revenue += shopRevenue;
            result.Shops[shop.BusinessId] = row;
        }
        double decided = m.Own + m.Rival + m.Home + m.Skipped, personDays = Math.Max(1, m.PersonDays);
        double Share(long count) => decided == 0 ? 0 : 100 * count / decided;
        var metrics = result.Metrics;
        metrics["OwnMealsPerDay"] = (double)meals / days; metrics["OwnItemsPerDay"] = (double)items / days; metrics["OwnRevenuePerDay"] = Dollars(revenue) / days;
        metrics["RevenuePerMeal"] = meals == 0 ? 0 : Dollars(revenue) / meals;
        metrics["OwnSharePercent"] = Share(m.Own); metrics["RivalSharePercent"] = Share(m.Rival);
        metrics["HomeSharePercent"] = Share(m.Home); metrics["SkippedSharePercent"] = Share(m.Skipped);
        metrics["ArrearsPercent"] = 100 * m.ArrearsDays / personDays; metrics["UnfedPercent"] = 100 * (m.UnfedAfter - m.UnfedBefore) / personDays;
        metrics["MedianWallet"] = m.Median.DefaultIfEmpty().Average(); metrics["LowWallet"] = m.Low.DefaultIfEmpty().Average();
        metrics["PeakHourUsePercent"] = peak;
        if (hash) result.FinalStateSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SaveCodec.Write(state)))).ToLowerInvariant();
        return result;
    }
}
