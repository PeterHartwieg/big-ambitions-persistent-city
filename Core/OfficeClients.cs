using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class OfficeClients
    {
        public const string LawyerFee = "ba:itemname_hourlylawyerfee";
        public const double LawyerPriceCare = 1.1, OtherPriceCare = 1.4;

        public const double ClientsPerWorker = .01;

        public static Dictionary<string, int> Workers(CityState city)
        {
            var areas = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var place in city.Places) if (place.Kind == PlaceKind.Work) areas[place.Id] = place.District;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            void Count(string workplace)
            {
                if (areas.TryGetValue(workplace, out string area)) counts[area] = counts.TryGetValue(area, out int known) ? known + 1 : 1;
            }
            foreach (var person in city.Citizens) Count(person.DayPlaceId);
            foreach (var person in city.Visitors) Count(person.Employment?.WorkplaceId ?? "");
            return counts;
        }

        public static double Local(int workersInArea, int ownOffices) => ClientsPerWorker * Math.Max(0, workersInArea) / Math.Max(1, ownOffices);

        public static double PriceCare(string fee) => fee == LawyerFee ? LawyerPriceCare : OtherPriceCare;

        public static double Share(string fee, Money price, Money normal)
        {
            if (normal <= Money.Zero) return 1;
            double ratio = Math.Max(0, (double)price.Units / normal.Units), care = PriceCare(fee);
            return ratio >= 1 ? ShoppingRules.WillingShare(ratio, care) : 1 + .5 * care * (1 - ratio);
        }
    }
}
