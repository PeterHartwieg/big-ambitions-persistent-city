using System;

namespace PersistentCity.Core
{
    public sealed class ShopSpace
    {
        public const double UsableShare = .6, FurnitureMetres = 1, RegisterMetres = 2, PersonMetres = 1.5, SmallestFreeShare = .1, CrampedRating = .7;

        private ShopSpace(int fitting, int wanted) { Fitting = fitting; Wanted = wanted; }
        public int Fitting { get; }
        public int Wanted { get; }
        public int CustomersPerHour => Math.Min(Fitting, Wanted);
        public double Comfort => Wanted <= Fitting ? 1 : CrampedRating + (1 - CrampedRating) * Fitting / Wanted;

        public static ShopSpace? For(string businessType, double squareMetres, int furniture, int registers, int wantedPerHour)
        {
            var profile = ShoppingRules.For(businessType);
            if (profile?.Kind == PlaceKind.Leisure || !(squareMetres > 0) || wantedPerHour <= 0) return null;
            double free = Math.Max(SmallestFreeShare * squareMetres, UsableShare * squareMetres - FurnitureMetres * furniture - RegisterMetres * registers);
            return new ShopSpace(Math.Max(1, (int)(free / PersonMetres * 60 / (profile?.VisitMinutes ?? 15))), wantedPerHour);
        }
    }
}
