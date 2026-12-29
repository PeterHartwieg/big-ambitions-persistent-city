using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PersistentCity.Core;
using PersistentCity.Runtime;

namespace PersistentCity.BalanceHarness;

public sealed class CompareRow
{
    public string BusinessId { get; set; } = "";
    public double GameItems { get; set; }
    public double HarnessItems { get; set; }
    public double LowestSeedItems { get; set; }
    public double HighestSeedItems { get; set; }
    public double AverageSeedItems { get; set; }
    public double GameRevenue { get; set; }
    public double HarnessRevenue { get; set; }
    public double ItemsDifferencePercent => Percent(HarnessItems, GameItems);
    public double RevenueDifferencePercent => Percent(HarnessRevenue, GameRevenue);
    public bool Within(double tolerancePercent) => Math.Abs(ItemsDifferencePercent) <= tolerancePercent && Math.Abs(RevenueDifferencePercent) <= tolerancePercent;
    private static double Percent(double value, double reference) => value == reference ? 0 : reference == 0 ? double.PositiveInfinity : 100 * (value - reference) / reference;
}
public sealed class CompareResult
{
    public int FirstDay { get; set; }
    public int Days { get; set; }
    public CompareRow Total { get; set; } = new() { BusinessId = "all shops" };
    public List<CompareRow> Shops { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

internal static class BalanceCompare
{
    internal const int ExtraSeeds = 4;
    internal const int MaximumDays = EconomicLedger.Days - 1;
    internal static (int First, int End) Window(double before, double later)
    {
        int first = (int)Math.Ceiling(before / 1440), end = (int)Math.Floor(later / 1440);
        if (end - first < 1) throw new HarnessInputException("the later save must be at least one full game day (midnight to midnight) after the first");
        if (end - first > MaximumDays) throw new HarnessInputException("the saves span more than " + MaximumDays + " full days, longer than the shop history keeps");
        return (first, end);
    }
    internal static CompareResult Run(BalanceCity start, string laterPayload, PrototypeSettings settings, int threads)
    {
        if (!start.FromSave) throw new HarnessInputException("compare needs a city file with a Save");
        var before = start.NewState(0); var later = BalanceCity.Load(laterPayload);
        if (before.Seed != later.Seed || before.Citizens.Count == 0 || !before.Citizens.Select(c => c.Identity.Id).Intersect(later.Citizens.Select(c => c.Identity.Id)).Any())
            throw new HarnessInputException("the two saves are not from the same city");
        var (first, end) = Window(before.Minute, later.Minute);
        var result = new CompareResult { FirstDay = first, Days = end - first };
        if (Math.Abs(before.TravelClockRate - settings.GameClockFactor) > 1e-9 || Math.Abs(later.TravelClockRate - settings.GameClockFactor) > 1e-9)
            result.Notes.Add("The clock rate in the saves differs from GameClockFactor, so walking distances per game minute do not match. Was the game fast-forwarded?");
        var journal = new FoodChangeJournal(later.Food!, later.Economy);
        foreach (var shop in start.Shops)
            if (journal.Find(shop.BusinessId)?.Changes.Any(c => c.ObservedMinute > before.Minute && (c.Kind == ShopChangeKind.Price || c.Kind == ShopChangeKind.StaffedCounters && c.Before > 0 && c.After > 0)) == true)
                result.Notes.Add(shop.BusinessId + " changed price or staff during the recorded days; the harness kept the first values.");
        var runs = new RunResult[1 + ExtraSeeds];
        Parallel.For(0, runs.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) },
            i => runs[i] = BalanceRun.Run(start, settings, start.Shops, start.Rivals, i, 0, result.Days));
        foreach (var shop in start.Shops)
        {
            var game = later.Food!.History.Where(h => h.BusinessId == shop.BusinessId && h.Day >= first && h.Day < end).ToArray();
            var items = runs.Select(r => r.Shops[shop.BusinessId].ItemsPerDay).ToArray();
            result.Shops.Add(new CompareRow { BusinessId = shop.BusinessId, GameItems = (double)game.Sum(g => g.Purchases) / result.Days,
                GameRevenue = game.Sum(g => BalanceRun.Dollars(g.Revenue.Units)) / result.Days, HarnessItems = items[0], LowestSeedItems = items.Min(), HighestSeedItems = items.Max(), AverageSeedItems = items.Average(),
                HarnessRevenue = runs[0].Shops[shop.BusinessId].RevenuePerDay });
        }
        var totals = runs.Select(r => r.Metrics["OwnItemsPerDay"]).ToArray();
        result.Total.GameItems = result.Shops.Sum(s => s.GameItems); result.Total.GameRevenue = result.Shops.Sum(s => s.GameRevenue);
        result.Total.HarnessItems = totals[0]; result.Total.LowestSeedItems = totals.Min(); result.Total.HighestSeedItems = totals.Max(); result.Total.AverageSeedItems = totals.Average();
        result.Total.HarnessRevenue = runs[0].Metrics["OwnRevenuePerDay"];
        return result;
    }
}
