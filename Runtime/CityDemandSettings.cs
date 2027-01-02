using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal sealed class VisitorAreaSetting
    {
        public int Commuters { get; set; }
        public int Tourists { get; set; }
    }

    internal sealed partial class PrototypeSettings
    {
        public const int MaximumAreaVisitors = 5000;
        private int touristWeekend = 125, touristMaximum = 150, touristReaction = 14, higherIncome = 100, commuterCity = 33, touristBudget = 150;
        private Dictionary<string, VisitorAreaSetting> visitorAreas = VisitorAreasDefault();

        public bool VisitorAreasEnabled { get; set; } = true;
        [JsonConverter(typeof(VisitorAreasConverter))]
        public Dictionary<string, VisitorAreaSetting> VisitorAreas { get => visitorAreas; set => visitorAreas = value ?? VisitorAreasDefault(); }
        [JsonConverter(typeof(FoodMemoryIntegerConverter), 50, 300)]
        public int TouristWeekendPercent { get => touristWeekend; set => touristWeekend = Within(value, 50, 300, 125); }
        [JsonConverter(typeof(FoodMemoryIntegerConverter), 100, 200)]
        public int TouristMaximumPercent { get => touristMaximum; set => touristMaximum = Within(value, 100, 200, 150); }
        [JsonConverter(typeof(FoodMemoryIntegerConverter), 1, 90)]
        public int TouristReactionDays { get => touristReaction; set => touristReaction = Within(value, 1, 90, 14); }

        public bool SpendingRulesEnabled { get; set; } = true;
        [JsonConverter(typeof(FoodMemoryIntegerConverter), 0, 400)]
        public int HigherIncomeSpendingPercent { get => higherIncome; set => higherIncome = Within(value, 0, 400, 100); }
        [JsonConverter(typeof(FoodMemoryIntegerConverter), 0, 100)]
        public int CommuterCitySpendingPercent { get => commuterCity; set => commuterCity = Within(value, 0, 100, 33); }
        [JsonConverter(typeof(FoodMemoryIntegerConverter), 1, 1000)]
        public int TouristDailyBudgetDollars { get => touristBudget; set => touristBudget = Within(value, 1, 1000, 150); }

        public bool ShoppingRulesEnabled { get; set; } = true;
        public bool HolidaysEnabled { get; set; } = true;
        public bool RivalsRespondEnabled { get; set; } = true;
        public bool LabourMarketEnabled { get; set; } = true;
        public bool StandbyWorkersEnabled { get; set; } = true;

        internal VisitorAreas? Areas() => !VisitorAreasEnabled ? null
            : new VisitorAreas(visitorAreas.Select(a => new VisitorArea(a.Key, a.Value.Commuters, a.Value.Tourists)), touristWeekend, touristMaximum, touristReaction);
        internal CitySpending? Spending() => SpendingRulesEnabled ? new CitySpending(higherIncome, commuterCity, touristBudget * 100) : null;

        private static int Within(int value, int low, int high, int fallback) => value == int.MinValue ? fallback : Math.Max(low, Math.Min(high, value));

        private static Dictionary<string, VisitorAreaSetting> VisitorAreasDefault()
        {
            var areas = new Dictionary<string, VisitorAreaSetting>(StringComparer.Ordinal);
            foreach (var area in Core.VisitorAreas.Manhattan().Areas) areas.Add(area.District, new VisitorAreaSetting { Commuters = area.Commuters, Tourists = area.Tourists });
            return areas;
        }
    }

    internal sealed class VisitorAreasConverter : JsonConverter<Dictionary<string, VisitorAreaSetting>>
    {
        public override bool CanWrite => false;

        public override Dictionary<string, VisitorAreaSetting>? ReadJson(JsonReader reader, Type type, Dictionary<string, VisitorAreaSetting>? existing, bool hasExisting,
            JsonSerializer serializer)
        {
            if (!(JToken.Load(reader) is JObject root)) return null;
            var areas = new Dictionary<string, VisitorAreaSetting>(StringComparer.Ordinal);
            foreach (var property in root.Properties())
                if (property.Value is JObject row && !string.IsNullOrWhiteSpace(property.Name) && property.Name.Length <= 256 && areas.Count < Core.VisitorAreas.MaximumAreas)
                    areas[property.Name] = new VisitorAreaSetting { Commuters = People(row["Commuters"]), Tourists = People(row["Tourists"]) };
            return areas;
        }

        private static int People(JToken? token) => token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float || token.Type == JTokenType.String)
            && double.TryParse(token.Type == JTokenType.String ? (string)token! : token.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && value >= 0 ? (int)Math.Min(PrototypeSettings.MaximumAreaVisitors, value) : 0;

        public override void WriteJson(JsonWriter writer, Dictionary<string, VisitorAreaSetting>? value, JsonSerializer serializer) => throw new NotSupportedException();
    }
}
