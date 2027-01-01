using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PersistentCity.Core
{
    public enum RivalStyle { Prices, Service, Both }

    public readonly struct RivalMove
    {
        public RivalMove(string placeId, RivalStyle style, int from, int to) { PlaceId = placeId; Style = style; From = from; To = to; }
        public string PlaceId { get; }
        public RivalStyle Style { get; }
        public int From { get; }
        public int To { get; }
    }

    public static class RivalNews
    {
        public static readonly IReadOnlyList<string> Keys = new[] { "persistentcity_rival_prices", "persistentcity_rival_service", "persistentcity_rival_both", "persistentcity_rival_relaxed" };
        public static string? Key(RivalMove move) => move.From == 0 ? Keys[(int)move.Style] : move.To == 0 ? Keys[3] : null;
    }

    public readonly struct RivalShop
    {
        public RivalShop(string placeId, string type, bool food, Position position) { PlaceId = placeId; Type = type; Food = food; Position = position; }
        public string PlaceId { get; }
        public string Type { get; }
        public bool Food { get; }
        public Position Position { get; }
    }

    public sealed class RivalMoves
    {
        public const int MaximumLevel = 3, ShortestDelayDays = 3, DelaySpreadDays = 3, MaximumRows = 4096;
        public const double ReachMetres = 800, LeastTrade = 5, Memory = .5;
        public const double LosingShare = .5, RecoveredShare = .35, ShareStep = .05;
        public const double PriceCut = .03, ServiceGain = 5;
        public const string Meals = "meals";

        private sealed class Row
        {
            internal int Level, Days;
            internal double Share;
        }

        private readonly SortedDictionary<string, Row> rows = new SortedDictionary<string, Row>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, int> sold = new SortedDictionary<string, int>(StringComparer.Ordinal), kept = new SortedDictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, (FoodAlternativeObservation Seen, int Level, int Seed, FoodAlternativeObservation Shown)> applied
            = new Dictionary<string, (FoodAlternativeObservation, int, int, FoodAlternativeObservation)>(StringComparer.Ordinal);
        private int through = -1;

        public int Count => rows.Count;
        public int Records => rows.Count + sold.Count + kept.Count;
        public int Responding { get { int count = 0; foreach (var row in rows.Values) if (row.Level > 0) count++; return count; } }

        internal void Sold(string placeId, string type) { if (through >= 0) Add(sold, placeId + "\n" + type); }
        internal void Kept(string placeId) { if (through >= 0) Add(kept, placeId); }
        private static void Add(SortedDictionary<string, int> counts, string key) => counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;

        public int Level(string placeId) => rows.TryGetValue(placeId, out var row) ? row.Level : 0;
        public static RivalStyle Style(string placeId, int seed) => (RivalStyle)(Draw(placeId, seed, "style") % 3);
        public static int DelayDays(string placeId, int seed) => ShortestDelayDays + (int)(Draw(placeId, seed, "delay") % DelaySpreadDays);
        private static uint Draw(string placeId, int seed, string purpose)
            => StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed), "pc:rival-"), purpose), placeId));

        public double PriceFactor(string placeId, int seed)
        {
            int level = Level(placeId);
            var style = level == 0 ? RivalStyle.Service : Style(placeId, seed);
            return 1 - (style == RivalStyle.Service ? 0 : style == RivalStyle.Prices ? 1 : .5) * PriceCut * level;
        }

        public double ExtraService(string placeId, int seed)
        {
            int level = Level(placeId);
            var style = level == 0 ? RivalStyle.Prices : Style(placeId, seed);
            return (style == RivalStyle.Prices ? 0 : style == RivalStyle.Service ? 1 : .5) * ServiceGain * level;
        }

        internal FoodAlternativeObservation? Apply(FoodAlternativeObservation? rival, int seed)
        {
            if (rival == null) return null;
            int level = Level(rival.PlaceId);
            if (level == 0) return rival;
            if (applied.TryGetValue(rival.PlaceId, out var known) && ReferenceEquals(known.Seen, rival) && known.Level == level && known.Seed == seed) return known.Shown;
            double factor = PriceFactor(rival.PlaceId, seed);
            var offers = new List<FoodAdvertisedOffer>(rival.Offers.Count);
            foreach (var offer in rival.Offers)
                offers.Add(factor == 1 ? offer : new FoodAdvertisedOffer(offer.ProductId, Money.FromCents(Math.Max(1, (long)Math.Round(factor * offer.Price.Units / Money.FromCents(1).Units)))));
            int? service = rival.CustomerServicePercent.HasValue ? (int)Math.Min(100, rival.CustomerServicePercent.Value + ExtraService(rival.PlaceId, seed)) : (int?)null;
            var shown = new FoodAlternativeObservation(rival.Id, rival.PlaceId, rival.StreetName, rival.StreetNumber, rival.CreationDay, rival.BusinessType, rival.OwnerId, rival.Kind, rival.Accessible,
                rival.HasReadableDoor, rival.TemporarilyClosed, service, rival.UnsupportedProductCount, offers, rival.Hours);
            applied[rival.PlaceId] = (rival, level, seed, shown);
            return shown;
        }

        internal void Reset() { if (through < 0) return; through = -1; rows.Clear(); sold.Clear(); kept.Clear(); applied.Clear(); }
        internal bool Due(int day) => day > through;

        internal List<RivalMove> Advance(int day, int seed, IReadOnlyList<RivalShop> rivals, Func<string, Position?> where)
        {
            var moves = new List<RivalMove>();
            if (day <= through) return moves;
            through = day; applied.Clear();
            if (Records == 0) return moves;
            var sellers = new List<(Position At, string Type, int Count)>(sold.Count);
            foreach (var pair in sold)
            {
                int split = pair.Key.IndexOf('\n');
                if (where(pair.Key.Substring(0, split)) is { } at) sellers.Add((at, pair.Key.Substring(split + 1), pair.Value));
            }
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rival in rivals)
            {
                if (!present.Add(rival.PlaceId)) continue;
                double lost = 0;
                foreach (var seller in sellers)
                    if (seller.Type == rival.Type || rival.Food && seller.Type == Meals) lost += seller.Count * Math.Exp(-Position.Distance(seller.At, rival.Position) / ReachMetres);
                int own = kept.TryGetValue(rival.PlaceId, out int count) ? count : 0;
                double today = lost + own < LeastTrade ? 0 : lost / (lost + own);
                if (!rows.TryGetValue(rival.PlaceId, out var row))
                {
                    if (today < LosingShare || rows.Count >= MaximumRows) continue;
                    rows.Add(rival.PlaceId, row = new Row { Share = today });
                }
                row.Share = Math.Round((Memory * row.Share + (1 - Memory) * today) * 10000) / 10000;
                bool losing = row.Share >= LosingShare + ShareStep * row.Level, recovered = row.Share < RecoveredShare;
                row.Days = losing ? Math.Max(0, row.Days) + 1 : recovered ? Math.Min(0, row.Days) - 1 : 0;
                if (Math.Abs(row.Days) < DelayDays(rival.PlaceId, seed)) continue;
                int to = Math.Max(0, Math.Min(MaximumLevel, row.Level + Math.Sign(row.Days)));
                if (to != row.Level) moves.Add(new RivalMove(rival.PlaceId, Style(rival.PlaceId, seed), row.Level, to));
                row.Level = to; row.Days = 0;
            }
            var gone = new List<string>();
            foreach (var pair in rows) if (!present.Contains(pair.Key) || pair.Value.Level == 0 && pair.Value.Days == 0 && pair.Value.Share < RecoveredShare) gone.Add(pair.Key);
            foreach (string id in gone) rows.Remove(id);
            sold.Clear(); kept.Clear();
            return moves;
        }

        public string ToWire()
        {
            var text = new StringBuilder("1|").Append(through.ToString(CultureInfo.InvariantCulture));
            foreach (var pair in rows)
                text.Append('|').Append(Uri.EscapeDataString(pair.Key)).Append(',').Append(pair.Value.Level.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(pair.Value.Days.ToString(CultureInfo.InvariantCulture)).Append(',').Append(((int)Math.Round(pair.Value.Share * 10000)).ToString(CultureInfo.InvariantCulture));
            Write(text, sold); Write(text, kept);
            return text.ToString();
        }

        private static void Write(StringBuilder text, SortedDictionary<string, int> counts)
        {
            text.Append(';');
            string between = "";
            foreach (var pair in counts)
            { text.Append(between).Append(Uri.EscapeDataString(pair.Key)).Append(',').Append(pair.Value.ToString(CultureInfo.InvariantCulture)); between = "|"; }
        }

        public static RivalMoves FromWire(string wire)
        {
            var sections = wire.Split(';');
            var result = new RivalMoves();
            if (sections.Length != 3) throw Invalid();
            var parts = sections[0].Split('|');
            if (parts.Length < 2 || parts.Length > MaximumRows + 2 || parts[0] != "1" || !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result.through) || result.through < -1)
                throw Invalid();
            string previous = "";
            for (int i = 2; i < parts.Length; i++)
            {
                var cells = parts[i].Split(',');
                string id = Uri.UnescapeDataString(cells[0]);
                if (cells.Length != 4 || id.Length == 0 || id.Length > 256 || string.CompareOrdinal(previous, id) >= 0
                    || !int.TryParse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture, out int level) || level > MaximumLevel
                    || !int.TryParse(cells[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int days) || Math.Abs((long)days) > ShortestDelayDays + DelaySpreadDays
                    || !int.TryParse(cells[3], NumberStyles.None, CultureInfo.InvariantCulture, out int share) || share > 10000) throw Invalid();
                result.rows.Add(id, new Row { Level = level, Days = days, Share = share / 10000.0 });
                previous = id;
            }
            Read(sections[1], result.sold, true); Read(sections[2], result.kept, false);
            return result;
        }

        private static void Read(string text, SortedDictionary<string, int> counts, bool typed)
        {
            if (text.Length == 0) return;
            string previous = "";
            foreach (string part in text.Split('|'))
            {
                var cells = part.Split(',');
                string key = Uri.UnescapeDataString(cells[0]);
                if (cells.Length != 2 || key.Length == 0 || key.Length > 512 || typed != key.IndexOf('\n') > 0 || string.CompareOrdinal(previous, key) >= 0
                    || !int.TryParse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count == 0) throw Invalid();
                counts.Add(key, count);
                previous = key;
            }
        }

        private static FormatException Invalid() => new FormatException("Invalid rival moves.");
    }

    public sealed partial class CitySimulator
    {
        public bool RivalsRespond { get; set; }
        public Action<RivalMove>? RivalObserver { get; set; }

        private void AdvanceRivals()
        {
            int day = DayPlanner.PlanDay(State.Minute);
            if (!RivalsRespond) { State.RivalMoves.Reset(); return; }
            if (day < 0 || !State.RivalMoves.Due(day)) return;
            var rivals = new List<RivalShop>();
            var leisure = LeisureVenues.Ids(State.Places);
            var meal = food?.Market as IRivalFoodMarket;
            foreach (var place in State.Places)
            {
                if (place.Kind != PlaceKind.Shop && place.Kind != PlaceKind.Leisure) continue;
                bool meals = meal != null && meal.RivalAtPlace(place.Id);
                var profile = ShoppingActive ? ShoppingRules.For(place.BusinessType) : null;
                bool shop = profile != null && LeisureVenues.Sells(place, profile, leisure) && purchases is IShopOffers offers && !purchases.Serves(place.Id) && !offers.LeftToGame(place.Id);
                if (meals || shop) rivals.Add(new RivalShop(place.Id, shop ? place.BusinessType : "", meals, place.Position));
            }
            foreach (var move in State.RivalMoves.Advance(day, State.Seed, rivals, id => places.TryGetValue(id, out var at) ? at.Position : (Position?)null)) RivalObserver?.Invoke(move);
        }
    }
}
