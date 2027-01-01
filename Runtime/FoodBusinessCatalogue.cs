using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    public sealed class FoodCatalogueObservation
    {
        public double AtMinute { get; set; }
        public string Evidence { get; set; } = "Native saved products, prices, hours, customer-service score and district product demand. Stock, service capacity and routes unverified.";
        public List<FoodBusiness> Businesses { get; set; } = new List<FoodBusiness>();
        public List<string> UnavailablePlaces { get; set; } = new List<string>();
    }

    public static class FoodBusinessCatalogue
    {
        internal class CatalogueRefusalException : InvalidOperationException
        {
            internal CatalogueRefusalException(string message, Exception? cause = null) : base(message, cause) { }
        }

        internal sealed class UnsupportedPriceException : CatalogueRefusalException
        {
            internal UnsupportedPriceException(ArgumentOutOfRangeException cause)
                : base("Food price is outside the supported range or precision.", cause) { }
        }

        internal static string BusinessIdentity(BuildingRegistration reg)
        {
            string address = Uri.EscapeDataString(reg.StreetName) + ":" + reg.StreetNumber.ToString(CultureInfo.InvariantCulture);
            string owner = reg.RentedByPlayer ? "player" : reg.businessOwnerRivalId ?? "unknown";
            return "business:" + address + ":" + reg.creationDay.ToString(CultureInfo.InvariantCulture)
                + ":" + Uri.EscapeDataString(reg.businessTypeName ?? "") + ":" + Uri.EscapeDataString(owner);
        }

        public static FoodCatalogueObservation Read(IReadOnlyCollection<string> shopPlaceIds, IReadOnlyCollection<string> foodProductIds)
        {
            var manager = CityManager.Instance;
            if (manager == null || manager.cityBuildingControllers == null)
                throw new InvalidOperationException("No live city catalogue is available.");
            return ReadSelected(shopPlaceIds, foodProductIds, manager.cityBuildingControllers);
        }

        internal static FoodCatalogueObservation ReadSelected(IReadOnlyCollection<string> shopPlaceIds,
            IReadOnlyCollection<string> foodProductIds, IEnumerable<CityBuildingController> controllers, Func<BuildingRegistration, string>? identity = null)
            => ReadSelectedCore(shopPlaceIds, foodProductIds, controllers, identity, null);

        internal static FoodCatalogueObservation ReadCompleteMenus(IReadOnlyCollection<string> shopPlaceIds,
            IEnumerable<CityBuildingController> controllers, Func<BuildingRegistration, IReadOnlyCollection<string>?> menu,
            Func<BuildingRegistration, string>? identity = null,
            Action<BuildingRegistration, CatalogueRefusalException>? refused = null)
            => ReadSelectedCore(shopPlaceIds, null, controllers, identity, menu, refused);

        private static readonly Dictionary<(string Item, string District), (int Demand, bool Duplicate)> cachedDemand
            = new Dictionary<(string, string), (int, bool)>();
        private static WeakReference<object>? cachedDemandSave;
        private static int cachedDemandFrame = int.MinValue;
        private static int cachedDemandCount = -1;
        private static int singleReadFrame = int.MinValue;

        internal static void ClearDemandCache()
        {
            cachedDemand.Clear();
            cachedDemandSave = null;
            cachedDemandFrame = int.MinValue;
            cachedDemandCount = -1;
            singleReadFrame = int.MinValue;
        }

        private static FoodCatalogueObservation ReadSelectedCore(IReadOnlyCollection<string> shopPlaceIds,
            IReadOnlyCollection<string>? foodProductIds, IEnumerable<CityBuildingController> controllers,
            Func<BuildingRegistration, string>? identity, Func<BuildingRegistration, IReadOnlyCollection<string>?>? menu,
            Action<BuildingRegistration, CatalogueRefusalException>? refused = null)
        {
            if (shopPlaceIds == null || shopPlaceIds.Count < 1 || shopPlaceIds.Count > 20000
                || menu == null && (foodProductIds == null || foodProductIds.Count < 1 || foodProductIds.Count > 16
                    || foodProductIds.Any(string.IsNullOrWhiteSpace))
                || shopPlaceIds.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Select one to twenty thousand shop places and one to sixteen reviewed food product IDs.");
            var save = SaveGameManager.Current;
            if (save == null)
                throw new InvalidOperationException("No live city catalogue is available.");
            var selected = new HashSet<string>(shopPlaceIds, StringComparer.Ordinal);
            var selectedProducts = foodProductIds == null ? null : new HashSet<string>(foodProductIds, StringComparer.Ordinal);
            var found = new HashSet<string>(StringComparer.Ordinal);
            var result = new FoodCatalogueObservation { AtMinute = save.Day * 1440.0 + save.Hour * 60.0 + save.Minute };
            Dictionary<(string Item, string District), (int Demand, bool Duplicate)>? marketDemand = null;
            var entries = save.productMarketEntries;
            if (entries != null && entries.Count > 0)
            {
                int frame = UnityEngine.Time.frameCount;
                bool sameSave = cachedDemandSave != null && cachedDemandSave.TryGetTarget(out var prev) && ReferenceEquals(prev, save);
                if (sameSave && cachedDemandFrame == frame && cachedDemandCount == entries.Count)
                    marketDemand = cachedDemand;
                else if (selected.Count == 1 && singleReadFrame != frame)
                {
                    if (!sameSave && cachedDemand.Count > 0) ClearDemandCache();
                    singleReadFrame = frame;
                }
                else
                {
                    cachedDemand.Clear();
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var entry = entries[i];
                        if (entry == null || string.IsNullOrEmpty(entry.itemName) || entry.demandValues == null) continue;
                        var values = entry.demandValues;
                        for (int j = 0; j < values.Count; j++)
                        {
                            var demand = values[j];
                            if (demand == null || string.IsNullOrEmpty(demand.neighborhood)) continue;
                            var key = (entry.itemName, demand.neighborhood);
                            if (cachedDemand.ContainsKey(key)) cachedDemand[key] = (0, true);
                            else cachedDemand.Add(key, (demand.demand, false));
                        }
                    }
                    if (cachedDemandSave == null) cachedDemandSave = new WeakReference<object>(save);
                    else cachedDemandSave.SetTarget(save);
                    cachedDemandFrame = frame;
                    cachedDemandCount = entries.Count;
                    marketDemand = cachedDemand;
                }
            }
            bool TryReadDistrictDemand(string itemName, string districtId, out int demand, out bool duplicate)
            {
                demand = 0; duplicate = false;
                if (districtId.Length == 0) return false;
                if (marketDemand != null)
                {
                    if (!marketDemand.TryGetValue((itemName, districtId), out var info)) return false;
                    demand = info.Demand; duplicate = info.Duplicate; return true;
                }
                if (entries == null) return false;
                bool seen = false;
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry == null || entry.itemName != itemName || entry.demandValues == null) continue;
                    var values = entry.demandValues;
                    for (int j = 0; j < values.Count; j++)
                    {
                        var d = values[j];
                        if (d == null || d.neighborhood != districtId) continue;
                        if (seen) { duplicate = true; return true; }
                        seen = true; demand = d.demand;
                    }
                }
                return seen;
            }
            foreach (var controller in controllers)
            {
                if (controller == null || controller.building == null || !GamePlaces.BuildingAccessible(controller)) continue;
                var reg = controller.buildingRegistration;
                if (reg == null || string.IsNullOrWhiteSpace(reg.StreetName)) continue;
                string address = Uri.EscapeDataString(reg.StreetName) + ":" + reg.StreetNumber.ToString(CultureInfo.InvariantCulture);
                string place = "address:" + address + ":shop";
                if (!selected.Contains(place) || !reg.HasEstablishedBusiness || reg.AvailableForRent
                    || BusinessTypes.Normalize(reg.businessTypeName).Length == 0) continue;
                var completeMenu = menu?.Invoke(reg);
                if (menu != null && completeMenu == null) continue;
                try
                {
                if (!found.Add(place)) throw new CatalogueRefusalException("Duplicate live shop address; observation refused.");
                IReadOnlyCollection<string> products = menu == null ? selectedProducts! : completeMenu!;
                if (menu != null && (products == null || products.Count < 1 || products.Count > FoodMenuPolicy.MaximumOffers
                    || reg.cachedAvailableProducts == null || reg.cachedAvailableProducts.Count != products.Count
                    || products.Any(p => !FoodNameIdentity.IsCanonical(p) || !reg.cachedAvailableProducts.Contains(p))
                    || products.Distinct(StringComparer.Ordinal).Count() != products.Count
                    || reg.retailPrices == null || reg.retailPrices.Count > 128))
                    throw new CatalogueRefusalException("Complete food menu changed or is outside its bounds.");
                var business = new FoodBusiness { Id = identity?.Invoke(reg) ?? BusinessIdentity(reg),
                    PlaceId = place, Name = reg.BusinessName, DistrictId = controller.building.Neighbourhood ?? "" };
                if (reg.satisfaction != null)
                {
                    int quality = reg.satisfaction.customerService;
                    if (quality < 0 || quality > 100) throw new CatalogueRefusalException("Customer-service score is outside 0–100.");
                    business.CustomerServicePercent = (int)Math.Round(NativeBuildingLimit.Comfort(reg) * ShopQuality.Rating(quality, reg.satisfaction.cleanliness, reg.satisfaction.facility));
                    business.CustomerServiceEvidence = "Native saved service, cleanliness and facility scores combined, lower in a cramped shop; may be the game's initial default";
                }
                if (!reg.temporarilyClosed && reg.scheduleDays != null)
                    foreach (var day in reg.scheduleDays)
                    {
                        if (day == null || !day.isOpen || day.openingHourSlots == null) continue;
                        int weekday = (int)day.day - 1;
                        if (weekday < 0 || weekday > 6) continue;
                        foreach (var slot in day.openingHourSlots)
                            if (slot != null && slot.startingHour >= 0 && slot.startingHour < slot.endingHour && slot.endingHour <= 24)
                                business.Hours.Add(new OpeningWindow { Day = weekday, FromMinute = slot.startingHour * 60, ToMinute = slot.endingHour * 60 });
                    }
                if (reg.retailPrices != null && reg.cachedAvailableProducts != null)
                    foreach (var price in reg.retailPrices)
                    {
                        if (price == null || !products.Contains(price.itemName) || !reg.cachedAvailableProducts.Contains(price.itemName)) continue;
                        if (price.price == 0f) continue;
                        Money exact;
                        try { exact = Money.FromNative(price.price); }
                        catch (ArgumentOutOfRangeException ex) { throw new UnsupportedPriceException(ex); }
                        if (exact == Money.Zero || business.Offers.Any(o => o.ProductId == price.itemName))
                            throw new CatalogueRefusalException("Ambiguous food price; observation refused.");
                        var offer = new FoodOffer { ProductId = price.itemName, Price = exact, Units = null };
                        if (TryReadDistrictDemand(price.itemName, business.DistrictId, out int demandValue, out bool duplicateDemand))
                        {
                            if (duplicateDemand) throw new CatalogueRefusalException("Duplicate saved product/district demand; observation refused.");
                            offer.DistrictDemandPercent = Math.Max(0, Math.Min(100, demandValue));
                            offer.DistrictDemandEvidence = "Native saved product/district demand " + demandValue.ToString(CultureInfo.InvariantCulture)
                                + "; normalized to 0–100; includes provider saturation and market events, not a resident count";
                        }
                        business.Offers.Add(offer);
                    }
                if (menu != null && business.Offers.Count != products.Count)
                    throw new CatalogueRefusalException("Complete food menu requires one explicit price for every advertised product.");
                business.Offers.Sort((a, b) => StringComparer.Ordinal.Compare(a.ProductId, b.ProductId));
                business.Hours = business.Hours.OrderBy(h => h.Day).ThenBy(h => h.FromMinute).ThenBy(h => h.ToMinute).ToList();
                result.Businesses.Add(business);
                }
                catch (CatalogueRefusalException error) when (menu != null && refused != null)
                {
                    result.Businesses.RemoveAll(b => b.PlaceId == place);
                    refused(reg, error);
                }
            }
            result.Businesses.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            result.UnavailablePlaces = selected.Where(p => !found.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
            return result;
        }
    }
}
