using System;

namespace PersistentCity.Core
{
    public static class LabourCustomerEffect
    {
        public const double MaxPositiveHouseholdBonus = 0.25;
        public const double MaxNegativeHouseholdPenalty = 0.30;
        public const double MinPreferenceMultiplier = 0.55;
        public const double MaxPreferenceMultiplier = 1.50;

        public static double PlayerShopPreference(CityState? city, CitizenState? person, int day, double incomeLevel)
            => city == null ? 1.0 : PlayerShopPreference(city.Labour, person, day, incomeLevel);

        public static double PlayerShopPreference(LabourMarketState? labour, CitizenState? person, int day, double incomeLevel)
        {
            if (labour == null || labour.Records == 0) return 1.0;
            int safeDay = day < 0 ? 0 : day;
            double safeIncome = Position.Finite(incomeLevel) ? incomeLevel : 0.0;
            double rating = labour.Employer.CurrentRating(safeDay);
            double employerFactor = EmployerRating.WealthyCustomerPreference(rating, safeIncome);
            double householdFactor = 1.0;
            if (person != null && !person.IsVisitor && person.HomeId.Length != 0)
            {
                double sentiment = labour.GetHouseholdSentiment(person.HomeId, safeDay);
                if (sentiment > 0.0)
                    householdFactor = 1.0 + sentiment * MaxPositiveHouseholdBonus;
                else if (sentiment < 0.0)
                    householdFactor = 1.0 + sentiment * MaxNegativeHouseholdPenalty;
            }
            double combined = employerFactor * householdFactor;
            if (combined == 1.0) return 1.0;
            return LabourSkills.Clamp(combined, MinPreferenceMultiplier, MaxPreferenceMultiplier);
        }

        public static double ApplyToFoodWeight(double weight, FoodAlternativeKind alternativeKind, CityState? city, CitizenState? person, int day, double incomeLevel)
        {
            if (alternativeKind != FoodAlternativeKind.Player || city == null || city.Labour.Records == 0)
                return weight;
            double multiplier = PlayerShopPreference(city.Labour, person, day, incomeLevel);
            return multiplier == 1.0 ? weight : weight * multiplier;
        }

        public static double ApplyToShopWeight(double weight, bool served, LabourMarketState? labour, CitizenState? person, int day, double incomeLevel)
        {
            if (!served || labour == null || labour.Records == 0)
                return weight;
            double multiplier = PlayerShopPreference(labour, person, day, incomeLevel);
            return multiplier == 1.0 ? weight : weight * multiplier;
        }

        public static double ApplyToShopUtility(double utility, bool served, LabourMarketState? labour, CitizenState? person, int day, double incomeLevel, double choiceSpread = ShoppingMarket.ChoiceSpread)
        {
            if (!served || labour == null || labour.Records == 0)
                return utility;
            double multiplier = PlayerShopPreference(labour, person, day, incomeLevel);
            return multiplier == 1.0 ? utility : utility + choiceSpread * Math.Log(multiplier);
        }
    }
}
