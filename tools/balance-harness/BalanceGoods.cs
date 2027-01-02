using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

public sealed class GoodsItem
{
    public string ItemId { get; set; } = "";
    public int PriceCents { get; set; }
    public int NormalPriceCents { get; set; }
    public bool Entry { get; set; }
    public string Department { get; set; } = "";
}

public sealed class GoodsSpec
{
    public string BusinessId { get; set; } = "";
    public string PlaceId { get; set; } = "";
    public string BusinessType { get; set; } = "";
    public bool Rival { get; set; }
    public bool FormerShop { get; set; }
    public int CustomersPerHour { get; set; } = 30;
    public int ServicePercent { get; set; } = 50;
    public int? CleanlinessPercent { get; set; }
    public int? InteriorPercent { get; set; }
    public double Comfort { get; set; } = 1;
    public int Fitting { get; set; }
    public int Wanted { get; set; }
    public double Help { get; set; }
    public List<GoodsItem> Extras { get; set; } = new();
    public int MarketingPercent { get; set; }
    public List<GoodsItem> Items { get; set; } = new();
    public List<HoursSpec> Hours { get; set; } = new();
    public GoodsSpec Copy() => JsonConvert.DeserializeObject<GoodsSpec>(JsonConvert.SerializeObject(this), CityFile.Strict)!;
}

public sealed class GoodsResult
{
    public double VisitsPerDay { get; set; }
    public double SalesPerDay { get; set; }
    public double ItemsPerDay { get; set; }
    public double RevenuePerDay { get; set; }
    public double RivalRevenuePerDay { get; set; }
    public double ResidentShare { get; set; }
    public double CommuterShare { get; set; }
    public double TouristShare { get; set; }
}

internal static class GoodsCatalogue
{
    private static readonly Dictionary<string, (string Item, int Cents)[]> Items = new(StringComparer.Ordinal)
    {
        [ShoppingRules.Supermarket] = new[] { ("freshfood", 800), ("frozenfood", 600), ("sodacan", 300), ("energydrink", 390), ("icecream", 1150) },
        [ShoppingRules.FruitAndVegetables] = new[] { ("apple", 289), ("banana", 235), ("carrot", 224), ("lettuce", 212), ("pear", 262), ("tomato", 256) },
        [ShoppingRules.Liquor] = new[] { ("bottleofwine", 2100), ("beer", 1200), ("whisky", 2600), ("cigar", 1200), ("cigarette", 1000) },
        [ShoppingRules.Clothing] = new[] { ("classiccheapmaleclothing", 5500), ("classiccheapfemaleclothing", 5500), ("classicexpensivemaleclothing", 12200), ("classicexpensivefemaleclothing", 12200) },
        [ShoppingRules.Electronics] = new[] { ("smartphone1", 79900), ("smartphone2", 99900), ("smartwatch1", 39900), ("smartwatch2", 32400), ("earbuds01", 15900), ("headphones01", 34900) },
        [ShoppingRules.Jewelry] = new[] { ("cheapjewelry", 16000), ("expensivejewelry", 127000) },
        [ShoppingRules.Gifts] = new[] { ("cheapgift", 1800), ("expensivegift", 3200), ("umbrella", 2400) },
        [ShoppingRules.Florist] = new[] { ("cheapflower", 2500), ("expensiveflower", 4000) },
        [ShoppingRules.Books] = new[] { ("novel", 2800), ("youngnovel", 1400), ("motivationalbook", 2500), ("technicalmanual", 4400), ("picturebook", 600), ("limitededitionbook", 9000) },
        [ShoppingRules.Hairdresser] = new[] { ("hairshampooingfee", 6000), ("hairchemicalfee", 15000), ("haircuttingfee", 8000), ("hairstylingfee", 10500) },
        [ShoppingRules.Cinema] = new[] { ("*cinematicket", 1600), ("sodacan", 300), ("slushi", 700), ("popcorn", 850), ("cottoncandy", 675) },
        [ShoppingRules.Theater] = new[] { ("*theaterticket", 8500), ("martini", 2000), ("whisky", 2600), ("cheeseplatter", 1500), ("popcorn", 850) },
        [ShoppingRules.Gym] = new[] { ("*gymcovercharge", 2000), ("energydrink", 390), ("sodacan", 300) },
        [ShoppingRules.Nightclub] = new[] { ("*nightclubweekdaycovercharge", 1500), ("beer", 1200), ("martini", 2000), ("margarita", 1600), ("whisky", 2600), ("coatcheckfee", 500) },
    };

