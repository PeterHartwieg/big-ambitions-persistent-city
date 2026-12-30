using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public sealed class ShopQueues
    {
        public const int UsualMinutes = 10;
        public const double Stranger = .6, Known = 1, Regular = 1.5, LongVisit = 3;
        private readonly Dictionary<string, double> freeAt = new Dictionary<string, double>(StringComparer.Ordinal);

        public static double Patience(CitizenState person, bool regular, int visitMinutes = 15)
            => UsualMinutes * Math.Min(LongVisit, Math.Max(1, visitMinutes / 15.0)) * (regular ? Regular : Stranger) * (.5 + .25 * (person.Traits?.Band(ResidentTrait.QueuePatience) ?? 2));

        public double Wait(string shop, double minute) => freeAt.TryGetValue(shop, out double free) ? Math.Max(0, free - minute) : 0;

        public void Join(string shop, double minute, int people, int perHour)
        {
            if (perHour > 0) freeAt[shop] = minute + Wait(shop, minute) + 60.0 * people / perHour;
        }

        public void Leave(string shop, int people, int perHour)
        {
            if (perHour > 0 && freeAt.TryGetValue(shop, out double free)) freeAt[shop] = free - 60.0 * people / perHour;
        }

        public void Restore(IDictionary<string, string> receipts, Func<string, int> perHour)
        {
            freeAt.Clear();
            var sales = PurchaseContract.Sales(receipts);
            sales.Sort((a, b) => a.Minute != b.Minute ? a.Minute.CompareTo(b.Minute) : StringComparer.Ordinal.Compare(a.Building, b.Building));
            foreach (var sale in sales) Join(sale.Building, sale.Minute, sale.Guests, perHour(sale.Building));
        }
    }

    public interface IPurchaseQueue
    {
        double? WaitMinutes { get; }
    }
}
