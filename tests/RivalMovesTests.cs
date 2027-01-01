using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RivalMovesTests
{
    private const string Near = "address:near:1:shop", Far = "address:far:1:shop", Own = "address:own:1:shop";
    private static readonly RivalShop[] Rivals = { new(Near, ShoppingRules.Clothing, false, new Position(50, 0, 0)), new(Far, ShoppingRules.Clothing, false, new Position(6000, 0, 0)) };
    private static Position? Where(string id) => new Position(0, 0, 0);

    private static List<(int Day, RivalMove Move)> Trade(RivalMoves moves, int from, int days, int own, int near, string type = ShoppingRules.Clothing)
    {
        var seen = new List<(int, RivalMove)>();
        for (int day = from; day < from + days; day++)
        {
            for (int n = 0; n < own; n++) moves.Sold(Own, type);
            for (int n = 0; n < near; n++) { moves.Kept(Near); moves.Kept(Far); }
            seen.AddRange(moves.Advance(day + 1, 1, Rivals, Where).Select(m => (day + 1, m)));
        }
        return seen;
    }

    private static RivalMoves Started() { var moves = new RivalMoves(); moves.Advance(0, 1, Rivals, Where); return moves; }

    [Fact]
    public void ARivalThatLosesItsCustomersRespondsAfterSomeDaysAndStepByStep()
    {
        var moves = Started();
        int delay = RivalMoves.DelayDays(Near, 1);
        Assert.InRange(delay, 3, 5);
        var seen = Trade(moves, 0, 30, 60, 10);
        Assert.Equal(new[] { delay, 2 * delay, 3 * delay }, seen.Select(s => s.Day));
        Assert.All(seen, s => Assert.Equal(Near, s.Move.PlaceId));
        Assert.Equal(RivalMoves.MaximumLevel, moves.Level(Near));
        Assert.Equal(0, moves.Level(Far));
        Assert.True(moves.PriceFactor(Near, 1) < 1 || moves.ExtraService(Near, 1) > 0);
    }

    [Fact]
    public void ItReturnsToNormalWhenItsCustomersComeBack()
    {
        var moves = Started();
        Trade(moves, 0, 20, 60, 10);
        Assert.Contains(Trade(moves, 20, 30, 2, 60), s => s.Move.To == 0);
        Assert.Equal(0, moves.Count);
    }

    [Fact]
    public void AFairShareOfTheCustomersOrAnotherKindOfShopProvokesNobody()
    {
        Assert.Empty(Trade(Started(), 0, 30, 20, 30));
        Assert.Empty(Trade(Started(), 0, 30, 60, 10, ShoppingRules.Books));
        Assert.Empty(Trade(Started(), 0, 30, 3, 0));
    }

    [Fact]
    public void RivalsDifferInHowTheyRespond()
        => Assert.Equal(3, Enumerable.Range(0, 60).Select(n => RivalMoves.Style("r" + n, 1)).Distinct().Count());

    [Fact]
    public void ResponsesAreSavedWithTheCity()
    {
        var moves = Started();
        Trade(moves, 0, 11, 60, 10);
        moves.Sold(Own, ShoppingRules.Clothing); moves.Kept(Near);
        var state = CurrentSchemaOnlyTests.City();
        Assert.DoesNotContain("RivalMoves", SaveCodec.Write(state));
        state.RivalMoves = moves;
        var read = SaveCodec.Read(SaveCodec.Write(state)).State!;
        Assert.Equal(moves.ToWire(), read.RivalMoves.ToWire());
        Assert.Equal(moves.Level(Near), read.RivalMoves.Level(Near));
        Assert.Throws<FormatException>(() => RivalMoves.FromWire("1|5|a,9,0,1;;"));
    }

    [Fact]
    public void ACheaperRivalShowsItsLowerPricesToTheResidents()
    {
        string id = Enumerable.Range(0, 99).Select(n => "address:r:" + n + ":shop").First(i => RivalMoves.Style(i, 1) == RivalStyle.Prices);
        var moves = RivalMoves.FromWire("1|5|" + Uri.EscapeDataString(id) + ",2,0,7000;;");
        var rival = new FoodAlternativeObservation("b", id, "Street", 1, 0, "ba:businesstype_coffeeshop", "o", FoodAlternativeKind.Rival, true, true, false, 50, 0,
            new[] { new FoodAdvertisedOffer(FoodProducts.Croissant, Money.FromCents(1000)) }, Array.Empty<FoodAdvertisedHours>());
        Assert.Equal(Money.FromCents(940), moves.Apply(rival, 1)!.Offers[0].Price);
        Assert.Same(moves.Apply(rival, 1), moves.Apply(rival, 1));
        var dearer = new FoodAlternativeObservation("b", id, "Street", 1, 0, "ba:businesstype_coffeeshop", "o", FoodAlternativeKind.Rival, true, true, false, 50, 0,
            new[] { new FoodAdvertisedOffer(FoodProducts.Croissant, Money.FromCents(2000)) }, Array.Empty<FoodAdvertisedHours>());
        Assert.Equal(Money.FromCents(1880), moves.Apply(dearer, 1)!.Offers[0].Price);
        var place = new Place { Id = id, Kind = PlaceKind.Shop, BusinessType = ShoppingRules.Books };
        Assert.Equal(.94, new ShoppingMarket(new[] { place }, null, 80, 1, moves, 1).Find(id)!.Ratio, 9);
    }

    [Fact]
    public void RivalsAreFollowedWithoutTheShoppingRulesAndForgottenWhenSwitchedOff()
    {
        var (state, food) = WorkplaceCapacityTests.Fresh(3, 5150);
        var city = new CitySimulator(state, new FreshCityTraceTests.Walk()) { RivalsRespond = true };
        city.AttachFoodMarket(food);
        double at = Math.Ceiling(state.Minute) + 90;
        while (!city.AdvanceTo(at, 128).CaughtUp) { }
        Assert.DoesNotContain("1|-1", city.State.RivalMoves.ToWire());
        city.RivalsRespond = false;
        while (!city.AdvanceTo(at + 5, 128).CaughtUp) { }
        Assert.Contains("1|-1", city.State.RivalMoves.ToWire());
    }

    [Fact]
    public void EveryDayCountsWhenManyDaysPassInOneAdvance()
    {
        var (state, food) = WorkplaceCapacityTests.Fresh(3, 5150);
        var city = new CitySimulator(state, new FreshCityTraceTests.Walk()) { RivalsRespond = true };
        city.AttachFoodMarket(food);
        double until = Math.Ceiling(state.Minute) + 3 * 1440;
        Assert.True(city.AdvanceTo(until, int.MaxValue).CaughtUp);
        Assert.StartsWith("1|" + DayPlanner.PlanDay(until), city.State.RivalMoves.ToWire());
    }

    [Theory]
    [InlineData("address:x:1:leisure", PlaceKind.Leisure, true)]
    [InlineData("address:x:1:shop", PlaceKind.Shop, false)]
    [InlineData("address:x:2:shop", PlaceKind.Shop, true)]
    public void AGymThatIsAlsoListedAsAShopRespondsOnce(string id, PlaceKind kind, bool responds)
        => Assert.Equal(responds, LeisureVenues.Sells(new Place { Id = id, Kind = kind, BusinessType = ShoppingRules.Gym }, ShoppingRules.For(ShoppingRules.Gym)!, new HashSet<string> { "address:x:1:leisure" }));

    [Fact]
    public void TheSettingShipsOn() => Assert.True(new PrototypeSettings().RivalsRespondEnabled);
}
