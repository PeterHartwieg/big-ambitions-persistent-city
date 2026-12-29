using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class MenuFocusTests
{
    private const string Pizza = "ba:itemname_pizza", Salad = "ba:itemname_salad", Soda = "ba:itemname_sodacan", Fries = "ba:itemname_frenchfries";
    private const string Restaurant = "ba:businesstype_fastfoodrestaurant", Supermarket = "ba:businesstype_supermarket";
    private static FoodDecisionOffer[] Menu(params string[] products) => products.Select(p => new FoodDecisionOffer { ProductId = p }).ToArray();
    private static double Fan(string type, params string[] menu) => MenuFocus.Devotion(Cuisine.Italian, Pizza, 2, Menu(menu), type);

    [Fact]
    public void ADishIsTrustedLessAtAShopThatMostlySellsOtherFood()
    {
        double Trust(string product, int band, params string[] menu) => MenuFocus.Trust(product, Menu(menu), band, Restaurant);
        const string Coffee = "ba:itemname_cupofcoffee", Tea = "ba:itemname_cupoftea", Soda = "ba:itemname_sodacan";
        Assert.Equal(1, Trust(Pizza, 4, Pizza, Soda, Coffee));
        Assert.InRange(Trust(Pizza, 2, Pizza, Salad), .7, .8);
        Assert.True(Trust(Pizza, 4, Pizza, Salad) < Trust(Pizza, 0, Pizza, Salad));
        Assert.True(Trust(Pizza, 2, Pizza, Coffee, Tea) < 1);
        Assert.Equal(1, Trust(FoodProducts.Croissant, 2, FoodProducts.Croissant, Coffee, Tea));
        Assert.Equal(1, Trust(Coffee, 2, Pizza, Coffee, Tea));
        Assert.Equal(1, MenuFocus.Trust(Pizza, Menu(Pizza, Salad), 4, "ba:businesstype_supermarket"));
    }

    [Fact]
    public void EveryFurtherKindOfFoodSlowsTheKitchen()
    {
        Assert.Equal(1, MenuFocus.Pace(new[] { FoodProducts.Burger, FoodProducts.HotDog, "ba:itemname_frenchfries" }, null));
        Assert.Equal(1 / 1.15, MenuFocus.Pace(new[] { FoodProducts.Burger, Pizza }, null), 6);
        Assert.Equal(1 / 1.3, MenuFocus.Pace(new[] { FoodProducts.Burger, Pizza, Salad }, Restaurant), 6);
        Assert.Equal(31, ShopQuality.PacedCapacity(40, 70, new[] { FoodProducts.Burger, Pizza, Salad }, Restaurant));
        Assert.Equal(40, ShopQuality.PacedCapacity(40, 70, new[] { FoodProducts.Burger, Pizza, Salad }, Supermarket));
    }

    [Fact]
    public void FansLikeAFocusedMenuMostAndSidesDrinksAndUnknownDishesDoNotDiluteIt()
    {
        Assert.Equal(1, Fan(Restaurant, Pizza));
        Assert.Equal(1, Fan(Restaurant, Pizza, Fries, Soda, "mod:pasta"));
        Assert.InRange(Fan(Restaurant, Pizza, Salad), .1, .9);
        Assert.Equal(0, Fan(Restaurant, Pizza, Salad, FoodProducts.Burger, FoodProducts.HotDog, FoodProducts.Croissant));
        Assert.Equal(0, Fan(Supermarket, Pizza));
        Assert.Equal(0, MenuFocus.Devotion(Cuisine.Italian, Pizza, 1, Menu(Pizza), Restaurant));
        Assert.Equal(0, MenuFocus.Devotion(Cuisine.None, Pizza, 4, Menu(Pizza), Restaurant));
        Assert.Equal(0, MenuFocus.Devotion(Cuisine.Italian, Salad, 4, Menu(Pizza, Salad), Restaurant));
    }

    [Fact]
    public void ALongerMenuHelpsLessWithEveryDishAndMostForPeopleWithoutAFavourite()
    {
        double Total(Cuisine favourite, int dishes, string type) => dishes * MenuFocus.Breadth(favourite, Menu(Enumerable.Range(0, dishes).Select(i => "mod:dish" + i).ToArray()), MealKind.Dinner, true, type);
        Assert.True(Total(Cuisine.American, 8, Restaurant) > Total(Cuisine.American, 4, Restaurant));
        Assert.True(Total(Cuisine.American, 60, Restaurant) < 5 * Total(Cuisine.American, 4, Restaurant));
        Assert.True(Total(Cuisine.None, 12, Restaurant) > Total(Cuisine.American, 12, Restaurant));
        Assert.True(Total(Cuisine.American, 12, Supermarket) > Total(Cuisine.None, 12, Restaurant));
        Assert.Equal(4, Total(Cuisine.American, 4, Restaurant));
        Assert.Equal(1, Total(Cuisine.American, 1, Restaurant));
        Assert.Equal(1, Total(Cuisine.None, 1, Restaurant));
    }

    [Fact]
    public void FavouritesAreStableAndVaried()
    {
        var all = Enumerable.Range(0, 4000).Select(i => MenuFocus.Favourite(9, "r" + i)).ToArray();
        Assert.Equal(all, Enumerable.Range(0, 4000).Select(i => MenuFocus.Favourite(9, "r" + i)));
        Assert.Equal(6, all.Distinct().Count());
        Assert.InRange(all.Count(c => c == Cuisine.None), 1050, 1350);
    }

    [Fact]
    public void BurgerFansPreferTheBurgerPlaceAndPeopleWithoutAFavouriteDoNot()
    {
        (int Focused, int Mixed) Count(bool fans)
        {
            int focused = 0, mixed = 0;
            for (int seed = 0; seed < 900; seed++)
            {
                var favourite = MenuFocus.Favourite(seed, "r");
                if (favourite != (fans ? Cuisine.American : Cuisine.None)) continue;
                var (city, _, _) = HeldPolicyExecutionTests.Ready(seed, HeldPolicyExecutionTests.Policy(null, Pizza, Salad, FoodProducts.Burger, FoodProducts.HotDog),
                    new[] { FoodProducts.Burger, FoodProducts.HotDog }, new[] { FoodProducts.Burger, Pizza, Salad });
                var meal = city.State.Food!.Residents.Single();
                for (int i = 0; i < 64 && string.IsNullOrEmpty(meal.ProductId); i++) city.AdvanceTo(meal.DesiredAt, 1);
                if (meal.PlaceId == "s0") focused++; else if (meal.PlaceId == "s1") mixed++;
            }
            return (focused, mixed);
        }
        var fan = Count(true); var casual = Count(false);
        Assert.True(fan.Focused > 1.4 * fan.Mixed, fan + " " + casual);
        Assert.True(casual.Mixed > casual.Focused, fan + " " + casual);
    }
}
