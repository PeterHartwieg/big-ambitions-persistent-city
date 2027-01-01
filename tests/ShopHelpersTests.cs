using System;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ShopHelpersTests
{
    private static ShopOffer Item(string id, int cents, double fit = 1) => new(id, Money.FromCents(cents), Money.FromCents(cents), 1000, fit: fit);

    [Fact]
    public void ALargeShopNeedsMoreHelpersAndTrainingCounts()
    {
        Assert.Equal(0, ShopHelpers.Coverage(0, 75));
        Assert.Equal(1, ShopHelpers.Coverage(ShopHelpers.Work(100), 75));
        Assert.Equal(.25, ShopHelpers.Coverage(ShopHelpers.Work(100), 1000));
        Assert.Equal(1, ShopHelpers.Coverage(6 * ShopHelpers.Work(100), 1000));
        Assert.True(ShopHelpers.Work(0) > 0 && ShopHelpers.Work(80) > ShopHelpers.Work(20));
    }

    [Fact]
    public void HelpedCustomersBuyMoreAndDearerThings()
    {
        var clothes = ShoppingRules.For(ShoppingRules.Clothing)!;
        var rack = new[] { Item("shirt", 5500), Item("suit", 12200) };
        (double Items, double Each) Sales(double help)
        {
            var lines = Enumerable.Range(0, 4000).SelectMany(n => ShoppingRules.Basket(clothes, rack, "p" + n, 0, false, Money.FromCents(1000000), 1, 7, null, 1, help)).ToList();
            return (lines.Count, lines.Average(l => l.Price.Units));
        }
        var alone = Sales(0); var helped = Sales(1);
        Assert.InRange(helped.Items / alone.Items, 1.1, 1.8);
        Assert.InRange(helped.Each / alone.Each, 1.01, 1.2);
    }

    [Fact]
    public void HardlyAnyonePicksUpAPhoneWithTheGroceries()
    {
        var groceries = ShoppingRules.For(ShoppingRules.Supermarket)!;
        var shelf = new[] { Item("bread", 800), Item("milk", 600), Item("soda", 300), Item("phone", 79900, .025), Item("gift", 1800, .025) };
        var lines = Enumerable.Range(0, 4000).SelectMany(n => ShoppingRules.Basket(groceries, shelf, "p" + n, 0, false, Money.FromCents(1000000), 1, 7)).ToList();
        Assert.True(lines.Count(l => l.ItemId == "phone") < lines.Count / 5000.0 + 3);
        Assert.True(lines.Count(l => l.ItemId == "gift") > lines.Count(l => l.ItemId == "phone"));
    }
}
