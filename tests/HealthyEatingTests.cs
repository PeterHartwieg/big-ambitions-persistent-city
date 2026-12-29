using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using PersistentCity.Core;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class HealthyEatingTests
{
    private const string Salad = "ba:itemname_salad", Fries = "ba:itemname_frenchfries", Unlisted = "mod:mystery";
    private static ResidentTraits Eater(int health) => new() { Bands = "2222222" + health + "22" };
    private static EvaluatedFoodOffer Offer(string shop, string product)
        => new(shop, product, Money.FromCents(1250), 5, 0, 20, 90, null, null, MealKind.Dinner, newTasteBand: product == FoodProducts.Burger ? -1 : 2);

    private static (int Burger, int Salad, int Home) Day(int health, bool salad, double weight = 1)
    {
        var offers = new List<EvaluatedFoodOffer> { Offer("burgers", FoodProducts.Burger) };
        if (salad) offers.Add(Offer("greens", Salad));
        int burger = 0, green = 0, home = 0;
        for (int i = 0; i < 2000; i++)
        {
            var pick = FoodChoicePolicy.Select(offers, Eater(health), Money.FromCents(5000), new FoodDrawContext(7, "r" + i, 3, MealKind.Dinner, "x", 1),
                new FoodChoiceSettings { FoodChoiceHealthWeight = weight }, true);
            if (pick.Outside) home++; else if (offers[pick.Index].ProductId == Salad) green++; else burger++;
        }
        return (burger, green, home);
    }

    [Fact]
    public void HealthConsciousPeopleChooseSaladAndHeartyEatersChooseBurgers()
    {
        var hearty = Day(0, true); var neutral = Day(2, true); var careful = Day(4, true);
        Assert.True(careful.Salad > 5 * careful.Burger, careful.ToString());
        Assert.True(hearty.Burger > 1.5 * hearty.Salad, hearty.ToString());
        Assert.InRange(neutral.Salad / (double)neutral.Burger, .8, 1.25);
    }

    [Fact]
    public void WithOnlyFastFoodAroundHealthConsciousPeopleEatAtHomeMoreOftenButNotAlways()
    {
        var neutral = Day(2, false); var careful = Day(4, false);
        Assert.True(careful.Burger < .7 * neutral.Burger, careful + " " + neutral);
        Assert.True(careful.Burger > 100, careful.ToString());
        Assert.Equal(neutral, Day(4, false, 0));
    }

    [Fact]
    public void AnItemWithoutAKnownHealthinessIsNeutral()
    {
        Assert.Equal(1, FoodChoicePolicy.HealthFactor(Unlisted, Eater(4), 1));
        Assert.Equal(1, FoodChoicePolicy.HealthFactor(Unlisted, Eater(0), 1));
    }

    [Theory]
    [InlineData(Fries, 0, 4)] [InlineData(Fries, 2, 2)] [InlineData(Fries, 4, 0)] [InlineData("ba:itemname_apple", 4, 4)] [InlineData(Unlisted, 4, 2)]
    public void ExtrasFollowTheSamePreference(string product, int health, int liking)
        => Assert.Equal(liking, FoodChoicePolicy.ExtraLiking(product, Eater(health), 2));

    [Fact]
    public void AHealthyChoiceIsNamedAsTheReason()
    {
        var offers = new[] { Offer("greens", Salad) };
        FoodPolicyResult Pick(int health) => FoodChoicePolicy.Select(offers, Eater(health), Money.FromCents(5000), new FoodDrawContext(7, "r", 3, MealKind.Dinner, "x", 1), new FoodChoiceSettings(), false);
        Assert.Equal(MealFactor.Health, Pick(4).Factor1);
        Assert.Equal(MealFactor.None, Pick(2).Factor1);
    }

    [Fact]
    public void ShippedAndCompiledDefaultsAreOn()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(Here())!)!;
        Assert.Equal(1, new FoodChoiceSettings().FoodChoiceHealthWeight);
        Assert.Equal(1, JsonConvert.DeserializeObject<PrototypeSettings>(File.ReadAllText(Path.Combine(root, "config", "persistent-city.json")))!.FoodChoiceHealthWeight);
    }
    private static string Here([CallerFilePath] string path = "") => path;
}
