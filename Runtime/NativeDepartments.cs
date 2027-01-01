using System;
using System.Collections.Generic;
using BigAmbitions.Items;
using Buildings;
using Entities;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class NativeDepartments
    {
        private static readonly Dictionary<string, Dictionary<string, float>> products = new Dictionary<string, Dictionary<string, float>>(StringComparer.Ordinal);

        private static Dictionary<string, bool>? sellable;

        internal static void Forget() { products.Clear(); sellable = null; }

        private static bool Sellable(string item)
        {
            if (sellable == null)
            {
                sellable = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (var known in ItemsGetter.AllItems)
                    if (known?.itemName != null) sellable[known.itemName] = (known.type & (ItemType.RetailProduct | ItemType.ServiceProduct)) != 0;
            }
            return sellable.TryGetValue(item, out bool sold) && sold;
        }

        private static Dictionary<string, float> Products(string type)
        {
            if (products.TryGetValue(type, out var known)) return known;
            var found = new Dictionary<string, float>(StringComparer.Ordinal);
            var listed = BusinessTypeHelper.GetData(type)?.businessProducts;
            if (listed != null) foreach (var product in listed) if (product?.itemName != null) found[product.itemName] = product.impact;
            products.Add(type, found);
            return found;
        }

        internal static IReadOnlyList<ShopOffer> Offers(IReadOnlyList<ShopOffer> all, string type)
        {
            var known = Products(type);
            List<ShopOffer>? offers = null;
            foreach (var offer in all)
                if (known.TryGetValue(offer.ItemId, out float fit)) (offers ??= new List<ShopOffer>()).Add(new ShopOffer(offer.ItemId, offer.Price, offer.NormalPrice, offer.Units, false, fit));
            return offers ?? (IReadOnlyList<ShopOffer>)Array.Empty<ShopOffer>();
        }

        internal static bool Free(string item, BuildingRegistration reg)
        {
            if (reg.retailPrices != null)
                foreach (var price in reg.retailPrices) if (price != null && price.itemName == item) return price.price == 0f && ItemsGetter.GetByName(item)?.HasTag(BigAmbitions.Tags.TagRef.Itemtag.isbag) != true;
            return false;
        }

        private static readonly Dictionary<string, ItemInstance> NoShelves = new Dictionary<string, ItemInstance>(StringComparer.Ordinal);
        private static readonly HashSet<string> NothingFree = new HashSet<string>(StringComparer.Ordinal);

        private static HashSet<string> FreeItems(BuildingRegistration reg)
        {
            HashSet<string>? free = null;
            if (reg.retailPrices != null)
                foreach (var price in reg.retailPrices) if (price != null && price.price == 0f && !string.IsNullOrEmpty(price.itemName) && Free(price.itemName, reg)) (free ??= new HashSet<string>(StringComparer.Ordinal)).Add(price.itemName);
            return free ?? NothingFree;
        }

        private static string? Stocked(ItemInstance? instance)
        {
            if (instance?.ItemCached == null || (instance.ItemCached.type & ItemType.ShowcaseShelf) == 0 || instance.cargoInstances == null || instance.cargoInstances.Count == 0) return null;
            var cargo = instance.GetStockInstance();
            return cargo != null && cargo.amount > 0 && !string.IsNullOrEmpty(cargo.itemName) ? cargo.itemName : null;
        }

        private static Dictionary<string, ItemInstance> FreeShelves(BuildingRegistration reg)
        {
            var free = FreeItems(reg);
            if (free.Count == 0 || reg.itemInstances == null) return NoShelves;
            var shelves = new Dictionary<string, ItemInstance>(StringComparer.Ordinal);
            foreach (var instance in reg.itemInstances.Values)
                if (Stocked(instance) is { } item && free.Contains(item) && !shelves.ContainsKey(item)) shelves.Add(item, instance);
            return shelves;
        }

        internal static IReadOnlyList<FreeExtra> Extras(BuildingRegistration reg)
        {
            List<FreeExtra>? extras = null;
            foreach (string item in FreeShelves(reg).Keys)
                if (Money.TryFromNative(ItemHelper.GetDefaultMarketPrice(item), out var worth)) (extras ??= new List<FreeExtra>()).Add(new FreeExtra(item, worth));
            return extras ?? (IReadOnlyList<FreeExtra>)Array.Empty<FreeExtra>();
        }

        internal static IReadOnlyList<FreeExtra> HandOut(BuildingRegistration reg, bool adult)
        {
            var given = new List<FreeExtra>();
            if (ShoppingRules.For(reg.businessTypeName)?.Kind != PlaceKind.Shop) return given;
            foreach (var shelf in FreeShelves(reg))
                if (FreeExtras.Allowed(shelf.Key, adult) && shelf.Value.SubtractFromStock() && Money.TryFromNative(ItemHelper.GetDefaultMarketPrice(shelf.Key), out var worth)) given.Add(new FreeExtra(shelf.Key, worth));
            return given;
        }

        internal static int Capacity(IEnumerable<Item.ItemCapacity> limits, BuildingRegistration reg)
        {
            var own = Products(reg.businessTypeName);
            var free = FreeItems(reg);
            var stocked = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var foreign = new HashSet<string>(StringComparer.Ordinal);
            foreach (var instance in reg.itemInstances.Values)
                if (Stocked(instance) is { } item && !own.ContainsKey(item) && !free.Contains(item) && foreign.Add(item))
                    foreach (var profile in ShoppingRules.Profiles)
                        if (ConnectedShops.Goods(profile.Type) && Products(profile.Type).TryGetValue(item, out float fit) && fit >= 1)
                        {
                            if (!stocked.TryGetValue(profile.Type, out var range)) stocked.Add(profile.Type, range = new HashSet<string>(StringComparer.Ordinal));
                            range.Add(item);
                        }
            string? Department(string item)
            {
                if (!Sellable(item)) return "";
                if (free.Contains(item)) return null;
                if (own.ContainsKey(item)) return reg.businessTypeName;
                foreach (var profile in ShoppingRules.Profiles)
                    if (stocked.TryGetValue(profile.Type, out var range) && range.Contains(item) && GrandShops.IsDepartment(profile, range.Count)) return profile.Type;
                return null;
            }
            var list = new List<(string, int)>();
            foreach (var limit in limits) list.Add((limit.itemName, limit.CustomersLimit));
            return GrandShops.Capacity(list, Department);
        }
    }
}
