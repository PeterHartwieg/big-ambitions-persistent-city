using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public sealed class BusinessTypeProfile
    {
        internal BusinessTypeProfile(string type, string essentialCategory)
        { Type = type; EssentialCategory = essentialCategory; }
        public string Type { get; }
        public string EssentialCategory { get; }
        public int NeedIntervalDays => BusinessTypes.NeutralIntervalDays;
        public int NeedSpreadDays => BusinessTypes.NeutralSpreadDays;
        public bool IsNeutral => Type.Length == 0;
    }

    public static class BusinessTypes
    {
        public const string None = "";
        public const string Empty = "ba:businesstype_empty";
        public const int MaximumNameLength = 256;
        public const int NeutralIntervalDays = 7, NeutralSpreadDays = 3;
        public static readonly BusinessTypeProfile Neutral = new BusinessTypeProfile("", "");

        private static readonly Dictionary<string, BusinessTypeProfile> Rows = Table(
            ("ba:businesstype_clothingstore", HouseholdEssentials.Clothing),
            ("ba:businesstype_furniturestore", HouseholdEssentials.HouseholdGoods),
            ("ba:businesstype_appliancestore", HouseholdEssentials.HouseholdGoods),
            ("ba:businesstype_electronicsstore", HouseholdEssentials.HouseholdGoods));

        private static Dictionary<string, BusinessTypeProfile> Table(params (string Type, string Category)[] rows)
        {
            var table = new Dictionary<string, BusinessTypeProfile>(StringComparer.Ordinal);
            foreach (var (type, category) in rows) table.Add(type, new BusinessTypeProfile(type, category));
            return table;
        }

        public static BusinessTypeProfile For(string? type) => type != null && Rows.TryGetValue(type, out var row) ? row : Neutral;

        public static string Normalize(string? name) => string.IsNullOrWhiteSpace(name) || name == Empty ? None : name!;

        public static string? AddressKey(string placeId)
        {
            if (placeId == null || !placeId.StartsWith("address:", StringComparison.Ordinal)) return null;
            int kind = placeId.LastIndexOf(':');
            return kind <= "address:".Length ? null : placeId.Substring(0, kind);
        }
    }

    public readonly struct BusinessTypeChanges
    {
        public BusinessTypeChanges(int opened, int closed, int changed) { Opened = opened; Closed = closed; Changed = changed; }
        public int Opened { get; }
        public int Closed { get; }
        public int Changed { get; }
        public bool Any => Opened + Closed + Changed > 0;
        public override string ToString() => "opened=" + Opened + " closed=" + Closed + " changed=" + Changed;
    }

    public static class BusinessTypeRefresh
    {
        private static long revision;
        internal static long Revision => System.Threading.Volatile.Read(ref revision);

        public static BusinessTypeChanges Apply(IReadOnlyList<Place> places, IReadOnlyDictionary<string, string> live, AddressKeyCache? keys = null)
        {
            if (places == null || live == null) throw new ArgumentNullException(places == null ? nameof(places) : nameof(live));
            int opened = 0, closed = 0, changed = 0;
            foreach (var place in places)
            {
                if (place.Kind == PlaceKind.Home) continue;
                string? key = keys != null ? keys.PlaceKey(place.Id) : BusinessTypes.AddressKey(place.Id);
                if (key == null) continue;
                string now = live.TryGetValue(key, out var type) ? BusinessTypes.Normalize(type) : BusinessTypes.None;
                if (now.Length > BusinessTypes.MaximumNameLength) now = BusinessTypes.None;
                string before = place.BusinessType ?? BusinessTypes.None;
                if (string.Equals(before, now, StringComparison.Ordinal)) continue;
                if (before.Length == 0) opened++; else if (now.Length == 0) closed++; else changed++;
                place.BusinessType = now;
            }
            if (opened + closed + changed > 0) System.Threading.Interlocked.Increment(ref revision);
            return new BusinessTypeChanges(opened, closed, changed);
        }
    }

    public sealed class BusinessTypeIndex
    {
        private static readonly IReadOnlyList<string> NoPlaces = Array.Empty<string>();
        private readonly Dictionary<string, List<string>> byType = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public int TypeCount => byType.Count;
        public IEnumerable<string> Types => byType.Keys;

        public void Rebuild(IReadOnlyList<Place> places)
        {
            byType.Clear();
            foreach (var place in places)
            {
                string type = place.BusinessType ?? "";
                if (type.Length == 0) continue;
                if (!byType.TryGetValue(type, out var list)) byType.Add(type, list = new List<string>());
                list.Add(place.Id);
            }
            foreach (var list in byType.Values) list.Sort(StringComparer.Ordinal);
        }

        public IReadOnlyList<string> PlacesOf(string type) => type != null && byType.TryGetValue(type, out var list) ? list : NoPlaces;
    }

    public sealed class AddressKeyCache
    {
        public const int MaximumPlaces = 65536;
        private sealed class Building
        {
            internal Building(string street, int number, string key) { Street = street; Number = number; Key = key; }
            internal readonly string Street;
            internal readonly int Number;
            internal readonly string Key;
        }
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Building> buildings = new System.Runtime.CompilerServices.ConditionalWeakTable<object, Building>();
        private readonly Dictionary<string, string?> places = new Dictionary<string, string?>(StringComparer.Ordinal);
        public long BuildingKeyBuilds { get; private set; }
        public long PlaceKeyBuilds { get; private set; }

        public static string BuildingKey(string street, int number)
            => "address:" + Uri.EscapeDataString(street) + ":" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public string BuildingKey(object owner, string street, int number)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (buildings.TryGetValue(owner, out var known) && known.Number == number && string.Equals(known.Street, street, StringComparison.Ordinal))
                return known.Key;
            if (known != null) buildings.Remove(owner);
            var built = new Building(street, number, BuildingKey(street, number));
            buildings.Add(owner, built); BuildingKeyBuilds++;
            return built.Key;
        }

        public string? PlaceKey(string placeId)
        {
            if (placeId == null) return null;
            if (places.TryGetValue(placeId, out var key)) return key;
            if (places.Count >= MaximumPlaces) places.Clear();
            key = BusinessTypes.AddressKey(placeId); PlaceKeyBuilds++;
            places.Add(placeId, key);
            return key;
        }
    }
}
