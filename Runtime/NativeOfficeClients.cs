using System;
using System.Collections.Generic;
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
        private static Func<string, int>? workersIn;
        private static readonly Dictionary<string, int> workers = new Dictionary<string, int>(StringComparer.Ordinal);
        private static int countedDay = -1;

        internal static bool Attach(Func<bool> whileActive, Func<string, int> workersInArea)
        {
            if (!patched)
            {
                var clients = AccessTools.Method(typeof(CustomerEntriesCalculatorOffice), "GetCustomersByHour");
                if (clients == null) return false;
                patches.Patch(clients, prefix: new HarmonyMethod(typeof(NativeOfficeClients), nameof(WillingClients)));
                patched = true;
            }
            active = whileActive; workersIn = workersInArea; countedDay = -1;
            return true;
        }

        internal static void Refresh()
        {
            foreach (var reg in SaveGameManager.Current.BuildingRegistrations)
                if (Office(reg)) CustomerEntriesHelper.UpdateCustomerEntriesForPlayerBusiness(reg, TimeHelper.GetDayOfWeek());
        }

        internal static void Detach()
        {
            active = null; workersIn = null;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        private static bool Office(BuildingRegistration reg)
            => reg != null && reg.RentedByPlayer && reg.HasEstablishedBusiness && BusinessTypeHelper.GetData(reg.businessTypeName)?.simulator is OfficeBusinessSimulator;

        private static void WillingClients(BuildingRegistration ___registration, ref float initialCustomers)
        {
            if (active == null || !active() || !Office(___registration)) return;
            double willing = NativeHolidays.Today() ? HolidayRules.OfficeClientShare : 1;
            string? fee = ___registration.cachedAvailableProducts != null && ___registration.cachedAvailableProducts.Count > 0 ? ___registration.cachedAvailableProducts[0] : null;
            if (string.IsNullOrEmpty(fee)) { initialCustomers *= (float)willing; return; }
            initialCustomers = (float)(willing * OfficeClients.Local(Workers(___registration.Neighborhood), SameOffices(___registration, fee!)));
            if (!Money.TryFromNative(ItemHelper.GetPrice(fee, ___registration), out var price)
                || !Money.TryFromNative(ItemHelper.GetDefaultMarketPrice(fee), out var normal)) return;
            initialCustomers *= (float)OfficeClients.Share(fee!, price, normal);
        }

        private static int Workers(string area)
        {
            int day = SaveGameManager.Current.Day;
            if (day != countedDay) { countedDay = day; workers.Clear(); }
            if (!workers.TryGetValue(area, out int count)) workers.Add(area, count = workersIn!(area));
            return count;
        }

        private static int SameOffices(BuildingRegistration office, string fee)
        {
            int count = 0;
            foreach (var reg in SaveGameManager.Current.BuildingRegistrations)
                if (Office(reg) && reg.Neighborhood == office.Neighborhood && reg.cachedAvailableProducts?.Contains(fee) == true) count++;
            return count;
        }
    }
}
