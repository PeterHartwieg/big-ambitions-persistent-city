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
        private const string HairCare = "ba:itemname_haircareproduct";

        internal static IReadOnlyList<ShopOffer> Read(BuildingRegistration reg, PurchaseFamily family)
        {
            var type = BusinessTypeHelper.GetData(reg.businessTypeName);
            if (type == null || reg.itemInstances == null || !reg.AreAllRequirementsMet()) return Array.Empty<ShopOffer>();
            bool open = BusinessHelper.IsBusinessOpen(reg), service = family != PurchaseFamily.SelfService;
            bool containers = service || !type.CustomersNeedShoppingContainer, scales = false, till = false, stockedTill = false;
            var units = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var services = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var instance in reg.itemInstances.Values)
            {
                var item = instance?.ItemCached;
                if (item == null) continue;
                bool basket = item.HasTag(TagRef.Itemtag.isshoppingcontainerprovider), scale = item.HasTag(TagRef.Itemtag.isweighingscale);
                bool shelf = (item.type & ItemType.ShowcaseShelf) != 0, register = (item.type & ItemType.PointOfSale) != 0;
                var makes = service && (item.type & ItemType.EmployeeWorkstation) != 0 ? item.producerSettings?.itemsToProduce : null;
                if (!basket && !scale && !shelf && !register && (makes == null || makes.Length == 0) || ItemHelper.HasAnyMissingRequirements(instance)) continue;
                containers |= basket; scales |= scale; till |= register;
                if (makes != null && makes.Length > 0 && (!open || EmployeeHelper.IsEmployeeStationEmployedAtHour(reg, instance!.id, SaveGameManager.Current.Hour)))
                    foreach (string name in makes) if ((ItemsGetter.GetByName(name)?.type & ItemType.ServiceProduct) > 0) services.Add(name);
                if (!shelf && !register) continue;
                var stock = instance!.cargoInstances != null && instance.cargoInstances.Count == 1 ? instance.cargoInstances[0] : null;
                if (stock == null || stock.amount <= 0) continue;
                stockedTill |= register;
                if (!shelf || string.IsNullOrEmpty(stock.itemName)) continue;
                units.TryGetValue(stock.itemName, out int have); units[stock.itemName] = have + stock.amount;
            }
            bool sellsGoods = family switch
            {
                PurchaseFamily.Gym => true,
                PurchaseFamily.CinemaTheater => till,
                PurchaseFamily.Nightclub => till,
                _ => stockedTill,
            };
            if (!containers || !service && !sellsGoods || family == PurchaseFamily.Hairdresser && !units.ContainsKey(HairCare)) return Array.Empty<ShopOffer>();
            var fits = new Dictionary<string, float>(StringComparer.Ordinal);
            if (type.businessProducts != null) foreach (var product in type.businessProducts) if (product?.itemName != null) fits[product.itemName] = product.impact;
            var offers = new List<ShopOffer>(units.Count + services.Count + 1);
            string? entry = Entry(reg, type, family);
            if (entry != null) Add(entry, 1, true, 1);
            else if (PurchaseAdapters.For(family).TicketFirst || type.hasEntranceFee) return Array.Empty<ShopOffer>();
            foreach (string name in services) Add(name, 1, false, 1);
            if (sellsGoods)
                foreach (var pair in units)
                {
                    var item = ItemsGetter.GetByName(pair.Key);
                    if (item == null || item.requiresWeighing && !scales) continue;
                    double fit = fits.TryGetValue(pair.Key, out float impact) ? impact : BusinessProduct.ImpactForUnrelatedProducts;
                    Add(pair.Key, pair.Value, false, ConnectedShops.Fit(family, fit));
                }
            if (entry != null && (offers.Count == 0 || !offers[0].Entry)) return Array.Empty<ShopOffer>();
            return offers;

            void Add(string name, int amount, bool isEntry, double fit)
            {
                if (Money.TryFromNative(ItemHelper.GetPrice(name, reg), out var price) && price > Money.Zero
                    && Money.TryFromNative(ItemHelper.GetDefaultMarketPrice(name), out var normal) && normal > Money.Zero)
                    offers.Add(new ShopOffer(name, price, normal, amount, isEntry, fit));
            }
        }

        internal static string? Entry(BuildingRegistration reg, BusinessType type, PurchaseFamily family)
        {
            var adapter = PurchaseAdapters.For(family);
            if (adapter.TicketFirst)
            {
                if (reg.cachedAvailableProducts != null)
                    foreach (string name in reg.cachedAvailableProducts)
                        if (ItemsGetter.GetByName(name)?.HasTag(TagRef.Itemtag.isticket) == true) return name;
                return null;
            }
            string? fee = adapter.AppendsEntranceFee && type.hasEntranceFee ? BusinessTypeHelper.GetEntranceFeeNameForBusinessType(type) : null;
            return string.IsNullOrEmpty(fee) ? null : fee;
        }
    }
}
