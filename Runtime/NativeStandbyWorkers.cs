using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BigAmbitions.Characters;
using BigAmbitions.Characters.Skills;
using Buildings.Office.Headquarters;
using Entities;
using HarmonyLib;
using Helpers;
using Localizor;
using PersistentCity.Core;
using UI.Notification;

namespace PersistentCity.Runtime
{
    internal static class NativeStandbyWorkers
    {
        private readonly struct PayWageRestore
        {
            public PayWageRestore(bool active, int workedHours, float hourlyWage, bool isReplaced)
            {
                Active = active;
                WorkedHours = workedHours;
                HourlyWage = hourlyWage;
                IsReplaced = isReplaced;
            }

            public bool Active { get; }
            public int WorkedHours { get; }
            public float HourlyWage { get; }
            public bool IsReplaced { get; }
        }

        private const string PatchId = "persistentcity.standby-workers";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static CitySimulator? activeSimulation;
        private static StandbyBridgeLogic? logic;
        private static Action<string>? warning;
        private static bool patched;

        internal static bool Active => activeSimulation != null && logic != null;

        internal static bool Attach(CitySimulator simulation, Action<string>? warn, out string missing)
        {
            if (simulation == null) throw new ArgumentNullException(nameof(simulation));
            missing = "";
            warning = warn;

            if (!patched)
            {
                var runDaily = AccessTools.Method(typeof(EmployeeHelper), "RunDaily", Type.EmptyTypes);
                var payWage = AccessTools.Method(typeof(EmployeeInstance), "PayWage", new[] { typeof(BuildingRegistration) });
                var trainEmployees = AccessTools.Method(typeof(HrManagerPlan), "TrainEmployees", Type.EmptyTypes);

                missing = MissingMember(
                    ("EmployeeHelper.RunDaily", runDaily),
                    ("EmployeeInstance.PayWage", payWage),
                    ("HrManagerPlan.TrainEmployees", trainEmployees));
                if (missing.Length > 0) return false;

                try
                {
                    patches.Patch(runDaily, postfix: new HarmonyMethod(typeof(NativeStandbyWorkers), nameof(AfterRunDaily)));
                    patches.Patch(payWage,
                        prefix: new HarmonyMethod(typeof(NativeStandbyWorkers), nameof(BeforePayWage)),
                        finalizer: new HarmonyMethod(typeof(NativeStandbyWorkers), nameof(FinallyPayWage)));
                    patches.Patch(trainEmployees, prefix: new HarmonyMethod(typeof(NativeStandbyWorkers), nameof(BeforeTrainEmployees)));
                    patched = true;
                }
                catch (Exception error)
                {
                    patches.UnpatchAll(PatchId);
                    patched = false;
                    missing = error.Message;
                    warning?.Invoke("Standby workers patching failed: " + error.Message);
                    return false;
                }
            }

            activeSimulation = simulation;
            logic = new StandbyBridgeLogic();
            return true;
        }

        internal static void Rebind(CitySimulator simulation)
        {
            if (simulation == null || activeSimulation == null) return;
            activeSimulation = simulation;
        }

        internal static void Detach()
        {
            activeSimulation = null;
            logic?.Reset();
            logic = null;
            warning = null;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        internal static IReadOnlyList<string> BuildPanelLines(CityState state, int day, EmployerRatingSummary rating)
        {
            var current = logic ?? new StandbyBridgeLogic();
            return current.BuildLabourPanelLines(state, day, rating);
        }

        internal static bool ToggleStandby(CityState state, string employeeId)
        {
            var current = logic ?? new StandbyBridgeLogic();
            return current.ToggleStandby(state, employeeId);
        }

        internal static IReadOnlyList<StandbyToggleEntry> GetStandbyToggleEntries(CityState state)
        {
            if (state == null) return Array.Empty<StandbyToggleEntry>();
            try
            {
                var list = EmployeeHelper.GetEmployeeInstances();
                if (list == null || list.Count == 0) return Array.Empty<StandbyToggleEntry>();
                var entries = new List<StandbyToggleEntry>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    var emp = list[i];
                    if (emp == null || emp.IsCandidate || string.IsNullOrEmpty(emp.id)) continue;
                    var primary = FindPrimarySkill(emp);
                    string skillName = FormatSkillLabel(primary?.name ?? emp.GetPrimarySkill() ?? "");
                    var reg = emp.assignedAddress != null ? BuildingHelper.GetBuildingRegistration(emp.assignedAddress) : null;
                    string businessName = ResolveBusinessName(reg, emp.assignedAddress);
                    string employeeName = !string.IsNullOrWhiteSpace(emp.characterData?.name) ? emp.characterData!.name : emp.id;
                    entries.Add(new StandbyToggleEntry(
                        emp.id,
                        employeeName,
                        skillName,
                        businessName,
                        state.Labour.IsStandbyEmployee(emp.id)));
                }
                entries.Sort((a, b) =>
                {
                    int cmp = string.Compare(a.BusinessName, b.BusinessName, StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.EmployeeName, b.EmployeeName, StringComparison.OrdinalIgnoreCase);
                });
                return entries;
            }
            catch (Exception)
            {
                return Array.Empty<StandbyToggleEntry>();
            }
        }

