using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.BalanceHarness;
using PersistentCity.Core;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class HolidayTests
{
    private const int Seed = 7, Friday = 4, HolidayDay = 4;
    private static readonly Lazy<Dictionary<string, Dictionary<string, double>>> Sales = new(RunCities);

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "config", "persistent-city.json"))) at = at.Parent!;
        return at.FullName;
    }

    private static Dictionary<string, Dictionary<string, double>> RunCities()
    {
        var config = BalanceConfig.Read(Path.Combine(Root(), "config", "persistent-city.json"));
        var spec = new SyntheticSpec { Homes = 30, Workplaces = 40, SpreadMetres = 700, Stations = 5, Areas = true, NonFoodShopsPerType = 2, NonFoodRivalsPerType = 1 };
        var on = new SortedDictionary<string, JToken>(StringComparer.Ordinal)
        {
            ["VisitorAreas"] = JObject.Parse("{\"ba:neighborhood_midtown\":{\"Commuters\":300,\"Tourists\":400},\"ba:neighborhood_thehamptons\":{\"Commuters\":0,\"Tourists\":30}}"),
        };
        var results = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        System.Threading.Tasks.Parallel.ForEach(HolidayRules.All.Select(h => h.Id).Append(""), id =>
        {
            var plan = new Plan { Days = 1, WarmupDays = HolidayDay - 2, Seeds = new() { 0, 1, 2 }, Variants = { new Variant { Name = "on", Config = on } } };
            if (id.Length > 0) plan.Holidays.Add(HolidayDay, id);
            var runs = BalanceSweep.Run(BalanceCity.Create(spec), config, plan, 3).Single(r => r.Name == "on").Runs;
            var numbers = runs.SelectMany(r => r.NonFood.Keys).Distinct(StringComparer.Ordinal)
                .ToDictionary(t => t, t => runs.Average(r => r.NonFood.TryGetValue(t, out var g) ? g.RevenuePerDay + g.RivalRevenuePerDay : 0), StringComparer.Ordinal);
            foreach (string metric in new[] { "TouristsPerDay", "CommutersPerDay", "MealsOutPerResidentWeek" }) numbers.Add(metric, runs.Average(r => r.Metrics[metric]));
            lock (results) results.Add(id, numbers);
        });
        return results;
    }

    private static double Times(Holiday holiday, string what) => Sales.Value[holiday.Id].GetValueOrDefault(what) / Math.Max(1, Sales.Value[""].GetValueOrDefault(what));

    private static CitizenState Person(int number, string home = "", string work = "") => new()
    { Identity = new CitizenIdentity { Id = "p" + number, Name = "P", District = "d", Age = 35 }, HomeId = home, DayPlaceId = work };

    private static Place Site(string id, PlaceKind kind, string type) => new()
    { Id = id, Name = id, Kind = kind, BusinessType = type, District = "d", Position = new(0, 0, 0), Capacity = 10, OpenMinute = 480, CloseMinute = 1200 };

    [Fact]
    public void ThreeHolidaysComeOnceEveryYear()
    {
        var calendar = new HolidayCalendar(60);
        Assert.Equal(new[] { 8, 31, 54 }, HolidayRules.All.Select(h => calendar.DayIn(h, 0)));
        foreach (int length in new[] { 30, 60, 90, 365 })
            for (int year = 0; year < 7; year++)
            {
                var other = new HolidayCalendar(length);
                var days = HolidayRules.All.Select(h => other.DayIn(h, year)).ToArray();
                Assert.Equal(3, days.Distinct().Count());
                for (int i = 0; i < 3; i++) Assert.Same(HolidayRules.All[i], other.On(days[i]));
                Assert.Equal(Friday, DayPlanner.Weekday(days[2]));
            }
        Assert.Equal(21, Enumerable.Range(1, 420).Count(day => calendar.On(day) != null));
        Assert.Equal((HolidayRules.Independence, 31), calendar.Next(9)!.Value);
    }

    [Fact]
    public void OfficesCloseAndShopsKeepTheirStaff()
    {
        Assert.True(HolidayRules.Closes(Site("bank", PlaceKind.Work, "ba:businesstype_bank")));
        Assert.True(HolidayRules.Closes(Site("firm", PlaceKind.Work, "")));
        Assert.False(HolidayRules.Closes(Site("shop", PlaceKind.Shop, ShoppingRules.Gifts)));
        var places = new[] { Site("home", PlaceKind.Home, ""), Site("bank", PlaceKind.Work, "ba:businesstype_bank"), Site("shop", PlaceKind.Shop, ShoppingRules.Gifts) };
        var index = places.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var clerk = Person(1, "home", "bank"); var seller = Person(2, "home", "shop");
        int day = Enumerable.Range(8, 7).First(d => !DayPlanner.DayOff(clerk, d, index) && !DayPlanner.DayOff(seller, d, index));
        var calendar = new HolidayCalendar(new Dictionary<int, Holiday> { [day] = HolidayRules.BlackFriday });
        foreach (var place in places) place.Holidays = calendar;
        Assert.True(DayPlanner.DayOff(clerk, day, index));
        Assert.False(DayPlanner.DayOff(seller, day, index));
        Assert.DoesNotContain(DailyRoutine.Intervals(index["bank"], day * 1440.0), i => i.From >= day * 1440.0 && i.From < (day + 1) * 1440.0);
        Assert.NotEmpty(DailyRoutine.Intervals(index["shop"], day * 1440.0));
    }

    [Fact]
    public void EveryHolidayBringsTouristsAndKeepsOfficeWorkersAway()
    {
        foreach (var holiday in HolidayRules.All)
        {
            Assert.InRange(Times(holiday, "TouristsPerDay"), 1.2, 2.2);
            Assert.InRange(Times(holiday, "CommutersPerDay"), .1, .9);
            Assert.True(Times(holiday, "MealsOutPerResidentWeek") > 1, holiday.Id);
        }
    }

    [Fact]
    public void EachHolidaySellsItsOwnTheme()
    {
        Assert.True(Times(HolidayRules.Valentines, ShoppingRules.Florist) > 2);
        Assert.True(Times(HolidayRules.BlackFriday, ShoppingRules.Electronics) > 2 && Times(HolidayRules.BlackFriday, ShoppingRules.Clothing) > 2);
        Assert.True(Times(HolidayRules.Independence, ShoppingRules.Supermarket) > 1.4);
        Assert.True(Times(HolidayRules.Independence, ShoppingRules.Supermarket) > Times(HolidayRules.BlackFriday, ShoppingRules.Supermarket));
        Assert.True(Times(HolidayRules.Valentines, ShoppingRules.Florist) > Times(HolidayRules.BlackFriday, ShoppingRules.Florist));
        Assert.True(Times(HolidayRules.BlackFriday, ShoppingRules.Electronics) > Times(HolidayRules.Valentines, ShoppingRules.Electronics));
    }

    [Fact]
    public void BargainHuntersMindPricesMoreAndCouplesLess()
    {
        var clothing = ShoppingRules.For(ShoppingRules.Clothing)!;
        double usual = ShoppingRules.PriceCare(clothing, 0, false);
        Assert.True(ShoppingRules.PriceCare(clothing, 0, false, HolidayRules.BlackFriday) > usual);
        Assert.True(ShoppingRules.PriceCare(clothing, 0, false, HolidayRules.Valentines) < usual);
        Assert.True(HolidayRules.Independence.Favour("ba:itemname_hotdog") > 1);
        Assert.Equal(1, HolidayRules.BlackFriday.Favour("ba:itemname_hotdog"));
    }

    [Fact]
    public void LeisureVenuesOpenAsOnASundayUnlessThePlayerRunsThem()
    {
        const int tuesday = 9;
        OpeningWindow Window(int day, int from, int to) => new() { Day = day, FromMinute = from, ToMinute = to };
        var theater = Site("theater", PlaceKind.Leisure, ShoppingRules.Theater);
        theater.WeeklyHours = new() { Window(1, 1140, 1320), Window(6, 0, 120), Window(6, 720, 1380) };
        var shop = Site("shop", PlaceKind.Shop, ShoppingRules.Gifts);
        shop.WeeklyHours = theater.WeeklyHours;
        double noon = tuesday * 1440.0 + 780;
        Assert.Null(DailyRoutine.NextClose(theater, noon));
        foreach (var place in new[] { theater, shop })
        { place.OpeningCache = null; place.Holidays = new HolidayCalendar(new Dictionary<int, Holiday> { [tuesday] = HolidayRules.Independence }); }
        Assert.Equal(tuesday * 1440.0 + 1380, DailyRoutine.NextClose(theater, noon));
        Assert.Null(DailyRoutine.NextClose(theater, tuesday * 1440.0 + 60));
        Assert.Null(DailyRoutine.NextClose(theater, noon + 1440));
        Assert.Null(DailyRoutine.NextClose(shop, noon));
        var allDay = Site("allday", PlaceKind.Leisure, ShoppingRules.Cinema);
        allDay.WeeklyHours = new() { Window(6, 0, 1440) };
        allDay.Holidays = theater.Holidays;
        Assert.Equal((tuesday + 1) * 1440.0, DailyRoutine.NextClose(allDay, noon));
        theater.OwnersHours = true; theater.OpeningCache = null;
        Assert.Null(DailyRoutine.NextClose(theater, noon));
    }

    [Fact]
    public void ShowsOutsideTheThemeSellAsOnASunday()
    {
        foreach (var holiday in new[] { HolidayRules.Independence, HolidayRules.BlackFriday })
            foreach (string type in new[] { ShoppingRules.Cinema, ShoppingRules.Theater, ShoppingRules.Gym })
            {
                Assert.False(holiday.Themed(type));
                Assert.Equal(HolidayRules.SundayTouristPercent, holiday.TouristPercent * holiday.DemandFor(type), 6);
            }
        Assert.Equal(HolidayRules.SundayTouristPercent, new PrototypeSettings().TouristWeekendPercent);
        Assert.True(HolidayRules.Valentines.Themed(ShoppingRules.Theater));
        var busy = new HolidayCalendar(60, 160).On(31)!;
        Assert.Equal(160, busy.TouristPercent * busy.DemandFor(ShoppingRules.Cinema), 6);
        Assert.Equal(HolidayRules.Independence.DemandFor(ShoppingRules.Liquor), busy.DemandFor(ShoppingRules.Liquor));
    }

    [Fact]
    public void ResidentsBuyMoreOfTheThemeOnly()
    {
        int Buyers(string type) => Enumerable.Range(0, 5000).Count(n => HolidayRules.Wants(HolidayRules.Valentines, ShoppingRules.For(type)!, Person(n), 0, 8, Seed));
        Assert.True(Buyers(ShoppingRules.Florist) > 100);
        Assert.Equal(0, Buyers(ShoppingRules.Electronics));
    }

    [Fact]
    public void OfficesHaveHardlyAnyClients() => Assert.InRange(HolidayRules.OfficeClientShare, 0, .05);

    [Fact]
    public void TheHolidayIsAnnouncedAWeekAndADayAheadAndOnTheMorning()
    {
        var calendar = new HolidayCalendar(60);
        var seen = new List<(double, string)>();
        for (int minute = 1440; minute < 61 * 1440; minute += 10)
            if (HolidayNews.Between(calendar, minute, minute + 10) is { } notice) seen.Add((minute + 10, notice.Key));
        Assert.Equal(9, seen.Count);
        Assert.Contains((31 * 1440 + 420, "persistentcity_holiday_independence_today"), seen);
        Assert.Contains((24 * 1440 + 540, "persistentcity_holiday_independence_week"), seen);
        Assert.Contains((30 * 1440 + 1080, "persistentcity_holiday_independence_tomorrow"), seen);
        Assert.EndsWith("_today", HolidayNews.Between(calendar, 20 * 1440, 31 * 1440 + 800)!.Value.Key);
        using var words = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "Runtime", "Localization", "en.json")));
        foreach (var holiday in HolidayRules.All)
            foreach (int ahead in new[] { 0, 1, 7 })
            {
                var notice = new HolidayNotice(holiday, ahead);
                Assert.Equal(HolidayNews.English(notice), words.RootElement.GetProperty(notice.Key).GetString());
            }
    }

    [Fact]
    public void HolidaysAreOnByDefault()
    {
        Assert.True(new PrototypeSettings().HolidaysEnabled);
        Assert.True((bool)JObject.Parse(File.ReadAllText(Path.Combine(Root(), "config", "persistent-city.json")))["HolidaysEnabled"]!);
    }
}
