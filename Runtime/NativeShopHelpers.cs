using System;
using System.Collections.Generic;
using BigAmbitions.Items;
using Buildings;
using Controllers;
using Entities;
using HarmonyLib;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class NativeShopHelpers
    {
        private const string PatchId = "persistentcity.shop-helpers", Locker = "ba:itemname_securityguardlocker", CustomerService = "ba:skill_customerservice";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static string[]? native;

        internal static bool Attach(out string missing)
        {
            missing = "";
            if (native != null) return true;
            var locker = ItemsGetter.GetByName(Locker);
            var work = AccessTools.Method(typeof(EmployeeStationController), "CanWork");
            missing = locker?.suitableSkills == null ? "the security guard locker" : work == null ? "EmployeeStationController.CanWork" : "";
            if (missing.Length > 0) return false;
            patches.Patch(work, postfix: new HarmonyMethod(typeof(NativeShopHelpers), nameof(OnlyStaffWalkTheFloor)));
            native = locker!.suitableSkills;
            if (Array.IndexOf(native, CustomerService) < 0)
            {
                var both = new string[native.Length + 1];
                native.CopyTo(both, 0); both[native.Length] = CustomerService;
                locker.suitableSkills = both;
            }
            return true;
        }

        internal static void Detach()
        {
            if (native == null) return;
            var locker = ItemsGetter.GetByName(Locker);
            if (locker != null) locker.suitableSkills = native;
            native = null;
            patches.UnpatchAll(PatchId);
        }

        private static void OnlyStaffWalkTheFloor(EmployeeStationController __instance, ref bool __result)
        {
            if (__instance is SecurityGuardLockerController) __result = false;
        }

        internal static double Help(BuildingRegistration reg, int? at = null)
        {
            if (native == null || reg.itemInstances == null) return 0;
            var today = BuildingHelper.GetTodaySchedule(reg);
            if (today == null || !today.isOpen || today.workShifts == null) return 0;
            int open = 0;
            for (int hour = 0; hour < 24; hour++) if ((at == null || hour == at) && today.IsOpenAtHour(hour)) open++;
            double work = 0;
            foreach (var shift in today.workShifts)
            {
                if (string.IsNullOrEmpty(shift.employeeId) || string.IsNullOrEmpty(shift.itemInstanceId)
                    || !reg.itemInstances.TryGetValue(shift.itemInstanceId, out var station) || station?.itemName != Locker) continue;
                var employee = EmployeeHelper.GetEmployeeById(shift.employeeId, showError: false);
                if (employee == null || !employee.HasSkill(CustomerService) || !employee.IsEmployeeAvailable()) continue;
                int hours = 0;
                for (int hour = shift.startingHour; hour < shift.endingHour; hour++) if ((at == null || hour == at) && today.IsOpenAtHour(hour)) hours++;
                work += hours * ShopHelpers.Work(employee.GetSkillValue(CustomerService));
            }
            var building = open == 0 || work == 0 ? null : BuildingHelper.GetBuilding(reg.Address);
            return building == null ? 0 : ShopHelpers.Coverage(work / open, BuildingSizeHelper.GetData(building.BuildingSize)?.squareMeters ?? 0);
        }
    }
}
