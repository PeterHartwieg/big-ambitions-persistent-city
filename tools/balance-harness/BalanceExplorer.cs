using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

public sealed class Choice
{
    public string Name { get; set; } = "";
    public bool Careless { get; set; }
    public double PricePercent { get; set; } = 100;
    public int Registers { get; set; } = 1;
    public int ServicePercent { get; set; } = 50;
    public int Helpers { get; set; }
    public int? CleanlinessPercent { get; set; }
    public int? InteriorPercent { get; set; }
    public List<string> Campaigns { get; set; } = new();
    public List<string> Items { get; set; } = new();
    public List<string> Departments { get; set; } = new();
    public List<string> FreeExtras { get; set; } = new();
    public int Open { get; set; } = 8;
    public int Close { get; set; } = 20;
    public double OwnerHours { get; set; } = 8;
    public double CleanerHours { get; set; } = 2;
}

public sealed class ExplorePlan
{
    public string Buildings { get; set; } = "";
    public List<string> ShopTypes { get; set; } = new();
    public string Addresses { get; set; } = "vacant";
    public List<string> Districts { get; set; } = new();
    public int MinimumSquareMetres { get; set; }
    public int MaximumSquareMetres { get; set; } = 1000;
    public int AddressLimit { get; set; } = 60;
    public int ShopsPerType { get; set; } = 3;
    public int ChoiceAddresses { get; set; } = 5;
    public List<Choice> Choices { get; set; } = new();
    public List<int> Seeds { get; set; } = new() { 1, 2 };
    public int Days { get; set; } = 7;
    public int WarmupDays { get; set; } = 3;
    public int Loan { get; set; } = BalanceEconomy.FirstLoanDollars;
}

public sealed class ExploreRow
{
    public string ShopType { get; set; } = "";
    public Building At { get; set; } = new("", "", "", 0, 0, 0);
    public string Choice { get; set; } = "";
    public bool Careless { get; set; }
    public double LocationValue { get; set; }
    public double Rent { get; set; }
    public double CustomersPerDay { get; set; }
    public double BusiestHourPercent { get; set; }
    public double SeedSpread { get; set; }
    public SortedDictionary<string, ProfitResult> Results { get; set; } = new(StringComparer.Ordinal);
    [JsonIgnore] public double Hard => Results["hard"].Profit;
}

public sealed record Warning(string Kind, string ShopType, string Text);

public static class BalanceExplorer
{
    private sealed record Job(ShopType Type, Building At, Choice Choice);
    private sealed class BuildingRow { public string s { get; set; } = ""; public string h { get; set; } = ""; public int n { get; set; } public int m { get; set; } public int x { get; set; } }

