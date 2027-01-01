using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

public sealed record GameDifficulty(string Name, int StartingCash, int TaxPercent, double GoodsCost, double Wages, double Interest)
{
    public static readonly IReadOnlyList<GameDifficulty> All = new[]
    {
        new GameDifficulty("hard", 4200, 30, 1.3, 1, 1.3), new GameDifficulty("normal", 10000, 5, .7, .7, .7), new GameDifficulty("easy", 15000, 2, .7, .5, .7),
    };
    public static GameDifficulty Find(string name) => All.FirstOrDefault(d => d.Name == name)
        ?? throw new HarnessInputException("unknown difficulty " + name + "; use one of " + string.Join(", ", All.Select(d => d.Name)));
}

public sealed record ShopType(string Name, bool Food, string[] Menu, int SetupDollars, int FurniturePerRegister)
{
    public string Id => "ba:businesstype_" + Name;
    public static readonly IReadOnlyList<ShopType> All = new[]
    {
        new ShopType("fastfoodrestaurant", true, new[] { "burger", "hotdog", "sodacan" }, 6900, 6), new ShopType("coffeeshop", true, new[] { "cupofcoffee", "cupoftea", "croissant", "donut", "cupcake" }, 3700, 7),
        new ShopType("giftshop", false, Array.Empty<string>(), 2900, 8), new ShopType("florist", false, Array.Empty<string>(), 2800, 6), new ShopType("clothingstore", false, Array.Empty<string>(), 3500, 15),
        new ShopType("electronicsstore", false, Array.Empty<string>(), 4800, 20), new ShopType("jewelrystore", false, Array.Empty<string>(), 10500, 6), new ShopType("bookstore", false, Array.Empty<string>(), 3100, 9),
        new ShopType("liquorstore", false, Array.Empty<string>(), 5100, 13), new ShopType("supermarket", false, Array.Empty<string>(), 9000, 9), new ShopType("fruitandvegetablestore", false, Array.Empty<string>(), 3000, 15),
    };
    public static ShopType Find(string name) => All.FirstOrDefault(t => t.Name == name)
        ?? throw new HarnessInputException("no full costs are known for the shop type " + name + "; use one of " + string.Join(", ", All.Select(t => t.Name)));
}

public static class BalanceEconomy
{
    public const int CashierHourly = 16, CleanerHourly = 12, CustomersPerRegister = 30, FirstLoanDollars = 15500;
    public const double ExtraRegisterShare = .7, DecorPerSquareMetre = 40, DepositDays = 62.84, BaseInterestPercent = 20, LoanYears = 2, DaysPerYear = 60;

    private static readonly Dictionary<string, (double Cost, double Price)> Products = new(StringComparer.Ordinal)
    {
        ["burger"] = (4.75, 12.5), ["hotdog"] = (4.45, 11.65), ["frenchfries"] = (2.22, 6.25), ["pizza"] = (8, 22), ["salad"] = (4.9, 13), ["kabob"] = (5.2, 14), ["icecream"] = (4.33, 11.5), ["sodacan"] = (.5, 3),
        ["energydrink"] = (.9, 3.9), ["cupofcoffee"] = (.9, 3.9), ["cupoftea"] = (.9, 3.9), ["croissant"] = (2.91, 7.2), ["donut"] = (1.52, 3.8), ["cupcake"] = (2.1, 5.2),
        ["freshfood"] = (2.5, 8), ["frozenfood"] = (1.1, 6), ["apple"] = (.32, 2.89), ["banana"] = (.26, 2.35), ["carrot"] = (.28, 2.24), ["lettuce"] = (.28, 2.12), ["pear"] = (.29, 2.62), ["tomato"] = (.29, 2.56),
        ["bottleofwine"] = (5.8, 21), ["beer"] = (2, 12), ["whisky"] = (8, 26), ["cigar"] = (3.6, 12), ["cigarette"] = (3.2, 10),
        ["classiccheapmaleclothing"] = (24, 55), ["classiccheapfemaleclothing"] = (24, 55), ["classicexpensivemaleclothing"] = (41, 122), ["classicexpensivefemaleclothing"] = (41, 122), ["modernexpensivemaleclothing"] = (45, 127), ["modernexpensivefemaleclothing"] = (45, 127),
        ["smartphone1"] = (350, 799), ["smartphone2"] = (450, 999), ["smartwatch1"] = (250, 399), ["smartwatch2"] = (150, 324), ["earbuds01"] = (79, 159), ["headphones01"] = (200, 349),
        ["cheapjewelry"] = (91, 160), ["expensivejewelry"] = (768, 1270), ["cheapgift"] = (5, 18), ["expensivegift"] = (7, 32), ["umbrella"] = (7, 24), ["cheapflower"] = (6, 25), ["expensiveflower"] = (10, 40),
        ["novel"] = (11.5, 28), ["youngnovel"] = (5.5, 14), ["motivationalbook"] = (10, 25), ["technicalmanual"] = (18, 44), ["picturebook"] = (2.5, 6), ["limitededitionbook"] = (45, 90),
    };
    private static readonly Dictionary<string, (int Dollars, int Metres)> Campaigns = new(StringComparer.Ordinal)
    {
        ["small internet"] = (100, 20), ["medium internet"] = (250, 40), ["large internet"] = (500, 60), ["small billboard"] = (500, 100), ["medium billboard"] = (2500, 250), ["large billboard"] = (6000, 600),
    };

