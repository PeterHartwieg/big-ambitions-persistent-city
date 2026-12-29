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
    [InlineData(20, '0', true)] [InlineData(30, '0', false)] [InlineData(60, '4', true)] [InlineData(70, '4', false)]
    public void EachPersonHasTheirOwnWalkingLimit(double minutes, char willingness, bool goes)
    {
        var (city, meal, market) = Trip(minutes, willingness);
        Advance(city, meal.DesiredAt + 1);
        Assert.Equal(goes ? MealStatus.Travelling : MealStatus.Missed, meal.Status);
        Advance(city, 2880);
        Assert.Equal(goes ? 1 : 0, market.Orders.Count);
    }

    [Fact]
    public void SomeoneAboutToLeaveTriesAgainAfterwardsInsteadOfLosingTheMeal()
    {
        var (city, meal, _) = Trip(20, '2');
        var person = city.State.Citizens[0];
        double leaves = meal.DesiredAt + 30;
        person.NextEventMinute = person.ActivityUntilMinute = leaves;
        Advance(city, meal.DesiredAt);
        Assert.Equal(MealStatus.Pending, meal.Status);
        Assert.Equal(1, meal.ContextAttempts);
        Assert.Null(meal.Decision);
        Assert.True(meal.DueAt > leaves);
        var read = PersistentCity.Persistence.SaveCodec.Read(PersistentCity.Persistence.SaveCodec.Write(city.State));
        Assert.Equal("", read.Error);
    }
}