    internal static GoodsSpec Shop(string type, int number, bool rival)
    {
        string name = (rival ? "z-other-" : "goods-") + type.Substring("ba:businesstype_".Length) + "-" + number.ToString(CultureInfo.InvariantCulture);
        int from = type == ShoppingRules.Nightclub ? 1260 : 480, to = type == ShoppingRules.Nightclub ? 1620 : ShoppingRules.For(type)!.Kind == PlaceKind.Leisure ? 1430 : 1320;
        return new GoodsSpec
        {
            BusinessId = name, PlaceId = "place-" + name, BusinessType = type, Rival = rival,
            Items = Items[type].Select(i => new GoodsItem { ItemId = "ba:itemname_" + i.Item.TrimStart('*'), Entry = i.Item[0] == '*', PriceCents = i.Cents, NormalPriceCents = i.Cents }).ToList(),
            Hours = Enumerable.Range(0, 7).SelectMany(d => to <= 1440 ? new[] { new HoursSpec { Day = d, From = from, To = to } }
                : new[] { new HoursSpec { Day = d, From = from, To = to - 1440 } }).ToList(),
        };
    }

    internal static List<GoodsSpec> Create(int own, int rivals) => ShoppingRules.Profiles
        .Where(p => Items.ContainsKey(p.Type))
        .SelectMany(p => Enumerable.Range(0, own).Select(n => Shop(p.Type, n, false)).Concat(Enumerable.Range(0, rivals).Select(n => Shop(p.Type, n, true)))).ToList();
}

internal sealed class GoodsMarket : IPurchaseMarket, IShopOffers, IGrandShops
{
    private sealed class Native : IPurchaseNative, IPurchaseQueue
    {
        private readonly GoodsMarket market; private readonly string venue;
        internal Native(GoodsMarket market, string venue, PurchaseFamily family, IReadOnlyList<PurchaseLine> basket, int served, int capacity, long minute)
        { this.market = market; this.venue = venue; Family = family; Basket = basket; ServedThisHour = served; CapacityThisHour = capacity; this.minute = minute; }
        private readonly long minute;
        private IReadOnlyList<PurchaseLine> sold = Array.Empty<PurchaseLine>();
        public double? WaitMinutes => Family == PurchaseFamily.CinemaTheater ? (double?)null : market.queues.Wait(venue, minute);
        public PurchaseFamily Family { get; }
        public IReadOnlyList<PurchaseLine> Basket { get; }
        public int ServedThisHour { get; }
        public int CapacityThisHour { get; }
        public int? NativeHourlyCount => null;
        public PurchaseNativeOutcome Sell(IReadOnlyList<PurchaseLine> lines) { sold = lines; return PurchaseNativeOutcome.Processed(lines); }
        public void Undo() => sold = Array.Empty<PurchaseLine>();
        public void Commit()
        {
            var key = ((int)(minute / 1440), venue);
            if (!market.Sales.TryGetValue(key, out var tally)) market.Sales[key] = tally = new BalanceMarket.Tally();
            tally.Meals++; tally.Items += sold.Count; tally.Hours[minute % 1440 / 60]++;
            foreach (var line in sold) { tally.RevenueUnits += line.Price.Units; tally.Count(line.ItemId); }
            if (WaitMinutes.HasValue) market.queues.Join(venue, minute, PurchaseContract.Guests(Basket), CapacityThisHour);
            market.served[venue] = market.served.TryGetValue(venue, out int count) ? count + PurchaseContract.Guests(Basket) : PurchaseContract.Guests(Basket);
        }
    }

