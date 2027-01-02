using System;
using System.Collections.Generic;
using System.Globalization;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal readonly struct StandbyEmployeeSnapshot
    {
        public StandbyEmployeeSnapshot(
            string employeeId,
            string residentId,
            string employeeName,
            string businessPlaceId,
            string businessName,
            string hrPlanId,
            string skillName,
            double effectiveSkill,
            double hourlyWage,
            int assignedWeeklyHours,
            double scheduledHoursToday,
            bool isAbsentToday,
            bool isTrainingDay,
            bool isCandidate = false)
        {
            EmployeeId = employeeId;
            ResidentId = residentId;
            EmployeeName = employeeName;
            BusinessPlaceId = businessPlaceId;
            BusinessName = businessName;
            HrPlanId = hrPlanId;
            SkillName = skillName;
            EffectiveSkill = effectiveSkill;
            HourlyWage = hourlyWage;
            AssignedWeeklyHours = assignedWeeklyHours;
            ScheduledHoursToday = scheduledHoursToday;
            IsAbsentToday = isAbsentToday;
            IsTrainingDay = isTrainingDay;
            IsCandidate = isCandidate;
        }

        public string EmployeeId { get; }
        public string ResidentId { get; }
        public string EmployeeName { get; }
        public string BusinessPlaceId { get; }
        public string BusinessName { get; }
        public string HrPlanId { get; }
        public string SkillName { get; }
        public double EffectiveSkill { get; }
        public double HourlyWage { get; }
        public int AssignedWeeklyHours { get; }
        public double ScheduledHoursToday { get; }
        public bool IsAbsentToday { get; }
        public bool IsTrainingDay { get; }
        public bool IsCandidate { get; }
    }

    internal readonly struct StandbyToggleEntry
    {
        public StandbyToggleEntry(string employeeId, string employeeName, string skillName, string businessName, bool isStandby)
        {
            EmployeeId = employeeId;
            EmployeeName = employeeName;
            SkillName = skillName;
            BusinessName = businessName;
            IsStandby = isStandby;
            ButtonLabel = isStandby ? "Standby: ON" : "Standby: OFF";
            RowLabel = employeeName + " (" + skillName + ") — " + businessName;
        }

        public string EmployeeId { get; }
        public string EmployeeName { get; }
        public string SkillName { get; }
        public string BusinessName { get; }
        public bool IsStandby { get; }
        public string ButtonLabel { get; }
        public string RowLabel { get; }
    }

    internal sealed class StandbyBridgeLogic
    {
        private const int MaxListedPanelEvents = 5;

        private readonly HashSet<string> coveredAbsentEmployeeIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, StandbyAssignment> calledInStandbyById = new Dictionary<string, StandbyAssignment>(StringComparer.Ordinal);
        private readonly Dictionary<string, StandbyRetainerCharge> idleRetainerById = new Dictionary<string, StandbyRetainerCharge>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> employeeNamesById = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> businessNamesByPlaceId = new Dictionary<string, string>(StringComparer.Ordinal);

        public DailyStandbyResolution LastResolution { get; private set; } = new DailyStandbyResolution();
        public int LastResolvedDay { get; private set; } = -1;
        public int LastStandbyBenchCount { get; private set; }
        public IReadOnlyCollection<string> CoveredAbsentEmployeeIds => coveredAbsentEmployeeIds;
        public IReadOnlyDictionary<string, StandbyAssignment> CalledInStandbyById => calledInStandbyById;
        public IReadOnlyDictionary<string, StandbyRetainerCharge> IdleRetainerById => idleRetainerById;

        public void Reset()
        {
            coveredAbsentEmployeeIds.Clear();
            calledInStandbyById.Clear();
            idleRetainerById.Clear();
            employeeNamesById.Clear();
            businessNamesByPlaceId.Clear();
            LastResolution = new DailyStandbyResolution();
            LastResolvedDay = -1;
            LastStandbyBenchCount = 0;
        }

        public static bool IsEligibleForStandbyBench(bool hasBusiness, bool explicitStandby, int assignedWeeklyHours, double scheduledHoursToday, bool isUnavailable)
        {
            if (!hasBusiness || isUnavailable) return false;
            double scheduled = Position.Finite(scheduledHoursToday) && scheduledHoursToday > 0.0 ? scheduledHoursToday : 0.0;
            if (scheduled > 0.0) return false;
            return explicitStandby || assignedWeeklyHours <= 0;
        }

        public DailyStandbyResolution ResolveDailyStandby(CityState state, IReadOnlyList<StandbyEmployeeSnapshot> employees, int day)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            int safeDay = Math.Max(0, day);

            coveredAbsentEmployeeIds.Clear();
            calledInStandbyById.Clear();
            idleRetainerById.Clear();
            employeeNamesById.Clear();
            businessNamesByPlaceId.Clear();
            LastResolvedDay = safeDay;

            if (employees == null || employees.Count == 0)
            {
                LastResolution = new DailyStandbyResolution();
                LastStandbyBenchCount = 0;
                return LastResolution;
            }

            var bench = new List<StandbyWorkerRecord>();
            var absences = new List<AbsentShiftRequest>();

            for (int i = 0; i < employees.Count; i++)
            {
                var emp = employees[i];
                if (emp.IsCandidate || string.IsNullOrEmpty(emp.EmployeeId)) continue;

                if (!string.IsNullOrWhiteSpace(emp.EmployeeName))
                    employeeNamesById[emp.EmployeeId] = emp.EmployeeName;
                if (!string.IsNullOrWhiteSpace(emp.BusinessPlaceId) && !string.IsNullOrWhiteSpace(emp.BusinessName))
                    businessNamesByPlaceId[emp.BusinessPlaceId] = emp.BusinessName;

                bool hasBusiness = !string.IsNullOrWhiteSpace(emp.BusinessPlaceId);
                bool explicitStandby = state.Labour.IsStandbyEmployee(emp.EmployeeId);
                bool unavailable = emp.IsAbsentToday || emp.IsTrainingDay;
                double scheduledHours = Position.Finite(emp.ScheduledHoursToday) && emp.ScheduledHoursToday > 0.0
                    ? emp.ScheduledHoursToday : 0.0;

                if (unavailable)
                {
                    absences.Add(new AbsentShiftRequest
                    {
                        AbsentEmployeeId = emp.EmployeeId,
                        AbsentEmployeeName = emp.EmployeeName ?? "",
                        BusinessPlaceId = emp.BusinessPlaceId ?? "",
                        HrPlanId = emp.HrPlanId ?? "",
                        SkillName = emp.SkillName ?? "",
                        ShiftHours = scheduledHours,
                        Reason = emp.IsTrainingDay ? AbsenceReason.Training : AbsenceReason.Sick
                    });
                }
                else if (IsEligibleForStandbyBench(hasBusiness, explicitStandby, emp.AssignedWeeklyHours, scheduledHours, isUnavailable: false))
                {
                    bench.Add(new StandbyWorkerRecord
                    {
                        EmployeeId = emp.EmployeeId,
                        ResidentId = emp.ResidentId ?? "",
                        BusinessPlaceId = emp.BusinessPlaceId ?? "",
                        HrPlanId = emp.HrPlanId ?? "",
                        SkillName = emp.SkillName ?? "",
                        EffectiveSkill = emp.EffectiveSkill,
                        HourlyWage = emp.HourlyWage,
                        ExplicitStandby = explicitStandby
                    });
                }
            }

            var resolution = StandbyBench.ResolveDay(bench, absences);
            LastResolution = resolution;
            LastStandbyBenchCount = bench.Count;

            for (int i = 0; i < resolution.Assignments.Count; i++)
            {
                var assignment = resolution.Assignments[i];
                if (!string.IsNullOrEmpty(assignment.AbsentEmployeeId))
                    coveredAbsentEmployeeIds.Add(assignment.AbsentEmployeeId);
                if (!string.IsNullOrEmpty(assignment.StandbyEmployeeId))
                    calledInStandbyById[assignment.StandbyEmployeeId] = assignment;
            }

            for (int i = 0; i < resolution.Retainers.Count; i++)
            {
                var retainer = resolution.Retainers[i];
                if (!string.IsNullOrEmpty(retainer.StandbyEmployeeId))
                    idleRetainerById[retainer.StandbyEmployeeId] = retainer;
            }

            return resolution;
        }

        public List<HrScheduledTraining> SelectHrAutoTrainees(
            CityState state,
            HrTrainingPlanInput plan,
            IReadOnlyList<HrTrainableEmployee> employees,
            int day)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (employees == null) throw new ArgumentNullException(nameof(employees));
            int safeDay = Math.Max(0, day);

            return HrAutoTraining.SelectDailyTrainees(plan, employees, safeDay);
        }

        public void RecordAutoTrainingCompleted(CityState state, string employeeId, int day)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            state.Labour.RecordAutoTrainingDay(employeeId, Math.Max(0, day));
        }

        public bool ToggleStandby(CityState state, string employeeId)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            bool next = !state.Labour.IsStandbyEmployee(employeeId);
            state.Labour.SetStandbyEmployee(employeeId, next);
            return next;
        }

        public double? CalculateDailyPayrollOverride(string employeeId, double vanillaWage)
        {
            if (string.IsNullOrEmpty(employeeId)) return null;
            if (coveredAbsentEmployeeIds.Contains(employeeId)) return 0.0;
            if (calledInStandbyById.TryGetValue(employeeId, out var assignment)) return assignment.CalledInPay;
            if (idleRetainerById.TryGetValue(employeeId, out var retainer)) return retainer.RetainerPay;
            return null;
        }

        public bool TryGetPayrollOverride(string employeeId, out double overridePay)
        {
            double? value = CalculateDailyPayrollOverride(employeeId, 0.0);
            if (value.HasValue)
            {
                overridePay = value.Value;
                return true;
            }
            overridePay = 0.0;
            return false;
        }

        public bool IsCoveredAbsent(string employeeId)
            => !string.IsNullOrEmpty(employeeId) && coveredAbsentEmployeeIds.Contains(employeeId);

        public bool TryGetCalledInAssignment(string employeeId, out StandbyAssignment assignment)
        {
            if (!string.IsNullOrEmpty(employeeId) && calledInStandbyById.TryGetValue(employeeId, out var found))
            {
                assignment = found;
                return true;
            }
            assignment = null!;
            return false;
        }

        public bool TryGetIdleRetainer(string employeeId, out StandbyRetainerCharge retainer)
        {
            if (!string.IsNullOrEmpty(employeeId) && idleRetainerById.TryGetValue(employeeId, out var found))
            {
                retainer = found;
                return true;
            }
            retainer = null!;
            return false;
        }

        public string GetEmployeeDisplayName(string employeeId)
        {
            if (!string.IsNullOrEmpty(employeeId) && employeeNamesById.TryGetValue(employeeId, out var name) && !string.IsNullOrWhiteSpace(name))
                return name;
            return string.IsNullOrWhiteSpace(employeeId) ? "Employee" : employeeId;
        }

        public string GetBusinessDisplayName(string businessPlaceId)
        {
            if (!string.IsNullOrEmpty(businessPlaceId) && businessNamesByPlaceId.TryGetValue(businessPlaceId, out var name) && !string.IsNullOrWhiteSpace(name))
                return name;
            return string.IsNullOrWhiteSpace(businessPlaceId) ? "Your business" : businessPlaceId;
        }

        public IReadOnlyList<string> BuildLabourPanelLines(CityState state, int day, EmployerRatingSummary rating)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var lines = new List<string>(8);
            var ic = CultureInfo.InvariantCulture;

            lines.Add("Living Labour Market & Standby");
            lines.Add("Employer rating: " + rating.Rating.ToString("F1", ic) + " / 100 (insurance +"
                + rating.InsuranceBoost.ToString("F1", ic) + ", bonuses +"
                + rating.BonusBoost.ToString("F1", ic) + ", firing -"
                + rating.FiringPenalty.ToString("F1", ic) + "; wage discount "
                + (rating.BonusWageDiscount * 100.0).ToString("F1", ic) + "%)");

            int covered = LastResolution.Assignments.Count;
            int uncovered = LastResolution.UncoveredAlerts.Count;
            int retainers = LastResolution.Retainers.Count;
            int tracked = Math.Max(rating.BoundEmployeeCount, state.Labour.PlayerEmployerCount);
            lines.Add("Player-hired residents: " + tracked.ToString(ic)
                + "; explicit standby: " + state.Labour.StandbyEmployeeCount.ToString(ic)
                + "; standby bench today: " + LastStandbyBenchCount.ToString(ic)
                + " (" + covered.ToString(ic) + " covered, "
                + uncovered.ToString(ic) + " uncovered, "
                + retainers.ToString(ic) + " idle retainers)");

            int shownCovered = Math.Min(covered, MaxListedPanelEvents);
            for (int i = 0; i < shownCovered; i++)
            {
                var a = LastResolution.Assignments[i];
                string standbyName = GetEmployeeDisplayName(a.StandbyEmployeeId);
                string absentName = GetEmployeeDisplayName(a.AbsentEmployeeId);
                string skill = ResidentInsight.HumanizeSkillName(a.SkillName);
                lines.Add("  Covered: " + standbyName + " covered " + absentName + "'s " + skill
                    + " shift (" + a.ShiftHours.ToString("F0", ic) + "h, $" + a.CalledInPay.ToString("F0", ic) + ")");
            }

            int shownUncovered = Math.Min(uncovered, MaxListedPanelEvents);
            for (int i = 0; i < shownUncovered; i++)
            {
                var u = LastResolution.UncoveredAlerts[i];
                string absentName = !string.IsNullOrWhiteSpace(u.AbsentEmployeeName)
                    ? u.AbsentEmployeeName : GetEmployeeDisplayName(u.AbsentEmployeeId);
                string business = GetBusinessDisplayName(u.BusinessPlaceId);
                string skill = ResidentInsight.HumanizeSkillName(u.SkillName);
                lines.Add("  Uncovered: " + absentName + "'s " + skill + " shift at " + business
                    + " had no standby worker (" + u.ShiftHours.ToString("F0", ic) + "h)");
            }

            return lines;
        }

        public static string ResolvePlaceId(CityState state, string? streetName, int streetNumber)
        {
            if (string.IsNullOrWhiteSpace(streetName)) return "";
            string key = "address:" + Uri.EscapeDataString(streetName) + ":" + streetNumber.ToString(CultureInfo.InvariantCulture);
            if (state != null)
            {
                string prefix = key + ":";
                for (int i = 0; i < state.Places.Count; i++)
                {
                    var place = state.Places[i];
                    if (place.Id.StartsWith(prefix, StringComparison.Ordinal))
                        return place.Id;
                }
            }
            return key + ":shop";
        }
    }
}
