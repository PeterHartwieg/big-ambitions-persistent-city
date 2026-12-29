using System;
using AI.Customers.CustomerEntries;
using Buildings.Office;
using Entities;
using HarmonyLib;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class NativeOfficeClients
    {
        private const string PatchId = "persistentcity.office-clients";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static Func<bool>? active;
        private static bool patched;

        internal static bool Attach(Func<bool> whileActive)
        {
            if (!patched)
            {
                var clients = AccessTools.Method(typeof(CustomerEntriesCalculator), "GetInitialCustomers", Type.EmptyTypes);
                if (clients == null) return false;
                patches.Patch(clients, postfix: new HarmonyMethod(typeof(NativeOfficeClients), nameof(WillingClients)));
                patched = true;
            }
            active = whileActive;
            return true;
        }

        internal static void Refresh()
        {
            foreach (var reg in SaveGameManager.Current.BuildingRegistrations)
                if (Office(reg)) CustomerEntriesHelper.UpdateCustomerEntriesForPlayerBusiness(reg, TimeHelper.GetDayOfWeek());
        }

        internal static void Detach()
        {
            active = null;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        private static bool Office(BuildingRegistration reg)
            => reg != null && reg.RentedByPlayer && reg.HasEstablishedBusiness && BusinessTypeHelper.GetData(reg.businessTypeName)?.simulator is OfficeBusinessSimulator;

        private static void WillingClients(BuildingRegistration ___registration, ref float __result)
        {
            if (active == null || !active() || !Office(___registration)) return;
            string? fee = ___registration.cachedAvailableProducts != null && ___registration.cachedAvailableProducts.Count > 0 ? ___registration.cachedAvailableProducts[0] : null;
            if (string.IsNullOrEmpty(fee) || !Money.TryFromNative(ItemHelper.GetPrice(fee, ___registration), out var price)
                || !Money.TryFromNative(ItemHelper.GetDefaultMarketPrice(fee), out var normal)) return;
            __result *= (float)OfficeClients.Share(fee!, price, normal);
        }
    }
}
