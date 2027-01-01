using System;

namespace PersistentCity.Core
{
    public static class ShopHelpers
    {
        public const double MetresPerHelper = 250, UntrainedShare = .5;
        public const double Pull = .2, Loyalty = .35, MoreItemChance = .25, DearerTilt = .3, FindsRestShare = .5;

        public static double Work(double skill) => UntrainedShare + (1 - UntrainedShare) * Math.Max(0, Math.Min(100, skill)) / 100;

        public static double Coverage(double work, double squareMetres) => work <= 0 ? 0 : Math.Min(1, work / Math.Max(1, squareMetres / MetresPerHelper));
    }
}
