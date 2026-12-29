using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class LightMealTests
{
    private const string Soda = "ba:itemname_sodacan", Apple = "ba:itemname_apple", Coffee = "ba:itemname_cupofcoffee";

    private static (int Soda, int Bought) Meals(params string[] menu)
    {
        int soda = 0, bought = 0;
        for (int seed = 0; seed < 150; seed++)
        {
            var (city, market, _) = HeldPolicyExecutionTests.Ready(seed, HeldPolicyExecutionTests.Policy(null, Soda, FoodProducts.Burger), menu);
            var meal = city.State.Food!.Residents.Single();
            for (int i = 0; i < 64 && string.IsNullOrEmpty(meal.ProductId); i++) city.AdvanceTo(meal.DesiredAt, 1);
            if (string.IsNullOrEmpty(meal.ProductId)) continue;
            bought++; if (meal.ProductId == Soda) soda++;
        }
        return (soda, bought);
    }

    [Fact]
    public void ASodaRarelyReplacesAMealWhereRealFoodIsSold()
    {
        var mixed = Meals(FoodProducts.Burger, Soda);
        Assert.InRange(mixed.Bought, 100, 150);
        Assert.InRange(mixed.Soda, 0, mixed.Bought / 5);
    }

    [Fact]
    public void AShopThatSellsOnlyDrinksKeepsItsCustomers()
    {
        var only = Meals(Soda);
        Assert.InRange(only.Soda, 100, 150);
    }

    [Theory]
    [InlineData(Soda, MealKind.Lunch, true)] [InlineData(Apple, MealKind.Dinner, true)] [InlineData(Apple, MealKind.Breakfast, false)]
    [InlineData(Coffee, MealKind.Lunch, true)] [InlineData(Coffee, MealKind.Breakfast, false)] [InlineData(Soda, MealKind.Breakfast, true)]
    [InlineData("ba:itemname_salad", MealKind.Dinner, false)] [InlineData("mod:mystery", MealKind.Dinner, false)]
    public void OnlyKnownDrinksAndSnacksAreLightAndCoffeeAndFruitAreABreakfast(string product, MealKind meal, bool light)
        => Assert.Equal(light, FoodChoicePolicy.Filling(product, meal) < 1);

    private const string Supermarket = "ba:businesstype_supermarket", Restaurant = "ba:businesstype_fastfoodrestaurant";

    [Fact]
    public void PeopleWhoOnlyWantASodaMostlyGetItAtTheSupermarket()
    {
        int restaurant = 0, supermarket = 0, wanting = 0;
        for (int seed = 0; seed < 2000; seed++)
        {
            if (!FoodChoicePolicy.WantsOnlyATreat(seed, "r", 1, MealKind.Legacy)) continue;
            wanting++;
            var (city, _, _) = HeldPolicyExecutionTests.Ready(seed, HeldPolicyExecutionTests.Policy(null, Soda, FoodProducts.Burger),
                new[] { FoodProducts.Burger, Soda }, new[] { FoodProducts.Burger, Soda });
            city.State.Places.Single(p => p.Id == "s0").BusinessType = Restaurant;
            city.State.Places.Single(p => p.Id == "s1").BusinessType = Supermarket;
            var meal = city.State.Food!.Residents.Single();
            for (int i = 0; i < 64 && string.IsNullOrEmpty(meal.ProductId); i++) city.AdvanceTo(meal.DesiredAt, 1);
            if (meal.ProductId != Soda) continue;
            if (meal.PlaceId == "s1") supermarket++; else restaurant++;
        }
        Assert.InRange(wanting, 100, 220);
        Assert.True(supermarket > 3 * restaurant && restaurant > 0, supermarket + " " + restaurant);
        Assert.True(supermarket + restaurant > .7 * wanting);
    }

    [Fact]
    public void DrinkPricesMatterLeastWithARestaurantMealAndMostAtASupermarket()
    {
        double Limit(string product, string type, bool meal) => FoodChoicePolicy.PriceLimit(7, "r", 3, new ResidentTraits { Bands = "2222222222" }, null, 2, false, true, FoodChoicePolicy.ElasticityAt(product, type, meal));
        Assert.True(Limit(Soda, Restaurant, true) > Limit(Soda, Restaurant, false));
        Assert.True(Limit(Soda, Restaurant, false) > Limit(Soda, Supermarket, false));
        Assert.Equal(Limit(Soda, Supermarket, false), Limit(Soda, Supermarket, true));
        Assert.Equal(Limit(FoodProducts.Burger, Restaurant, true), Limit(FoodProducts.Burger, Supermarket, false));
    }

    [Fact]
    public void NobodyWantsOnlyATreatForBreakfastAndPeopleDifferByMeal()
    {
        int lunch = 0, both = 0;
        for (int i = 0; i < 5000; i++)
        {
            Assert.False(FoodChoicePolicy.WantsOnlyATreat(3, "r" + i, 2, MealKind.Breakfast));
            bool l = FoodChoicePolicy.WantsOnlyATreat(3, "r" + i, 2, MealKind.Lunch);
            if (l) lunch++;
            if (l && FoodChoicePolicy.WantsOnlyATreat(3, "r" + i, 2, MealKind.Dinner)) both++;
        }
        Assert.InRange(lunch, 300, 500);
        Assert.InRange(both, 0, lunch / 4);
    }
}
