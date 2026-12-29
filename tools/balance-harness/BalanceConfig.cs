using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Runtime;

namespace PersistentCity.BalanceHarness;

internal static class BalanceConfig
{
    private static readonly HashSet<string> Supported = new(StringComparer.Ordinal)
    {
        "RivalChoiceWeight", "RivalAssumedServiceMinutes", "RivalCapacityPercent", "RivalServiceLanes", "RivalMealPeriodUnits", "RivalServiceProfiles",
        "FoodMenuMaximumOffersPerShop", "FoodMenuNewTasteWeight", "FoodMenuHealthWeight",
        "FoodChoiceTemperature", "FoodChoiceWeightFloor", "FoodChoiceTasteWeight", "FoodChoicePriceWeight", "FoodChoiceDistanceWeight", "FoodChoiceDistanceScaleMinutes",
        "FoodChoiceQueueWeight", "FoodChoiceQualityWeight", "FoodChoiceTimePressureWeight", "FoodChoiceHealthWeight", "FoodChoiceHouseholdWeight", "FoodShortlistTemperature",
        "FoodMarketingNeighbourhoodMetres", "FoodMarketingNeighbourhoodDrawsPerAnchor", "FoodMarketingDiscoveryDailyProbability",
        "FoodMemoryWeight", "FoodMemoryLoyalReturnMultiplier", "FoodMemoryCuriousNoveltyMultiplier", "FoodMemoryServedGain", "FoodMemoryStockPenalty", "FoodMemoryClosedPenalty",
        "FoodMemoryQueuePenalty", "FoodMemoryBadVisitTraitWeight", "FoodMemoryDecayDaysPerPoint", "FoodMemoryMinimumMultiplier", "FoodMemoryMaximumMultiplier",
        "FoodMemoryCapacity", "FoodMemoryForgetAfterDays", "FoodMemoryRegularServedVisits", "FoodMemoryRegularRecentDays",
        "OrdinaryRetailVisitCents", "OrdinaryLeisureVisitCents", "GameClockFactor", "HouseholdOutingsEnabled", "FirstRoutineSpreadMinutes",
        "VisitorAreasEnabled", "VisitorAreas", "TouristWeekendPercent", "TouristMaximumPercent", "TouristReactionDays",
        "SpendingRulesEnabled", "HigherIncomeSpendingPercent", "CommuterCitySpendingPercent", "TouristDailyBudgetDollars", "ShoppingRulesEnabled",
    };
    internal static IEnumerable<string> SupportedKeys => Supported.OrderBy(k => k, StringComparer.Ordinal);

    internal static JObject Read(string path)
    {
        if (!File.Exists(path)) throw new HarnessInputException("file not found: " + path);
        try { return JObject.Parse(File.ReadAllText(path)); }
        catch (JsonException error) { throw new HarnessInputException(path + ": " + error.Message); }
    }

    internal static PrototypeSettings Build(JObject file, IReadOnlyDictionary<string, JToken> overrides)
    {
        var known = typeof(PrototypeSettings).GetProperties().Where(p => p.CanWrite).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var property in file.Properties())
            if (!known.Contains(property.Name)) throw new HarnessInputException("the mod has no setting " + property.Name);
        var merged = (JObject)file.DeepClone();
        foreach (var (key, value) in overrides)
        {
            if (!known.Contains(key)) throw new HarnessInputException("the mod has no setting " + key);
            if (!Supported.Contains(key)) throw new HarnessInputException(key + " has no effect in this harness, so varying it would show nothing. Test it in the game.");
            merged[key] = value;
        }
        PrototypeSettings settings;
        try { settings = merged.ToObject<PrototypeSettings>() ?? throw new HarnessInputException("the configuration is empty"); }
        catch (JsonException error) { throw new HarnessInputException("the configuration was refused: " + error.Message); }
        var adjusted = new List<string>();
        settings.FoodChoice.Clamp(adjusted.Add); settings.Rivals.Clamp(adjusted.Add); settings.Awareness.Clamp(adjusted.Add);
        settings.Campaigns.Clamp(adjusted.Add); settings.FoodMemory.Clamp(adjusted.Add); settings.Weather.Clamp(adjusted.Add);
        if (!(settings.GameClockFactor > 0) || double.IsInfinity(settings.GameClockFactor)) throw new HarnessInputException("GameClockFactor must be positive");
        if (adjusted.Count > 0) throw new HarnessInputException("the mod would change these values: " + string.Join("; ", adjusted));
        var effective = JObject.FromObject(settings);
        foreach (var key in overrides.Keys)
            if (!Same(merged[key]!, effective[key]!)) throw new HarnessInputException("the mod would change " + key + " from " + merged[key]!.ToString(Formatting.None) + " to " + effective[key]!.ToString(Formatting.None));
        return settings;
    }
    private static bool Number(JToken token) => token.Type == JTokenType.Integer || token.Type == JTokenType.Float;
    private static bool Same(JToken asked, JToken used) => Number(asked) && Number(used) ? (double)asked == (double)used : JToken.DeepEquals(asked, used);
}
