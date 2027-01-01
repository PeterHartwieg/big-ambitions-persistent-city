using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct FreeExtra
    {
        public FreeExtra(string item, Money worth) { Item = item; Worth = worth; }
        public string Item { get; }
        public Money Worth { get; }
    }

    public static class FreeExtras
    {
        public const int AdultAge = 18;
        public const double ExpectedDollars = 4, WorthGrowth = 2, NextExtraShare = .5, TobaccoFans = .3, TobaccoDislike = -.3;
        public const double Loyalty = 1.2, FirstVisitShare = .25, DemandGain = .25, OrdinaryShopShare = .6;

        private static readonly HashSet<string> Alcohol = new HashSet<string>(StringComparer.Ordinal)
        { "ba:itemname_beer", "ba:itemname_bottleofwine", "ba:itemname_whisky", "ba:itemname_martini", "ba:itemname_margarita" };
        private static readonly HashSet<string> Tobacco = new HashSet<string>(StringComparer.Ordinal) { "ba:itemname_cigar", "ba:itemname_cigarette" };

        public static bool Allowed(string item, bool adult) => adult || !Alcohol.Contains(item) && !Tobacco.Contains(item);

        public static double Appeal(FreeExtra extra, CitizenIdentity person, ResidentTraits? traits, double level, int seed)
        {
            if (extra.Worth <= Money.Zero) return 0;
            if (!Allowed(extra.Item, person.Age >= AdultAge)) return 0;
            double liking = ShoppingRules.Uniform(seed, person.Id, extra.Item, "extra", 0);
            if (Tobacco.Contains(extra.Item))
            {
                if (liking >= TobaccoFans) return TobaccoDislike;
                liking = 1;
            }
            if (traits != null)
            {
                string? known = traits.IsValid && FoodProducts.Known(extra.Item) ? extra.Item : null;
                if (known != null) liking = FoodMenuPolicy.Taste(traits, seed, person.Id, known) / (double)ResidentTraits.MaximumBand;
                if (traits.IsValid) liking = Math.Min(1, liking * FoodChoicePolicy.HealthFactor(extra.Item, traits, 1));
            }
            double worth = (double)extra.Worth.Units / Money.FromCents(100).Units / (ExpectedDollars * Math.Pow(WorthGrowth, level));
            return liking * (1 - Math.Pow(2, -worth));
        }

        public static double Appeal(IReadOnlyList<FreeExtra> extras, bool luxury, CitizenIdentity person, ResidentTraits? traits, double level, int seed)
        {
            if (extras.Count == 0) return 0;
            double best = 0, rest = 0, bad = 0;
            foreach (var extra in extras)
            {
                double appeal = Appeal(extra, person, traits, level, seed);
                if (appeal < 0) bad = Math.Min(bad, appeal);
                else if (appeal > best) { rest += best; best = appeal; }
                else rest += appeal;
            }
            return bad + (luxury ? 1 : OrdinaryShopShare) * Math.Min(1, best + NextExtraShare * (1 - best) * Math.Min(1, rest));
        }
    }
}
