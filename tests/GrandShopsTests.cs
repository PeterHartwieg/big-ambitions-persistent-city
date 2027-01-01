using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class GrandShopsTests
{
    private const string Wine = "ba:itemname_bottleofwine", Coffee = "ba:itemname_cupofcoffee", Cigar = "ba:itemname_cigar";

    private sealed class Store : IPurchaseMarket, IShopOffers, IGrandShops
    {
        internal readonly List<string> All = new();
        internal readonly Dictionary<string, ShopOffer[]> Departments = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, ShopSetting> Settings = new(StringComparer.Ordinal);
        internal readonly List<PurchaseRequest> Sold = new();
        internal ShopOffer[] Main = { Item("bread", 800), Item("milk", 600), Item("soda", 300) };
        public bool Serves(string venueId) => All.Contains(venueId);
        public IReadOnlyList<string> Venues => All;
        public IDictionary<string, string> Receipts { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public void Guarded(Action unit) => unit();
        public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason)
        {
            refusal = PurchaseRefusal.None; reason = ""; Sold.Add(request);
            return new NeedPurchaseTests.Native { Family = PurchaseFamily.SelfService, Basket = request.Basket! };
        }
        public IReadOnlyList<ShopOffer> Offers(string venueId) => Main;
        public IReadOnlyList<ShopOffer> Department(string venueId, string type) => Departments.TryGetValue(type, out var found) ? found : Array.Empty<ShopOffer>();
        public ShopSetting Setting(string venueId) => Settings.TryGetValue(venueId, out var found) ? found : default;
        public IReadOnlyList<FreeExtra> GivenOut { get; set; } = Array.Empty<FreeExtra>();
        public int ServicePercent(string venueId) => 80;
        public double Load(string venueId) => 0;
        public int Seats(string venueId) => 1000;
        public double AdStrength(string venueId) => 0;
        public bool LeftToGame(string venueId) => false;
    }

    private static ShopOffer Item(string id, int cents) => new(id, Money.FromCents(cents), Money.FromCents(cents), 100000);
    private static ShopOffer[] Gifts(int count) => Enumerable.Range(0, count).Select(n => Item("gift" + n, 2000)).ToArray();
    private static Place Shop(string id, string type, double x = 0) => new()
    { Id = id, Name = id, Kind = PlaceKind.Shop, BusinessType = type, District = "d", Position = new(x, 0, 0), Capacity = 10, OpenMinute = 0, CloseMinute = 1440 };
    private static CitizenIdentity Person(string id, int age = 40) => new() { Id = id, Age = age };
    private static ShopSetting Room(int interior, int fitting, int wanted, params FreeExtra[] extras) => new(interior, fitting, wanted, extras);

    [Fact]
    public void AShopOnlyCountsAsADepartmentStoreWithEnoughOfTheOtherGoods()
    {
        var store = new Store(); store.All.Add("big");
        var places = new[] { Shop("big", ShoppingRules.Supermarket) };
        store.Departments[ShoppingRules.Gifts] = Gifts(2);
        Assert.Single(new ShoppingMarket(places, store, 80, 1).Store("big"));
        store.Departments[ShoppingRules.Gifts] = Gifts(3);
        var views = new ShoppingMarket(places, store, 80, 1).Store("big");
        Assert.Equal(new[] { ShoppingRules.Supermarket, ShoppingRules.Gifts }, views.Select(v => v.Profile.Type));
        Assert.Equal(new[] { false, true }, views.Select(v => v.Department));
    }

    [Fact]
    public void AFullDepartmentStaysOpenWhenTheMainGoodsAreSoldOut()
    {
        var store = new Store { Main = Array.Empty<ShopOffer>() }; store.All.Add("big");
        var places = new[] { Shop("big", ShoppingRules.Supermarket) };
        var empty = new ShoppingMarket(places, store, 80, 1);
        Assert.Empty(empty.Store("big")); Assert.Null(empty.Find("big"));
        store.Departments[ShoppingRules.Gifts] = Gifts(3);
        var market = new ShoppingMarket(places, store, 80, 1);
        Assert.Equal(ShoppingRules.Gifts, Assert.Single(market.Store("big")).Profile.Type);
        Assert.True(market.Sells(ShoppingRules.Gifts) && !market.Sells(ShoppingRules.Supermarket));
    }

    [Theory]
    [InlineData(Wine, false)]
    [InlineData(Cigar, false)]
    [InlineData(Coffee, true)]
    public void ChildrenAreGivenNoAlcoholOrTobacco(string item, bool child)
    { Assert.Equal(child, FreeExtras.Allowed(item, false)); Assert.True(FreeExtras.Allowed(item, true)); }

    [Fact]
    public void SomePeopleShopForGiftsInADepartmentStoreAndOthersWantAGiftShop()
    {
        var store = new Store(); store.All.Add("big");
        store.Departments[ShoppingRules.Gifts] = Gifts(3);
        var market = new ShoppingMarket(new[] { Shop("big", ShoppingRules.Supermarket), Shop("small", ShoppingRules.Gifts, 4000) }, store, 80, 1);
        var gifts = ShoppingRules.For(ShoppingRules.Gifts)!;
        int department = 0;
        for (int n = 0; n < 1000; n++)
        {
            string id = "p" + n;
            var chosen = market.Choose(gifts, new Position(0, 0, 0), 10000, 1, "", id, 1, 1, _ => true);
            if (!GrandShops.BuysInDepartments(gifts, id, 1)) Assert.NotEqual("big", chosen?.Place.Id);
            else if (chosen?.Place.Id == "big") department++;
        }
        Assert.InRange(department, 200, 350);
    }

    [Fact]
    public void InARunningCityOneVisitFillsOneBasketFromSeveralDepartments()
    {
        var (state, food) = WorkplaceCapacityTests.Fresh(3, 5150);
        var store = new Store();
        foreach (var place in state.Places.Where(p => p.Kind == PlaceKind.Shop)) { place.BusinessType = ShoppingRules.Supermarket; store.All.Add(place.Id); }
        store.Departments[ShoppingRules.Gifts] = Gifts(3);
        var city = new CitySimulator(state, new FreshCityTraceTests.Walk());
        city.AttachFoodMarket(food); city.AttachPurchases(store); city.AttachShoppingRules();
        var visits = new List<ShoppingVisit>(); city.ShoppingObserver = visits.Add;
        while (!city.AdvanceTo(3 * 1440, 128).CaughtUp) { }
        var mixed = store.Sold.Where(s => s.Basket!.Any(l => l.ItemId.StartsWith("gift", StringComparison.Ordinal)) && s.Basket!.Any(l => !l.ItemId.StartsWith("gift", StringComparison.Ordinal))).ToList();
        Assert.NotEmpty(mixed);
        var one = mixed[0];
        var both = visits.Where(v => v.PersonId == one.ResidentId && v.Minute == one.Minute && v.Bought).ToList();
        Assert.Equal(new[] { ShoppingRules.Gifts, ShoppingRules.Supermarket }, both.Select(v => v.Type).OrderBy(t => t, StringComparer.Ordinal));
        Assert.Equal(one.Basket!.Sum(l => l.Price.Units), both.Sum(v => v.Paid.Units));
    }

    [Fact]
    public void ABeautifulRoomyShopIsElegantAndACrampedOrPlainOneIsNot()
    {
        Assert.InRange(GrandShops.Elegance(Room(100, 320, 10)), .99, 1);
        Assert.True(GrandShops.Elegance(Room(95, 400, 60)) > GrandShops.Elegance(Room(95, 60, 60)));
        Assert.True(GrandShops.Elegance(Room(95, 60, 60)) > GrandShops.Elegance(Room(95, 30, 60)));
        Assert.True(GrandShops.Elegance(Room(20, 400, 60)) < 0);
        Assert.Equal(0, GrandShops.Elegance(Room(60, 0, 0)));
    }

    [Fact]
    public void OnlyShopsWithDearGoodsGainFromElegance()
    {
        var store = new Store { Main = new[] { Item("suit", 12200), Item("gown", 12200), Item("coat", 12700) } };
        store.All.Add("fine"); store.Settings["fine"] = Room(100, 400, 60);
        var places = new[] { Shop("fine", ShoppingRules.Clothing) };
        Assert.True(new ShoppingMarket(places, store, 80, 1).Find("fine")!.Elegance > .5);
        store.Main = new[] { Item("shirt", 5500), Item("skirt", 5500), Item("jeans", 5700) };
        Assert.Equal(0, new ShoppingMarket(places, store, 80, 1).Find("fine")!.Elegance);
    }

    [Fact]
    public void PeopleDifferInTheFreeExtrasTheyLike()
    {
        var coffee = new FreeExtra(Coffee, Money.FromCents(390));
        var wine = new FreeExtra(Wine, Money.FromCents(2100));
        var liking = Enumerable.Range(0, 1000).Select(n => FreeExtras.Appeal(coffee, Person("p" + n), null, 0, 1)).ToList();
        Assert.True(liking.Max() > 5 * liking.OrderBy(v => v).ElementAt(100));
        double Average(FreeExtra extra, double level) => Enumerable.Range(0, 1000).Average(n => FreeExtras.Appeal(extra, Person("p" + n), null, level, 1));
        Assert.True(Average(coffee, 1) < .7 * Average(coffee, -1));
        Assert.True(Average(wine, 1) > 2 * Average(coffee, 1));
        Assert.Equal(0, FreeExtras.Appeal(wine, Person("child", 12), null, 0, 1));
    }

    [Fact]
    public void AnyProductWorksAndHealthyPeoplePreferFruitToSweets()
    {
        Assert.True(FreeExtras.Appeal(new FreeExtra("some:other_mod_item", Money.FromCents(900)), Person("p"), null, 0, 1) > 0);
        var fit = new ResidentTraits { Bands = "2222222422" };
        double Average(string item) => Enumerable.Range(0, 500).Average(n => FreeExtras.Appeal(new FreeExtra(item, Money.FromCents(400)), Person("p" + n), fit, 0, 1));
        Assert.True(Average("ba:itemname_apple") > 1.5 * Average("ba:itemname_cottoncandy"));
    }

    [Fact]
    public void FreeTobaccoWinsSomeCustomersAndPutsOthersOff()
    {
        var cigar = new[] { new FreeExtra(Cigar, Money.FromCents(1200)) };
        var appeal = Enumerable.Range(0, 1000).Select(n => FreeExtras.Appeal(cigar, true, Person("p" + n), null, 0, 1)).ToList();
        Assert.InRange(appeal.Count(a => a > .5), 200, 400);
        Assert.InRange(appeal.Count(a => a < 0), 600, 800);
    }

    [Fact]
    public void EachFurtherExtraAddsLess()
    {
        var all = new[] { Coffee, Wine, "ba:itemname_cheapgift", "ba:itemname_cheapflower" }.Select(i => new FreeExtra(i, Money.FromCents(1500))).ToArray();
        double Average(int count) => Enumerable.Range(0, 1000).Average(n => FreeExtras.Appeal(all.Take(count).ToArray(), true, Person("p" + n), null, 0, 1));
        Assert.True(Average(2) > Average(1) && Average(4) > Average(2) && Average(4) - Average(3) < Average(2) - Average(1) && Average(4) <= 1);
    }

    [Fact]
    public void RegularsReturnMoreOftenToAShopWithFreeExtras()
    {
        var store = new Store(); store.All.Add("a"); store.All.Add("b");
        var places = new[] { Shop("a", ShoppingRules.Supermarket, 0), Shop("b", ShoppingRules.Supermarket, 1) };
        int Loyal()
        {
            var market = new ShoppingMarket(places, store, 80, 1);
            return Enumerable.Range(0, 2000).Count(n => market.Choose(ShoppingRules.For(ShoppingRules.Supermarket)!, new Position(0, 0, 0), 5000, 1, "a", "p" + n, 1, 1, _ => true, null, 0,
                new CitizenState { Identity = Person("p" + n) })?.Place.Id == "a");
        }
        int before = Loyal();
        store.Settings["a"] = Room(50, 0, 0, new FreeExtra(Coffee, Money.FromCents(390)), new FreeExtra("ba:itemname_cheapgift", Money.FromCents(1800)));
        Assert.True(Loyal() > before + 40);
    }

    [Fact]
    public void DepartmentsAddUpButRegistersStillLimitTheShop()
    {
        string? Department(string item) => item == "register" ? "" : item == "odd" ? null : item[..1];
        Assert.Equal(50, GrandShops.Capacity(new[] { ("register", 90), ("a1", 30), ("a2", 40), ("b1", 20), ("odd", 5) }, Department));
        Assert.Equal(45, GrandShops.Capacity(new[] { ("register", 45), ("a1", 30), ("b1", 20) }, Department));
        Assert.Equal(30, GrandShops.Capacity(new[] { ("register", 90), ("a1", 30), ("a2", 40) }, Department));
        Assert.Equal(90, GrandShops.Capacity(new[] { ("register", 90), ("odd", 5) }, Department));
    }
}
