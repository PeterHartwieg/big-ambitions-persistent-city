using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class ShopQuality
    {
        public const double WeakestShare = .25, AdHalfway = 25, UnknownAd = .5, GoodEnough = 50, NotPicky = .1;

        public static int Rating(int customerService, int cleanliness, int facility)
        {
            double mean = (customerService + cleanliness + facility) / 3.0, weakest = Math.Min(customerService, Math.Min(cleanliness, facility));
            return Math.Max(0, Math.Min(100, (int)Math.Round(mean + WeakestShare * (weakest - mean))));
        }

        public static double AcceptedBy(double rating)
        {
            double share = Math.Max(0, Math.Min(1, rating / GoodEnough));
            return NotPicky + (1 - NotPicky) * share * share;
        }

        public static bool Avoids(string person, double rating, int seed)
            => rating < GoodEnough && (StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed), person), ":standards")) + .5) / 4294967296.0 >= AcceptedBy(rating);

        public static double Pace(double service) => .65 + .005 * Math.Max(0, Math.Min(100, service));

        public static int PacedCapacity(int perHour, double service, IEnumerable<string> menu, string? businessType) => perHour <= 0 ? perHour : Math.Max(1, (int)Math.Round(perHour * Pace(service) * MenuFocus.Pace(menu, businessType)));

        public static double AdStrength(double marketingPercent) => marketingPercent <= 0 ? 0 : 1 - Math.Pow(2, -Math.Min(100, marketingPercent) / AdHalfway);

        public static List<string> Expects(IEnumerable<KeyValuePair<string, double>> demands, double districtWeight, string shop, long hour, int order, int seed)
        {
            var wanted = new List<string>();
            foreach (var demand in demands)
                if ((StableRandom.Finish(StableRandom.AppendDecimal(StableRandom.Append(StableRandom.AppendDecimal(StableRandom.Append(StableRandom.Append(StableRandom.Append(
                    StableRandom.Begin(seed), shop), ":expects:"), demand.Key), (int)hour), "|"), order)) + .5) / 4294967296.0 < districtWeight * demand.Value) wanted.Add(demand.Key);
            return wanted;
        }
    }
}
