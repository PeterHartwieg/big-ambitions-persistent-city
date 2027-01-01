using System;
using BigAmbitions.Items;
using Buildings;
using HarmonyLib;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class NativeShopCosts
    {
        private const string PatchId = "persistentcity.shop-costs", RetailBuilding = "ba:buildingtype_retail";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static Func<bool>? active;
        private static ShopRent? rents;
        private static bool patched;

        internal static bool Attach(Func<bool> whileActive, ShopRent rent, out string missing)
        {
            missing = "";
            if (!patched)
            {
                var land = AccessTools.Method(typeof(Building), "GetMarketPricePerSqm", Type.EmptyTypes);
                var goods = AccessTools.Method(typeof(ItemHelper), "GetWholesalePrice", new[] { typeof(Item) });
                missing = land == null ? "Building.GetMarketPricePerSqm" : goods == null ? "ItemHelper.GetWholesalePrice" : "";
                if (missing.Length > 0) return false;
                patches.Patch(land, postfix: new HarmonyMethod(typeof(NativeShopCosts), nameof(FollowCustomers)));
                patches.Patch(goods, postfix: new HarmonyMethod(typeof(NativeShopCosts), nameof(Wholesale)));
                patched = true;
            }
            active = whileActive; rents = rent;
            return true;
        }

        internal static void Detach()
        {
            active = null; rents = null;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        private static void FollowCustomers(Building __instance, ref float __result)
        {
            if (active == null || !active() || rents == null || __instance.BuildingType != RetailBuilding || __instance.Address == null) return;
            int metres = BuildingSizeHelper.GetData(__instance.BuildingSize)?.squareMeters ?? 0;
            float perPrice = metres * (NeighborhoodHelper.GetData(__instance.Neighbourhood)?.rentMultiplierPerSqmPrice ?? 0)
                * (BuildingTypeHelper.GetData(__instance.BuildingType)?.buildingPriceMultiplierForRent ?? 0);
            if (perPrice > 0 && rents.Daily(NativeFoodMarket.PlaceId(__instance.Address.streetName, __instance.Address.streetNumber), metres) is { } daily) __result = (float)(daily / perPrice);
        }

        private static void Wholesale(Item item, ref float __result)
        {
            if (active != null && active()) __result *= (float)GoodsCosts.Multiplier(item.itemName);
        }
    }
}
