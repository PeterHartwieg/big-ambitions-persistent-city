using System;
using AI.Customers.CustomerEntries;
using Buildings.Retail.Simulation;
using Entities;
using HarmonyLib;
using Helpers;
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
        private static int lifted, hidden;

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
                var insight = AccessTools.Method(typeof(BizManInsight), "RefreshCustomerCapacity");
                var presentation = AccessTools.Method(typeof(BizManPresentation), "LoadLeftSide");
                var resume = AccessTools.Method(typeof(BuildingResume), "UpdateDetails");
                missing = limit == null ? "BuildingSizeData.GetCustomerCapacity"
                    : demand == null ? "CustomerEntriesCalculator.GetInitialCustomers"
                    : served == null ? "RetailBusinessSimulator.GetMaxCustomerCapacityThisHour"
                    : fixtures == null ? "BusinessHelper.UpdateCustomerCapacity"
                    : designer == null ? "CustomerCapacityInfoPanelUI.OnEnterInteriorDesignerMode"
                    : insight == null ? "BizManInsight.RefreshCustomerCapacity"
                    : presentation == null ? "BizManPresentation.LoadLeftSide"
                    : resume == null ? "BuildingResume.UpdateDetails" : "";
                if (missing.Length > 0) return false;
                patches.Patch(served, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
                patches.Patch(fixtures, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
                patches.Patch(designer, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
                patches.Patch(insight, prefix: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(Lift)),
                    finalizer: new HarmonyMethod(typeof(NativeBuildingLimit), nameof(EndLift)));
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
            active = null; lifted = hidden = 0;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        private static void Lift() => lifted++;
        private static void EndLift() => lifted = Math.Max(0, lifted - 1);
        private static void Hide() => hidden++;
        private static void EndHide() => hidden = Math.Max(0, hidden - 1);

        private static void Limit(ref int __result)
        {
            if (__result <= 0 || lifted + hidden == 0 || active == null || !active()) return;
            __result = lifted > 0 ? Unlimited : Unknown;
        }

        private static void FixturesDraw(BuildingRegistration ___registration, ref float __result)
        {
            if (active == null || !active() || ___registration == null || !___registration.RentedByPlayer || !___registration.HasEstablishedBusiness) return;
            int fixtures = ___registration.customerCapacity;
            if (fixtures > 0 && fixtures < Unlimited) __result = fixtures;
        }
    }
}