    internal static List<Building> Addresses(IReadOnlyList<Place> places, VisitorAreas? areas, string buildings, ExplorePlan plan, List<string> notes)
    {
        List<BuildingRow> rows;
        if (!File.Exists(buildings)) throw new HarnessInputException("file not found: " + buildings + "; Buildings needs big-copilot's ba_buildings.json");
        try { rows = JsonConvert.DeserializeObject<List<BuildingRow>>(File.ReadAllText(buildings)) ?? new(); }
        catch (JsonException error) { throw new HarnessInputException(buildings + ": " + error.Message); }
        var rents = new ShopRent(places, areas);
        var known = rows.ToDictionary(b => (b.s, b.n));
        if (plan.Addresses is not ("vacant" or "all")) throw new HarnessInputException("Addresses is either vacant or all");
        var found = new List<Building>(); int unknown = 0;
        foreach (var place in places.Where(p => p.Kind == PlaceKind.Shop && (plan.Addresses == "all" || p.BusinessType.Length == 0)))
        {
            var parts = place.Id.Split(':');
            string street = parts.Length == 4 ? Uri.UnescapeDataString(parts[1]) : "";
            if (street.Length == 0 || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number) || !known.TryGetValue((street, number), out var building)) { unknown++; continue; }
            if (building.m < plan.MinimumSquareMetres || building.m > plan.MaximumSquareMetres || plan.Districts.Count > 0 && !plan.Districts.Contains(building.h)) continue;
            found.Add(new Building(place.Id, number.ToString(CultureInfo.InvariantCulture) + " " + street.Replace("ba:street_", ""), building.h, building.m, building.x, Math.Round(rents.Footfall(place.Id) ?? 0, 3)));
        }
        if (unknown > 0) notes.Add(unknown + " addresses are left out because their size and rent are not known (Real Life Overhaul's own districts).");
        if (found.Count == 0) throw new HarnessInputException("no address matches the plan");
        found = found.OrderBy(Value).ThenBy(b => b.PlaceId, StringComparer.Ordinal).ToList();
        return found.Count <= plan.AddressLimit ? found : Spread(found, plan.AddressLimit);
    }
    internal static double Value(Building at) => at.Footfall;
    internal static List<T> Spread<T>(IReadOnlyList<T> ordered, int count) => count >= ordered.Count ? ordered.ToList() : count == 1 ? new List<T> { ordered[0] }
        : Enumerable.Range(0, count).Select(i => ordered[(int)Math.Round((double)i * (ordered.Count - 1) / (count - 1))]).ToList();

    private static List<List<Job>> Pack(IEnumerable<Job> jobs, int perType)
    {
        var runs = new List<List<Job>>();
        foreach (var job in jobs)
        {
            var run = runs.FirstOrDefault(r => r.Count(other => other.Type == job.Type) < perType && r.All(other => other.At != job.At));
            if (run == null) runs.Add(run = new List<Job>());
            run.Add(job);
        }
        return runs;
    }

    private static List<Job> Turn(List<Job> run, int turn, Choice choice)
        => run.Select((job, i) => run.Take(i).Count(other => other.Type == job.Type) == turn ? job with { Choice = choice } : job).ToList();

    private static ShopSpace Space(Job job) => BalanceEconomy.Space(job.Type, job.At, job.Choice);
    private static List<HoursSpec> Hours(Choice choice) => SyntheticCity.Daily(choice.Open * 60, choice.Close * 60);
    private static ShopSpec Food(Job job, string id) => new()
    {
        BusinessId = id, PlaceId = job.At.PlaceId, BusinessType = job.Type.Id, MealsPerHour = Space(job).CustomersPerHour, Comfort = Space(job).Comfort, Hours = Hours(job.Choice),
        ServicePercent = job.Choice.ServicePercent, CleanlinessPercent = job.Choice.CleanlinessPercent, InteriorPercent = job.Choice.InteriorPercent,
        MarketingPercent = BalanceEconomy.Ads(job.Choice.Campaigns, job.At.SquareMetres).Percent,
        PricesCents = new(job.Type.Menu.ToDictionary(BalanceEconomy.Item, m => Price(BalanceEconomy.NormalCents(m), job.Choice)), StringComparer.Ordinal),
    };
    private static GoodsSpec Goods(Job job, string id)
    {
        var shop = GoodsCatalogue.Shop(job.Type.Id, 0, false);
        shop.BusinessId = id; shop.PlaceId = job.At.PlaceId; shop.CustomersPerHour = Space(job).CustomersPerHour; shop.Comfort = Space(job).Comfort; shop.Hours = Hours(job.Choice);
        shop.ServicePercent = job.Choice.ServicePercent; shop.CleanlinessPercent = job.Choice.CleanlinessPercent; shop.InteriorPercent = job.Choice.InteriorPercent;
        shop.MarketingPercent = BalanceEconomy.Ads(job.Choice.Campaigns, job.At.SquareMetres).Percent;
        shop.Help = ShopHelpers.Coverage(job.Choice.Helpers * ShopHelpers.Work(job.Choice.ServicePercent), job.At.SquareMetres);
        shop.Fitting = Space(job).Fitting; shop.Wanted = Space(job).Wanted;
        if (job.Choice.Items.Count > 0) shop.Items = job.Choice.Items.Select(i => new GoodsItem { ItemId = BalanceEconomy.Item(i), NormalPriceCents = BalanceEconomy.NormalCents(i) }).ToList();
        foreach (var department in BalanceEconomy.Departments(job.Type, job.Choice).Skip(1))
            foreach (var item in GoodsCatalogue.Shop(department.Id, 0, false).Items) { item.Department = department.Id; shop.Items.Add(item); }
        shop.Extras = job.Choice.FreeExtras.Select(i => new GoodsItem { ItemId = BalanceEconomy.Item(i), NormalPriceCents = BalanceEconomy.NormalCents(i) }).ToList();
        foreach (var item in shop.Items) item.PriceCents = Price(item.NormalPriceCents, job.Choice);
        return shop;
    }
    private static int Price(int normal, Choice choice) => Math.Max(1, (int)Math.Round(normal * choice.PricePercent / 100, MidpointRounding.AwayFromZero));

    private static void Check(ExplorePlan plan)
    {
        if (plan.Choices.Count == 0 || plan.Choices.Any(c => c.Name.Length == 0) || plan.Choices.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != plan.Choices.Count) throw new HarnessInputException("the plan needs choices with different names; the first is the sensible one that every address is tried with");
        if (plan.Choices[0].Careless) throw new HarnessInputException("the first choice is the sensible one and cannot be careless");
        foreach (var c in plan.Choices)
            if (!(c.PricePercent > 0) || c.Registers < 1 || c.Helpers < 0 || c.Open < 0 || c.Close > 24 || c.Open >= c.Close || c.OwnerHours < 0 || c.CleanerHours < 0
                || new[] { c.ServicePercent, c.CleanlinessPercent ?? 0, c.InteriorPercent ?? 0 }.Any(v => v is < 0 or > 100)) throw new HarnessInputException("the choice " + c.Name + " has an impossible value");
        if (plan.Choices.Any(c => c.Items.Count + c.Departments.Count + c.FreeExtras.Count + c.Helpers > 0) && (plan.ShopTypes.Count == 0 || plan.ShopTypes.Any(t => ShopType.Find(t).Food))) throw new HarnessInputException("items, departments, helpers and free extras only work for shops without food; list them in ShopTypes");
        foreach (var c in plan.Choices) if (c.Departments.Any(d => ShopType.Find(d).Food)) throw new HarnessInputException("the choice " + c.Name + " has a food department");
        if (plan.Seeds.Count == 0 || plan.Seeds.Distinct().Count() != plan.Seeds.Count) throw new HarnessInputException("the plan needs seeds that differ from each other");
        if (plan.Days < 1 || plan.WarmupDays < 0 || plan.AddressLimit < 1 || plan.ChoiceAddresses < 1 || plan.ShopsPerType < 1 || plan.Loan < 0) throw new HarnessInputException("days, addresses and the loan must be positive");
    }

    public static ExploreReport Run(BalanceCity city, JObject config, ExplorePlan plan, string folder, int threads, Action<string>? progress = null)
    {
        Check(plan);
        var settings = BalanceConfig.Build(config, new Dictionary<string, JToken>());
        if (!settings.ShoppingRulesEnabled) throw new HarnessInputException("exploring shops needs ShoppingRulesEnabled");
        var types = plan.ShopTypes.Count == 0 ? ShopType.All.ToList() : plan.ShopTypes.Select(ShopType.Find).Distinct().ToList();
        var notes = city.Notes.ToList();
        var addresses = Addresses(city.FreshPlaces, settings.Areas(), Path.Combine(folder, plan.Buildings), plan, notes);
        var fair = plan.Choices[0];
        int step = Enumerable.Range(Math.Max(1, addresses.Count / 3), addresses.Count).First(n => System.Numerics.BigInteger.GreatestCommonDivisor(n, addresses.Count) == 1);
        var first = Enumerable.Range(0, addresses.Count).SelectMany(shift => types.Select((type, i) => new Job(type, addresses[(shift * step + i * 7) % addresses.Count], fair)));
        var rows = Measure(Pack(first, plan.ShopsPerType), "addresses");
        var trials = new List<ExploreRow>();
        if (plan.Choices.Count > 1)
        {
            var places = types.SelectMany(type => Spread(rows.Where(r => r.ShopType == type.Name).OrderByDescending(r => r.Hard).ToList(), plan.ChoiceAddresses).Select(r => new Job(type, r.At, fair))).ToList();
            var groups = Pack(places, plan.ShopsPerType);
            var changed = plan.Choices.Skip(1).SelectMany(choice => groups.SelectMany(g => Enumerable.Range(0, plan.ShopsPerType).Select(turn => Turn(g, turn, choice)))).Where(run => run.Any(job => job.Choice != fair)).ToList();
            trials = Measure(groups.Concat(changed).ToList(), "choices").Where((row, i) => i < places.Count || row.Choice != fair.Name).ToList();
        }
        return new ExploreReport { Notes = notes, Plan = plan, Rows = rows, Trials = trials, Warnings = Judge(rows, trials, fair.Name) };

        List<ExploreRow> Measure(List<List<Job>> runs, string stage)
        {
            var sold = new List<DaySales>[runs.Count * plan.Seeds.Count][];
            int done = 0;
            Parallel.For(0, sold.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, i =>
            {
                var run = runs[i / plan.Seeds.Count];
                var shops = run.Select((job, n) => (Job: job, Id: "own-" + n.ToString(CultureInfo.InvariantCulture))).ToList();
                var here = city.With(shops.Where(s => s.Job.Type.Food).Select(s => Food(s.Job, s.Id)).ToList(), shops.Where(s => !s.Job.Type.Food).Select(s => Goods(s.Job, s.Id)).ToList());
                var result = BalanceRun.Run(here, BalanceConfig.Build(config, new Dictionary<string, JToken>()), here.Shops, here.Rivals, plan.Seeds[i % plan.Seeds.Count], plan.WarmupDays, plan.Days);
                sold[i] = shops.Select(s => result.Sold[s.Id]).ToArray();
                progress?.Invoke(stage + ": " + Interlocked.Increment(ref done) + " of " + sold.Length + " runs");
            });
            return runs.SelectMany((run, r) => run.Select((job, n) => Row(job, Enumerable.Range(0, plan.Seeds.Count).Select(s => sold[r * plan.Seeds.Count + s][n]).ToList(), plan.Loan))).ToList();
        }
    }

    private static ExploreRow Row(Job job, List<List<DaySales>> seeds, double loan)
    {
        var all = seeds.SelectMany(s => s).ToList();
        var row = new ExploreRow
        {
            ShopType = job.Type.Name, At = job.At, Choice = job.Choice.Name, Careless = job.Choice.Careless, LocationValue = Math.Round(Value(job.At), 3), Rent = BalanceEconomy.Rent(job.At),
            CustomersPerDay = all.Average(d => d.Customers), BusiestHourPercent = 100 * all.Average(d => d.BusiestHour) / Space(job).CustomersPerHour,
        };
        foreach (var difficulty in GameDifficulty.All) row.Results[difficulty.Name] = BalanceEconomy.Profit(job.Type, job.At, job.Choice, difficulty, all, loan);
        var each = seeds.Select(s => BalanceEconomy.Profit(job.Type, job.At, job.Choice, GameDifficulty.Find("hard"), s, loan).ProfitBeforeTax).ToList();
        row.SeedSpread = each.Max() - each.Min();
        return row;
    }

    internal static double RankCorrelation(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        static double[] Ranks(IReadOnlyList<double> values) => values.Select(v => values.Count(o => o < v) + (values.Count(o => o == v) - 1) / 2.0).ToArray();
        double[] x = Ranks(a), y = Ranks(b); double mx = x.Average(), my = y.Average();
        double spread = Math.Sqrt(x.Sum(v => (v - mx) * (v - mx)) * y.Sum(v => (v - my) * (v - my)));
        return spread == 0 ? 0 : x.Zip(y, (p, q) => (p - mx) * (q - my)).Sum() / spread;
    }

    internal static List<Warning> Judge(IReadOnlyList<ExploreRow> rows, IReadOnlyList<ExploreRow> trials, string fair)
    {
        var warnings = new List<Warning>();
        string M(double dollars) => (dollars < 0 ? "-$" : "$") + Math.Abs(dollars).ToString("0", CultureInfo.InvariantCulture);
        string At(ExploreRow r) => r.At.Address + " (" + r.At.District + ", footfall " + r.At.Footfall.ToString("0.0", CultureInfo.InvariantCulture) + ", " + r.At.SquareMetres + " m², rent " + M(r.Rent) + ")";
        foreach (var type in rows.GroupBy(r => r.ShopType))
        {
            void Add(string kind, string text) => warnings.Add(new Warning(kind, type.Key, text));
            var sensible = type.ToList();
            var byProfit = sensible.OrderByDescending(r => r.Hard).ToList();
            var byValue = sensible.OrderBy(r => r.LocationValue).ToList();
            int quarter = sensible.Count / 4, third = sensible.Count / 3;
            if (quarter > 0)
            {
                var poorest = byValue.Take(quarter).ToHashSet(); var poorThird = byValue.Take(third).ToHashSet(); var dearThird = byValue.TakeLast(third).ToHashSet();
                var hidden = byProfit.Take(Math.Max(1, sensible.Count / 10)).Where(r => poorThird.Contains(r) && r.Hard > 0).ToList();
                var duds = Enumerable.Reverse(byProfit).Take(Math.Max(1, sensible.Count / 10)).Where(r => dearThird.Contains(r) && r.Hard < 0).ToList();
                if (hidden.Count > 0) Add("hidden winner", hidden.Count + " of the best addresses are cheap, quiet ones, such as " + At(hidden[0]) + ", which earns " + M(hidden[0].Hard) + " a day on Hard");
                if (duds.Count > 0) Add("expensive dud", duds.Count + " of the worst addresses are busy, dear ones, such as " + At(duds[0]) + ", which loses " + M(-duds[0].Hard) + " a day on Hard");
                int alive = poorest.Count(r => r.Hard > 0);
                if (alive * 2 > poorest.Count) Add("bad locations pay", alive + " of the " + poorest.Count + " poorest addresses still make a profit on Hard");
                double link = RankCorrelation(sensible.Select(r => r.LocationValue).ToList(), sensible.Select(r => r.CustomersPerDay).ToList());
                if (link < .3) Add("rent does not follow customers", "the rank link between footfall, which sets the rent, and customers is " + link.ToString("0.00", CultureInfo.InvariantCulture) + " (1 is perfect, 0 is none)");
            }
            int paying = sensible.Count(r => r.Hard > 0), normal = sensible.Count(r => r.Results["normal"].Profit > 0);
            if (paying == sensible.Count && sensible.Count > 1) Add("cannot fail", "every address makes a profit on Hard");
            if (normal == 0) Add("cannot work", "no address makes a profit, even on Normal");
            else if (paying == 0) Add("closed on Hard", "no address makes a profit on Hard");
            var reference = trials.Where(r => r.ShopType == type.Key && r.Choice == fair).ToDictionary(r => r.At.PlaceId);
            foreach (var choice in trials.Where(r => r.ShopType == type.Key && r.Choice != fair).GroupBy(r => r.Choice))
            {
                int better = choice.Count(r => r.Hard > reference[r.At.PlaceId].Hard), profitable = choice.Count(r => r.Hard > 0), all = choice.Count();
                double gain = choice.Average(r => r.Hard - reference[r.At.PlaceId].Hard);
                if (choice.First().Careless && better * 2 > all) Add("careless choice wins", choice.Key + " beats " + fair + " at " + better + " of " + all + " addresses, by " + M(gain) + " a day on average");
                else if (choice.First().Careless && profitable * 2 > all) Add("careless choice survives", choice.Key + " still makes a profit on Hard at " + profitable + " of " + all + " addresses");
                else if (!choice.First().Careless && better == all && all > 2) Add("always better", choice.Key + " beats " + fair + " at every address, by " + M(gain) + " a day on average, so it is not a real decision");
            }
        }
        return warnings;
    }
}

