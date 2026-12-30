using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class OfficeClients
    {
        public const string LawyerFee = "ba:itemname_hourlylawyerfee";
        public const double LawyerPriceCare = 1.1, OtherPriceCare = 1.4;

        public const double ClientsPerWorker = .01;

        public static int Workers(CityState city, string area)
        {
            var here = new HashSet<string>(StringComparer.Ordinal);
            foreach (var place in city.Places) if (place.District == area && place.Kind == PlaceKind.Work) here.Add(place.Id);
            int count = 0;
            foreach (var person in city.Citizens) if (here.Contains(person.DayPlaceId)) count++;
            foreach (var person in city.Visitors) if (here.Contains(person.Employment?.WorkplaceId ?? "")) count++;
            return count;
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