    public static string Item(string name) => "ba:itemname_" + name;
    public static readonly IReadOnlyDictionary<string, int> NormalPricesCents = Products.ToDictionary(p => Item(p.Key), p => (int)Math.Round(p.Value.Price * 100), StringComparer.Ordinal);
    private static (double Cost, double Price) Product(string item) => Products.TryGetValue(item.StartsWith("ba:itemname_", StringComparison.Ordinal) ? item["ba:itemname_".Length..] : item, out var found) ? found
        : throw new HarnessInputException("no goods cost is known for " + item);
    public static double UnitCost(string item) => Product(item).Cost * GoodsCosts.Multiplier(Item(item.StartsWith("ba:itemname_", StringComparison.Ordinal) ? item["ba:itemname_".Length..] : item));
    public static int NormalCents(string item) => (int)Math.Round(Product(item).Price * 100);

    public static double Rent(Building at) => Math.Ceiling(ShopRent.Daily(at.Footfall, at.SquareMetres));
    public static IReadOnlyList<ShopType> Departments(ShopType type, Choice choice) => choice.Departments.Select(ShopType.Find).Where(d => d != type).Distinct().Prepend(type).ToList();
    public static ShopSpace Space(ShopType type, Building at, Choice choice)
    {
        var departments = Departments(type, choice);
        double registers = (double)choice.Registers / departments.Count;
        int shelves = departments.Count == 1 ? choice.Registers * (type.FurniturePerRegister - 1)
            : departments.Sum(d => (int)Math.Ceiling(Math.Max(GoodsCatalogue.Shop(d.Id, 0, false).Items.Count, registers * (d.FurniturePerRegister - 1))));
        return ShopSpace.For(type.Id, at.SquareMetres, choice.Registers + shelves + choice.FreeExtras.Count + choice.Helpers, choice.Registers, choice.Registers * CustomersPerRegister)!;
    }
    public static double Setup(ShopType type, Building at, Choice choice)
    {
        var departments = Departments(type, choice);
        double registers = (double)choice.Registers / departments.Count;
        return departments.Sum(d => d.SetupDollars * (1 + (registers - 1) * ExtraRegisterShare)) + Math.Max(0, (choice.InteriorPercent ?? choice.ServicePercent) - 50) / 50.0 * DecorPerSquareMetre * at.SquareMetres;
    }
    public static double Deposit(double rent) => Math.Round(rent * DepositDays / 10) * 10;
    public static double Hourly(int atSkillZero, double skill) => atSkillZero * (1 + Math.Pow(1.05, Math.Clamp(skill, 0, 100)) / 100);

    public static (int Dollars, int Percent) Ads(IEnumerable<string> campaigns, int squareMetres)
    {
        int dollars = 0, metres = 0;
        foreach (string name in campaigns)
        {
            if (!Campaigns.TryGetValue(name, out var campaign)) throw new HarnessInputException("unknown campaign " + name + "; use one of " + string.Join(", ", Campaigns.Keys));
            dollars += campaign.Dollars; metres += campaign.Metres;
        }
        return (dollars, (int)Math.Round(100 * Math.Min(1, (double)metres / squareMetres)));
    }

    public static double LoanPayment(double amount, GameDifficulty difficulty) => amount <= 0 ? 0
        : Math.Floor(amount * BaseInterestPercent * difficulty.Interest / 100 / DaysPerYear) + Math.Max(5, Math.Floor(amount / (DaysPerYear * LoanYears)));

    public static double FixedCosts(Building at, Choice choice, GameDifficulty difficulty)
    {
        int open = choice.Close - choice.Open;
        double staffed = Math.Max(0, open * choice.Registers - Math.Min(choice.OwnerHours, open)) + open * choice.Helpers;
        return Rent(at) + Ads(choice.Campaigns, at.SquareMetres).Dollars
            + difficulty.Wages * (staffed * Hourly(CashierHourly, choice.ServicePercent) + choice.CleanerHours * Hourly(CleanerHourly, 50));
    }

    public static ProfitResult Profit(ShopType type, Building at, Choice choice, GameDifficulty difficulty, IReadOnlyList<DaySales> days, double loan)
    {
        double fixedCosts = FixedCosts(at, choice, difficulty), treats = choice.FreeExtras.Sum(UnitCost);
        double Goods(DaySales d) => d.Units.Sum(u => u.Value * UnitCost(u.Key)) + d.Customers * treats;
        var daily = days.Select(d => d.Revenue - Goods(d) * difficulty.GoodsCost - fixedCosts).ToArray();
        double before = daily.Average(), goods = days.Average(Goods) * difficulty.GoodsCost;
        double deposit = Deposit(Rent(at)), setup = Setup(type, at, choice), payment = LoanPayment(loan, difficulty);
        double cash = difficulty.StartingCash + loan - deposit - setup - Math.Ceiling(3 * goods), lowest = cash, earned = 0;
        int? broke = cash < 0 ? 0 : null, paidBack = null;
        for (int day = 1; day <= DaysPerYear; day++)
        {
            double profit = daily[(day - 1) % daily.Length] - Math.Max(0, before) * difficulty.TaxPercent / 100;
            cash += profit - payment; earned += profit;
            lowest = Math.Min(lowest, cash);
            if (cash < 0) broke ??= day;
            if (earned >= setup) paidBack ??= day;
        }
        return new ProfitResult(difficulty.Name, days.Average(d => d.Revenue), goods, fixedCosts, before, before - Math.Max(0, before) * difficulty.TaxPercent / 100, deposit + setup, lowest, broke, paidBack);
    }
}

public sealed record Building(string PlaceId, string Address, string District, int SquareMetres, int Traffic, double Footfall);
public sealed record DaySales(long Customers, long BusiestHour, double Revenue, IReadOnlyDictionary<string, long> Units)
{
    public static readonly DaySales None = new(0, 0, 0, new Dictionary<string, long>());
}
public sealed record ProfitResult(string Difficulty, double Revenue, double Goods, double FixedCosts, double ProfitBeforeTax, double Profit, double Investment, double LowestCash, int? OutOfMoneyDay, int? PaidBackDay);
