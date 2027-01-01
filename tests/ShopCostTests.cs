using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ShopCostTests
{
    private const string FastFood = "ba:businesstype_fastfoodrestaurant";
    private static Place At(string id, PlaceKind kind, double x, int capacity, string district = "ba:neighborhood_midtown")
        => new() { Id = id, Kind = kind, Position = new Position(x, 0, 0), Capacity = capacity, District = district };

    private static List<Place> Street() => new()
    {
        At("home", PlaceKind.Home, 0, 100), At("office", PlaceKind.Work, 50, 200),
        At("address:a:1:shop", PlaceKind.Shop, 20, 1), At("address:a:2:shop", PlaceKind.Shop, 600, 1), At("address:a:3:shop", PlaceKind.Shop, 3000, 1),
    };

    [Fact]
    public void RentFollowsThePeopleAroundAnAddress()
    {
        var rent = new ShopRent(Street(), null);
        double near = rent.Footfall("address:a:1:shop")!.Value, middle = rent.Footfall("address:a:2:shop")!.Value, far = rent.Footfall("address:a:3:shop")!.Value;
        Assert.Equal(1, middle, 9);
        Assert.True(near > 2 && far < .01);
        Assert.Equal(100, rent.Daily("address:a:2:shop", 75)!.Value, 9);
        Assert.InRange(rent.Daily("address:a:3:shop", 75)!.Value, 30, 31);
        Assert.Null(rent.Daily("address:a:4:shop", 75));
        Assert.Null(rent.Daily("address:a:1:shop", 0));
    }

    [Fact]
    public void TouristsRaiseTheRentOfTheirArea()
    {
        var places = Street();
        places.Add(At("address:b:1:shop", PlaceKind.Shop, 3000, 1, "ba:neighborhood_uptown"));
        var areas = new VisitorAreas(new[] { new VisitorArea("ba:neighborhood_uptown", 0, 500) });
        Assert.True(new ShopRent(places, areas).Footfall("address:b:1:shop") > 10 * new ShopRent(places, null).Footfall("address:b:1:shop"));
    }

    [Fact]
    public void ACityWithoutPeopleKeepsTheGamesRent()
    {
        Assert.Equal(0, new ShopRent(Street().Where(p => p.Kind == PlaceKind.Shop), null).Shops);
        Assert.Equal(0, new ShopRent(Array.Empty<Place>(), null).Shops);
    }

    [Fact]
    public void ALargeShopPaysMoreInTotalAndLessPerSquareMetre()
    {
        Assert.InRange(ShopRent.Daily(1, 1000) / ShopRent.Daily(1, 75), 3, 1000 / 75.0 * .5);
        Assert.True(ShopRent.Daily(2, 75) > 1.9 * ShopRent.Daily(1, 75));
    }

    private static ShopSpace Kitchen(double metres, int registers) => ShopSpace.For(FastFood, metres, 6 * registers, registers, 30 * registers)!;

    [Fact]
    public void ASmallShopFitsTwoOrThreeRegistersAndALargeOneMany()
    {
        int Best(double metres) => Enumerable.Range(1, 60).OrderByDescending(r => Kitchen(metres, r).CustomersPerHour).ThenBy(r => r).First();
        Assert.InRange(Best(75), 2, 3);
        Assert.InRange(Best(225), 6, 9);
        Assert.InRange(Best(1000), 25, 40);
        Assert.Equal(1, Kitchen(75, 1).Comfort);
        Assert.True(Kitchen(75, 4).CustomersPerHour < Kitchen(75, 2).CustomersPerHour);
        Assert.InRange(Kitchen(75, 4).Comfort, ShopSpace.CrampedRating, .9);
    }

    [Fact]
    public void AnOverfilledShopStillServesSomeoneAndShowsHaveNoSuchLimit()
    {
        Assert.True(ShopSpace.For(FastFood, 75, 500, 20, 600)!.CustomersPerHour > 0);
        Assert.Null(ShopSpace.For(ShoppingRules.Cinema, 75, 500, 20, 600));
        Assert.Null(ShopSpace.For(FastFood, 75, 0, 0, 0));
    }

    [Fact]
    public void OnlyTheGoodsThatEarnedTooMuchCostMore()
    {
        Assert.Equal(1, GoodsCosts.Multiplier("ba:itemname_burger"));
        Assert.Equal(1, GoodsCosts.Multiplier("mod:freshfood"));
        Assert.Equal(1, GoodsCosts.Multiplier(null));
        Assert.True(GoodsCosts.Multiplier("ba:itemname_freshfood") > 2 && GoodsCosts.Multiplier("ba:itemname_smartphone1") > 1);
    }
}
