using System;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using PersistentCity.Core;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class F6kPriceWeightTests
{
    static readonly Money Cap = Money.FromCents(1000000);
    static readonly ResidentTraits Neutral = new() { Bands = "2222222222" };
    static EvaluatedFoodOffer Offer(int cents)
        => new("sole", FoodProducts.Burger, Money.FromCents(cents), 0, 0, 0, 90, null, null, MealKind.Legacy);
    static string Root([CallerFilePath] string path = "") => Path.GetDirectoryName(Path.GetDirectoryName(path)!)!;

    [Fact]
    public void CompiledAndShippedDefaultIsOnePointTwoAndHouseholdWeightIsUnchanged()
    {
        var compiled = new FoodChoiceSettings();
        Assert.Equal(1.2, compiled.FoodChoicePriceWeight);
        Assert.Equal(1, compiled.FoodChoiceHouseholdWeight);
        Assert.Equal(1.2, new PrototypeSettings().FoodChoicePriceWeight);
        var shipped = JsonConvert.DeserializeObject<PrototypeSettings>(File.ReadAllText(Path.Combine(Root(), "config", "persistent-city.json")))!;
        Assert.Equal(1.2, shipped.FoodChoicePriceWeight);
        Assert.Equal(1, shipped.FoodChoiceHouseholdWeight);
        Assert.Equal(1.2, JsonConvert.DeserializeObject<PrototypeSettings>("{}")!.FoodChoicePriceWeight);
    }

    [Theory]
    [InlineData(-1, 0)] [InlineData(0, 0)] [InlineData(1, 1)] [InlineData(3, 3)] [InlineData(9, 3)]
    [InlineData(double.NaN, 1.2)] [InlineData(double.NegativeInfinity, 0)] [InlineData(double.PositiveInfinity, 3)]
    public void ClampRangeStaysZeroToThreeAndNaNFallsBackToOnePointTwo(double input, double expected)
    {
        var settings = new FoodChoiceSettings { FoodChoicePriceWeight = input };
        settings.Clamp();
        Assert.Equal(expected, settings.FoodChoicePriceWeight);
    }

    [Theory]
    [InlineData("2222222222")] [InlineData("2220222222")] [InlineData("2224222222")]
    public void FiftyPercentOverTheMealReferenceIsPenalizedMoreAtOnePointTwo(string bands)
    {
        var traits = new ResidentTraits { Bands = bands };
        double Ratio(double weight)
        {
            var settings = new FoodChoiceSettings { FoodChoicePriceWeight = weight };
            return FoodChoicePolicy.Weight(Offer(1875), traits, Cap, settings)
                / FoodChoicePolicy.Weight(Offer(1250), traits, Cap, settings);
        }
        Assert.True(Ratio(1.2) < Ratio(1));
        Assert.Equal(1.0, FoodChoicePolicy.Weight(Offer(1250), Neutral, Cap, new FoodChoiceSettings()), 12);
        if (bands == "2222222222")
        {
            Assert.Equal(Math.Pow(2.0 / 3, 2.4), Ratio(1.2), 12);
            Assert.Equal(4.0 / 9, Ratio(1), 12);
        }
    }

    [Fact]
    public void HowMuchAResidentPaysDependsOnWhoTheyAreWhatTheyCraveAndTheCompetition()
    {
        ResidentTraits Sensitive(char band) { var t = new string('2', ResidentTraits.Count).ToCharArray(); t[(int)ResidentTrait.PriceSensitivity] = band; return new ResidentTraits { Bands = new string(t) }; }
        double Limit(char band = '2', int income = 20000, int taste = 2, bool craving = false, bool competition = true, double elasticity = 1)
            => FoodChoicePolicy.PriceLimit(1, "a", 3, Sensitive(band), income, taste, craving, competition, elasticity);
        Assert.True(Limit('0') > Limit() && Limit() > Limit('4'));
        Assert.True(Limit(income: 40000) > Limit() && Limit() > Limit(income: 10000));
        Assert.True(Limit(taste: 4) > Limit() && Limit() > Limit(taste: 0));
        Assert.True(Limit(craving: true, competition: false) > Limit(craving: true) && Limit(craving: true) > Limit());
        Assert.Equal(Limit(competition: false), Limit(), 9);
        Assert.True(Limit(elasticity: .5) > Limit() && Limit() > Limit(elasticity: 1.3));

        double Effect(double elasticity = 1, int income = 20000, bool craving = false, bool competition = true) => FoodChoicePolicy.PriceEffect(elasticity, income, craving, competition);
        Assert.True(Effect(1.3) > Effect() && Effect() > Effect(.5));
        Assert.True(Effect(income: 10000) > Effect() && Effect() > Effect(income: 40000));
        Assert.True(Effect(craving: true, competition: false) < Effect(craving: true) && Effect(craving: true) < Effect());

        int people = 20000, atNormal = 0, atDouble = 0, atTriple = 0, cravings = 0;
        for (int i = 0; i < people; i++)
        {
            string id = "p" + i; var traits = ResidentTraits.Generate(7, id);
            int taste = traits.Band(ResidentTrait.BurgerTaste);
            bool craving = FoodChoicePolicy.Craves(7, id, 3, FoodProducts.Burger, taste);
            double limit = FoodChoicePolicy.PriceLimit(7, id, 3, traits, 9500 + i * 7919 % 40000, taste, craving, false, FoodChoicePolicy.Elasticity(FoodProducts.Burger));
            if (craving) cravings++;
            if (limit >= 1) atNormal++; if (limit >= 2) atDouble++; if (limit >= 3) atTriple++;
        }
        Assert.True(atNormal > people * .97);
        Assert.True(atDouble < people * .3);
        Assert.InRange(atTriple, 0, people / 100);
        Assert.InRange(cravings, people / 20, people / 8);
    }
    [Fact]
    public void WriterAndTuningWireAreUnchangedAndAStoredOneIsKept()
    {
        var wide = FoodDecisionTuning.Capture(new FoodChoiceSettings()).ToWire();
        Assert.Equal(FoodDecisionTuning.ExtendedWireLength, wide.Length);
        Assert.True(FoodDecisionTuning.TryParse(wide, out var wideImage));
        Assert.Equal(wide, wideImage!.ToWire());
        var fresh = FoodDecisionTuning.Capture(LegacyFoodChoice.Settings()).ToWire();
        Assert.Equal(FoodDecisionTuning.WireLength, fresh.Length);
        Assert.True(FoodDecisionTuning.TryParse(fresh, out var image));
        Assert.Equal(fresh, image!.ToWire());
        var old = FoodDecisionTuning.Capture(LegacyFoodChoice.Settings().Also(s => s.FoodChoicePriceWeight = 1)).ToWire();
        Assert.NotEqual(fresh, old);
        Assert.True(FoodDecisionTuning.TryParse(old, out var held));
        Assert.Equal(old, held!.ToWire());
    }
}