    private const double UnrelatedFit = .025;
    private readonly Dictionary<string, (GoodsSpec Spec, ShopOffer[] Offers)> shops = new(StringComparer.Ordinal);
    private Dictionary<string, int> served = new(StringComparer.Ordinal), before = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> receipts = new(StringComparer.Ordinal);
    internal SortedDictionary<(int Day, string Venue), BalanceMarket.Tally> Sales { get; } = new();
    private readonly ShopQueues queues = new();
    private long hour = -1;

    internal GoodsMarket(IEnumerable<GoodsSpec> goods)
    {
        foreach (var shop in goods)
            if (!shop.Rival) shops.Add(shop.PlaceId, (shop, shop.Items.Select(i => new ShopOffer(i.ItemId, Money.FromCents(i.PriceCents), Money.FromCents(i.NormalPriceCents), int.MaxValue / 2, i.Entry, i.Department.Length == 0 ? 1 : UnrelatedFit)).ToArray()));
        Venues = shops.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }

    internal void Enter(long epoch)
    {
        long now = epoch / 60;
        if (now == hour) return;
        if (now / 24 != hour / 24) receipts.Clear();
        before = served; served = new(StringComparer.Ordinal); hour = now;
    }

    public IReadOnlyList<string> Venues { get; }
    public IDictionary<string, string> Receipts => receipts;
    public bool Serves(string venueId) => shops.ContainsKey(venueId);
    public void Guarded(Action unit) => unit();
    public IReadOnlyList<ShopOffer> Offers(string venueId) => shops[venueId].Offers;
    public IReadOnlyList<ShopOffer> Department(string venueId, string type) => shops[venueId].Spec.Items.Where(i => i.Department == type)
        .Select(i => new ShopOffer(i.ItemId, Money.FromCents(i.PriceCents), Money.FromCents(i.NormalPriceCents), int.MaxValue / 2, false, 1)).ToArray();
    public ShopSetting Setting(string venueId) => shops[venueId].Spec is var s ? new ShopSetting(s.InteriorPercent ?? s.ServicePercent, s.Fitting, s.Wanted, s.Extras.Select(e => new FreeExtra(e.ItemId, Money.FromCents(e.NormalPriceCents))).ToArray(), s.Help) : default;
    public IReadOnlyList<FreeExtra> GivenOut { get; private set; } = Array.Empty<FreeExtra>();
    public int Seats(string venueId) => shops[venueId].Spec.CustomersPerHour;
    public int ServicePercent(string venueId) => shops[venueId].Spec is var s ? (int)Math.Round(s.Comfort * ShopQuality.Rating(s.ServicePercent, s.CleanlinessPercent ?? s.ServicePercent, s.InteriorPercent ?? s.ServicePercent)) : 0;
    public double AdStrength(string venueId) => ShopQuality.AdStrength(shops[venueId].Spec.MarketingPercent);
    public bool LeftToGame(string venueId) => false;
    public double Load(string venueId) => before.TryGetValue(venueId, out int count) ? (double)count / Math.Max(1, shops[venueId].Spec.CustomersPerHour) : 0;
    public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason)
    {
        refusal = PurchaseRefusal.None; reason = "";
        var spec = shops[request.VenueId].Spec;
        GivenOut = Setting(request.VenueId).Extras.Where(e => FreeExtras.Allowed(e.Item, request.Adult)).ToArray();
        return new Native(this, request.VenueId, Family(spec.BusinessType), request.Basket ?? Array.Empty<PurchaseLine>(), served.TryGetValue(request.VenueId, out int count) ? count : 0, spec.CustomersPerHour, request.Minute);
    }

    private static PurchaseFamily Family(string type) => type switch
    {
        ShoppingRules.Hairdresser => PurchaseFamily.Hairdresser, ShoppingRules.Gym => PurchaseFamily.Gym, ShoppingRules.Nightclub => PurchaseFamily.Nightclub,
        ShoppingRules.Cinema or ShoppingRules.Theater => PurchaseFamily.CinemaTheater, _ => PurchaseFamily.SelfService,
    };
}