        private static string MissingMember(params (string Name, MethodInfo? Method)[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
                if (checks[i].Method == null) return checks[i].Name;
            return "";
        }

        private static Skill? FindPrimarySkill(EmployeeInstance employee)
        {
            var list = employee.characterData?.skills;
            if (list == null || list.Count == 0) return null;
            string? primaryName = employee.GetPrimarySkill();
            if (!string.IsNullOrEmpty(primaryName))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var skill = list[i];
                    if (skill != null && string.Equals(skill.name, primaryName, StringComparison.Ordinal))
                        return skill;
                }
            }
            return list[0];
        }

        private static void AfterRunDaily()
        {
            var sim = activeSimulation;
            var current = logic;
            if (sim == null || current == null) return;
            try
            {
                var list = EmployeeHelper.GetEmployeeInstances();
                if (list == null || list.Count == 0)
                {
                    current.ResolveDailyStandby(sim.State, Array.Empty<StandbyEmployeeSnapshot>(), CurrentDay(sim.State));
                    return;
                }

                var byId = new Dictionary<string, EmployeeInstance>(list.Count, StringComparer.Ordinal);
                var snapshots = new List<StandbyEmployeeSnapshot>(list.Count);

                for (int i = 0; i < list.Count; i++)
                {
                    var emp = list[i];
                    if (emp == null) continue;
                    emp.isReplaced = false;
                    if (emp.IsCandidate || string.IsNullOrEmpty(emp.id)) continue;

                    byId[emp.id] = emp;
                    var primary = FindPrimarySkill(emp);
                    string skillName = primary?.name ?? emp.GetPrimarySkill() ?? "";
                    double effectiveSkill = primary?.value ?? 0.0;
                    string residentId = NativeLabourMarket.TryGetResidentId(emp.id) ?? "";
                    var reg = emp.assignedAddress != null ? BuildingHelper.GetBuildingRegistration(emp.assignedAddress) : null;
                    string placeId = ResolveAddressPlaceId(sim.State, emp.assignedAddress);
                    string businessName = ResolveBusinessName(reg, emp.assignedAddress);
                    string employeeName = !string.IsNullOrWhiteSpace(emp.characterData?.name) ? emp.characterData!.name : emp.id;
                    double scheduledHours = ComputeScheduledHoursToday(emp, reg);

                    snapshots.Add(new StandbyEmployeeSnapshot(
                        emp.id,
                        residentId,
                        employeeName,
                        placeId,
                        businessName,
                        emp.assignedHrManagerPlanId ?? "",
                        skillName,
                        effectiveSkill,
                        emp.hourlyWage,
                        scheduledHours,
                        emp.isAbsent,
                        emp.isTrainingDay,
                        emp.IsCandidate));
                }

                int day = CurrentDay(sim.State);
                var resolution = current.ResolveDailyStandby(sim.State, snapshots, day);

                for (int i = 0; i < resolution.Assignments.Count; i++)
                {
                    var assignment = resolution.Assignments[i];
                    if (byId.TryGetValue(assignment.AbsentEmployeeId, out var absentEmp))
                        absentEmp.isReplaced = true;

                    var data = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["business"] = current.GetBusinessDisplayName(assignment.BusinessPlaceId),
                        ["standby"] = current.GetEmployeeDisplayName(assignment.StandbyEmployeeId),
                        ["employee"] = current.GetEmployeeDisplayName(assignment.AbsentEmployeeId),
                        ["skill"] = FormatSkillLabel(assignment.SkillName)
                    };
                    Notifications.Show(
                        NotificationType.Info,
                        "persistentcity_standby_called_in",
                        data,
                        10f,
                        "pc:calledin:" + day.ToString(CultureInfo.InvariantCulture) + ":" + assignment.AbsentEmployeeId);
                }

                for (int i = 0; i < resolution.UncoveredAlerts.Count; i++)
                {
                    var alert = resolution.UncoveredAlerts[i];
                    string absentName = !string.IsNullOrWhiteSpace(alert.AbsentEmployeeName)
                        ? alert.AbsentEmployeeName : current.GetEmployeeDisplayName(alert.AbsentEmployeeId);
                    var data = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["business"] = current.GetBusinessDisplayName(alert.BusinessPlaceId),
                        ["employee"] = absentName,
                        ["skill"] = FormatSkillLabel(alert.SkillName)
                    };
                    Notifications.Show(
                        NotificationType.Warning,
                        "persistentcity_standby_uncovered",
                        data,
                        12f,
                        "pc:uncovered:" + day.ToString(CultureInfo.InvariantCulture) + ":" + alert.AbsentEmployeeId);
                }
            }
            catch (Exception error)
            {
                warning?.Invoke("Standby daily hook failed: " + error.Message);
            }
        }

        private static bool BeforePayWage(EmployeeInstance? __instance, out PayWageRestore __state)
        {
            __state = default;
            var current = logic;
            if (current == null || __instance == null || string.IsNullOrEmpty(__instance.id)) return true;
            try
            {
                if (!current.TryGetPayrollOverride(__instance.id, out double overridePay)) return true;
                if (overridePay <= 0.0) return false;

                __state = new PayWageRestore(
                    active: true,
                    workedHours: __instance.workedHoursToday,
                    hourlyWage: __instance.hourlyWage,
                    isReplaced: __instance.isReplaced);
                __instance.workedHoursToday = 1;
                __instance.hourlyWage = (float)overridePay;
                __instance.isReplaced = false;
                return true;
            }
            catch (Exception error)
            {
                warning?.Invoke("Standby payroll prefix failed: " + error.Message);
                return true;
            }
        }

        private static void FinallyPayWage(EmployeeInstance? __instance, PayWageRestore __state)
        {
            if (!__state.Active || __instance == null) return;
            __instance.workedHoursToday = __state.WorkedHours;
            __instance.hourlyWage = __state.HourlyWage;
            __instance.isReplaced = __state.IsReplaced;
        }

        private static bool BeforeTrainEmployees(HrManagerPlan? __instance)
        {
            var sim = activeSimulation;
            var current = logic;
            if (sim == null || current == null || __instance == null) return true;
            try
            {
                if (__instance.trainingTarget <= 0 || __instance.assignedEmployees == null || __instance.assignedEmployees.Count == 0)
                    return false;

                int day = CurrentDay(sim.State);
                var trainables = new List<HrTrainableEmployee>(__instance.assignedEmployees.Count);
                var empById = new Dictionary<string, EmployeeInstance>(__instance.assignedEmployees.Count, StringComparer.Ordinal);
                var previousTrainingDays = new Dictionary<string, int>(__instance.assignedEmployees.Count, StringComparer.Ordinal);
                int availableStandbyCount = 0;

                for (int i = 0; i < __instance.assignedEmployees.Count; i++)
                {
                    string empId = __instance.assignedEmployees[i];
                    if (string.IsNullOrEmpty(empId)) continue;
                    var emp = EmployeeHelper.GetEmployeeById(empId, false);
                    if (emp == null || emp.IsCandidate || string.IsNullOrEmpty(emp.id)) continue;

                    empById[emp.id] = emp;
                    var primary = FindPrimarySkill(emp);
                    string skillName = primary?.name ?? emp.GetPrimarySkill() ?? "";
                    string residentId = NativeLabourMarket.TryGetResidentId(emp.id) ?? "";
                    string placeId = ResolveAddressPlaceId(sim.State, emp.assignedAddress);
                    var reg = emp.assignedAddress != null ? BuildingHelper.GetBuildingRegistration(emp.assignedAddress) : null;
                    double scheduledHours = ComputeScheduledHoursToday(emp, reg);
                    bool explicitStandby = sim.State.Labour.IsStandbyEmployee(emp.id);
                    bool alreadyTraining = emp.isTrainingDay || emp.trainingSession != null;

                    if (!emp.isAbsent && !alreadyTraining && (explicitStandby || scheduledHours <= 0.0))
                        availableStandbyCount++;

                    var skillRec = !string.IsNullOrEmpty(residentId) && !string.IsNullOrEmpty(skillName)
                        ? sim.State.Labour.GetSkill(residentId, skillName) : null;
                    double permanent = skillRec != null ? skillRec.PermanentMastery : (primary?.value ?? 0.0);
                    double decayedBoost = skillRec != null ? LabourSkills.DecayedTempBoost(skillRec, day) : 0.0;
                    double effective = skillRec != null ? LabourSkills.EffectiveSkill(skillRec, day) : (primary?.value ?? 0.0);
                    int lastAutoDay = sim.State.Labour.GetLastAutoTrainingDay(emp.id);
                    previousTrainingDays[emp.id] = lastAutoDay;

                    trainables.Add(new HrTrainableEmployee
                    {
                        EmployeeId = emp.id,
                        ResidentId = residentId,
                        BusinessPlaceId = placeId,
                        SkillName = skillName,
                        PermanentMastery = permanent,
                        DecayedTempBoost = decayedBoost,
                        EffectiveSkill = effective,
                        LastTrainingDay = lastAutoDay,
                        IsAbsentToday = emp.isAbsent,
                        IsAlreadyTraining = alreadyTraining,
                        IsStandby = explicitStandby
                    });
                }

                var planInput = new HrTrainingPlanInput
                {
                    HrPlanId = __instance.id ?? "",
                    TrainingTarget = __instance.trainingTarget,
                    MaxConcurrentTraineesPerBusiness = 1,
                    AvailableStandbyCount = availableStandbyCount
                };

                var selected = current.SelectHrAutoTrainees(sim.State, planInput, trainables, day);
                float multiplier = __instance.TrainingPriceMultiplier > 0f
                    && !float.IsNaN(__instance.TrainingPriceMultiplier)
                    && !float.IsInfinity(__instance.TrainingPriceMultiplier)
                    ? __instance.TrainingPriceMultiplier : 1f;

                for (int i = 0; i < selected.Count; i++)
                {
                    var item = selected[i];
                    if (!empById.TryGetValue(item.EmployeeId, out var emp) || string.IsNullOrWhiteSpace(item.SkillName))
                    {
                        RestoreAutoTrainingDay(sim.State, item.EmployeeId, previousTrainingDays);
                        continue;
                    }

                    float baseCost = EmployeeHelper.GetTrainingCost(emp, item.SkillName, EmployeeHelper.EmployeeTrainingSkillIncrease);
                    float totalCost = baseCost > 0f && !float.IsNaN(baseCost) && !float.IsInfinity(baseCost)
                        ? baseCost * multiplier : 0f;

                    if (totalCost > 0f)
                    {
                        var save = SaveGameManager.Current;
                        if (save == null || save.Money < totalCost)
                        {
                            RestoreAutoTrainingDay(sim.State, item.EmployeeId, previousTrainingDays);
                            continue;
                        }
                        var txData = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["employee"] = !string.IsNullOrWhiteSpace(emp.characterData?.name) ? emp.characterData!.name : emp.id,
                            ["skill"] = item.SkillName
                        };
                        var txInfo = new TransactionInfo("Expense", "Training", txData);
                        bool charged = GameManager.ChangeMoneySafe(-totalCost, txInfo, day, emp.assignedAddress, force: false, showNotification: false);
                        if (!charged)
                        {
                            RestoreAutoTrainingDay(sim.State, item.EmployeeId, previousTrainingDays);
                            continue;
                        }
                    }

                    emp.trainingSession = new TrainingInstance
                    {
                        skill = item.SkillName,
                        startDay = day
                    };
                    emp.isTrainingDay = true;
                }

                return false;
            }
            catch (Exception error)
            {
                warning?.Invoke("HR auto-training hook failed: " + error.Message);
                return false;
            }
        }

        private static void RestoreAutoTrainingDay(CityState state, string employeeId, Dictionary<string, int> previousTrainingDays)
        {
            if (previousTrainingDays.TryGetValue(employeeId, out int previous) && previous >= 0)
                state.Labour.RecordAutoTrainingDay(employeeId, previous);
            else
                state.Labour.ClearAutoTrainingDay(employeeId);
        }

        private static double ComputeScheduledHoursToday(EmployeeInstance emp, BuildingRegistration? reg)
        {
            if (reg == null) return 0.0;
            var today = BuildingHelper.GetTodaySchedule(reg);
            if (today == null || !today.isOpen || today.workShifts == null) return 0.0;
            double hours = emp.GetWorkingHoursOnDay(today);
            return hours > 0.0 && Position.Finite(hours) ? hours : 0.0;
        }

        private static string ResolveAddressPlaceId(CityState state, Address? address)
        {
            if (address == null || string.IsNullOrWhiteSpace(address.streetName)) return "";
            return StandbyBridgeLogic.ResolvePlaceId(state, address.streetName, address.streetNumber);
        }

        private static string ResolveBusinessName(BuildingRegistration? reg, Address? address)
        {
            if (reg != null && !string.IsNullOrWhiteSpace(reg.BusinessName)) return reg.BusinessName;
            if (address != null && !string.IsNullOrWhiteSpace(address.streetName))
                return address.streetName + " " + address.streetNumber.ToString(CultureInfo.InvariantCulture);
            return "Your business";
        }

        private static string FormatSkillLabel(string? skillName)
        {
            if (string.IsNullOrWhiteSpace(skillName)) return "general work";
            try
            {
                string localized = LocalizorManager.Localize(skillName!, (object?)null).ToString();
                if (!string.IsNullOrWhiteSpace(localized) && !string.Equals(localized, skillName, StringComparison.Ordinal))
                    return localized;
            }
            catch (Exception)
            {
            }
            return ResidentInsight.HumanizeSkillName(skillName);
        }

        private static int CurrentDay(CityState state)
        {
            var save = SaveGameManager.Current;
            if (save != null && save.Day >= 0) return save.Day;
            return Math.Max(0, (int)(state.Minute / 1440.0));
        }
    }
}
