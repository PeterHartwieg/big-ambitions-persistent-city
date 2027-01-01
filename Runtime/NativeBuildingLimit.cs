using System;
using System.Runtime.CompilerServices;
using AI.Customers.CustomerEntries;
using Buildings.Retail.Simulation;
using Entities;
using HarmonyLib;
using BigAmbitions.Items;
using Buildings;
using Helpers;
using PersistentCity.Core;
using UI.InGameUI;
using UI.InteriorDesigner;
using UI.Smartphone.Apps.BizMan;

namespace PersistentCity.Runtime
{
    internal static class NativeBuildingLimit
    {
        private const string PatchId = "persistentcity.building-limit";
        private const int Unlimited = 9999, Unknown = -1;
        private static readonly Harmony patches = new Harmony(PatchId);
        private static Func<bool>? active;
        private static bool patched;
        private static int lifted, hidden, shown;
        private static ConditionalWeakTable<BuildingRegistration, StrongBox<ShopSpace?>> spaces = new ConditionalWeakTable<BuildingRegistration, StrongBox<ShopSpace?>>();

        internal static bool Attach(Func<bool> whileActive, out string missing)
        {
            missing = "";
            if (!patched)
            {
                var limit = AccessTools.Method(typeof(BuildingSizeData), "GetCustomerCapacity");
                var demand = AccessTools.Method(typeof(CustomerEntriesCalculator), "GetInitialCustomers", Type.EmptyTypes);
                var served = AccessTools.Method(typeof(RetailBusinessSimulator), "GetMaxCustomerCapacityThisHour");
                var fixtures = AccessTools.Method(typeof(BusinessHelper), "UpdateCustomerCapacity");
                var designer = AccessTools.Method(typeof(CustomerCapacityInfoPanelUI), "OnEnterInteriorDesignerMode");
                var designed = AccessTools.Method(typeof(CustomerCapacityInfoPanelUI), "UpdateCustomerCapacity");
                var insight = AccessTools.Method(typeof(BizManInsight), "RefreshCustomerCapacity");
                var presentation = AccessTools.Method(typeof(BizManPresentation), "LoadLeftSide");
                var resume = AccessTools.Method(typeof(BuildingResume), "UpdateDetails");
                missing = limit == null ? "BuildingSizeData.GetCustomerCapacity"
                    : demand == null ? "CustomerEntriesCalculator.GetInitialCustomers"
                    : served == null ? "RetailBusinessSimulator.GetMaxCustomerCapacityThisHour"
                    : fixtures == null ? "BusinessHelper.UpdateCustomerCapacity"
                    : designer == null ? "CustomerCapacityInfoPanelUI.OnEnterInteriorDesignerMode"
                    : designed == null ? "CustomerCapacityInfoPanelUI.UpdateCustomerCapacity"
                    : insight == null ? "BizManInsight.RefreshCustomerCapacity"
                    : presentation == null ? "BizManPresentation.LoadLeftSide"
                    : resume == null ? "BuildingResume.UpdateDetails" : "";
                if (missing.Length > 0) return false;
                patches.Patch(served, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)),
                    postfix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(ServeWhatFits)), finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
                patches.Patch(fixtures, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)), postfix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(HoldWhatFits)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
                patches.Patch(designer, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
                patches.Patch(designed, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(ShowDesigned)));
                patches.Patch(insight, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(ShowInsight)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndInsight)));
                patches.Patch(presentation, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Hide)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndHide)));
                patches.Patch(resume, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Hide)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndHide)));
                patches.Patch(limit, postfix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Limit)));
                patches.Patch(demand, postfix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(FixturesDraw)));
                patched = true;
            }
            active = whileActive;
            return true;
        }

        internal static void Refresh()
        {
            foreach (var reg in SaveGameManager.Current.BuildingRegistrations)
                if (reg != null && reg.RentedByPlayer && reg.HasEstablishedBusiness) BusinessHelper.UpdateCustomerCapacity(reg);
        }

        internal static void Detach()
        {
            active = null; lifted = hidden = shown = 0; spaces = new ConditionalWeakTable<BuildingRegistration, StrongBox<ShopSpace?>>();
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        private static void Lift() => lifted++;
        private static void EndLift() => lifted = Math.Max(0, lifted - 1);
        private static void Hide() => hidden++;
        private static void EndHide() => hidden = Math.Max(0, hidden - 1);

        private static void ShowInsight(BuildingRegistration ____buildingRegistration) { Lift(); shown = Measure(____buildingRegistration, Unlimited)?.Fitting ?? 0; }
        private static void EndInsight() { EndLift(); shown = 0; }
        private static void ShowDesigned(ref int ____buildingLimit)
        {
            var manager = InstanceBehavior<BuildingManager>.Instance;
            if (Active && manager != null && Measure(manager.buildingRegistration, Unlimited) is { } space) ____buildingLimit = space.Fitting;
        }

        internal static double Comfort(BuildingRegistration reg)
        {
            if (!Active || reg == null) return 1;
            if (!spaces.TryGetValue(reg, out _)) BusinessHelper.UpdateCustomerCapacity(reg);
            return spaces.TryGetValue(reg, out var held) ? held.Value?.Comfort ?? 1 : 1;
        }

        private static bool Active => active != null && active();

        private static ShopSpace? Measure(BuildingRegistration reg, int wanted)
        {
            if (!Active || reg == null || !reg.RentedByPlayer || reg.itemInstances == null || wanted <= 0) return null;
            var building = BuildingHelper.GetBuilding(reg.Address);
            if (building == null || building.BuildingType != "ba:buildingtype_retail") return null;
            int furniture = 0, registers = 0;
            foreach (var instance in reg.itemInstances.Values)
            {
                var item = instance?.ItemCached;
                if (item == null || item.addedCustomersPerHour <= 0) continue;
                furniture++;
                if ((item.type & ItemType.PointOfSale) != 0) registers++;
            }
            return ShopSpace.For(reg.businessTypeName, BuildingSizeHelper.GetData(building.BuildingSize)?.squareMeters ?? 0, furniture, registers, wanted);
        }

        private static void HoldWhatFits(BuildingRegistration registration)
        {
            if (!Active || registration == null) return;
            var space = registration.customerCapacity < Unlimited ? Measure(registration, registration.customerCapacity) : null;
            spaces.Remove(registration); spaces.Add(registration, new StrongBox<ShopSpace?>(space));
            if (space != null) registration.customerCapacity = space.CustomersPerHour;
        }

        private static void ServeWhatFits(BuildingRegistration ___buildingRegistration, ref int __result)
        {
            if (Measure(___buildingRegistration, __result) is { } space) __result = space.CustomersPerHour;
        }

        private static void Limit(ref int __result)
        {
            if (__result <= 0 || lifted + hidden == 0 || active == null || !active()) return;
            __result = lifted > 0 ? shown > 0 ? shown : Unlimited : Unknown;
        }

        private static void FixturesDraw(BuildingRegistration ___registration, ref float __result)
        {
            if (active == null || !active() || ___registration == null || !___registration.RentedByPlayer || !___registration.HasEstablishedBusiness) return;
            int fixtures = ___registration.customerCapacity;
            if (fixtures > 0 && fixtures < Unlimited) __result = fixtures;
        }
    }
}