internal sealed class GoodsTally
{
    private sealed class Row { internal long Visits, Sales, Items, Own, Rival, Residents, Commuters, Tourists; }
    private readonly SortedDictionary<string, Row> rows = new(StringComparer.Ordinal), shops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> stops = new(StringComparer.Ordinal);
    private readonly int first, days;
    private readonly Dictionary<string, VisitorPattern> visitors = new(StringComparer.Ordinal);
    internal long Trips, Stops;

    internal GoodsTally(int first, int days) { this.first = first; this.days = days; }

    internal void Add(ShoppingVisit visit, CityState state)
    {
        int day = (int)(visit.Minute / 1440);
        if (day < first || day >= first + days) return;
        if (!rows.TryGetValue(visit.Type, out var row)) rows.Add(visit.Type, row = new Row());
        if (visit.Served)
        {
            if (!shops.TryGetValue(visit.VenueId, out var shop)) shops.Add(visit.VenueId, shop = new Row());
            row.Visits++; shop.Visits++;
            if (visit.Bought) { shop.Sales++; shop.Items += visit.Items; shop.Own += visit.Paid.Units; }
        }
        if (!visit.Bought) return;
        if (visit.Served) { row.Sales++; row.Items += visit.Items; row.Own += visit.Paid.Units; } else row.Rival += visit.Paid.Units;
        if (visitors.Count != state.Visitors.Count) { visitors.Clear(); foreach (var v in state.Visitors) visitors[v.Id] = v.Stay.Pattern; }
        if (!visitors.TryGetValue(visit.PersonId, out var pattern)) row.Residents += visit.Paid.Units;
        else if (pattern == VisitorPattern.DayVisit) row.Tourists += visit.Paid.Units; else row.Commuters += visit.Paid.Units;
        if (ShoppingRules.For(visit.Type)!.Kind != PlaceKind.Shop) return;
        string key = visit.PersonId + ":" + day.ToString(CultureInfo.InvariantCulture);
        if (!stops.TryGetValue(key, out var places)) { stops.Add(key, places = new HashSet<string>(StringComparer.Ordinal)); Trips++; }
        if (places.Add(visit.VenueId)) Stops++;
    }

    internal void Write(RunResult result)
    {
        double D(long units) => BalanceRun.Dollars(units) / days;
        long residents = 0, commuters = 0, tourists = 0, own = 0, rival = 0;
        foreach (var (place, row) in shops)
            result.NonFoodShops[place] = new GoodsResult { VisitsPerDay = (double)row.Visits / days, SalesPerDay = (double)row.Sales / days, ItemsPerDay = (double)row.Items / days, RevenuePerDay = D(row.Own) };
        foreach (var (type, row) in rows)
        {
            double all = Math.Max(1, row.Residents + row.Commuters + row.Tourists);
            result.NonFood[type] = new GoodsResult { VisitsPerDay = (double)row.Visits / days, SalesPerDay = (double)row.Sales / days, ItemsPerDay = (double)row.Items / days,
                RevenuePerDay = D(row.Own), RivalRevenuePerDay = D(row.Rival), ResidentShare = row.Residents / all, CommuterShare = row.Commuters / all, TouristShare = row.Tourists / all };
            residents += row.Residents; commuters += row.Commuters; tourists += row.Tourists; own += row.Own; rival += row.Rival;
        }
        var m = result.Metrics;
        m["NonFoodOwnRevenuePerDay"] = D(own); m["NonFoodRivalRevenuePerDay"] = D(rival);
        m["NonFoodResidentsPerDay"] = D(residents); m["NonFoodCommutersPerDay"] = D(commuters); m["NonFoodTouristsPerDay"] = D(tourists);
        m["StoresPerShoppingTrip"] = Trips == 0 ? 0 : (double)Stops / Trips;
    }
}
