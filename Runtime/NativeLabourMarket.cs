using System;
using System.Collections.Generic;
using System.Reflection;
using BigAmbitions.Characters;
using Buildings.Office.Headquarters;
using Entities;
using HarmonyLib;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class NativeLabourMarket
    {
        private const string PatchId = "persistentcity.labour-market";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static LabourBridgeLogic? bridge;
        private static Action<string>? warning;
        private static bool patched;

        [ThreadStatic]
        private static int firingDepth;

        [ThreadStatic]
        private static bool suppressWageHook;

        internal static bool Active => bridge != null;

        internal static bool Attach(CitySimulator simulation, Action<string>? warn, out string missing)
        {
            if (simulation == null) throw new ArgumentNullException(nameof(simulation));
            missing = "";
            warning = warn;

            if (!patched)
            {
                var generateCandidate = AccessTools.Method(typeof(RecruitmentHelper), "GenerateCandidate",
                    new[] { typeof(string), typeof(float), typeof(Address), typeof(List<string>), typeof(float) });
                var replaceEmployee = AccessTools.Method(typeof(HeadhunterPlan), "ReplaceEmployee",
                    new[] { typeof(EmployeeInstance) });
                var hireCandidate = AccessTools.Method(typeof(EmployeeHelper), "HireCandidate",
                    new[] { typeof(EmployeeInstance) });
                var discardCandidate = AccessTools.Method(typeof(EmployeeHelper), "DiscardCandidate",
                    new[] { typeof(EmployeeInstance) });
                var calcWage = AccessTools.Method(typeof(EmployeeHelper), "CalculateHourlyWageForSkill",
                    new[] { typeof(string), typeof(float) });
                var runDaily = AccessTools.Method(typeof(EmployeeHelper), "RunDaily", Type.EmptyTypes);
                var giveBonus = AccessTools.Method(typeof(EmployeeInstance), "GiveBonus", Type.EmptyTypes);
                var finishTraining = AccessTools.Method(typeof(EmployeeInstance), "FinishTraining", Type.EmptyTypes);
                var removeEmployee = AccessTools.Method(typeof(EmployeeInstance), "RemoveEmployee", Type.EmptyTypes);
                var resign = AccessTools.Method(typeof(EmployeeInstance), "Resign", Type.EmptyTypes);
                var fireEmployee = AccessTools.Method(typeof(UI.Smartphone.Apps.MyEmployees.MyEmployees), "FireEmployee");
                var fireMass = AccessTools.Method(typeof(UI.Smartphone.Apps.MyEmployees.Types.FireMassAction), "Perform");

                missing = MissingMember(
                    ("RecruitmentHelper.GenerateCandidate", generateCandidate),
                    ("HeadhunterPlan.ReplaceEmployee", replaceEmployee),
                    ("EmployeeHelper.HireCandidate", hireCandidate),
                    ("EmployeeHelper.DiscardCandidate", discardCandidate),
                    ("EmployeeHelper.CalculateHourlyWageForSkill", calcWage),
                    ("EmployeeHelper.RunDaily", runDaily),
                    ("EmployeeInstance.GiveBonus", giveBonus),
                    ("EmployeeInstance.FinishTraining", finishTraining),
                    ("EmployeeInstance.RemoveEmployee", removeEmployee),
                    ("EmployeeInstance.Resign", resign),
                    ("MyEmployees.FireEmployee", fireEmployee),
                    ("FireMassAction.Perform", fireMass));
                if (missing.Length > 0) return false;

                patches.Patch(generateCandidate, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterGenerateCandidate)));
                patches.Patch(replaceEmployee, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterReplaceEmployee)));
                patches.Patch(hireCandidate, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterHireCandidate)));
                patches.Patch(discardCandidate, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterDiscardCandidate)));
                patches.Patch(calcWage, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterCalculateHourlyWageForSkill)));
                patches.Patch(runDaily, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterRunDaily)));
                patches.Patch(giveBonus, postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterGiveBonus)));
                patches.Patch(finishTraining,
                    prefix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(BeforeFinishTraining)),
                    postfix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(AfterFinishTraining)));
                patches.Patch(removeEmployee, prefix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(BeforeRemoveEmployee)));
                patches.Patch(resign, prefix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(BeforeResign)));
                patches.Patch(fireEmployee,
                    prefix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(BeginFiring)),
                    finalizer: new HarmonyMethod(typeof(NativeLabourMarket), nameof(EndFiring)));
                patches.Patch(fireMass,
                    prefix: new HarmonyMethod(typeof(NativeLabourMarket), nameof(BeginFiring)),
                    finalizer: new HarmonyMethod(typeof(NativeLabourMarket), nameof(EndFiring)));
                patched = true;
            }

            var created = new LabourBridgeLogic(simulation.State);
            bridge = created;
            try
            {
                var playerPlaces = CollectPlayerBusinessPlaceIds(created);
                created.EnsureUnemployedBaseline(playerPlaces);
                ReconcileLoadedEmployees(created);
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour market initialization warning: " + error.Message);
            }
            return true;
        }

        internal static void Rebind(CitySimulator simulation)
        {
            if (simulation == null || bridge == null) return;
            if (ReferenceEquals(bridge.State, simulation.State)) return;
            var created = new LabourBridgeLogic(simulation.State);
            bridge = created;
            try
            {
                ReconcileLoadedEmployees(created);
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour market rebind warning: " + error.Message);
            }
        }

        internal static void Detach()
        {
            bridge = null;
            warning = null;
            firingDepth = 0;
            suppressWageHook = false;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        internal static bool TryGetResidentId(string employeeId, out string residentId)
        {
            var current = bridge;
            if (current == null)
            {
                residentId = "";
                return false;
            }
            return current.TryGetResidentId(employeeId, out residentId);
        }

        internal static string? TryGetResidentId(string employeeId)
            => TryGetResidentId(employeeId, out var id) ? id : null;

        internal static EmployerRatingSummary GetEmployerRatingSummary(int day)
        {
            var current = bridge;
            if (current == null)
                return new EmployerRatingSummary(EmployerRating.NeutralRating, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0);
            return current.GetEmployerRatingSummary(day);
        }

        private static string MissingMember(params (string Name, MethodInfo? Method)[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
                if (checks[i].Method == null) return checks[i].Name;
            return "";
        }

        private static void AfterGenerateCandidate(string? __0, float __1, Address? __2, List<string>? __3, ref EmployeeInstance? __result)
        {
            var current = bridge;
            if (current == null || __result == null) return;
            try
            {
                ApplyCandidateSelection(current, __result, __0, __1, __2, __3, isReplacement: false);
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour candidate hook failed: " + error.Message);
            }
        }

        private static void AfterReplaceEmployee(EmployeeInstance? __0)
        {
            var current = bridge;
            if (current == null || __0 == null) return;
            try
            {
                var primary = __0.GetPrimarySkill();
                string? skillName = primary?.name;
                float requestedSkill = primary?.value ?? 0f;
                ApplyCandidateSelection(current, __0, skillName, requestedSkill, __0.assignedAddress, __0.demands, isReplacement: true);
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour headhunter replacement hook failed: " + error.Message);
            }
        }

        private static void ApplyCandidateSelection(LabourBridgeLogic current, EmployeeInstance employee,
            string? requestedSkillName, float requestedSkill, Address? assignedAddress, List<string>? demands, bool isReplacement)
        {
            int day = CurrentDay(current);
            var primary = employee.GetPrimarySkill();
            string skillName = !string.IsNullOrWhiteSpace(requestedSkillName) ? requestedSkillName! : primary?.name ?? "";
            string placeId = ResolveAddressPlaceId(current, assignedAddress ?? employee.assignedAddress);
            double baseWage = QueryVanillaBaseWage(skillName, employee.hourlyWage, requestedSkill, current, day);
            bool nightShift = HasNightShift(employee, assignedAddress ?? employee.assignedAddress);
            var playerPlaces = CollectPlayerBusinessPlaceIds(current);

            var selection = current.OnCandidateGenerated(
                employee.id ?? "",
                placeId,
                skillName,
                requestedSkill,
                baseWage,
                demands ?? employee.demands,
                nightShift,
                playerPlaces,
                day);

            if (selection.BoundToResident && employee.characterData != null)
            {
                employee.characterData.name = selection.Name;
                employee.characterData.gender = selection.Female ? Gender.Female : Gender.Male;
                employee.characterData.ageInDays = selection.AgeInDays;
            }

            if (primary != null) primary.value = (float)selection.EffectiveSkill;
            employee.hourlyWage = (float)selection.HourlyWage;

            if (isReplacement && employee.hired && selection.BoundToResident)
            {
                current.OnCandidateHired(
                    employee.id ?? "",
                    skillName,
                    selection.EffectiveSkill,
                    placeId,
                    employee.satisfaction,
                    day);
            }
        }

        private static void AfterHireCandidate(EmployeeInstance? __0)
        {
            var current = bridge;
            if (current == null || __0 == null) return;
            try
            {
                var primary = __0.GetPrimarySkill();
                string placeId = ResolveAddressPlaceId(current, __0.assignedAddress);
                current.OnCandidateHired(
                    __0.id ?? "",
                    primary?.name ?? "",
                    primary?.value ?? 0.0,
                    placeId,
                    __0.satisfaction,
                    CurrentDay(current));
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour hire hook failed: " + error.Message);
            }
        }

        private static void AfterDiscardCandidate(EmployeeInstance? __0)
        {
            var current = bridge;
            if (current == null || __0 == null) return;
            try
            {
                current.OnCandidateDiscarded(__0.id ?? "");
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour discard hook failed: " + error.Message);
            }
        }

        private static void BeginFiring() => firingDepth++;

        private static void EndFiring()
        {
            if (firingDepth > 0) firingDepth--;
        }

        private static void BeforeRemoveEmployee(EmployeeInstance? __instance)
        {
            var current = bridge;
            if (current == null || __instance == null) return;
            try
            {
                current.OnEmployeeRemoved(__instance.id ?? "", firingDepth > 0, CurrentDay(current));
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour remove hook failed: " + error.Message);
            }
        }

        private static void BeforeResign(EmployeeInstance? __instance)
        {
            var current = bridge;
            if (current == null || __instance == null) return;
            try
            {
                bool poached = __instance.poached || !string.IsNullOrEmpty(__instance.poachedByRivalId);
                current.OnEmployeeResigned(__instance.id ?? "", __instance.GetPrimarySkill()?.name ?? "", poached);
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour resign hook failed: " + error.Message);
            }
        }

        private static void AfterCalculateHourlyWageForSkill(string? __0, float __1, ref float __result)
        {
            if (suppressWageHook) return;
            var current = bridge;
            if (current == null || __result <= 0f) return;
            try
            {
                __result = (float)current.AdjustHourlyWageForSkill(__result, __1, CurrentDay(current));
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour wage hook failed: " + error.Message);
            }
        }

        private static void AfterGiveBonus(EmployeeInstance? __instance, bool __result)
        {
            var current = bridge;
            if (current == null || !__result || __instance == null) return;
            try
            {
                current.OnBonusGiven(__instance.id ?? "", CurrentDay(current));
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour bonus hook failed: " + error.Message);
            }
        }

        private static void BeforeFinishTraining(EmployeeInstance? __instance, out float __state)
        {
            __state = __instance?.GetPrimarySkill()?.value ?? 0f;
        }

        private static void AfterFinishTraining(EmployeeInstance? __instance, float __state)
        {
            var current = bridge;
            if (current == null || __instance == null) return;
            try
            {
                var primary = __instance.GetPrimarySkill();
                if (primary == null) return;
                double effective = current.OnTrainingFinished(__instance.id ?? "", primary.name ?? "", __state, CurrentDay(current));
                primary.value = (float)effective;
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour training hook failed: " + error.Message);
            }
        }

        private static void AfterRunDaily()
        {
            var current = bridge;
            if (current == null) return;
            try
            {
                var list = EmployeeHelper.GetEmployeeInstances();
                var snapshots = new List<DailyEmployeeSnapshot>();
                var byId = new Dictionary<string, EmployeeInstance>(StringComparer.Ordinal);

                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var emp = list[i];
                        if (emp == null || !emp.hired || string.IsNullOrEmpty(emp.id)) continue;
                        byId[emp.id] = emp;
                        snapshots.Add(BuildSnapshot(current, emp));
                    }
                }

                int day = CurrentDay(current);
                var actions = current.RunDaily(snapshots, day);
                if (actions.Count == 0) return;

                string? rivalId = PickActiveRivalId();
                for (int i = 0; i < actions.Count; i++)
                {
                    var action = actions[i];
                    if (!byId.TryGetValue(action.EmployeeId, out var emp)) continue;

                    if (action.ShouldUpdateSkill)
                    {
                        var primary = emp.GetPrimarySkill();
                        if (primary != null) primary.value = (float)action.UpdatedEffectiveSkill;
                    }

                    if (action.SatisfactionDelta != 0f)
                    {
                        float updated = emp.satisfaction + action.SatisfactionDelta;
                        emp.satisfaction = updated < 0f ? 0f : updated > 100f ? 100f : updated;
                    }

                    if (action.TriggerNightShiftQuit)
                    {
                        emp.Resign();
                    }
                    else if (action.TriggerRivalPoach)
                    {
                        if (!string.IsNullOrEmpty(rivalId))
                        {
                            emp.PoachByRival(rivalId!, action.PoachDeadlineDays, action.PoachPercentageRaise);
                        }
                        else
                        {
                            current.OnEmployeeResigned(action.EmployeeId, action.PrimarySkillName, true);
                            emp.Resign();
                        }
                    }
                }
            }
            catch (Exception error)
            {
                warning?.Invoke("Labour daily hook failed: " + error.Message);
            }
        }

        private static void ReconcileLoadedEmployees(LabourBridgeLogic current)
        {
            var list = EmployeeHelper.GetEmployeeInstances();
            if (list == null || list.Count == 0) return;
            var snapshots = new List<DailyEmployeeSnapshot>();
            for (int i = 0; i < list.Count; i++)
            {
                var emp = list[i];
                if (emp == null || !emp.hired || string.IsNullOrEmpty(emp.id)) continue;
                snapshots.Add(BuildSnapshot(current, emp));
            }
            if (snapshots.Count > 0) current.ReconcileHiredEmployees(snapshots);
        }

        private static DailyEmployeeSnapshot BuildSnapshot(LabourBridgeLogic current, EmployeeInstance emp)
        {
            var primary = emp.GetPrimarySkill();
            string placeId = ResolveAddressPlaceId(current, emp.assignedAddress);
            var tier = ResolveInsuranceTier(emp.assignedHrManagerPlanId);
            bool nightShift = HasNightShift(emp, emp.assignedAddress);
            string name = emp.characterData?.name ?? "";
            int ageInDays = emp.characterData?.ageInDays ?? 0;
            bool female = emp.characterData != null && emp.characterData.gender == Gender.Female;

            return new DailyEmployeeSnapshot(
                emp.id ?? "",
                primary?.name ?? "",
                primary?.value ?? 0.0,
                emp.satisfaction,
                emp.workedHoursToday,
                emp.isTrainingDay,
                emp.isAbsent,
                emp.poached || !string.IsNullOrEmpty(emp.poachedByRivalId),
                nightShift,
                placeId,
                tier,
                name,
                ageInDays,
                female);
        }

        private static HealthInsuranceTier ResolveInsuranceTier(string? hrPlanId)
        {
            if (string.IsNullOrEmpty(hrPlanId)) return HealthInsuranceTier.None;
            var plan = HrManagerHelper.GetPlanFromId(hrPlanId);
            if (plan == null || !plan.HasActiveHealthInsurance() || plan.healthInsurancePlan == null)
                return HealthInsuranceTier.None;
            int raw = (int)plan.healthInsurancePlan.planType;
            switch (raw)
            {
                case 0: return HealthInsuranceTier.Bronze;
                case 1: return HealthInsuranceTier.Silver;
                case 2: return HealthInsuranceTier.Gold;
                default: return HealthInsuranceTier.None;
            }
        }

        private static bool HasNightShift(EmployeeInstance emp, Address? address)
        {
            if (address == null) return false;
            var reg = BuildingHelper.GetBuildingRegistration(address);
            if (reg == null || reg.scheduleDays == null || reg.scheduleDays.Count == 0) return false;
            return emp.HasAnyShiftBetweenHours(22, 24, reg.scheduleDays)
                || emp.HasAnyShiftBetweenHours(0, 5, reg.scheduleDays);
        }

        private static double QueryVanillaBaseWage(string skillName, float currentHourlyWage, float requestedSkill, LabourBridgeLogic current, int day)
        {
            if (!string.IsNullOrWhiteSpace(skillName))
            {
                bool previous = suppressWageHook;
                suppressWageHook = true;
                try
                {
                    float zeroSkillWage = EmployeeHelper.CalculateHourlyWageForSkill(skillName, 0f);
                    if (zeroSkillWage > 0f && !float.IsNaN(zeroSkillWage) && !float.IsInfinity(zeroSkillWage))
                        return zeroSkillWage;
                }
                catch (Exception)
                {
                }
                finally
                {
                    suppressWageHook = previous;
                }
            }
            return current.RecoverBaseWageFromAdjusted(currentHourlyWage, requestedSkill, day);
        }

        private static HashSet<string> CollectPlayerBusinessPlaceIds(LabourBridgeLogic current)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            var save = SaveGameManager.Current;
            if (save == null || save.BuildingRegistrations == null) return result;
            foreach (var reg in save.BuildingRegistrations)
            {
                if (reg == null || !reg.RentedByPlayer || string.IsNullOrWhiteSpace(reg.StreetName)) continue;
                string placeId = current.ResolvePlaceId(reg.StreetName, reg.StreetNumber);
                if (!string.IsNullOrEmpty(placeId)) result.Add(placeId);
            }
            return result;
        }

        private static string? PickActiveRivalId()
        {
            var save = SaveGameManager.Current;
            if (save == null || save.BuildingRegistrations == null) return null;
            string? best = null;
            foreach (var reg in save.BuildingRegistrations)
            {
                if (reg == null || reg.RentedByPlayer || string.IsNullOrWhiteSpace(reg.businessOwnerRivalId)) continue;
                if (best == null || string.CompareOrdinal(reg.businessOwnerRivalId, best) < 0)
                    best = reg.businessOwnerRivalId;
            }
            return best;
        }

        private static string ResolveAddressPlaceId(LabourBridgeLogic current, Address? address)
        {
            if (address == null || string.IsNullOrWhiteSpace(address.streetName)) return "";
            return current.ResolvePlaceId(address.streetName, address.streetNumber);
        }

        private static int CurrentDay(LabourBridgeLogic current)
        {
            var save = SaveGameManager.Current;
            if (save != null && save.Day >= 0) return save.Day;
            return Math.Max(0, (int)(current.State.Minute / 1440.0));
        }
    }
}
