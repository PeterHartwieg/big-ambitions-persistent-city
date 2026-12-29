using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class FoodReachTests
{
    private sealed class Walk : IRoutePlanner, IFoodWalkingPace
    {
        public double Minutes = 1;
        public double WalkingMetresPerMinute => 120;
        public Route? Plan(Place a, Place b, double at, TravelPreferences p) => new()
            { Legs = new() { new RouteLeg { From = a.Position, To = b.Position, Mode = TravelMode.Walk, Minutes = Minutes } } };
    }

    private static (CitySimulator City, ResidentMeal Meal, WeightedFoodChoiceTests.Market Market) Trip(double minutes, char willingness)
    {
        var (source, market, _) = WeightedFoodChoiceTests.Ready(79);
        var state = source.State;
        state.Citizens[0].Traits = new ResidentTraits { Bands = "222222" + willingness + "222" };
        var city = new CitySimulator(state, new Walk { Minutes = minutes });
        city.AttachFoodMarket(market, LegacyFoodChoice.Settings());
        state.Food!.ChoiceStartsDay = 1;
        return (city, state.Food.Residents.Single(), market);
    }

    private static void Advance(CitySimulator city, double to) { while (!city.AdvanceTo(to, 64).CaughtUp) { } }

    [Theory]
    [InlineData(35, '0', true)] [InlineData(45, '0', false)] [InlineData(60, '4', true)] [InlineData(105, '4', false)]
    public void EachPersonHasTheirOwnWalkingLimit(double minutes, char willingness, bool goes)
    {
        var (city, meal, market) = Trip(minutes, willingness);
        Advance(city, meal.DesiredAt + 1);
        Assert.Equal(goes ? MealStatus.Travelling : MealStatus.Missed, meal.Status);
        Advance(city, 2880);
        Assert.Equal(goes ? 1 : 0, market.Orders.Count);
    }

    [Fact]
    public void CookingAtHomeAppealsMostAtLowIncomesAndFoodFromHomeLeastToTourists()
    {
        double poor = FoodChoicePolicy.HomeCooking(10000), typical = FoodChoicePolicy.HomeCooking(20000), rich = FoodChoicePolicy.HomeCooking(40000);
        Assert.True(poor > typical && typical > rich && rich > FoodChoicePolicy.TouristPackedMeal);
        Assert.Equal(typical, FoodChoicePolicy.HomeCooking(null));
        Assert.True(FoodChoicePolicy.CommuterPackedMeal > FoodChoicePolicy.TouristPackedMeal);
        Assert.True(FoodChoicePolicy.HomeCooking(20000, 1) > 2 * typical);
    }

    private static int MealsBought(int shops, int service = 90, bool home = true)
    {
        var traits = new ResidentTraits { Bands = "2222222222" };
        var offers = Enumerable.Range(0, shops).Select(i => new EvaluatedFoodOffer("shop" + i, FoodProducts.Burger,
            Money.FromCents(1250), 1, 0, 12, i == 0 ? service : 90, null, null, MealKind.Lunch)).ToArray();
        int bought = 0;
        for (int seed = 0; seed < 4096; seed++)
        {
            var pick = FoodChoicePolicy.Select(offers, traits, Money.FromCents(5000), new FoodDrawContext(seed, "person", 1, MealKind.Lunch, "stay", 1), new(), home);
            if (home ? !pick.Outside : pick.Index == 0) bought++;
        }
        return bought;
    }

    [Fact]
    public void MoreShopsAddLittleToHowOftenPeopleEatOut()
    {
        int few = MealsBought(2), many = MealsBought(20);
        Assert.True(many > few);
        Assert.True(many < 2 * few, $"{few} meals with 2 shops, {many} with 20");
    }

    [Fact]
    public void BadServiceCostsAShopAQuarterOfItsCustomersOrMore()
        => Assert.True(MealsBought(8, 20, false) < .75 * MealsBought(8, 90, false));
}
