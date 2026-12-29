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
}
