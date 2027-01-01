using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct ShopSetting
    {
        public ShopSetting(int interior, int fitting, int wanted, IReadOnlyList<FreeExtra> extras, double help = 0, double? helpNow = null) { Help = help; HelpNow = helpNow ?? help; Interior = interior; Fitting = fitting; Wanted = wanted; Extras = extras; }
        public int Interior { get; }
        public int Fitting { get; }
        public int Wanted { get; }
        public IReadOnlyList<FreeExtra> Extras { get; }
        public double Help { get; }
        public double HelpNow { get; }
    }

    public interface IGrandShops
    {
        IReadOnlyList<ShopOffer> Department(string venueId, string type);
        ShopSetting Setting(string venueId);
        IReadOnlyList<FreeExtra> GivenOut { get; }
    }

    public static class GrandShops
    {
        public const int DepartmentRange = 3, MinutesPerDepartment = 5;
        public const double DepartmentPenalty = .5, OneStopPull = .4, DepartmentShoppers = .3, EarlyPurchaseShare = .02;
        public const double PlainInterior = 60, InteriorWeight = .6, RoomDoublings = 5;
        public const double ElegancePull = .35, EleganceReach = .1, EleganceEase = .1, EleganceDemandGain = .1;

        public static bool IsDepartment(ShoppingProfile profile, int range) => range >= Math.Min(DepartmentRange, profile.FullRange);

        public static double Elegance(ShopSetting setting)
        {
            double interior = Math.Max(-1, Math.Min(1, (setting.Interior - PlainInterior) / (100 - PlainInterior)));
            if (setting.Fitting <= 0 || setting.Wanted <= 0) return interior * (interior > 0 ? InteriorWeight : 1);
            double room = Math.Max(-1, Math.Min(1, Math.Log((double)setting.Fitting / setting.Wanted, 2) / RoomDoublings));
            return interior <= 0 ? Math.Max(-1, interior + Math.Min(0, room)) : InteriorWeight * interior + (1 - InteriorWeight) * (room > 0 ? room * interior : room);
        }

        public static bool BuysInDepartments(ShoppingProfile profile, string personId, int seed)
            => ShoppingRules.Uniform(seed, personId, profile.Type, "department", 0) < DepartmentShoppers;

        internal static bool Ready(ShoppingProfile profile, NeedState need, int day) => need.NextDueDay - day <= 1 + EarlyPurchaseShare * profile.Need.IntervalDays;

        public static int Capacity(IEnumerable<(string Item, int Limit)> limits, Func<string, string?> department)
        {
            int required = int.MaxValue;
            var shelves = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (item, limit) in limits)
            {
                string? name = department(item);
                if (name == null) continue;
                if (name.Length == 0) required = Math.Min(required, limit);
                else shelves[name] = shelves.TryGetValue(name, out int least) ? Math.Min(least, limit) : limit;
            }
            if (shelves.Count == 0) return required;
            long sum = 0;
            foreach (int limit in shelves.Values) sum += limit;
            return (int)Math.Min(required, sum);
        }
    }
}
