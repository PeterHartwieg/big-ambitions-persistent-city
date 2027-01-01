using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.BalanceHarness;

const string Usage = """
Balance harness: runs the city without the game.

  run      --city <city.json> --plan <plan.json> [--config <persistent-city.json>] [--threads N] [--out <results.json>]
  inspect  --city <city.json> [--out <filled-in-city.json>]
  compare  --city <city.json> --later <later save> [--config <persistent-city.json>] [--tolerance 15] [--threads N]
  explore  --city <fresh-city.json> --plan <explore-plan.json> [--config <persistent-city.json>] [--threads N] [--out <results.json>]
  settings
""";
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
try
{
    if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Console.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    var allowed = args[0] switch
    {
        "run" or "explore" => new[] { "--city", "--plan", "--config", "--threads", "--out" }, "inspect" => new[] { "--city", "--out" },
        "compare" => new[] { "--city", "--later", "--config", "--tolerance", "--threads" }, "settings" => Array.Empty<string>(),
        _ => throw new HarnessInputException("unknown command " + args[0] + "\n\n" + Usage),
    };
    for (int i = 1; i < args.Length; i += 2)
        if (!allowed.Contains(args[i]) || i + 1 >= args.Length || !options.TryAdd(args[i], args[i + 1])) throw new HarnessInputException("bad option " + args[i] + "\n\n" + Usage);
    string Need(string name) => options.TryGetValue(name, out var value) ? value : throw new HarnessInputException(name + " is required");
    double Number(string name, double fallback) => !options.TryGetValue(name, out var text) ? fallback
        : double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) && value > 0 ? value : throw new HarnessInputException(name + " needs a positive number");
    int threads = (int)Math.Ceiling(Number("--threads", Environment.ProcessorCount));
    string F(double value, string format = "0.#") => BalanceSweep.F(value, format);
    JObject Config() => BalanceConfig.Read(options.TryGetValue("--config", out var path) ? path : DefaultConfig());
    void Notes(IEnumerable<string> notes) { foreach (string note in notes) Console.WriteLine("Note: " + note); }

    if (args[0] == "settings") { foreach (string key in BalanceConfig.SupportedKeys) Console.WriteLine(key); return 0; }
    var city = BalanceCity.FromFile(Need("--city"));
    if (args[0] == "inspect")
    {
        var state = city.NewState(0);
        Console.WriteLine("People: " + (state.Citizens.Count + state.Visitors.Count) + ", places: " + state.Places.Count + ", day " + (int)(state.Minute / 1440) + (city.FromSave ? ", clock factor " + F(Math.Round(state.TravelClockRate, 4), "0.####") : ""));
        foreach (var (kind, shop) in city.Shops.Select(s => ("shop", s)).Concat(city.Rivals.Select(r => ("rival", r))))
            Console.WriteLine("  " + kind + " " + shop.BusinessId + " at " + shop.PlaceId + ": " + (kind == "rival" ? "" : shop.MealsPerHour + " meals/h, ") + string.Join(", ", shop.PricesCents.Select(p => p.Key + " $" + BalanceSweep.F(p.Value / 100.0, "0.00"))));
        Notes(city.Notes);
        if (options.TryGetValue("--out", out var target))
        {
            var original = CityFile.Parse<CityFile>(options["--city"]);
            string? save = original.Save == null ? null : Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(target))!, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options["--city"]))!, original.Save));
            File.WriteAllText(target, JsonConvert.SerializeObject(new CityFile { Save = save, Fresh = original.Fresh, Residents = original.Residents, Synthetic = original.Synthetic, Shops = city.Shops.ToList(), Rivals = city.Rivals.ToList(), Goods = city.Goods.Count == 0 ? null : city.Goods.ToList(), Travel = city.Travel, ReplaceShops = original.ReplaceShops, NormalPricesCents = original.NormalPricesCents }, Formatting.Indented,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
        }
        return 0;
    }
    if (args[0] == "compare")
    {
        double tolerance = Number("--tolerance", 15);
        var compared = BalanceCompare.Run(city, BalanceCity.ReadPayload(Need("--later")), BalanceConfig.Build(Config(), new Dictionary<string, JToken>()), threads);
        Console.WriteLine("Days " + compared.FirstDay + " to " + (compared.FirstDay + compared.Days - 1) + ", averages per day");
        foreach (var row in compared.Shops.Append(compared.Total))
            Console.WriteLine((row.Within(tolerance) ? "  ok    " : "  DIFF  ") + row.BusinessId + ": items sold game " + F(row.GameItems) + ", harness " + F(row.HarnessItems) + " (" + F(row.ItemsDifferencePercent) + "%, average of all seeds " + F(row.AverageSeedItems) + ", range "
                + F(row.LowestSeedItems) + " to " + F(row.HighestSeedItems) + "); revenue game $" + F(row.GameRevenue) + ", harness $" + F(row.HarnessRevenue) + " (" + F(row.RevenueDifferencePercent) + "%)");
        Notes(city.Notes.Concat(compared.Notes));
        bool within = compared.Shops.Append(compared.Total).All(r => r.Within(tolerance));
        Console.WriteLine(within ? "Within " + F(tolerance) + "%." : "Outside " + F(tolerance) + "%: do not use this city for absolute numbers yet.");
        return within ? 0 : 1;
    }
    if (options.TryGetValue("--out", out var early) && Path.GetDirectoryName(Path.GetFullPath(early)) is { } folder && !Directory.Exists(folder)) throw new HarnessInputException("folder not found: " + folder);
    if (args[0] == "explore")
    {
        var exploration = CityFile.Parse<ExplorePlan>(Need("--plan"));
        var clock = Stopwatch.StartNew();
        var report = BalanceExplorer.Run(city, Config(), exploration, Path.GetDirectoryName(Path.GetFullPath(options["--plan"]))!, threads, text => Console.Error.Write("\r" + text + "   "));
        Console.Error.WriteLine();
        Notes(report.Notes);
        foreach (string line in report.Lines()) Console.WriteLine(line);
        Console.WriteLine("Finished in " + F(clock.Elapsed.TotalSeconds) + " s.");
        if (early != null) File.WriteAllText(early, JsonConvert.SerializeObject(report, Formatting.Indented));
        return 0;
    }
    var plan = CityFile.Parse<Plan>(Need("--plan"));
    var config = Config();
    Notes(city.Notes);
    var timer = Stopwatch.StartNew();
    var results = BalanceSweep.Run(city, config, plan, threads, (done, all) => Console.Error.Write("\r" + done + " of " + all + " runs"));
    Console.Error.WriteLine();
    string[] shown = { "OwnMealsPerDay", "OwnRevenuePerDay", "OwnSharePercent", "RivalSharePercent", "HomeSharePercent", "SkippedSharePercent", "ArrearsPercent", "PeakHourUsePercent" };
    Console.WriteLine(string.Format("{0,8} {1,10} {2,18} {3,11} {4,18} {5,6} {6,6} {7,6} {8,6} {9,8} {10,6}  {11}", "score", "meals/day", "change", "revenue", "change", "own%", "rival%", "home%", "skip%", "arrears%", "peak%", "variant"));
    foreach (var r in results)
    {
        string Change(string metric) => r.Name == BalanceSweep.BaseName ? "" : (r.ChangeFromBase[metric] >= 0 ? "+" : "") + F(r.ChangeFromBase[metric]) + (r.ChangeStandardError.TryGetValue(metric, out double error) ? " ±" + F(error) : "");
        Console.WriteLine(string.Format("{0,8} {1,10} {2,18} {3,11} {4,18} {5,6} {6,6} {7,6} {8,6} {9,8} {10,6}  {11}", r.Score is { } score ? BalanceSweep.F(score, "0.000") : "", F(r.Mean[shown[0]]), Change(shown[0]),
            F(r.Mean[shown[1]]), Change(shown[1]), F(r.Mean[shown[2]]), F(r.Mean[shown[3]]), F(r.Mean[shown[4]]), F(r.Mean[shown[5]]), F(r.Mean[shown[6]]), F(r.Mean[shown[7]]), r.Name));
    }
    foreach (var r in results.Where(r => r.Runs.Any(run => run.NonFood.Count > 0)))
    {
        Console.WriteLine(r.Name + ": non-food sales $" + F(r.Mean["NonFoodOwnRevenuePerDay"]) + " a day at your shops, $" + F(r.Mean["NonFoodRivalRevenuePerDay"]) + " elsewhere; " + BalanceSweep.F(r.Mean["StoresPerShoppingTrip"], "0.00") + " stores per trip; "
            + F(r.Mean["CommutersPerDay"]) + " commuters and " + F(r.Mean["TouristsPerDay"]) + " tourists a day");
        foreach (string type in r.Runs.SelectMany(run => run.NonFood.Keys).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal))
        {
            double Mean(Func<GoodsResult, double> value) => r.Runs.Average(run => run.NonFood.TryGetValue(type, out var row) ? value(row) : 0);
            Console.WriteLine(string.Format("  {0,-26} {1,8} sales {2,8} items {3,10} own $ {4,10} elsewhere $  residents {5,3}% commuters {6,3}% tourists {7,3}%", type["ba:businesstype_".Length..], F(Mean(x => x.SalesPerDay)), F(Mean(x => x.ItemsPerDay)),
                F(Mean(x => x.RevenuePerDay), "0"), F(Mean(x => x.RivalRevenuePerDay), "0"), F(100 * Mean(x => x.ResidentShare), "0"), F(100 * Mean(x => x.CommuterShare), "0"), F(100 * Mean(x => x.TouristShare), "0")));
        }
    }
    Console.WriteLine(results.Sum(r => r.Runs.Count) + " runs, " + results.Sum(r => r.Runs.Count) * (plan.Days + plan.WarmupDays) + " full game days in " + F(timer.Elapsed.TotalSeconds) + " s. The ± is one standard error of the change over the seeds.");
    if (early != null) File.WriteAllText(early, JsonConvert.SerializeObject(new { Notes = city.Notes, Plan = plan, BaseConfig = config, Results = results }, Formatting.Indented));
    return 0;
}
catch (HarnessInputException error) { Console.Error.WriteLine("Error: " + error.Message); return 2; }

static string DefaultConfig()
{
    for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
    { string path = Path.Combine(at.FullName, "config", "persistent-city.json"); if (File.Exists(path)) return path; }
    throw new HarnessInputException("config/persistent-city.json was not found; pass --config");
}
