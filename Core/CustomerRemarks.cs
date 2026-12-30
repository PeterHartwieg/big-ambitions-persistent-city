using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum RemarkMood { Happy, Mixed, Unhappy }

    public readonly struct CustomerRemark
    {
        public CustomerRemark(string key, RemarkMood mood) { Key = key; Mood = mood; }
        public string Key { get; }
        public RemarkMood Mood { get; }
        public string English => CustomerRemarks.English(Key);
    }

    public sealed class ShopGuest
    {
        public ShopGuest(CitizenIdentity identity, int day, int seed) { Identity = identity; Day = day; Seed = seed; }
        public CitizenIdentity Identity { get; }
        public int Day { get; }
        public int Seed { get; }
        public ResidentTraits? Traits { get; set; }
        public bool Regular { get; set; }
        public bool Tourist { get; set; }
        public bool Loves { get; set; }
        public string Product { get; set; } = "";
        public double PriceRatio { get; set; } = 1;
        public int Competitors { get; set; }
        public double HomeMetres { get; set; }
        public bool WideRange { get; set; }
        public bool NarrowRange { get; set; }
        public double PatienceMinutes { get; set; } = ShopQueues.UsualMinutes;
        internal int Band(ResidentTrait trait) => Traits?.Band(trait) ?? ResidentTraits.Neutral;
    }

    public readonly struct ShopImpression
    {
        public ShopImpression(int service, int cleanliness, int interior, bool visibleDirt = false) { Service = service; Cleanliness = cleanliness; Interior = interior; VisibleDirt = visibleDirt; }
        public int Service { get; }
        public int Cleanliness { get; }
        public int Interior { get; }
        public bool VisibleDirt { get; }
        public double Quality => ShopQuality.Rating(Service, Cleanliness, Interior);
    }

    public sealed class RecentRemarks
    {
        public const int People = 3;
        private readonly Queue<string> last = new Queue<string>();
        internal bool Contains(string key) => last.Contains(key);
        internal void Next(string key) { last.Enqueue(key); if (last.Count > People) last.Dequeue(); }
        public void Clear() => last.Clear();
    }

    public static class CustomerRemarks
    {
        public const string Prefix = "persistentcity_remark_";
        public const double ArrivalShare = .15, LeavingShare = .35;
        public const double FarMetres = 1500, NearMetres = 600, GoodQuality = 65;
        private const double ShortWait = 2, LongWaitShare = .6;

        private static readonly Dictionary<string, string> Table = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Prefix + "favorite_product"] = "This is my favorite place for {0}!",
            [Prefix + "favorite"] = "This is my favorite place in town!",
            [Prefix + "loves"] = "I love {0}, and this place does it well.",
            [Prefix + "hurry_regular"] = "I am in a hurry, luckily the queue is always fast here.",
            [Prefix + "hurry_fast"] = "I am in a hurry, luckily I was served right away.",
            [Prefix + "hurry_slow"] = "I am in a hurry, and that queue took far too long.",
            [Prefix + "worth_price"] = "The price is a bit higher, but the quality is much better than elsewhere.",
            [Prefix + "price_regular"] = "It costs more here, but I keep coming back for the quality.",
            [Prefix + "bargain"] = "Good price for {0}, I will tell my friends.",
            [Prefix + "bargain_good"] = "Good quality at a fair price, what more could I want?",
            [Prefix + "bargain_poor"] = "It is cheap, but you can tell.",
            [Prefix + "steep"] = "I like it here, but the prices are getting steep.",
            [Prefix + "steep_product"] = "That is a lot of money for {0}.",
            [Prefix + "only_choice"] = "Not cheap, but there is nothing else around here.",
            [Prefix + "finally"] = "Finally a place like this in the neighborhood!",
            [Prefix + "far"] = "I came all the way across town for this.",
            [Prefix + "round_corner"] = "So handy, I live just around the corner.",
            [Prefix + "service"] = "The staff here really know what they are doing.",
            [Prefix + "service_poor"] = "The staff could be a bit friendlier.",
            [Prefix + "clean"] = "Everything is so clean here!",
            [Prefix + "dirty"] = "Somebody should really clean this place.",
            [Prefix + "interior"] = "I love what they did with this place!",
            [Prefix + "interior_plain"] = "Good shop, but it could use some decoration.",
            [Prefix + "choice"] = "So much to choose from, I always find something.",
            [Prefix + "choice_poor"] = "There is not much to choose from here.",
            [Prefix + "wait_worth"] = "The queue was long, but it is worth the wait.",
            [Prefix + "wait_long"] = "They should open another register.",
            [Prefix + "first_good"] = "My first time here, and I will be back!",
            [Prefix + "tourist"] = "I wish we had a place like this back home.",
            [Prefix + "left_queue"] = "This queue is too long, I will try somewhere else.",
            [Prefix + "left_queue_regular"] = "I love this place, but I cannot wait this long today.",
            [Prefix + "left_queue_hurry"] = "I have no time for this queue.",
        };

        public static IReadOnlyDictionary<string, string> All => Table;
        public static string English(string key) => Table.TryGetValue(key, out var english) ? english : key;

        public static CustomerRemark? Arrival(ShopGuest guest, ShopImpression shop, RecentRemarks? recent = null)
        {
            if (!Speaks(guest, "arrival", ArrivalShare)) return null;
            var said = new Pick(guest, recent);
            if (guest.Regular && guest.Loves && guest.Product.Length > 0) said.Add("favorite_product", RemarkMood.Happy, 3);
            else if (guest.Regular) said.Add("favorite", RemarkMood.Happy, 1);
            if (guest.HomeMetres >= FarMetres && !guest.Tourist) said.Add("far", RemarkMood.Happy, 1);
            if (guest.HomeMetres > 0 && guest.HomeMetres <= NearMetres / 2) said.Add("round_corner", RemarkMood.Happy, 1);
            if (guest.Competitors == 0 && !guest.Regular && !guest.Tourist) said.Add("finally", RemarkMood.Happy, 1);
            Looks(ref said, shop);
            return said.Choose("arrival");
        }

        public static CustomerRemark? Leaving(ShopGuest guest, ShopImpression shop, double waitedMinutes, bool bought, RecentRemarks? recent = null)
        {
            if (!bought || !Speaks(guest, "leaving", LeavingShare)) return null;
            var said = new Pick(guest, recent);
            double quality = shop.Quality, ratio = guest.PriceRatio;
            bool hurry = guest.Band(ResidentTrait.TimePressure) > ResidentTraits.Neutral, good = quality >= GoodQuality;
            bool careful = guest.Band(ResidentTrait.PriceSensitivity) > ResidentTraits.Neutral;
            bool longWait = waitedMinutes > LongWaitShare * guest.PatienceMinutes;
            bool dear = ratio > 1.05, steep = ratio > (careful ? 1.15 : 1.3), cheap = ratio < .95;
            if (guest.Regular && guest.Loves && guest.Product.Length > 0) said.Add("favorite_product", RemarkMood.Happy, 3);
            else if (guest.Loves && good && guest.Product.Length > 0) said.Add("loves", RemarkMood.Happy, 2);
            else if (guest.Regular) said.Add("favorite", RemarkMood.Happy, 1);
            if (hurry && waitedMinutes <= ShortWait) said.Add(guest.Regular ? "hurry_regular" : "hurry_fast", RemarkMood.Happy, 3);
            if (hurry && longWait) said.Add("hurry_slow", RemarkMood.Unhappy, 3);
            else if (longWait) said.Add(guest.Regular || good ? "wait_worth" : "wait_long", guest.Regular || good ? RemarkMood.Mixed : RemarkMood.Unhappy, 3);
            if (dear && good && guest.Competitors > 0) said.Add(guest.Regular ? "price_regular" : "worth_price", RemarkMood.Mixed, 3);
            if (dear && guest.Competitors == 0) said.Add("only_choice", RemarkMood.Mixed, 2);
            if (steep && !good) said.Add(guest.Regular || guest.Product.Length == 0 ? "steep" : "steep_product", guest.Regular ? RemarkMood.Mixed : RemarkMood.Unhappy, careful ? 3 : 1);
            if (cheap && quality < 45) said.Add("bargain_poor", RemarkMood.Mixed, 2);
            else if (cheap && good) said.Add("bargain_good", RemarkMood.Happy, 2);
            else if (cheap && guest.Product.Length > 0) said.Add("bargain", RemarkMood.Happy, careful ? 3 : 1);
            if (shop.Service >= 75) said.Add("service", RemarkMood.Happy, 1);
            else if (shop.Service < 40) said.Add("service_poor", RemarkMood.Unhappy, 1);
            if (guest.WideRange) said.Add("choice", RemarkMood.Happy, 1);
            else if (guest.NarrowRange) said.Add("choice_poor", RemarkMood.Unhappy, 1);
            if (guest.Tourist && good) said.Add("tourist", RemarkMood.Happy, 2);
            else if (!guest.Regular && good) said.Add("first_good", RemarkMood.Happy, 1);
            Looks(ref said, shop);
            return said.Choose("leaving");
        }

        public static CustomerRemark LeftQueue(ShopGuest guest)
            => new CustomerRemark(Prefix + (guest.Regular ? "left_queue_regular" : guest.Band(ResidentTrait.TimePressure) > ResidentTraits.Neutral ? "left_queue_hurry" : "left_queue"),
                guest.Regular ? RemarkMood.Mixed : RemarkMood.Unhappy);

        private static void Looks(ref Pick said, ShopImpression shop)
        {
            if (shop.Cleanliness >= 85 && !shop.VisibleDirt) said.Add("clean", RemarkMood.Happy, 1);
            else if (shop.Cleanliness < 40) said.Add("dirty", RemarkMood.Unhappy, 2);
            if (shop.Interior >= 80) said.Add("interior", RemarkMood.Happy, 1);
            else if (shop.Interior < 35 && shop.Service >= 60) said.Add("interior_plain", RemarkMood.Mixed, 1);
        }

        private static bool Speaks(ShopGuest guest, string when, double share)
            => ShoppingRules.Uniform(guest.Seed, guest.Identity.Id, "remark", when, guest.Day) < share;

        private struct Pick
        {
            private readonly ShopGuest guest;
            private readonly RecentRemarks? recent;
            private readonly List<(CustomerRemark Remark, double Weight)> options;
            internal Pick(ShopGuest guest, RecentRemarks? recent) { this.guest = guest; this.recent = recent; options = new List<(CustomerRemark, double)>(); }
            internal void Add(string key, RemarkMood mood, double weight) => options.Add((new CustomerRemark(Prefix + key, mood), weight));
            internal CustomerRemark? Choose(string when)
            {
                if (options.Count == 0) return null;
                if (recent is { } lately) options.RemoveAll(o => lately.Contains(o.Remark.Key));
                var chosen = Draw(when);
                recent?.Next(chosen?.Key ?? "");
                return chosen;
            }
            private CustomerRemark? Draw(string when)
            {
                double total = 0;
                foreach (var option in options) total += option.Weight;
                double at = ShoppingRules.Uniform(guest.Seed, guest.Identity.Id, "remark", when + ":choice", guest.Day) * total;
                foreach (var option in options) if ((at -= option.Weight) < 0) return option.Remark;
                return options.Count == 0 ? (CustomerRemark?)null : options[options.Count - 1].Remark;
            }
        }
    }
}
