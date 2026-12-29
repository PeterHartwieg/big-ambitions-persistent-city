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

    public sealed class ShopHours
    {
        private readonly Dictionary<string, long> held = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> capacities = new Dictionary<string, int>(StringComparer.Ordinal);
        private Dictionary<string, int> before = new Dictionary<string, int>(StringComparer.Ordinal);
        private long loadHour = long.MinValue;

        public bool TakeHour(string shop, long hour, bool playerInside)
        {
            if (playerInside) { held.Remove(shop); return false; }
            held[shop] = hour;
            return true;
        }

        public bool Holds(string shop, long hour) => held.TryGetValue(shop, out long at) && at == hour;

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
