using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum HrTrainingReason
    {
        BelowTarget = 0,
        BoostRefresh = 1
    }

    public sealed class HrTrainableEmployee
    {
        public string EmployeeId { get; set; } = "";
        public string ResidentId { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double PermanentMastery { get; set; }
        public double DecayedTempBoost { get; set; }
        public double EffectiveSkill { get; set; }
        public int LastTrainingDay { get; set; } = -1;
        public bool IsAbsentToday { get; set; }
        public bool IsAlreadyTraining { get; set; }
        public bool IsStandby { get; set; }
    }

    public sealed class HrTrainingPlanInput
    {
        public string HrPlanId { get; set; } = "";
        public double TrainingTarget { get; set; }
        public int MaxConcurrentTraineesPerBusiness { get; set; } = 1;
        public int AvailableStandbyCount { get; set; }
    }

    public sealed class HrScheduledTraining
    {
        public string EmployeeId { get; set; } = "";
        public string ResidentId { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public HrTrainingReason Reason { get; set; }
    }

    public static class HrAutoTraining
    {
        public const int MinAutoTrainingIntervalDays = 25;
        public const double RefreshBoostThreshold = 2.0;
        public const double EffectiveTargetCeiling = LabourSkills.MaxPermanentMastery;

        private readonly struct EligibleCandidate
        {
            public readonly HrTrainableEmployee Employee;
            public readonly HrTrainingReason Reason;
            public readonly double SkillGap;
            public readonly double DecayedBoost;

            public EligibleCandidate(HrTrainableEmployee employee, HrTrainingReason reason, double skillGap, double decayedBoost)
            {
                Employee = employee;
                Reason = reason;
                SkillGap = skillGap;
                DecayedBoost = decayedBoost;
            }
        }

        public static List<HrScheduledTraining> SelectDailyTrainees(
            HrTrainingPlanInput plan,
            IReadOnlyList<HrTrainableEmployee> employees,
            int day)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (employees == null) throw new ArgumentNullException(nameof(employees));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));

            var selected = new List<HrScheduledTraining>();
            if (!Position.Finite(plan.TrainingTarget) || plan.TrainingTarget <= 0.0) return selected;
            int perBusinessCap = plan.MaxConcurrentTraineesPerBusiness;
            if (perBusinessCap <= 0) return selected;

            int planCap = plan.AvailableStandbyCount > 0
                ? plan.AvailableStandbyCount
                : Math.Max(1, perBusinessCap);

            double cappedTarget = Math.Min(plan.TrainingTarget, EffectiveTargetCeiling);

            var activeByBusiness = new Dictionary<string, int>(StringComparer.Ordinal);
            int activeTotal = 0;
            var eligible = new List<EligibleCandidate>();

            for (int i = 0; i < employees.Count; i++)
            {
                var emp = employees[i];
                if (emp == null || string.IsNullOrEmpty(emp.EmployeeId)) continue;
                string businessId = emp.BusinessPlaceId ?? "";

                if (emp.IsAlreadyTraining)
                {
                    activeTotal++;
                    activeByBusiness.TryGetValue(businessId, out int count);
                    activeByBusiness[businessId] = count + 1;
                    continue;
                }

                if (emp.IsAbsentToday || emp.IsStandby) continue;
                if (emp.LastTrainingDay >= 0 && day - emp.LastTrainingDay < MinAutoTrainingIntervalDays) continue;

                double permanent = LabourSkills.Clamp(emp.PermanentMastery, 0.0, LabourSkills.MaxPermanentMastery);
                double effective = LabourSkills.Clamp(emp.EffectiveSkill, 0.0, LabourSkills.MaxEffectiveSkill);
                double boost = Position.Finite(emp.DecayedTempBoost) && emp.DecayedTempBoost > 0.0 ? emp.DecayedTempBoost : 0.0;

                if (permanent >= cappedTarget && effective >= cappedTarget) continue;

                if (effective < cappedTarget)
                {
                    eligible.Add(new EligibleCandidate(emp, HrTrainingReason.BelowTarget, cappedTarget - effective, boost));
                }
                else if (boost <= RefreshBoostThreshold && (emp.LastTrainingDay < 0 || day - emp.LastTrainingDay >= MinAutoTrainingIntervalDays))
                {
                    eligible.Add(new EligibleCandidate(emp, HrTrainingReason.BoostRefresh, 0.0, boost));
                }
            }

            if (eligible.Count == 0 || activeTotal >= planCap) return selected;

            eligible.Sort(CompareCandidates);

            for (int i = 0; i < eligible.Count && activeTotal < planCap; i++)
            {
                var candidate = eligible[i];
                var emp = candidate.Employee;
                string businessId = emp.BusinessPlaceId ?? "";
                activeByBusiness.TryGetValue(businessId, out int businessCount);
                if (businessCount >= perBusinessCap) continue;

                activeByBusiness[businessId] = businessCount + 1;
                activeTotal++;
                selected.Add(new HrScheduledTraining
                {
                    EmployeeId = emp.EmployeeId,
                    ResidentId = emp.ResidentId ?? "",
                    BusinessPlaceId = businessId,
                    SkillName = emp.SkillName ?? "",
                    Reason = candidate.Reason
                });
            }

            return selected;
        }

        private static int CompareCandidates(EligibleCandidate a, EligibleCandidate b)
        {
            int cmp = b.SkillGap.CompareTo(a.SkillGap);
            if (cmp != 0) return cmp;
            cmp = a.DecayedBoost.CompareTo(b.DecayedBoost);
            if (cmp != 0) return cmp;
            cmp = a.Employee.LastTrainingDay.CompareTo(b.Employee.LastTrainingDay);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.Employee.EmployeeId ?? "", b.Employee.EmployeeId ?? "");
        }
    }
}
