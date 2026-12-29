using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ConnectedShopsTests
{
    private class Market : IPurchaseMarket, IShopOffers
    {
        internal readonly HashSet<string> Connected = new(StringComparer.Ordinal), Native = new(StringComparer.Ordinal);
        internal ShopOffer[] Goods = { new("a", Money.FromCents(600), Money.FromCents(600), 20) };
        public bool Serves(string venueId) => Connected.Contains(venueId);
        public IReadOnlyList<string> Venues => new List<string>(Connected);
        public IDictionary<string, string> Receipts { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public void Guarded(Action unit) => unit();
        public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason) { refusal = PurchaseRefusal.VenueNotReady; reason = ""; return null; }
        public IReadOnlyList<ShopOffer> Offers(string venueId) => Goods;
        public int ServicePercent(string venueId) => 50;
        public double Load(string venueId) => 0;
        public int Seats(string venueId) => 100;
        public virtual double AdStrength(string venueId) => 0;
        public bool LeftToGame(string venueId) => Native.Contains(venueId);
    }

    private sealed class AdMarket : Market
    {
        internal double Ad;
        public override double AdStrength(string venueId) => venueId == "far" ? Ad : 0;
    }

    private static Place Shop(string id, string type) => new()
    { Id = id, Name = id, Kind = PlaceKind.Shop, BusinessType = type, District = "d", Position = new(0, 0, 0), Capacity = 10, OpenMinute = 0, CloseMinute = 1440 };

    private static string Key(string shop, long minute) => new PurchaseRequest("p" + minute, shop, PurchaseIntention.Need("n"), Money.Zero, minute).Key;

    [Fact]
    public void EveryCustomerTypeIsConnectedThroughItsOwnKindOfCheckout()
    {
        PurchaseFamily Family(string type) => type switch
        {
            ShoppingRules.Hairdresser => PurchaseFamily.Hairdresser, ShoppingRules.Gym => PurchaseFamily.Gym, ShoppingRules.Nightclub => PurchaseFamily.Nightclub,
            ShoppingRules.Cinema or ShoppingRules.Theater => PurchaseFamily.CinemaTheater, _ => PurchaseFamily.SelfService,
        };
        foreach (var profile in ShoppingRules.Profiles)
            foreach (PurchaseFamily family in Enum.GetValues(typeof(PurchaseFamily)))
                Assert.Equal(family == Family(profile.Type), ConnectedShops.Connects(profile.Type, family));
        Assert.False(ConnectedShops.Connects(null, PurchaseFamily.SelfService));
    }

    [Fact]
    public void AHaircutIsTheReasonToComeAndShampooOnlyAnExtra()
    {
        var hair = ShoppingRules.For(ShoppingRules.Hairdresser)!;
        double fit = ConnectedShops.Fit(PurchaseFamily.Hairdresser, 1);
        var menu = new[] { new ShopOffer("cut", Money.FromCents(8000), Money.FromCents(8000), 1), new ShopOffer("wash", Money.FromCents(6000), Money.FromCents(6000), 1), Item("bottle", 1900, fit) };
        for (int n = 0; n < 300; n++)
        {
            var basket = ShoppingRules.Basket(hair, menu, "p" + n, 0, false, Money.FromCents(1000000), 1, 7);
            if (basket.Count > 0) Assert.NotEqual("bottle", basket[0].ItemId);
        }
        Assert.Equal(1, ConnectedShops.Fit(PurchaseFamily.CinemaTheater, 1));
    }

    [Fact]
    public void AnHourBelongsToTheGameOrToTheCityButNeverToBoth()
    {
        var hours = new ShopHours();
        Assert.True(hours.CityHas("s", 10));
        Assert.True(hours.PlayerSeen("s", 11));
        Assert.False(hours.PlayerSeen("s", 11));
        Assert.False(hours.CityHas("s", 11));
        Assert.True(hours.CityHas("s", 10) && hours.CityHas("s", 12) && hours.CityHas("other", 11));
        Assert.True(hours.PlayerSeen("s", 12));
        Assert.False(hours.CityHas("s", 11) || hours.CityHas("s", 12));
        Assert.True(hours.CityHas("s", 13));
    }

    [Fact]
    public void AGymInAFormerShopTakesVisitorsUnlessTheBuildingHasItsOwnLeisurePlace()
    {
        var gym = Shop("address:a:1:shop", ShoppingRules.Gym);
        var twin = Shop("address:b:2:shop", ShoppingRules.Gym);
        var leisure = Shop("address:b:2:leisure", ShoppingRules.Gym); leisure.Kind = PlaceKind.Leisure;
        var work = Shop("address:a:1:work", ShoppingRules.Gym); work.Kind = PlaceKind.Work;
        var view = new ShoppingMarket(new[] { gym, twin, leisure, work }, null, 80, 1);
        Assert.NotNull(view.Find(gym.Id));
        Assert.Null(view.Find(twin.Id));
        Assert.NotNull(view.Find(leisure.Id));
        Assert.Null(view.Find(work.Id));
    }

    [Fact]
    public void LoadComesFromLastHoursReceiptsAndOldReceiptsAreDropped()
    {
        var hours = new ShopHours();
        var receipts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Key("s", 9 * 60 + 1)] = "paid|1|x", [Key("s", 9 * 60 + 2)] = "paid|1|x", [Key("s", 8 * 60)] = "paid|1|x", [Key("s", 7 * 60)] = "paid|1|x",
            [Key("s", 7 * 60 + 1)] = "uncertain|x", ["unrelated"] = "kept",
        };
        Assert.Equal(.5, hours.Load("s", 10, receipts, 4));
        Assert.False(receipts.ContainsKey(Key("s", 7 * 60)));
        Assert.True(receipts.ContainsKey(Key("s", 8 * 60)) && receipts.ContainsKey(Key("s", 7 * 60 + 1)) && receipts.ContainsKey("unrelated"));
        hours.SawCapacity("s", 2);
        hours.SawCapacity("s", 0);
        Assert.Equal(1, hours.Load("s", 10, receipts, 4));
        Assert.Equal(0, hours.Load("other", 10, receipts, 4));
    }

    [Fact]
    public void ResidentsSkipOwnedShopsTheGameStillRunsAndShopsThatCannotSell()
    {
        var market = new Market();
        market.Connected.Add("own"); market.Native.Add("salon");
        var places = new[] { Shop("own", ShoppingRules.Supermarket), Shop("salon", ShoppingRules.Hairdresser), Shop("rival", ShoppingRules.Hairdresser) };
        var view = new ShoppingMarket(places, market, 80, 1);
        Assert.True(view.Find("own")!.Served);
        Assert.Null(view.Find("salon"));
        Assert.False(view.Find("rival")!.Served);
        market.Goods = Array.Empty<ShopOffer>();
        Assert.Null(new ShoppingMarket(places, market, 80, 1).Find("own"));
    }

    private static ShopOffer Item(string id, int cents, double fit = 1, double ratio = 1)
        => new(id, Money.FromCents((long)(cents * ratio)), Money.FromCents(cents), 100, fit: fit);

    [Fact]
    public void PeopleComeForThePhoneAndSometimesAddASoda()
    {
        var phones = ShoppingRules.For(ShoppingRules.Electronics)!;
        var shelf = new[] { Item("phone", 79900), Item("soda", 300, .75), Item("odd", 100, .025) };
        int sodas = 0, empty = 0;
        for (int n = 0; n < 1000; n++)
        {
            var basket = ShoppingRules.Basket(phones, shelf, "p" + n, 0, false, Money.FromCents(1000000), 1, 7);
            if (basket.Count == 0) { empty++; continue; }
            Assert.Equal("phone", basket[0].ItemId);
            Assert.InRange(basket.Count, 1, 2);
            if (basket.Count == 2 && basket[1].ItemId == "soda") sodas++;
        }
        Assert.InRange(empty, 400, 600);
        Assert.InRange(sodas, 40, 110);
        Assert.Empty(ShoppingRules.Basket(phones, new[] { Item("soda", 300, .75) }, "p", 0, false, Money.FromCents(1000000), 1, 7));
    }

    [Fact]
    public void ClothingStoresCountAsLuxuryOnlyWithADearRange()
    {
        bool Luxury(string type, params ShopOffer[] goods)
        {
            var market = new Market { Goods = goods }; market.Connected.Add("own");
            return new ShoppingMarket(new[] { Shop("own", type) }, market, 80, 1).Find("own")!.Luxury;
        }
        Assert.True(Luxury(ShoppingRules.Clothing, Item("fine", 12200)));
        Assert.False(Luxury(ShoppingRules.Clothing, Item("fine", 12200), Item("plain", 5500)));
        Assert.False(Luxury(ShoppingRules.Clothing, Item("plain", 5500), Item("diamond", 127000, .15)));
        Assert.False(Luxury(ShoppingRules.Electronics, Item("phone", 99900)));
    }

    [Fact]
    public void OfficeClientsLeaveWhenTheFeeIsHighAndLawFirmsLoseFewer()
    {
        double Share(string fee, int percent) => OfficeClients.Share(fee, Money.FromCents(160L * percent), Money.FromCents(16000));
        const string design = "ba:itemname_hourlygraphicdesignerfee";
        Assert.Equal(1, Share(design, 100));
        Assert.InRange(Share(design, 300), 0, .05);
        Assert.InRange(Share(design, 80), 1.05, 1.3);
        Assert.True(Share(OfficeClients.LawyerFee, 150) > Share(design, 150));
        Assert.Equal(1, OfficeClients.Share(design, Money.FromCents(100), Money.Zero));
    }

    [Fact]
    public void TheWeakestSideOfAShopCountsMost()
    {
        Assert.Equal(70, ShopQuality.Rating(70, 70, 70));
        Assert.True(ShopQuality.Rating(100, 100, 10) < ShopQuality.Rating(70, 70, 70));
        Assert.Equal(52, ShopQuality.Rating(90, 60, 30));
        Assert.Equal(100, ShopQuality.Rating(200, 200, 200));
    }

    [Fact]
    public void PickyPeopleRefuseABadlyRatedShop()
    {
        int Refusing(double rating) => Enumerable.Range(0, 2000).Count(i => ShopQuality.Avoids("p" + i, rating, 7));
        Assert.Equal(0, Refusing(50));
        Assert.InRange(Refusing(40), 540, 760);
        Assert.InRange(Refusing(20), 1420, 1620);
        Assert.InRange(Refusing(0), 1730, 1870);
        Assert.All(Enumerable.Range(0, 200).Where(i => ShopQuality.Avoids("p" + i, 40, 7)), i => Assert.True(ShopQuality.Avoids("p" + i, 20, 7)));
    }

    [Fact]
    public void UntrainedStaffServeFewerCustomers()
    {
        Assert.Equal(40, ShopQuality.PacedCapacity(40, 70, new[] { FoodProducts.Burger }, null));
        Assert.Equal(30, ShopQuality.PacedCapacity(40, 20, new[] { FoodProducts.Burger }, null));
        Assert.Equal(45, ShopQuality.PacedCapacity(40, 95, new[] { FoodProducts.Burger }, null));
        Assert.Equal(0, ShopQuality.PacedCapacity(0, 70, new[] { FoodProducts.Burger }, null));
        Assert.Equal(1, ShopQuality.PacedCapacity(1, 0, new[] { FoodProducts.Burger }, null));
    }

    [Fact]
    public void DemandingDistrictsExpectMoreOfAShop()
    {
        var demands = new[] { new KeyValuePair<string, double>("music", 1), new KeyValuePair<string, double>("toilet", .5) };
        int Count(double district, string name) => Enumerable.Range(0, 2000).Count(order => ShopQuality.Expects(demands, district, "shop", 30, order, 0).Contains(name));
        Assert.InRange(Count(.8, "music"), 1500, 1700);
        Assert.InRange(Count(.8, "toilet"), 700, 900);
        Assert.InRange(Count(.2, "music"), 330, 470);
        Assert.Equal(0, Count(0, "music"));
    }

    [Fact]
    public void AdsBringCustomersFromFurtherAway()
    {
        var market = new AdMarket(); market.Connected.Add("near"); market.Connected.Add("far");
        Place At(string id, float x) => new() { Id = id, Name = id, Kind = PlaceKind.Shop, BusinessType = ShoppingRules.Clothing, District = "d", Position = new(x, 0, 0), Capacity = 10, OpenMinute = 0, CloseMinute = 1440 };
        int Far(double ad)
        {
            market.Ad = ad;
            var shops = new ShoppingMarket(new[] { At("near", 0), At("far", 600) }, market, 80, 1);
            return Enumerable.Range(0, 1000).Count(i => shops.Choose(ShoppingRules.For(ShoppingRules.Clothing)!, new Position(0, 0, 0), 5000, 1, "", "p" + i, 1, 1, _ => true)!.Place.Id == "far");
        }
        int quiet = Far(0), small = Far(.25), large = Far(.9);
        Assert.True(quiet > 0 && small > quiet * 1.1 && large > small * 1.3, quiet + " " + small + " " + large);
    }
}
