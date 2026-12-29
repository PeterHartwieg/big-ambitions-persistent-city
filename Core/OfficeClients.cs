using System;

namespace PersistentCity.Core
{
    public static class OfficeClients
    {
        public const string LawyerFee = "ba:itemname_hourlylawyerfee";
        public const double LawyerPriceCare = 1.1, OtherPriceCare = 1.4;

        public static double PriceCare(string fee) => fee == LawyerFee ? LawyerPriceCare : OtherPriceCare;

        public static double Share(string fee, Money price, Money normal)
        {
            if (normal <= Money.Zero) return 1;
            double ratio = Math.Max(0, (double)price.Units / normal.Units), care = PriceCare(fee);
            return ratio >= 1 ? ShoppingRules.WillingShare(ratio, care) : 1 + .5 * care * (1 - ratio);
        }
    }
}