public sealed class ExploreReport
{
    public List<string> Notes { get; set; } = new();
    public ExplorePlan Plan { get; set; } = new();
    public List<Warning> Warnings { get; set; } = new();
    public List<ExploreRow> Rows { get; set; } = new();
    public List<ExploreRow> Trials { get; set; } = new();

    public IEnumerable<string> Lines()
    {
        string F(double v) => v.ToString("0", CultureInfo.InvariantCulture);
        string fair = Plan.Choices[0].Name;
        double Median(IEnumerable<double> values) => SaveFacts.Median(values.ToList());
        yield return "Profit per day after tax, with the choice \"" + fair + "\" at every address:";
        yield return string.Format("  {0,-22} {1,9} {2,9} {3,9} {4,9} {5,11} {6,11} {7,11} {8,10}  {9}", "shop type", "addresses", "best", "median", "worst", "pays Hard", "pays Normal", "broke Hard", "seed gap", "best address on Hard");
        foreach (var type in Rows.GroupBy(r => r.ShopType).OrderByDescending(g => Median(g.Select(r => r.Hard))))
        {
            var best = type.MaxBy(r => r.Hard)!;
            string Share(Func<ExploreRow, bool> test) => F(100.0 * type.Count(test) / type.Count()) + "%";
            yield return string.Format("  {0,-22} {1,9} {2,9} {3,9} {4,9} {5,11} {6,11} {7,11} {8,10}  {9}", type.Key, type.Count(), F(best.Hard), F(Median(type.Select(r => r.Hard))), F(type.Min(r => r.Hard)),
                Share(r => r.Hard > 0), Share(r => r.Results["normal"].Profit > 0), Share(r => r.Results["hard"].OutOfMoneyDay != null), F(Median(type.Select(r => r.SeedSpread))), best.At.Address + ", " + best.At.District);
        }
        foreach (var (title, key) in new (string, Func<ExploreRow, string>)[] { ("area", r => r.At.District), ("size", r => r.At.SquareMetres + " m²") })
        {
            yield return "All shop types by " + title + ":";
            foreach (var group in Rows.GroupBy(key).OrderByDescending(g => Median(g.Select(r => r.Hard))))
                yield return string.Format("  {0,-18} {1,3} addresses, median profit on Hard {2,6}, on Normal {3,6}, customers {4,4}, rent {5,5}, footfall {6}", group.Key, group.Select(r => r.At.PlaceId).Distinct().Count(), F(Median(group.Select(r => r.Hard))),
                    F(Median(group.Select(r => r.Results["normal"].Profit))), F(Median(group.Select(r => r.CustomersPerDay))), F(Median(group.Select(r => r.Rent))), Median(group.Select(r => r.LocationValue)).ToString("0.00", CultureInfo.InvariantCulture));
        }
        var others = Trials.Where(r => r.Choice != fair).GroupBy(r => r.Choice).ToList();
        if (others.Count > 0) yield return "Change in profit per day on Hard against \"" + fair + "\", at a few addresses from best to worst:";
        var reference = Trials.Where(r => r.Choice == fair).ToDictionary(r => (r.ShopType, r.At.PlaceId));
        foreach (var choice in others)
            yield return "  " + choice.Key + ": " + string.Join(", ", choice.GroupBy(r => r.ShopType).Select(g => g.Key + " " + F(g.Average(r => r.Hard - reference[(r.ShopType, r.At.PlaceId)].Hard))));
        yield return Warnings.Count + " warnings:";
        foreach (var w in Warnings) yield return "  [" + w.Kind + "] " + w.ShopType + ": " + w.Text;
    }
}
