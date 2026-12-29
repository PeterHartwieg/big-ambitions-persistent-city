using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class CoffeeRunTests
{
    private const string Coffee = "ba:itemname_cupofcoffee", Tea = "ba:itemname_cupoftea", Soda = "ba:itemname_sodacan", IceCream = "ba:itemname_icecream";
    private static CitizenState Person(int i) => new() { Identity = new CitizenIdentity { Id = "person:" + i } };
    private static List<FoodDecisionOffer> Menu(params string[] items) => items.Select(i => new FoodDecisionOffer { ProductId = i }).ToList();

    [Fact]
    public void TheDayRunsFromBreakfastToDinnerWithCoffeeBetween()
    {
        var kinds = new List<MealKind> { MealKind.Breakfast };
        while (kinds.Count < MealRhythm.KindsPerDay) kinds.Add(MealRhythm.Next(kinds[^1]));
        Assert.Equal(new[] { MealKind.Breakfast, MealKind.Coffee, MealKind.Lunch, MealKind.Break, MealKind.Dinner }, kinds);
        Assert.Equal(MealKind.Breakfast, MealRhythm.Next(MealKind.Dinner));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, kinds.Select(MealRhythm.Order));
    }

    [Fact]
    public void ResidentsWantAMorningCupOnAboutOneDayInSixAndHabitsDiffer()
    {
        var days = Enumerable.Range(0, 400).Select(i => Enumerable.Range(0, 50).Count(d => CoffeeRuns.Wants(Person(i), 7, d, MealKind.Coffee))).ToArray();
        Assert.InRange(days.Average() / 50, .15, .21);
        Assert.True(days.Max() > 15 && days.Min() < 3);
    }

    [Fact]
    public void ACoffeeRunNeverBuysASodaAndPrefersACoffeeShopMenu()
    {
        Assert.Equal(0, CoffeeRuns.Fit(Soda, false)); Assert.Equal(0, CoffeeRuns.Fit(Soda, true)); Assert.Equal(0, CoffeeRuns.Fit(FoodProducts.Burger, false));
        Assert.True(CoffeeRuns.Fit(Coffee, false) > CoffeeRuns.Fit(IceCream, false));
        Assert.True(CoffeeRuns.Fit(IceCream, true) > CoffeeRuns.Fit(Coffee, true));
        Assert.Equal(1, CoffeeRuns.Focus(Menu(Coffee, Tea, FoodProducts.Croissant)), 6);
        Assert.True(CoffeeRuns.Focus(Menu(Coffee, FoodProducts.Burger, FoodProducts.HotDog)) < .5);
    }

    [Fact]
    public void APastryGoesWithACoffeeOnACoffeeRun()
    {
        int With(MealKind kind) => Enumerable.Range(0, 1000).Sum(i => FoodMealExtras.Plan(7, "p" + i, 1, kind, "shop", new FoodTicketLine(Coffee, Money.FromCents(390)),
            new[] { new FoodExtraOffer(FoodProducts.Croissant, Money.FromCents(720), 10, 2) }, Money.FromCents(5000)).Extras.Count);
        Assert.Equal(0, With(MealKind.Lunch));
        Assert.InRange(With(MealKind.Coffee), 300, 400);
    }
}
