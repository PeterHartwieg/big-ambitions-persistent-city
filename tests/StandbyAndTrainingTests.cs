using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class StandbyAndTrainingTests
{
    private static CityState BuildMinimalCity()
    {
        var places = new List<Place>
        {
            new Place { Id = "home-1", Name = "Apt 1", District = "Midtown", Kind = PlaceKind.Home, Position = new Position(100, 0, 0), Capacity = 20 },
            new Place { Id = "shop-1", Name = "Cafe 1", District = "Midtown", Kind = PlaceKind.Shop, Position = new Position(0, 0, 0), Capacity = 20, BusinessType = "ba:businesstype_coffeeshop" },
            new Place { Id = "work-1", Name = "Office 1", District = "Midtown", Kind = PlaceKind.Work, Position = new Position(300, 0, 0), Capacity = 20 },
            new Place { Id = "leisure-1", Name = "Park", District = "Midtown", Kind = PlaceKind.Leisure, Position = new Position(200, 0, 0), Capacity = 20 }
        };
        var identities = new List<CitizenIdentity>
        {
            new CitizenIdentity { Id = "res-00001", Name = "Alice", District = "Midtown", Age = 28, Female = true, Persona = Persona.Commuter, AppearanceSeed = 1 },
            new CitizenIdentity { Id = "res-00002", Name = "Bob", District = "Midtown", Age = 32, Female = false, Persona = Persona.Commuter, AppearanceSeed = 2 }
        };
        return Population.Create(identities, places, "standby-test", "rlo-1", 42, 480);
    }

    [Fact]
    public void LocalStandbyCoversSickShiftAtNormalPayWithoutRetainer()
    {
        var bench = new List<StandbyWorkerRecord>
        {
            new StandbyWorkerRecord
            {
                EmployeeId = "emp-sb-1",
                ResidentId = "res-1",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "CustomerService",
                EffectiveSkill = 65.0,
                HourlyWage = 20.0,
                ExplicitStandby = true
            },
            new StandbyWorkerRecord
            {
                EmployeeId = "emp-sb-idle",
                ResidentId = "res-2",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Cleaning",
                EffectiveSkill = 50.0,
                HourlyWage = 16.0,
                ExplicitStandby = true
            }
        };

        var absences = new List<AbsentShiftRequest>
        {
            new AbsentShiftRequest
            {
                AbsentEmployeeId = "emp-sick-1",
                AbsentEmployeeName = "Alex",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "CustomerService",
                ShiftHours = 8,
                Reason = AbsenceReason.Sick
            }
        };

        var res = StandbyBench.ResolveDay(bench, absences);

        Assert.Single(res.Assignments);
        Assert.Empty(res.UncoveredAlerts);
        Assert.Single(res.Retainers);

        var assignment = res.Assignments[0];
        Assert.Equal("emp-sick-1", assignment.AbsentEmployeeId);
        Assert.Equal("emp-sb-1", assignment.StandbyEmployeeId);
        Assert.Equal("shop-a", assignment.BusinessPlaceId);
        Assert.Equal("CustomerService", assignment.SkillName);
        Assert.Equal(8.0, assignment.ShiftHours);
        Assert.Equal(160.0, assignment.CalledInPay);

        var retainer = res.Retainers[0];
        Assert.Equal("emp-sb-idle", retainer.StandbyEmployeeId);
        Assert.Equal("shop-a", retainer.BusinessPlaceId);
        Assert.Equal(StandbyBench.DefaultRetainerHours, retainer.RetainerHours);
        Assert.Equal(StandbyBench.DefaultRetainerFraction, retainer.RetainerRateFraction);
        Assert.Equal(32.0, retainer.RetainerPay);
    }

    [Fact]
    public void PrefersLocalStandbyOverHigherSkillHrPlanFallbackAndFallsBackWhenLocalUnavailable()
    {
        var bench = new List<StandbyWorkerRecord>
        {
            new StandbyWorkerRecord
            {
                EmployeeId = "emp-hr-star",
                ResidentId = "res-star",
                BusinessPlaceId = "shop-b",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                EffectiveSkill = 90.0,
                HourlyWage = 30.0,
                ExplicitStandby = true
            },
            new StandbyWorkerRecord
            {
                EmployeeId = "emp-local",
                ResidentId = "res-local",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                EffectiveSkill = 55.0,
                HourlyWage = 18.0,
                ExplicitStandby = true
            }
        };

        var absences = new List<AbsentShiftRequest>
        {
            new AbsentShiftRequest
            {
                AbsentEmployeeId = "emp-a1",
                AbsentEmployeeName = "First",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                ShiftHours = 6,
                Reason = AbsenceReason.Training
            },
            new AbsentShiftRequest
            {
                AbsentEmployeeId = "emp-a2",
                AbsentEmployeeName = "Second",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                ShiftHours = 8,
                Reason = AbsenceReason.Sick
            }
        };

        var res = StandbyBench.ResolveDay(bench, absences);

        Assert.Equal(2, res.Assignments.Count);
        Assert.Empty(res.UncoveredAlerts);
        Assert.Empty(res.Retainers);

        Assert.Equal("emp-a1", res.Assignments[0].AbsentEmployeeId);
        Assert.Equal("emp-local", res.Assignments[0].StandbyEmployeeId);
        Assert.Equal(108.0, res.Assignments[0].CalledInPay);

        Assert.Equal("emp-a2", res.Assignments[1].AbsentEmployeeId);
        Assert.Equal("emp-hr-star", res.Assignments[1].StandbyEmployeeId);
        Assert.Equal(240.0, res.Assignments[1].CalledInPay);
    }

    [Fact]
    public void SkillMismatchAndSingleAssignmentCapEmitUncoveredShiftAlerts()
    {
        var bench = new List<StandbyWorkerRecord>
        {
            new StandbyWorkerRecord
            {
                EmployeeId = "emp-sb-sales",
                ResidentId = "res-1",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                EffectiveSkill = 60.0,
                HourlyWage = 20.0,
                ExplicitStandby = true
            }
        };

        var absences = new List<AbsentShiftRequest>
        {
            new AbsentShiftRequest
            {
                AbsentEmployeeId = "emp-law-1",
                AbsentEmployeeName = "Jordan",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Law",
                ShiftHours = 8,
                Reason = AbsenceReason.Sick
            },
            new AbsentShiftRequest
            {
                AbsentEmployeeId = "emp-sales-1",
                AbsentEmployeeName = "Taylor",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                ShiftHours = 8,
                Reason = AbsenceReason.Sick
            },
            new AbsentShiftRequest
            {
                AbsentEmployeeId = "emp-sales-2",
                AbsentEmployeeName = "Morgan",
                BusinessPlaceId = "shop-a",
                HrPlanId = "hr-1",
                SkillName = "Sales",
                ShiftHours = 6,
                Reason = AbsenceReason.Training
            }
        };

        var res = StandbyBench.ResolveDay(bench, absences);

        Assert.Single(res.Assignments);
        Assert.Equal("emp-sales-1", res.Assignments[0].AbsentEmployeeId);
        Assert.Equal("emp-sb-sales", res.Assignments[0].StandbyEmployeeId);

        Assert.Equal(2, res.UncoveredAlerts.Count);
        Assert.Contains(res.UncoveredAlerts, a => a.AbsentEmployeeId == "emp-law-1" && a.AbsentEmployeeName == "Jordan" && a.Reason == AbsenceReason.Sick);
        Assert.Contains(res.UncoveredAlerts, a => a.AbsentEmployeeId == "emp-sales-2" && a.AbsentEmployeeName == "Morgan" && a.Reason == AbsenceReason.Training && a.ShiftHours == 6.0);
        Assert.Empty(res.Retainers);
    }

    [Fact]
    public void StandbyResolutionIsDeterministicRegardlessOfInputOrder()
    {
        var benchA = new List<StandbyWorkerRecord>
        {
            new StandbyWorkerRecord { EmployeeId = "sb-2", BusinessPlaceId = "shop-1", SkillName = "Sales", EffectiveSkill = 70.0, HourlyWage = 20.0 },
            new StandbyWorkerRecord { EmployeeId = "sb-1", BusinessPlaceId = "shop-1", SkillName = "Sales", EffectiveSkill = 70.0, HourlyWage = 20.0 },
            new StandbyWorkerRecord { EmployeeId = "sb-3", BusinessPlaceId = "shop-1", SkillName = "Sales", EffectiveSkill = 85.0, HourlyWage = 25.0 }
        };
        var benchB = new List<StandbyWorkerRecord>(benchA);
        benchB.Reverse();

        var absencesA = new List<AbsentShiftRequest>
        {
            new AbsentShiftRequest { AbsentEmployeeId = "abs-b", BusinessPlaceId = "shop-1", SkillName = "Sales", ShiftHours = 8, Reason = AbsenceReason.Sick },
            new AbsentShiftRequest { AbsentEmployeeId = "abs-a", BusinessPlaceId = "shop-1", SkillName = "Sales", ShiftHours = 8, Reason = AbsenceReason.Sick }
        };
        var absencesB = new List<AbsentShiftRequest>(absencesA);
        absencesB.Reverse();

        var resA = StandbyBench.ResolveDay(benchA, absencesA);
        var resB = StandbyBench.ResolveDay(benchB, absencesB);

        Assert.Equal(2, resA.Assignments.Count);
        Assert.Equal("abs-a", resA.Assignments[0].AbsentEmployeeId);
        Assert.Equal("sb-3", resA.Assignments[0].StandbyEmployeeId);
        Assert.Equal("abs-b", resA.Assignments[1].AbsentEmployeeId);
        Assert.Equal("sb-1", resA.Assignments[1].StandbyEmployeeId);
        Assert.Single(resA.Retainers);
        Assert.Equal("sb-2", resA.Retainers[0].StandbyEmployeeId);

        Assert.Equal(resA.Assignments.Select(a => a.AbsentEmployeeId + ":" + a.StandbyEmployeeId),
            resB.Assignments.Select(a => a.AbsentEmployeeId + ":" + a.StandbyEmployeeId));
        Assert.Equal(resA.Retainers.Select(r => r.StandbyEmployeeId),
            resB.Retainers.Select(r => r.StandbyEmployeeId));
    }

    [Fact]
    public void StandbyResolutionScalesCleanlyAcrossTwoThousandWorkersAndFiveHundredAbsences()
    {
        var skills = new[] { "CustomerService", "Sales", "Cleaning", "Logistics", "Law" };
        var bench = new List<StandbyWorkerRecord>(2000);
        for (int i = 0; i < 2000; i++)
        {
            bench.Add(new StandbyWorkerRecord
            {
                EmployeeId = "sb-" + i.ToString("D5"),
                ResidentId = "res-" + i.ToString("D5"),
                BusinessPlaceId = "shop-" + (i % 100).ToString("D3"),
                HrPlanId = "hr-" + (i % 10).ToString("D2"),
                SkillName = skills[i % skills.Length],
                EffectiveSkill = 40.0 + (i % 50),
                HourlyWage = 15.0 + (i % 15),
                ExplicitStandby = true
            });
        }

        var absences = new List<AbsentShiftRequest>(500);
        for (int i = 0; i < 500; i++)
        {
            absences.Add(new AbsentShiftRequest
            {
                AbsentEmployeeId = "abs-" + i.ToString("D5"),
                AbsentEmployeeName = "Worker " + i,
                BusinessPlaceId = "shop-" + (i % 100).ToString("D3"),
                HrPlanId = "hr-" + (i % 10).ToString("D2"),
                SkillName = skills[i % skills.Length],
                ShiftHours = 8,
                Reason = (i & 1) == 0 ? AbsenceReason.Sick : AbsenceReason.Training
            });
        }

        var sw = Stopwatch.StartNew();
        var res = StandbyBench.ResolveDay(bench, absences);
        sw.Stop();

        Assert.Equal(500, res.Assignments.Count);
        Assert.Empty(res.UncoveredAlerts);
        Assert.Equal(1500, res.Retainers.Count);
        Assert.Equal(500, res.Assignments.Select(a => a.StandbyEmployeeId).Distinct(StringComparer.Ordinal).Count());
        PerfGate.Under(sw.ElapsedMilliseconds, 1000, "500 standby absences across 2,000 standby workers");
    }

    [Fact]
    public void HrAutoTrainingSchedulesOneToTwoSessionsPerSixtyDayYearAndRespectsCooldown()
    {
        var skill = new ResidentSkillRecord
        {
            ResidentId = "res-1",
            SkillName = "CustomerService",
            PermanentMastery = 55.0
        };
        var plan = new HrTrainingPlanInput
        {
            HrPlanId = "hr-1",
            TrainingTarget = 85.0,
            MaxConcurrentTraineesPerBusiness = 1,
            AvailableStandbyCount = 1
        };

        int lastTrainingDay = -1;
        var trainingDays = new List<int>();
        for (int day = 0; day < 60; day++)
        {
            double boost = LabourSkills.DecayedTempBoost(skill, day);
            double effective = LabourSkills.EffectiveSkill(skill, day);
            var employees = new List<HrTrainableEmployee>
            {
                new HrTrainableEmployee
                {
                    EmployeeId = "emp-1",
                    ResidentId = "res-1",
                    BusinessPlaceId = "shop-1",
                    SkillName = "CustomerService",
                    PermanentMastery = skill.PermanentMastery,
                    DecayedTempBoost = boost,
                    EffectiveSkill = effective,
                    LastTrainingDay = lastTrainingDay
                }
            };

            var scheduled = HrAutoTraining.SelectDailyTrainees(plan, employees, day);
            if (scheduled.Count > 0)
            {
                Assert.Single(scheduled);
                if (lastTrainingDay >= 0)
                    Assert.True(day - lastTrainingDay >= HrAutoTraining.MinAutoTrainingIntervalDays);
                trainingDays.Add(day);
                lastTrainingDay = day;
                LabourSkills.ApplyTraining(skill, day, 1.0);
            }
            else
            {
                LabourSkills.ApplyTenureDay(skill, day);
            }
        }

        Assert.InRange(trainingDays.Count, 1, 2);
        Assert.Equal(0, trainingDays[0]);
        Assert.Equal(2, trainingDays.Count);
        Assert.True(trainingDays[1] >= HrAutoTraining.MinAutoTrainingIntervalDays);
    }

    [Fact]
    public void AbsentBenchWorkersCannotCoverEachOtherOrReceiveRetainersAndZeroHoursSkipped()
    {
        var bench = new List<StandbyWorkerRecord>
        {
            new StandbyWorkerRecord { EmployeeId = "sb-1", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", EffectiveSkill = 70.0, HourlyWage = 20.0 },
            new StandbyWorkerRecord { EmployeeId = "sb-2", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", EffectiveSkill = 65.0, HourlyWage = 20.0 },
            new StandbyWorkerRecord { EmployeeId = "sb-healthy", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", EffectiveSkill = 50.0, HourlyWage = double.MaxValue }
        };

        var absences = new List<AbsentShiftRequest>
        {
            new AbsentShiftRequest { AbsentEmployeeId = "sb-1", AbsentEmployeeName = "Sick 1", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", ShiftHours = 8, Reason = AbsenceReason.Sick },
            new AbsentShiftRequest { AbsentEmployeeId = "sb-2", AbsentEmployeeName = "Sick 2", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", ShiftHours = 8, Reason = AbsenceReason.Sick },
            new AbsentShiftRequest { AbsentEmployeeId = "emp-zero", AbsentEmployeeName = "Zero", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", ShiftHours = 0, Reason = AbsenceReason.Sick },
            new AbsentShiftRequest { AbsentEmployeeId = "emp-nan", AbsentEmployeeName = "NaN", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", ShiftHours = double.NaN, Reason = AbsenceReason.Sick }
        };

        var res = StandbyBench.ResolveDay(bench, absences);

        Assert.Single(res.Assignments);
        Assert.Equal("sb-1", res.Assignments[0].AbsentEmployeeId);
        Assert.Equal("sb-healthy", res.Assignments[0].StandbyEmployeeId);
        Assert.True(Position.Finite(res.Assignments[0].CalledInPay));
        Assert.Equal(8.0 * StandbyBench.MaxHourlyWage, res.Assignments[0].CalledInPay);

        Assert.Single(res.UncoveredAlerts);
        Assert.Equal("sb-2", res.UncoveredAlerts[0].AbsentEmployeeId);
        Assert.Empty(res.Retainers);
    }

    [Fact]
    public void TwoPassLocalFirstMatchingPreventsCrossBusinessStealingOfLocalStandby()
    {
        var bench = new List<StandbyWorkerRecord>
        {
            new StandbyWorkerRecord { EmployeeId = "sb-b-local", BusinessPlaceId = "shop-b", HrPlanId = "hr-1", SkillName = "Sales", EffectiveSkill = 80.0, HourlyWage = 22.0 },
            new StandbyWorkerRecord { EmployeeId = "sb-floater", BusinessPlaceId = "shop-c", HrPlanId = "hr-1", SkillName = "Sales", EffectiveSkill = 60.0, HourlyWage = 18.0 }
        };

        var absences = new List<AbsentShiftRequest>
        {
            new AbsentShiftRequest { AbsentEmployeeId = "abs-a", AbsentEmployeeName = "Shop A", BusinessPlaceId = "shop-a", HrPlanId = "hr-1", SkillName = "Sales", ShiftHours = 8, Reason = AbsenceReason.Sick },
            new AbsentShiftRequest { AbsentEmployeeId = "abs-b", AbsentEmployeeName = "Shop B", BusinessPlaceId = "shop-b", HrPlanId = "hr-1", SkillName = "Sales", ShiftHours = 8, Reason = AbsenceReason.Sick }
        };

        var res = StandbyBench.ResolveDay(bench, absences);

        Assert.Equal(2, res.Assignments.Count);
        Assert.Empty(res.UncoveredAlerts);
        Assert.Equal("sb-floater", res.Assignments.Single(a => a.AbsentEmployeeId == "abs-a").StandbyEmployeeId);
        Assert.Equal("sb-b-local", res.Assignments.Single(a => a.AbsentEmployeeId == "abs-b").StandbyEmployeeId);
    }

    [Fact]
    public void HrAutoTrainingDeduplicatesEmployeesAndKeepsPlanCapMonotonic()
    {
        var plan = new HrTrainingPlanInput
        {
            HrPlanId = "hr-1",
            TrainingTarget = 80.0,
            MaxConcurrentTraineesPerBusiness = 2,
            AvailableStandbyCount = 0
        };

        var employees = new List<HrTrainableEmployee>
        {
            new HrTrainableEmployee { EmployeeId = "emp-1", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 40.0, EffectiveSkill = 40.0 },
            new HrTrainableEmployee { EmployeeId = "emp-1", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 40.0, EffectiveSkill = 40.0 },
            new HrTrainableEmployee { EmployeeId = "emp-2", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 30.0, EffectiveSkill = 30.0 },
            new HrTrainableEmployee { EmployeeId = "emp-2", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 30.0, EffectiveSkill = 30.0, IsAbsentToday = true },
            new HrTrainableEmployee { EmployeeId = "emp-3", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 50.0, EffectiveSkill = 50.0 }
        };

        var zeroStandby = HrAutoTraining.SelectDailyTrainees(plan, employees, 40);
        Assert.Single(zeroStandby);
        Assert.Equal("emp-1", zeroStandby[0].EmployeeId);

        plan.AvailableStandbyCount = 2;
        var twoStandby = HrAutoTraining.SelectDailyTrainees(plan, employees, 40);
        Assert.Equal(2, twoStandby.Count);
        Assert.Equal("emp-1", twoStandby[0].EmployeeId);
        Assert.Equal("emp-3", twoStandby[1].EmployeeId);
    }

    [Fact]
    public void HrAutoTrainingPrioritizesLargestGapAndDecayedBoostAndRespectsCapsAndExclusions()
    {
        var plan = new HrTrainingPlanInput
        {
            HrPlanId = "hr-1",
            TrainingTarget = 80.0,
            MaxConcurrentTraineesPerBusiness = 1,
            AvailableStandbyCount = 2
        };

        var employees = new List<HrTrainableEmployee>
        {
            new HrTrainableEmployee
            {
                EmployeeId = "emp-absent",
                BusinessPlaceId = "shop-1",
                SkillName = "Sales",
                PermanentMastery = 10.0,
                EffectiveSkill = 10.0,
                IsAbsentToday = true
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-standby",
                BusinessPlaceId = "shop-1",
                SkillName = "Sales",
                PermanentMastery = 15.0,
                EffectiveSkill = 15.0,
                IsStandby = true
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-cooldown",
                BusinessPlaceId = "shop-1",
                SkillName = "Sales",
                PermanentMastery = 20.0,
                EffectiveSkill = 20.0,
                LastTrainingDay = 20
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-small-gap",
                BusinessPlaceId = "shop-1",
                SkillName = "Sales",
                PermanentMastery = 70.0,
                EffectiveSkill = 70.0,
                LastTrainingDay = 0
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-big-gap",
                BusinessPlaceId = "shop-1",
                SkillName = "Sales",
                PermanentMastery = 40.0,
                EffectiveSkill = 40.0,
                LastTrainingDay = 0
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-refresh",
                BusinessPlaceId = "shop-2",
                SkillName = "Sales",
                PermanentMastery = 78.0,
                DecayedTempBoost = 1.5,
                EffectiveSkill = 80.5,
                LastTrainingDay = 5
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-already",
                BusinessPlaceId = "shop-3",
                SkillName = "Sales",
                PermanentMastery = 50.0,
                EffectiveSkill = 50.0,
                IsAlreadyTraining = true
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-shop3-blocked",
                BusinessPlaceId = "shop-3",
                SkillName = "Sales",
                PermanentMastery = 30.0,
                EffectiveSkill = 30.0
            }
        };

        var scheduled = HrAutoTraining.SelectDailyTrainees(plan, employees, 40);

        Assert.Single(scheduled);
        Assert.Equal("emp-big-gap", scheduled[0].EmployeeId);
        Assert.Equal(HrTrainingReason.BelowTarget, scheduled[0].Reason);

        plan.AvailableStandbyCount = 3;
        var scheduledWithMoreStandby = HrAutoTraining.SelectDailyTrainees(plan, employees, 40);
        Assert.Equal(2, scheduledWithMoreStandby.Count);
        Assert.Equal("emp-big-gap", scheduledWithMoreStandby[0].EmployeeId);
        Assert.Equal(HrTrainingReason.BelowTarget, scheduledWithMoreStandby[0].Reason);
        Assert.Equal("emp-refresh", scheduledWithMoreStandby[1].EmployeeId);
        Assert.Equal(HrTrainingReason.BoostRefresh, scheduledWithMoreStandby[1].Reason);
    }

    [Fact]
    public void HrAutoTrainingNeverInfinitelyChasesUnreachableHundredPercentSkill()
    {
        var plan = new HrTrainingPlanInput
        {
            HrPlanId = "hr-1",
            TrainingTarget = 100.0,
            MaxConcurrentTraineesPerBusiness = 1,
            AvailableStandbyCount = 2
        };

        var maxed = new List<HrTrainableEmployee>
        {
            new HrTrainableEmployee
            {
                EmployeeId = "emp-maxed",
                ResidentId = "res-maxed",
                BusinessPlaceId = "shop-1",
                SkillName = "Law",
                PermanentMastery = LabourSkills.MaxPermanentMastery,
                DecayedTempBoost = 0.0,
                EffectiveSkill = LabourSkills.MaxPermanentMastery,
                LastTrainingDay = 0
            }
        };

        var scheduled = HrAutoTraining.SelectDailyTrainees(plan, maxed, 100);
        Assert.Empty(scheduled);

        var dupCooldown = new List<HrTrainableEmployee>
        {
            new HrTrainableEmployee { EmployeeId = "emp-dup", ResidentId = "res-dup", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 40.0, EffectiveSkill = 40.0, LastTrainingDay = -1 },
            new HrTrainableEmployee { EmployeeId = "emp-dup", ResidentId = "res-dup", BusinessPlaceId = "shop-1", SkillName = "Sales", PermanentMastery = 40.0, EffectiveSkill = 40.0, LastTrainingDay = 39 }
        };
        Assert.Empty(HrAutoTraining.SelectDailyTrainees(plan, dupCooldown, 40));

        var zeroHourSickBench = StandbyBench.ResolveDay(
            new[] { new StandbyWorkerRecord { EmployeeId = "sb-sick", ResidentId = "r-sb", BusinessPlaceId = "shop-1", SkillName = "Sales", EffectiveSkill = 60.0, HourlyWage = 20.0 } },
            new[]
            {
                new AbsentShiftRequest { AbsentEmployeeId = "sb-sick", AbsentEmployeeName = "Sick Standby", BusinessPlaceId = "shop-1", SkillName = "Sales", ShiftHours = 0.0, Reason = AbsenceReason.Sick },
                new AbsentShiftRequest { AbsentEmployeeId = "emp-1", AbsentEmployeeName = "Absent Worker", BusinessPlaceId = "shop-1", SkillName = "Sales", ShiftHours = 8.0, Reason = AbsenceReason.Sick }
            });
        Assert.Empty(zeroHourSickBench.Assignments);
        Assert.Empty(zeroHourSickBench.Retainers);
        Assert.Single(zeroHourSickBench.UncoveredAlerts);
        Assert.Equal("emp-1", zeroHourSickBench.UncoveredAlerts[0].AbsentEmployeeId);
    }

    [Fact]
    public void SchemaOnePersistenceRoundTripsStandbyAndAutoTrainingAndRejectsMalformedWire()
    {
        var city = BuildMinimalCity();
        string emptyJson = SaveCodec.Write(city);
        Assert.DoesNotContain("\"Labour\"", emptyJson);

        Assert.True(city.Labour.SetStandbyEmployee("emp-b", true));
        Assert.True(city.Labour.SetStandbyEmployee("emp-a", true));
        Assert.False(city.Labour.SetStandbyEmployee("emp-a", true));
        city.Labour.RecordAutoTrainingDay("emp-z", 42);
        city.Labour.RecordAutoTrainingDay("emp-a", 10);

        Assert.Equal(2, city.Labour.StandbyEmployeeCount);
        Assert.Equal(2, city.Labour.LastAutoTrainingCount);
        Assert.Equal(4, city.Labour.Records);
        Assert.True(city.Labour.IsStandbyEmployee("emp-a"));
        Assert.False(city.Labour.IsStandbyEmployee("emp-missing"));
        Assert.Equal(10, city.Labour.GetLastAutoTrainingDay("emp-a"));
        Assert.Equal(-1, city.Labour.GetLastAutoTrainingDay("emp-missing"));

        string json = SaveCodec.Write(city);
        Assert.Contains("\"Labour\"", json);

        var read = SaveCodec.Read(json);
        Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
        Assert.Equal(CityState.CurrentSchema, read.State!.Schema);
        Assert.Equal(city.Labour.ToWire(), read.State.Labour.ToWire());
        Assert.True(read.State.Labour.IsStandbyEmployee("emp-a"));
        Assert.True(read.State.Labour.IsStandbyEmployee("emp-b"));
        Assert.Equal(10, read.State.Labour.GetLastAutoTrainingDay("emp-a"));
        Assert.Equal(42, read.State.Labour.GetLastAutoTrainingDay("emp-z"));

        var snapshot = SaveCodec.Capture(city);
        Assert.Equal(json, SaveCodec.Encode(snapshot));

        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;emp-b|emp-a;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;emp-a|emp-a;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;%20;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;;emp-b,10|emp-a,5"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;;emp-a,-1"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;;emp-a"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;;%20,5"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;;;;;" + new string('x', LabourMarketState.MaxIdLength + 1) + ";"));

        string oversized = new string('x', LabourMarketState.MaxIdLength + 1);
        Assert.Throws<ArgumentException>(() => city.Labour.SetStandbyEmployee("", true));
        Assert.Throws<ArgumentException>(() => city.Labour.SetStandbyEmployee(oversized, true));
        Assert.Throws<ArgumentException>(() => city.Labour.RecordAutoTrainingDay("", 1));
        Assert.Throws<ArgumentException>(() => city.Labour.RecordAutoTrainingDay(oversized, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => city.Labour.RecordAutoTrainingDay("emp-a", -1));

        Assert.True(city.Labour.SetStandbyEmployee("emp-a", false));
        Assert.False(city.Labour.IsStandbyEmployee("emp-a"));
        Assert.True(city.Labour.ClearAutoTrainingDay("emp-a"));
        Assert.Equal(-1, city.Labour.GetLastAutoTrainingDay("emp-a"));
    }
}
