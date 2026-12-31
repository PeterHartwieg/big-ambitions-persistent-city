using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Runtime;

namespace PersistentCity.BalanceHarness;

public sealed class Variant
{
    public string Name { get; set; } = "";
    public SortedDictionary<string, JToken> Config { get; set; } = new(StringComparer.Ordinal);
    public double OwnPricePercent { get; set; } = 100;
    public double RivalPricePercent { get; set; } = 100;
    public double OwnCapacityPercent { get; set; } = 100;
    public double NonFoodPricePercent { get; set; } = 100;
}
public sealed class Target
{
    public string Metric { get; set; } = "";
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double Weight { get; set; } = 1;
}
public sealed class Plan
{
    public int Days { get; set; } = 7;
    public int WarmupDays { get; set; } = 3;
    public SortedDictionary<int, string> Holidays { get; set; } = new();
    public List<int> Seeds { get; set; } = new() { 0, 1, 2 };
    public List<Variant> Variants { get; set; } = new();
    public SortedDictionary<string, List<JToken>> Grid { get; set; } = new(StringComparer.Ordinal);
    public List<Target> Targets { get; set; } = new();
}
public sealed class VariantResult
{
    public string Name { get; set; } = "";
    public Variant Variant { get; set; } = new();
    public double? Score { get; set; }
    public SortedDictionary<string, double> Mean { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, double> ChangeFromBase { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, double> ChangeStandardError { get; set; } = new(StringComparer.Ordinal);
    public List<RunResult> Runs { get; set; } = new();
}

public static class BalanceSweep
{
    public const string BaseName = "base";
    public const int MaximumRuns = 5000;
    private static readonly string[] Levers = { nameof(Variant.OwnPricePercent), nameof(Variant.RivalPricePercent), nameof(Variant.OwnCapacityPercent), nameof(Variant.NonFoodPricePercent) };

    public static List<Variant> Expand(Plan plan)
    {
        var all = new List<Variant> { new() { Name = BaseName } };
        all.AddRange(plan.Variants);
        long size = plan.Grid.Count == 0 ? 0 : 1;
        foreach (var axis in plan.Grid)
        {
            if (axis.Value.Count == 0) throw new HarnessInputException("grid setting " + axis.Key + " has no values");
            size *= axis.Value.Count;
            if (size > MaximumRuns) throw new HarnessInputException("the grid has more than " + MaximumRuns + " combinations");
        }
        if (size > 0)
        {
            var grid = new List<Variant> { new() };
            foreach (var (key, values) in plan.Grid)
                grid = grid.SelectMany(v => values.Select(value => With(v, key, value))).ToList();
            all.AddRange(grid);
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in all)
        {
            if (v.Name.Length == 0 || !names.Add(v.Name)) throw new HarnessInputException("variant names must be present and different from each other and from \"" + BaseName + "\": \"" + v.Name + "\"");
            if (!(v.OwnPricePercent > 0) || !(v.RivalPricePercent > 0) || !(v.OwnCapacityPercent >= 0) || !(v.NonFoodPricePercent > 0)) throw new HarnessInputException(v.Name + " has an invalid percentage");
        }
        return all;
    }
    private static Variant With(Variant from, string key, JToken value)
    {
        string text = key + "=" + value.ToString(Formatting.None);
        var next = new Variant { Name = from.Name.Length == 0 ? text : from.Name + ", " + text, Config = new(from.Config, StringComparer.Ordinal),
            OwnPricePercent = from.OwnPricePercent, RivalPricePercent = from.RivalPricePercent, OwnCapacityPercent = from.OwnCapacityPercent, NonFoodPricePercent = from.NonFoodPricePercent };
        if (!Levers.Contains(key)) { next.Config[key] = value; return next; }
        if (value.Type != JTokenType.Integer && value.Type != JTokenType.Float) throw new HarnessInputException(key + " needs numbers");
        typeof(Variant).GetProperty(key)!.SetValue(next, (double)value);
        return next;
    }

    internal static List<ShopSpec> Scale(IEnumerable<ShopSpec> shops, double pricePercent, double capacityPercent) => shops.Select(s =>
    {
        var shop = s.Copy();
        foreach (var product in shop.PricesCents.Keys.ToArray()) shop.PricesCents[product] = Math.Max(1, (int)Math.Round(shop.PricesCents[product] * pricePercent / 100, MidpointRounding.AwayFromZero));
        shop.MealsPerHour = (int)Math.Round(shop.MealsPerHour * capacityPercent / 100, MidpointRounding.AwayFromZero);
        return shop;
    }).ToList();

    internal static List<GoodsSpec> Priced(IEnumerable<GoodsSpec> goods, double pricePercent) => goods.Select(g =>
    {
        var shop = g.Copy();
        if (!shop.Rival) foreach (var item in shop.Items) item.PriceCents = Math.Max(1, (int)Math.Round(item.PriceCents * pricePercent / 100, MidpointRounding.AwayFromZero));
        return shop;
    }).ToList();

    public static double Distance(double value, Target target)
    {
        double bound = target.Min is { } min && value < min ? min : target.Max is { } max && value > max ? max : value;
        return target.Weight * Math.Abs(value - bound) / Math.Max(1, Math.Abs(bound));
    }

    public static List<VariantResult> Run(BalanceCity city, JObject config, Plan plan, int threads, Action<int, int>? progress = null)
    {
        foreach (var target in plan.Targets)
        {
            if (!BalanceRun.MetricNames.Contains(target.Metric)) throw new HarnessInputException("unknown target metric " + target.Metric + "; use one of " + string.Join(", ", BalanceRun.MetricNames));
            if (target.Min == null && target.Max == null || target.Min > target.Max || !(target.Weight > 0)) throw new HarnessInputException("target " + target.Metric + " needs Min, Max or both, in order, and a positive weight");
        }
        if (plan.Seeds.Count == 0 || plan.Seeds.Distinct().Count() != plan.Seeds.Count) throw new HarnessInputException("the plan needs seeds that differ from each other");
        var variants = Expand(plan);
        if ((long)variants.Count * plan.Seeds.Count > MaximumRuns) throw new HarnessInputException("the plan needs more than " + MaximumRuns + " runs");
        foreach (var v in variants)
            try { BalanceConfig.Build(config, v.Config); } catch (HarnessInputException error) { throw new HarnessInputException(v.Name + ": " + error.Message); }
        var holidays = plan.Holidays.ToDictionary(h => h.Key, h => HolidayRules.All.FirstOrDefault(x => x.Id == h.Value)
            ?? throw new HarnessInputException("unknown holiday " + h.Value + "; use one of " + string.Join(", ", HolidayRules.All.Select(x => x.Id))));
        var runs = new RunResult[variants.Count * plan.Seeds.Count];
        int done = 0;
        Parallel.For(0, runs.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, i =>
        {
            var v = variants[i / plan.Seeds.Count];
            runs[i] = BalanceRun.Run(city, BalanceConfig.Build(config, v.Config), Scale(city.Shops, v.OwnPricePercent, v.OwnCapacityPercent),
                Scale(city.Rivals, v.RivalPricePercent, 100), plan.Seeds[i % plan.Seeds.Count], plan.WarmupDays, plan.Days, goods: Priced(city.Goods, v.NonFoodPricePercent), holidays: holidays);
            progress?.Invoke(System.Threading.Interlocked.Increment(ref done), runs.Length);
        });
        var results = variants.Select((v, i) => Summarise(v, runs.Skip(i * plan.Seeds.Count).Take(plan.Seeds.Count).ToList(), runs, plan)).ToList();
        return plan.Targets.Count == 0 ? results : results.OrderBy(r => r.Score).ThenBy(r => r.Name == BaseName ? 0 : 1).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    private static VariantResult Summarise(Variant variant, List<RunResult> runs, RunResult[] all, Plan plan)
    {
        var result = new VariantResult { Name = variant.Name, Variant = variant, Runs = runs };
        foreach (string metric in BalanceRun.MetricNames)
        {
            var change = runs.Select((r, i) => r.Metrics[metric] - all[i].Metrics[metric]).ToArray();
            result.Mean[metric] = runs.Average(r => r.Metrics[metric]);
            result.ChangeFromBase[metric] = change.Average();
            if (change.Length > 1) result.ChangeStandardError[metric] = Math.Sqrt(change.Sum(c => Math.Pow(c - change.Average(), 2)) / (change.Length - 1) / change.Length);
        }
        if (plan.Targets.Count > 0) result.Score = runs.Average(r => plan.Targets.Sum(t => Distance(r.Metrics[t.Metric], t)));
        return result;
    }

    internal static string F(double value, string format = "0.#") => value.ToString(format, CultureInfo.InvariantCulture);
}
