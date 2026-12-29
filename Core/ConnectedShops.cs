using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class ConnectedShops
    {
        private static readonly string[] Rows = { ShoppingRules.Supermarket, ShoppingRules.FruitAndVegetables, ShoppingRules.Liquor,
            ShoppingRules.Clothing, ShoppingRules.Electronics, ShoppingRules.Jewelry, ShoppingRules.Gifts, ShoppingRules.Florist, ShoppingRules.Books };

        public static bool Connects(string? type, PurchaseFamily family) => type != null && family switch
        {
            PurchaseFamily.SelfService => Array.IndexOf(Rows, type) >= 0,
            PurchaseFamily.Hairdresser => type == ShoppingRules.Hairdresser,
            PurchaseFamily.Gym => type == ShoppingRules.Gym,
            PurchaseFamily.CinemaTheater => type == ShoppingRules.Cinema || type == ShoppingRules.Theater,
            PurchaseFamily.Nightclub => type == ShoppingRules.Nightclub,
            _ => false,
        };

        public static double Fit(PurchaseFamily family, double impact)
            => family == PurchaseFamily.Gym || family == PurchaseFamily.Hairdresser ? Math.Min(.9, impact) : impact;

        public static int ServicePercent(int customerService, int cleanliness, int facility)
            => Math.Max(0, Math.Min(100, (int)Math.Round((customerService + cleanliness + facility) / 3.0)));
    }

    internal static class LeisureVenues
    {
        private const string ShopEnd = ":shop", LeisureEnd = ":leisure";

        internal static HashSet<string> Ids(IReadOnlyList<Place> places)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var place in places) if (place.Kind == PlaceKind.Leisure) ids.Add(place.Id);
            return ids;
        }

        internal static bool Hosts(Place place, HashSet<string> leisure)
            => place.Kind == PlaceKind.Leisure || place.Kind == PlaceKind.Shop && !(place.Id.EndsWith(ShopEnd, StringComparison.Ordinal)
                && leisure.Contains(place.Id.Substring(0, place.Id.Length - ShopEnd.Length) + LeisureEnd));
    }

    public sealed class ShopHours
    {
        private readonly Dictionary<string, List<long>> visits = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> capacities = new Dictionary<string, int>(StringComparer.Ordinal);
        private Dictionary<string, int> before = new Dictionary<string, int>(StringComparer.Ordinal);
        private long loadHour = long.MinValue;

        public bool PlayerSeen(string shop, long hour)
        {
            if (!visits.TryGetValue(shop, out var seen)) visits.Add(shop, seen = new List<long>());
            if (seen.Contains(hour)) return false;
            seen.RemoveAll(at => at < hour - 1);
            seen.Add(hour);
            return true;
        }

        public bool CityHas(string shop, long hour) => !(visits.TryGetValue(shop, out var seen) && seen.Contains(hour));

        public void SawCapacity(string shop, int customers) { if (customers > 0) capacities[shop] = customers; }

        public double Load(string shop, long hour, IDictionary<string, string> receipts, int fallbackCapacity)
        {
            if (hour != loadHour)
            {
                loadHour = hour;
                before = PurchaseContract.ServedInHour(receipts, hour - 1);
                PurchaseContract.PruneBefore(receipts, (hour - 2) * 60);
            }
            if (!before.TryGetValue(shop, out int count)) return 0;
            return (double)count / Math.Max(1, capacities.TryGetValue(shop, out int seen) ? seen : fallbackCapacity);
        }
    }
}
