using System;
using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ConnectedShopsTests
{
    private sealed class Market : IPurchaseMarket, IShopOffers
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
        public bool LeftToGame(string venueId) => Native.Contains(venueId);
    }

    private static Place Shop(string id, string type) => new()
    { Id = id, Name = id, Kind = PlaceKind.Shop, BusinessType = type, District = "d", Position = new(0, 0, 0), Capacity = 10, OpenMinute = 0, CloseMinute = 1440 };

    private static string Key(string shop, long minute) => new PurchaseRequest("p" + minute, shop, PurchaseIntention.Need("n"), Money.Zero, minute).Key;

    [Fact]
    public void OnlyGroceriesAndLiquorAreConnected()
    {
        foreach (var profile in ShoppingRules.Profiles)
            Assert.Equal(profile.Type is ShoppingRules.Supermarket or ShoppingRules.FruitAndVegetables or ShoppingRules.Liquor,
                ConnectedShops.Connects(profile.Type, PurchaseFamily.SelfService));
        Assert.False(ConnectedShops.Connects(ShoppingRules.Supermarket, PurchaseFamily.FullService));
        Assert.False(ConnectedShops.Connects(null, PurchaseFamily.SelfService));
    }

    [Fact]
    public void AnHourBelongsToTheGameOrToTheCityButNeverToBoth()
    {
        var hours = new ShopHours();
        Assert.False(hours.Holds("s", 10));
        Assert.True(hours.TakeHour("s", 10, false));
        Assert.True(hours.Holds("s", 10));
        Assert.False(hours.Holds("s", 11));
        Assert.False(hours.Holds("other", 10));
        Assert.False(hours.TakeHour("s", 11, true));
        Assert.False(hours.Holds("s", 11));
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
        market.Connected.Add("own"); market.Native.Add("clothes");
        var places = new[] { Shop("own", ShoppingRules.Supermarket), Shop("clothes", ShoppingRules.Clothing), Shop("rival", ShoppingRules.Clothing) };
        var view = new ShoppingMarket(places, market, 80, 1);
        Assert.True(view.Find("own")!.Served);
        Assert.Null(view.Find("clothes"));
        Assert.False(view.Find("rival")!.Served);
        market.Goods = Array.Empty<ShopOffer>();
        Assert.Null(new ShoppingMarket(places, market, 80, 1).Find("own"));
    }

    [Fact]
    public void ServiceIgnoresTheGamesOwnPriceRating()
    {
        Assert.Equal(60, ConnectedShops.ServicePercent(90, 60, 30));
        Assert.Equal(100, ConnectedShops.ServicePercent(200, 200, 200));
    }
}
