using System;
using System.Collections.Generic;
using BigAmbitions.Items;
using BigAmbitions.Tags;
using Entities;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class NativeShelves
    {
        internal static IReadOnlyList<ShopOffer> Read(BuildingRegistration reg)
        {
            var type = BusinessTypeHelper.GetData(reg.businessTypeName);
            if (type == null || reg.itemInstances == null) return Array.Empty<ShopOffer>();
            bool containers = !type.CustomersNeedShoppingContainer, scales = false, checkout = false;
            var units = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var instance in reg.itemInstances.Values)
            {
                var item = instance?.ItemCached;
                if (item == null) continue;
                bool basket = item.HasTag(TagRef.Itemtag.isshoppingcontainerprovider), scale = item.HasTag(TagRef.Itemtag.isweighingscale);
                bool shelf = (item.type & ItemType.ShowcaseShelf) != 0, till = (item.type & ItemType.PointOfSale) != 0;
                if (!basket && !scale && !shelf && !till || ItemHelper.HasAnyMissingRequirements(instance)) continue;
                containers |= basket; scales |= scale;
                if (!shelf && !till) continue;
                var stock = instance!.cargoInstances != null && instance.cargoInstances.Count == 1 ? instance.cargoInstances[0] : null;
                if (stock == null || stock.amount <= 0) continue;
                checkout |= till;
                if (!shelf || string.IsNullOrEmpty(stock.itemName)) continue;
                units.TryGetValue(stock.itemName, out int have); units[stock.itemName] = have + stock.amount;
            }
            if (!containers || !checkout) return Array.Empty<ShopOffer>();
            var fits = new Dictionary<string, float>(StringComparer.Ordinal);
            if (type.businessProducts != null) foreach (var product in type.businessProducts) if (product?.itemName != null) fits[product.itemName] = product.impact;
            var offers = new List<ShopOffer>(units.Count);
            foreach (var pair in units)
            {
                var item = ItemsGetter.GetByName(pair.Key);
                if (item == null || item.requiresWeighing && !scales) continue;
                if (Money.TryFromNative(ItemHelper.GetPrice(pair.Key, reg), out var price) && price > Money.Zero
                    && Money.TryFromNative(ItemHelper.GetDefaultMarketPrice(pair.Key), out var normal) && normal > Money.Zero)
                    offers.Add(new ShopOffer(pair.Key, price, normal, pair.Value, fit: fits.TryGetValue(pair.Key, out float fit) ? fit : BusinessProduct.ImpactForUnrelatedProducts));
            }
            return offers;
        }
    }
}
