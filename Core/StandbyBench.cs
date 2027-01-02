using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum AbsenceReason
    {
        Sick = 0,
        Training = 1
    }

    public sealed class StandbyWorkerRecord
    {
        public string EmployeeId { get; set; } = "";
        public string ResidentId { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public string HrPlanId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double EffectiveSkill { get; set; }
        public double HourlyWage { get; set; }
        public bool ExplicitStandby { get; set; }
    }

    public sealed class AbsentShiftRequest
    {
        public string AbsentEmployeeId { get; set; } = "";
        public string AbsentEmployeeName { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public string HrPlanId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double ShiftHours { get; set; }
        public AbsenceReason Reason { get; set; }
    }

    public sealed class StandbyAssignment
    {
        public string AbsentEmployeeId { get; set; } = "";
        public string StandbyEmployeeId { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double ShiftHours { get; set; }
        public double CalledInPay { get; set; }
    }

    public sealed class UncoveredShiftAlert
    {
        public string AbsentEmployeeId { get; set; } = "";
        public string AbsentEmployeeName { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double ShiftHours { get; set; }
        public AbsenceReason Reason { get; set; }
    }

    public sealed class StandbyRetainerCharge
    {
        public string StandbyEmployeeId { get; set; } = "";
        public string BusinessPlaceId { get; set; } = "";
        public double RetainerHours { get; set; }
        public double RetainerRateFraction { get; set; }
        public double RetainerPay { get; set; }
    }

    public sealed class DailyStandbyResolution
    {
        public List<StandbyAssignment> Assignments { get; } = new List<StandbyAssignment>();
        public List<UncoveredShiftAlert> UncoveredAlerts { get; } = new List<UncoveredShiftAlert>();
        public List<StandbyRetainerCharge> Retainers { get; } = new List<StandbyRetainerCharge>();
    }

    public static class StandbyBench
    {
        public const double DefaultRetainerHours = 8.0;
        public const double DefaultRetainerFraction = 0.25;
        public const double MaxShiftHours = 24.0;

        private readonly struct SkillScopeKey : IEquatable<SkillScopeKey>
        {
            public readonly string SkillName;
            public readonly string ScopeId;

            public SkillScopeKey(string skillName, string scopeId)
            {
                SkillName = skillName;
                ScopeId = scopeId;
            }

            public bool Equals(SkillScopeKey other)
                => string.Equals(SkillName, other.SkillName, StringComparison.Ordinal)
                && string.Equals(ScopeId, other.ScopeId, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is SkillScopeKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (StringComparer.Ordinal.GetHashCode(SkillName) * 397) ^ StringComparer.Ordinal.GetHashCode(ScopeId);
                }
            }
        }

        private sealed class CandidateBucket
        {
            public readonly List<int> Indices = new List<int>();
            public int Cursor;
        }

        public static DailyStandbyResolution ResolveDay(
            IReadOnlyList<StandbyWorkerRecord> bench,
            IReadOnlyList<AbsentShiftRequest> absences,
            double retainerHours = DefaultRetainerHours,
            double retainerRateFraction = DefaultRetainerFraction)
        {
            if (bench == null) throw new ArgumentNullException(nameof(bench));
            if (absences == null) throw new ArgumentNullException(nameof(absences));
            if (!Position.Finite(retainerHours) || retainerHours < 0.0 || retainerHours > MaxShiftHours)
                throw new ArgumentOutOfRangeException(nameof(retainerHours));
            if (!Position.Finite(retainerRateFraction) || retainerRateFraction < 0.0 || retainerRateFraction > 1.0)
                throw new ArgumentOutOfRangeException(nameof(retainerRateFraction));

            var result = new DailyStandbyResolution();

            var workers = new List<StandbyWorkerRecord>(bench.Count);
            var seenBenchIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < bench.Count; i++)
            {
                var w = bench[i];
                if (w == null || string.IsNullOrEmpty(w.EmployeeId)) continue;
                if (!seenBenchIds.Add(w.EmployeeId)) continue;
                workers.Add(w);
            }

            var byLocal = new Dictionary<SkillScopeKey, CandidateBucket>();
            var byHrPlan = new Dictionary<SkillScopeKey, CandidateBucket>();
            for (int i = 0; i < workers.Count; i++)
            {
                var w = workers[i];
                string skill = w.SkillName ?? "";
                if (skill.Length == 0) continue;
                string businessId = w.BusinessPlaceId ?? "";
                if (businessId.Length > 0)
                {
                    var key = new SkillScopeKey(skill, businessId);
                    if (!byLocal.TryGetValue(key, out var bucket))
                    {
                        bucket = new CandidateBucket();
                        byLocal.Add(key, bucket);
                    }
                    bucket.Indices.Add(i);
                }
                string hrPlanId = w.HrPlanId ?? "";
                if (hrPlanId.Length > 0)
                {
                    var key = new SkillScopeKey(skill, hrPlanId);
                    if (!byHrPlan.TryGetValue(key, out var bucket))
                    {
                        bucket = new CandidateBucket();
                        byHrPlan.Add(key, bucket);
                    }
                    bucket.Indices.Add(i);
                }
            }

            Comparison<int> candidateComparison = (a, b) => CompareCandidates(workers[a], workers[b]);
            foreach (var bucket in byLocal.Values)
            {
                if (bucket.Indices.Count > 1) bucket.Indices.Sort(candidateComparison);
            }
            foreach (var bucket in byHrPlan.Values)
            {
                if (bucket.Indices.Count > 1) bucket.Indices.Sort(candidateComparison);
            }

            var sortedAbsences = new List<AbsentShiftRequest>(absences.Count);
            for (int i = 0; i < absences.Count; i++)
            {
                var a = absences[i];
                if (a == null) continue;
                sortedAbsences.Add(a);
            }
            sortedAbsences.Sort(CompareAbsences);

            var calledIn = new bool[workers.Count];
            for (int i = 0; i < sortedAbsences.Count; i++)
            {
                var absence = sortedAbsences[i];
                string skill = absence.SkillName ?? "";
                string businessId = absence.BusinessPlaceId ?? "";
                string hrPlanId = absence.HrPlanId ?? "";
                string absentId = absence.AbsentEmployeeId ?? "";
                double shiftHours = SanitizeHours(absence.ShiftHours);

                int chosenIndex = -1;
                if (skill.Length > 0 && businessId.Length > 0
                    && byLocal.TryGetValue(new SkillScopeKey(skill, businessId), out var localBucket))
                {
                    chosenIndex = TakeNextAvailable(localBucket, workers, calledIn, absentId);
                }

                if (chosenIndex < 0 && skill.Length > 0 && hrPlanId.Length > 0
                    && byHrPlan.TryGetValue(new SkillScopeKey(skill, hrPlanId), out var planBucket))
                {
                    chosenIndex = TakeNextAvailable(planBucket, workers, calledIn, absentId);
                }

                if (chosenIndex >= 0)
                {
                    calledIn[chosenIndex] = true;
                    var standby = workers[chosenIndex];
                    double wage = SanitizeWage(standby.HourlyWage);
                    result.Assignments.Add(new StandbyAssignment
                    {
                        AbsentEmployeeId = absentId,
                        StandbyEmployeeId = standby.EmployeeId,
                        BusinessPlaceId = businessId,
                        SkillName = skill,
                        ShiftHours = shiftHours,
                        CalledInPay = shiftHours * wage
                    });
                }
                else
                {
                    result.UncoveredAlerts.Add(new UncoveredShiftAlert
                    {
                        AbsentEmployeeId = absentId,
                        AbsentEmployeeName = absence.AbsentEmployeeName ?? "",
                        BusinessPlaceId = businessId,
                        SkillName = skill,
                        ShiftHours = shiftHours,
                        Reason = absence.Reason
                    });
                }
            }

            var idleWorkers = new List<StandbyWorkerRecord>();
            for (int i = 0; i < workers.Count; i++)
            {
                if (!calledIn[i]) idleWorkers.Add(workers[i]);
            }
            idleWorkers.Sort(CompareRetainerOrder);

            for (int i = 0; i < idleWorkers.Count; i++)
            {
                var standby = idleWorkers[i];
                double wage = SanitizeWage(standby.HourlyWage);
                result.Retainers.Add(new StandbyRetainerCharge
                {
                    StandbyEmployeeId = standby.EmployeeId,
                    BusinessPlaceId = standby.BusinessPlaceId ?? "",
                    RetainerHours = retainerHours,
                    RetainerRateFraction = retainerRateFraction,
                    RetainerPay = retainerHours * wage * retainerRateFraction
                });
            }

            return result;
        }

        private static int TakeNextAvailable(
            CandidateBucket bucket,
            List<StandbyWorkerRecord> workers,
            bool[] calledIn,
            string absentEmployeeId)
        {
            while (bucket.Cursor < bucket.Indices.Count && calledIn[bucket.Indices[bucket.Cursor]])
                bucket.Cursor++;

            for (int i = bucket.Cursor; i < bucket.Indices.Count; i++)
            {
                int workerIndex = bucket.Indices[i];
                if (calledIn[workerIndex]) continue;
                if (string.Equals(workers[workerIndex].EmployeeId, absentEmployeeId, StringComparison.Ordinal)) continue;
                if (i == bucket.Cursor) bucket.Cursor++;
                return workerIndex;
            }
            return -1;
        }

        private static int CompareCandidates(StandbyWorkerRecord a, StandbyWorkerRecord b)
        {
            double skillA = Position.Finite(a.EffectiveSkill) ? a.EffectiveSkill : 0.0;
            double skillB = Position.Finite(b.EffectiveSkill) ? b.EffectiveSkill : 0.0;
            int cmp = skillB.CompareTo(skillA);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.EmployeeId ?? "", b.EmployeeId ?? "");
        }

        private static int CompareAbsences(AbsentShiftRequest a, AbsentShiftRequest b)
        {
            int cmp = string.CompareOrdinal(a.BusinessPlaceId ?? "", b.BusinessPlaceId ?? "");
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(a.SkillName ?? "", b.SkillName ?? "");
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.AbsentEmployeeId ?? "", b.AbsentEmployeeId ?? "");
        }

        private static int CompareRetainerOrder(StandbyWorkerRecord a, StandbyWorkerRecord b)
        {
            int cmp = string.CompareOrdinal(a.BusinessPlaceId ?? "", b.BusinessPlaceId ?? "");
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.EmployeeId ?? "", b.EmployeeId ?? "");
        }

        private static double SanitizeHours(double hours)
            => !Position.Finite(hours) || hours <= 0.0 ? 0.0 : Math.Min(MaxShiftHours, hours);

        private static double SanitizeWage(double wage)
            => !Position.Finite(wage) || wage <= 0.0 ? 0.0 : wage;
    }
}
