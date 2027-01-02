using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Runtime;
using Xunit;
using Xunit.Abstractions;

namespace PersistentCity.Tests;

public sealed class LabourScaleStressTests
{
    private const string CustomerService = "ba:skill_customerservice";
    private const string Cleaning = "ba:skill_cleaning";
    private const string Logistics = "ba:skill_logistics";
    private const string Marketing = "ba:skill_marketing";

    private readonly ITestOutputHelper output;

    public LabourScaleStressTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    private static CityState BuildEmpireCity(
        int residentCount,
        int playerStoreCount,
        out List<string> playerBusinessIds,
        int seed = 2027)
    {
        var places = new List<Place>(playerStoreCount + 28);
        int homeCount = 12;
        int homeCap = Math.Max(200, (residentCount / homeCount) + 500);
        for (int h = 0; h < homeCount; h++)
        {
            double x = 150.0 + (h % 4) * 750.0;
            double z = 100.0 + (h / 4) * 900.0;
            places.Add(new Place
            {
                Id = "home-" + h.ToString("D2", CultureInfo.InvariantCulture),
                Name = "Apartment Block " + h.ToString(CultureInfo.InvariantCulture),
                District = h < 6 ? "Midtown" : "Queens",
                Kind = PlaceKind.Home,
                Position = new Position(x, 0, z),
                Capacity = homeCap
            });
        }

        places.Add(new Place
        {
            Id = "study-univ",
            Name = "Metro University",
            District = "Midtown",
            Kind = PlaceKind.Study,
            Position = new Position(800, 0, 500),
            Capacity = residentCount
        });
        places.Add(new Place
        {
            Id = "leisure-park",
            Name = "Central Park",
            District = "Midtown",
            Kind = PlaceKind.Leisure,
            Position = new Position(900, 0, 700),
            Capacity = residentCount
        });

        string[] bgTypes =
        {
            "ba:businesstype_headquarters",
            "ba:businesstype_lawfirm",
            "ba:businesstype_factory",
            "ba:businesstype_warehouse"
        };
        int bgCount = 12;
        int bgCap = Math.Max(500, (residentCount / bgCount) + 1000);
        for (int w = 0; w < bgCount; w++)
        {
            places.Add(new Place
            {
                Id = "bg-work-" + w.ToString("D2", CultureInfo.InvariantCulture),
                Name = "Background Workplace " + w.ToString(CultureInfo.InvariantCulture),
                District = w < 6 ? "Midtown" : "Harbor",
                Kind = PlaceKind.Work,
                Position = new Position(400.0 + (w % 4) * 650.0, 0, 300.0 + (w / 4) * 700.0),
                Capacity = bgCap,
                BusinessType = bgTypes[w % bgTypes.Length]
            });
        }

        string[] shopTypes =
        {
            "ba:businesstype_coffeeshop",
            "ba:businesstype_giftshop",
            "ba:businesstype_fastfoodrestaurant"
        };
        playerBusinessIds = new List<string>(playerStoreCount);
        for (int s = 0; s < playerStoreCount; s++)
        {
            string id = "address:EmpireAve:" + (100 + s).ToString(CultureInfo.InvariantCulture) + ":shop";
            playerBusinessIds.Add(id);
            places.Add(new Place
            {
                Id = id,
                Name = "Empire Store " + s.ToString("D2", CultureInfo.InvariantCulture),
                District = s < playerStoreCount / 2 ? "Midtown" : "Queens",
                Kind = PlaceKind.Shop,
                Position = new Position(200.0 + (s % 10) * 280.0, 0, 200.0 + (s / 10) * 350.0),
                Capacity = 150,
                BusinessType = shopTypes[s % shopTypes.Length]
            });
        }

        var personas = new[]
        {
            Persona.Commuter,
            Persona.Foodie,
            Persona.Parent,
            Persona.Student,
            Persona.Retiree,
            Persona.Sporty,
            Persona.NightOwl
        };
        var identities = new List<CitizenIdentity>(residentCount);
        for (int i = 0; i < residentCount; i++)
        {
            var persona = personas[i % personas.Length];
            int age = persona == Persona.Student ? 20 + (i % 5) : persona == Persona.Retiree ? 67 + (i % 12) : 24 + (i % 38);
            identities.Add(new CitizenIdentity
            {
                Id = "res-" + i.ToString("D5", CultureInfo.InvariantCulture),
                Name = "Resident " + i.ToString(CultureInfo.InvariantCulture),
                District = i % 2 == 0 ? "Midtown" : "Queens",
                Age = age,
                Female = (i & 1) == 0,
                Persona = persona,
                AppearanceSeed = i + 1
            });
        }

        return Population.Create(identities, places, "empire-stress", "rlo-1", seed, 480);
    }

    [Fact]
    public void Scenario1_ThreeThousandEmployeeChainAcrossSixtyStoresInFifteenThousandCity()
    {
        const int residentCount = 15000;
        const int storeCount = 60;
        const int totalHires = 3000;
        const int hireDay = 10;

        var city = BuildEmpireCity(residentCount, storeCount, out var storeIds, seed: 15000);
        var bridge = new LabourBridgeLogic(city);

        int unemployedCreated = bridge.EnsureUnemployedBaseline(storeIds);
        Assert.True(unemployedCreated > 0);

        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        city.Labour.Employer.RecordBonus(hireDay, 1.5);
        double rating = city.Labour.Employer.CurrentRating(hireDay);
        Assert.True(rating >= 70.0, $"Expected Employer Rating >= 70.0 with Gold insurance and bonuses, got {rating:F2}.");

        var storeSet = new HashSet<string>(storeIds, StringComparer.Ordinal);
        string[] skills = { CustomerService, Cleaning, Logistics, Marketing };

        var hiredResidents = new HashSet<string>(StringComparer.Ordinal);
        int unemployedHires = 0;
        int studentHires = 0;
        int backgroundSwitcherHires = 0;
        double maxInitialSkill = 0.0;

        var sw = Stopwatch.StartNew();

        const int bridgeDirectCount = 20;
        for (int i = 0; i < bridgeDirectCount; i++)
        {
            string empId = "emp-" + i.ToString("D4", CultureInfo.InvariantCulture);
            string storeId = storeIds[i % storeCount];
            string skill = skills[i % skills.Length];
            bool eveningOrWeekend = (i % 3) != 0;
            IReadOnlyList<string>? demands = eveningOrWeekend ? new[] { "PartTime", "EveningShift" } : null;

            var generated = bridge.OnCandidateGenerated(
                empId,
                storeId,
                skill,
                requestedSkill: 100.0,
                baseHourlyWage: 18.0,
                demands: demands,
                isNightShift: false,
                playerBusinessPlaceIds: storeSet,
                day: hireDay);

            Assert.True(generated.BoundToResident);
            Assert.False(generated.RememberedFromPlayer);
            Assert.True(generated.EffectiveSkill <= LabourSkills.MaxNonPlayerInitialSkill);
            Assert.True(generated.EffectiveSkill < 100.0);
            Assert.True(hiredResidents.Add(generated.ResidentId));
            if (generated.EffectiveSkill > maxInitialSkill) maxInitialSkill = generated.EffectiveSkill;

            Assert.True(bridge.OnCandidateHired(empId, skill, generated.EffectiveSkill, storeId, satisfaction: 80f, day: hireDay));
        }

        var index = HiringPool.BuildIndex(city, storeSet);
        Assert.True(index.Unemployed.Count > 0);
        Assert.True(index.Students.Count > 0);
        Assert.True(index.BackgroundSwitchers.Count > 0);

        for (int i = bridgeDirectCount; i < totalHires; i++)
        {
            string empId = "emp-" + i.ToString("D4", CultureInfo.InvariantCulture);
            string storeId = storeIds[i % storeCount];
            string skill = skills[i % skills.Length];
            bool partTimeEvening = (i % 3) != 0;

            var request = new HiringRequest
            {
                TargetPlaceId = storeId,
                SkillName = skill,
                RequestedSkill = 100.0,
                BaseHourlyWage = 18.0,
                PartTime = partTimeEvening,
                EveningShift = partTimeEvening && (i % 2 == 0),
                WeekendShift = partTimeEvening && (i % 2 == 1),
                PlayerBusinessPlaceIds = storeSet,
                SeedSalt = i + 1
            };

            var candidate = HiringPool.SelectCandidate(city, index, request, hireDay);
            Assert.NotNull(candidate);
            Assert.False(candidate!.RememberedFromPlayer);
            Assert.True(candidate.EffectiveSkill <= LabourSkills.MaxNonPlayerInitialSkill);
            Assert.True(candidate.EffectiveSkill < 100.0);
            Assert.True(hiredResidents.Add(candidate.ResidentId), $"Duplicate hire for resident {candidate.ResidentId} at hire #{i}.");

            if (candidate.EffectiveSkill > maxInitialSkill) maxInitialSkill = candidate.EffectiveSkill;

            switch (candidate.Tier)
            {
                case HiringPoolTier.Unemployed: unemployedHires++; break;
                case HiringPoolTier.Student: studentHires++; break;
                case HiringPoolTier.BackgroundSwitcher: backgroundSwitcherHires++; break;
            }

            bridge.BindEmployee(empId, candidate.ResidentId, storeId);
            city.Labour.RecordPlayerHire(candidate.ResidentId, skill, candidate.EffectiveSkill, hireDay, storeId);
        }

        sw.Stop();

        Assert.Equal(totalHires, hiredResidents.Count);
        Assert.Equal(totalHires, city.Labour.PlayerEmployerCount);
        Assert.Equal(totalHires, bridge.BoundEmployeeCount);
        Assert.True(unemployedHires > 0, "Expected hires from unemployed tier.");
        Assert.True(studentHires > 0, "Expected hires from student tier for evening/weekend part-time shifts.");
        Assert.True(backgroundSwitcherHires > 0, "Expected hires from background skyscraper/factory/warehouse switchers.");
        Assert.True(maxInitialSkill <= LabourSkills.MaxNonPlayerInitialSkill);
        PerfGate.Under(sw.Elapsed.TotalMilliseconds, 30000, "3,000 hires across 60 stores in 15,000-resident city");

        output.WriteLine($"Scenario 1: 3,000 hires across 60 stores in 15,000-resident city completed in {sw.ElapsedMilliseconds} ms (Unemployed={unemployedHires}, Student={studentHires}, BackgroundSwitcher={backgroundSwitcherHires}, MaxInitialSkill={maxInitialSkill:F2}).");
    }

    [Fact]
    public void Scenario2_EmployerRatingSwingsPoolDeterrenceWordOfMouthAndRivalPoachingRecovery()
    {
        var city = BuildEmpireCity(residentCount: 600, playerStoreCount: 4, out var storeIds, seed: 202);
        var bridge = new LabourBridgeLogic(city);
        bridge.EnsureUnemployedBaseline(storeIds);

        var storeSet = new HashSet<string>(storeIds, StringComparer.Ordinal);
        int day = 5;

        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        city.Labour.Employer.RecordBonus(day, 1.5);
        double healthyRating = city.Labour.Employer.CurrentRating(day);
        Assert.True(healthyRating >= 75.0);
        Assert.Equal(0.0, EmployerRating.DailyPoachRisk(healthyRating, 88.0));

        var index = HiringPool.BuildIndex(city, storeSet);
        var hiredEmployees = new List<(string EmpId, string ResidentId, string HomeId, string StoreId)>();

        for (int i = 0; i < 30; i++)
        {
            string empId = "emp-" + i.ToString("D3", CultureInfo.InvariantCulture);
            string storeId = storeIds[i % storeIds.Count];
            var candidate = HiringPool.SelectCandidate(city, index, new HiringRequest
            {
                TargetPlaceId = storeId,
                SkillName = CustomerService,
                RequestedSkill = 70.0,
                BaseHourlyWage = 20.0,
                PlayerBusinessPlaceIds = storeSet,
                SeedSalt = i + 1
            }, day);
            Assert.NotNull(candidate);
            bridge.BindEmployee(empId, candidate!.ResidentId, storeId);
            city.Labour.RecordPlayerHire(candidate.ResidentId, CustomerService, candidate.EffectiveSkill, day, storeId);
            hiredEmployees.Add((empId, candidate.ResidentId, candidate.HomeId, storeId));
        }

        var trainedTarget = hiredEmployees[15];
        var trainedRecord = city.Labour.GetSkill(trainedTarget.ResidentId, CustomerService);
        Assert.NotNull(trainedRecord);
        trainedRecord!.PermanentMastery = 84.0;
        LabourSkills.ApplyTraining(trainedRecord, day, 1.5);
        double trainedSkillBeforeCrisis = LabourSkills.EffectiveSkill(trainedRecord, day);
        Assert.True(trainedSkillBeforeCrisis > 88.0 && trainedSkillBeforeCrisis < 100.0);

        int crisisDay = 6;
        var firedHomes = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < 12; i++)
        {
            Assert.True(bridge.OnEmployeeRemoved(hiredEmployees[i].EmpId, isPlayerFiring: true, day: crisisDay));
            firedHomes.Add(hiredEmployees[i].HomeId);
        }
        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 0.0);

        double crisisRating = city.Labour.Employer.CurrentRating(crisisDay);
        Assert.True(crisisRating < 20.0, $"Expected Employer Rating to plunge below 20 after 12 firings and cancelled insurance, got {crisisRating:F2}.");

        double healthyHighSkillWillingness = EmployerRating.HighSkillApplicantWillingness(healthyRating, 75.0);
        double crisisHighSkillWillingness = EmployerRating.HighSkillApplicantWillingness(crisisRating, 75.0);
        Assert.True(crisisHighSkillWillingness < healthyHighSkillWillingness * 0.35);
        Assert.True(crisisHighSkillWillingness < 0.35);

        Assert.Equal(0.0, EmployerRating.BackgroundSwitcherWillingness(crisisRating));
        var crisisIndex = HiringPool.BuildIndex(city, storeSet);
        for (int probe = 0; probe < 15; probe++)
        {
            var probeCandidate = HiringPool.SelectCandidate(city, crisisIndex, new HiringRequest
            {
                TargetPlaceId = storeIds[0],
                SkillName = CustomerService,
                RequestedSkill = 75.0,
                BaseHourlyWage = 20.0,
                PlayerBusinessPlaceIds = storeSet,
                SeedSalt = 500 + probe
            }, crisisDay);
            if (probeCandidate != null)
            {
                Assert.NotEqual(HiringPoolTier.BackgroundSwitcher, probeCandidate.Tier);
                city.Labour.DiscardPendingCandidate(probeCandidate.ResidentId);
            }
        }

        foreach (string homeId in firedHomes)
        {
            double sentiment = city.Labour.GetHouseholdSentiment(homeId, crisisDay);
            Assert.True(sentiment < 0.0);
            var housemate = FindResidentInHome(city, homeId);
            Assert.NotNull(housemate);
            double preference = LabourCustomerEffect.PlayerShopPreference(city, housemate, crisisDay, incomeLevel: 2.0);
            Assert.True(preference < 1.0, $"Expected soured household {homeId} to reduce PlayerShopPreference below 1.0, got {preference:F3}.");
        }

        double crisisPoachRisk = EmployerRating.DailyPoachRisk(crisisRating, trainedSkillBeforeCrisis);
        Assert.True(crisisPoachRisk > 0.02, $"Expected elevated rival poach risk during crisis, got {crisisPoachRisk:F4}.");

        Assert.True(bridge.OnEmployeeResigned(trainedTarget.EmpId, CustomerService, poachedByRival: true));
        Assert.False(city.Labour.IsPlayerEmployed(trainedTarget.ResidentId));
        var poachedRecord = city.Labour.GetSkill(trainedTarget.ResidentId, CustomerService);
        Assert.NotNull(poachedRecord);
        Assert.True(poachedRecord!.EverPlayerHired);
        Assert.True(poachedRecord.PoachedByRival);

        var poachedCitizen = FindResidentById(city, trainedTarget.ResidentId);
        Assert.NotNull(poachedCitizen);
        poachedCitizen!.DayPlaceId = "";

        int recoveryDay = crisisDay + 200;
        city.Labour.AdvanceToDay(recoveryDay);
        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        city.Labour.Employer.RecordBonus(recoveryDay, 2.0);
        double recoveredRating = city.Labour.Employer.CurrentRating(recoveryDay);
        Assert.True(recoveredRating >= 75.0, $"Expected Employer Rating to recover >= 75.0, got {recoveredRating:F2}.");

        var excludedOthers = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < city.Citizens.Count; i++)
        {
            string id = city.Citizens[i].Identity.Id;
            if (!string.Equals(id, trainedTarget.ResidentId, StringComparison.Ordinal))
                excludedOthers.Add(id);
        }

        var reapplyIndex = HiringPool.BuildIndex(city, storeSet);
        var reapplied = HiringPool.SelectCandidate(city, reapplyIndex, new HiringRequest
        {
            TargetPlaceId = storeIds[0],
            SkillName = CustomerService,
            RequestedSkill = 60.0,
            BaseHourlyWage = 20.0,
            ExcludedResidentIds = excludedOthers,
            PlayerBusinessPlaceIds = storeSet,
            SeedSalt = 999
        }, recoveryDay);

        Assert.NotNull(reapplied);
        Assert.Equal(trainedTarget.ResidentId, reapplied!.ResidentId);
        Assert.True(reapplied.RememberedFromPlayer);
        Assert.True(reapplied.PreviouslyPoached);
        Assert.True(reapplied.EffectiveSkill > LabourSkills.MaxNonPlayerInitialSkill,
            $"Expected poached resident's remembered skill to remain above 75%, got {reapplied.EffectiveSkill:F2}.");
        Assert.True(reapplied.EffectiveSkill < 100.0);
    }

    [Fact]
    public void Scenario3_SixtyDayYearHrAutoTrainingCyclesBoostDecayTenureAndDayOffProtection()
    {
        const int employeeCount = 200;
        const int storeCount = 20;
        const int simulationDays = 60;

        var city = BuildEmpireCity(residentCount: 600, playerStoreCount: storeCount, out var storeIds, seed: 303);
        var labourBridge = new LabourBridgeLogic(city);
        var standbyBridge = new StandbyBridgeLogic();

        var cohort = new List<(string EmpId, string ResidentId, string Name, string StoreId, string HrPlanId, double InitialMastery)>(employeeCount);
        var trainingDaysByEmp = new Dictionary<string, List<int>>(employeeCount, StringComparer.Ordinal);
        var initialPermanentByEmp = new Dictionary<string, double>(employeeCount, StringComparer.Ordinal);
        int citizenCursor = 0;

        for (int i = 0; i < employeeCount; i++)
        {
            while (city.Citizens[citizenCursor].Identity.Persona == Persona.Retiree
                || city.Citizens[citizenCursor].Identity.Persona == Persona.Student)
            {
                citizenCursor++;
            }
            var citizen = city.Citizens[citizenCursor++];
            string empId = "cohort-" + i.ToString("D3", CultureInfo.InvariantCulture);
            string storeId = storeIds[i % storeCount];
            string hrPlanId = i < employeeCount / 2 ? "hr-plan-95" : "hr-plan-100";
            double initialSkill = 45.0 + (i % 30);

            labourBridge.BindEmployee(empId, citizen.Identity.Id, storeId);
            city.Labour.RecordPlayerHire(citizen.Identity.Id, CustomerService, initialSkill, day: 0, businessPlaceId: storeId);
            var rec = city.Labour.GetSkill(citizen.Identity.Id, CustomerService)!;
            initialPermanentByEmp[empId] = rec.PermanentMastery;
            trainingDaysByEmp[empId] = new List<int>(2);
            cohort.Add((empId, citizen.Identity.Id, citizen.Identity.Name, storeId, hrPlanId, rec.PermanentMastery));
        }

        double peakEffectiveSkillObserved = 0.0;
        int boostDecayChecksVerified = 0;
        int dayOffChecksVerified = 0;

        var plan95 = new HrTrainingPlanInput
        {
            HrPlanId = "hr-plan-95",
            TrainingTarget = 95.0,
            MaxConcurrentTraineesPerBusiness = 2,
            AvailableStandbyCount = 30
        };
        var plan100 = new HrTrainingPlanInput
        {
            HrPlanId = "hr-plan-100",
            TrainingTarget = 100.0,
            MaxConcurrentTraineesPerBusiness = 2,
            AvailableStandbyCount = 30
        };

        var sw = Stopwatch.StartNew();

        for (int day = 1; day <= simulationDays; day++)
        {
            var plan95Input = new List<HrTrainableEmployee>(employeeCount / 2);
            var plan100Input = new List<HrTrainableEmployee>(employeeCount / 2);

            for (int i = 0; i < cohort.Count; i++)
            {
                var emp = cohort[i];
                var rec = city.Labour.GetSkill(emp.ResidentId, CustomerService)!;
                double decayedBoost = LabourSkills.DecayedTempBoost(rec, day);
                double effective = LabourSkills.EffectiveSkill(rec, day);
                if (effective > peakEffectiveSkillObserved) peakEffectiveSkillObserved = effective;

                var trainable = new HrTrainableEmployee
                {
                    EmployeeId = emp.EmpId,
                    ResidentId = emp.ResidentId,
                    BusinessPlaceId = emp.StoreId,
                    SkillName = CustomerService,
                    PermanentMastery = rec.PermanentMastery,
                    DecayedTempBoost = decayedBoost,
                    EffectiveSkill = effective,
                    LastTrainingDay = city.Labour.GetLastAutoTrainingDay(emp.EmpId),
                    IsAbsentToday = false,
                    IsAlreadyTraining = false,
                    IsStandby = false
                };

                if (emp.HrPlanId == "hr-plan-95") plan95Input.Add(trainable);
                else plan100Input.Add(trainable);
            }

            var trainedToday = new HashSet<string>(StringComparer.Ordinal);
            var selected95 = standbyBridge.SelectHrAutoTrainees(city, plan95, plan95Input, day);
            var selected100 = standbyBridge.SelectHrAutoTrainees(city, plan100, plan100Input, day);

            foreach (var scheduled in selected95)
            {
                trainedToday.Add(scheduled.EmployeeId);
                trainingDaysByEmp[scheduled.EmployeeId].Add(day);
            }
            foreach (var scheduled in selected100)
            {
                trainedToday.Add(scheduled.EmployeeId);
                trainingDaysByEmp[scheduled.EmployeeId].Add(day);
            }

            var dailySnapshots = new List<DailyEmployeeSnapshot>(cohort.Count);
            var standbySnapshots = new List<StandbyEmployeeSnapshot>(cohort.Count);

            for (int i = 0; i < cohort.Count; i++)
            {
                var emp = cohort[i];
                bool isTraining = trainedToday.Contains(emp.EmpId);
                bool isRegularDayOff = !isTraining && ((day + i) % 7 == 0 || (day + i) % 7 == 1);
                var rec = city.Labour.GetSkill(emp.ResidentId, CustomerService)!;

                if (isTraining)
                {
                    double beforeEffective = LabourSkills.EffectiveSkill(rec, day);
                    double afterEffective = labourBridge.OnTrainingFinished(emp.EmpId, CustomerService, beforeEffective, day);
                    standbyBridge.RecordAutoTrainingCompleted(city, emp.EmpId, day);
                    Assert.True(afterEffective < 99.6);
                    Assert.True(rec.TempBoost >= LabourSkills.BaseTrainingTempBoost - 1e-6);
                    if (afterEffective > peakEffectiveSkillObserved) peakEffectiveSkillObserved = afterEffective;
                }
                else
                {
                    var history = trainingDaysByEmp[emp.EmpId];
                    if (history.Count > 0 && day - history[history.Count - 1] == 15)
                    {
                        double midBoost = LabourSkills.DecayedTempBoost(rec, day);
                        Assert.True(midBoost > 0.0 && midBoost < LabourSkills.BaseTrainingTempBoost);
                        boostDecayChecksVerified++;
                    }
                }

                double currentEffective = LabourSkills.EffectiveSkill(rec, day);
                dailySnapshots.Add(new DailyEmployeeSnapshot(
                    emp.EmpId,
                    CustomerService,
                    currentEffective,
                    satisfaction: 75f,
                    workedHoursToday: isTraining || isRegularDayOff ? 0 : 8,
                    isTrainingDay: isTraining,
                    isAbsent: false,
                    alreadyPoached: false,
                    hasNightShift: false,
                    businessPlaceId: emp.StoreId,
                    insuranceTier: HealthInsuranceTier.Gold,
                    name: emp.Name,
                    ageInDays: 30 * 365,
                    female: (i & 1) == 0));

                standbySnapshots.Add(new StandbyEmployeeSnapshot(
                    emp.EmpId,
                    emp.ResidentId,
                    emp.Name,
                    emp.StoreId,
                    "Store",
                    emp.HrPlanId,
                    CustomerService,
                    currentEffective,
                    hourlyWage: 20.0,
                    assignedWeeklyHours: 32,
                    scheduledHoursToday: isRegularDayOff ? 0.0 : 8.0,
                    isAbsentToday: false,
                    isTrainingDay: isTraining));
            }

            labourBridge.RunDaily(dailySnapshots, day);
            standbyBridge.ResolveDailyStandby(city, standbySnapshots, day);

            for (int i = 0; i < cohort.Count; i++)
            {
                var emp = cohort[i];
                bool isTraining = trainedToday.Contains(emp.EmpId);
                bool isRegularDayOff = !isTraining && ((day + i) % 7 == 0 || (day + i) % 7 == 1);
                if (isRegularDayOff)
                {
                    Assert.False(standbyBridge.TryGetIdleRetainer(emp.EmpId, out _));
                    Assert.Null(standbyBridge.CalculateDailyPayrollOverride(emp.EmpId, vanillaWage: 0.0));
                    dayOffChecksVerified++;
                }
            }
        }

        sw.Stop();

        int trainedOnce = 0;
        int trainedTwice = 0;
        for (int i = 0; i < cohort.Count; i++)
        {
            var emp = cohort[i];
            var days = trainingDaysByEmp[emp.EmpId];
            Assert.InRange(days.Count, 1, 2);
            if (days.Count == 1) trainedOnce++;
            else trainedTwice++;

            if (days.Count == 2)
                Assert.True(days[1] - days[0] >= HrAutoTraining.MinAutoTrainingIntervalDays);

            var rec = city.Labour.GetSkill(emp.ResidentId, CustomerService)!;
            Assert.True(rec.PermanentMastery > initialPermanentByEmp[emp.EmpId]);
            Assert.True(rec.PermanentMastery <= LabourSkills.MaxPermanentMastery);
            Assert.True(rec.TenureDaysWorked > 30);

            double finalEffective = LabourSkills.EffectiveSkill(rec, simulationDays);
            Assert.True(finalEffective < 99.6);
            if (finalEffective > peakEffectiveSkillObserved) peakEffectiveSkillObserved = finalEffective;
        }

        Assert.True(peakEffectiveSkillObserved < 99.6, $"Peak effective skill must stay < 99.6, got {peakEffectiveSkillObserved:F3}.");
        Assert.True(boostDecayChecksVerified >= employeeCount);
        Assert.True(dayOffChecksVerified > 1000);

        output.WriteLine($"Scenario 3: 60-day year for 200 employees completed in {sw.ElapsedMilliseconds} ms (Trained1x={trainedOnce}, Trained2x={trainedTwice}, PeakEffectiveSkill={peakEffectiveSkillObserved:F3}, DayOffChecks={dayOffChecksVerified}).");
    }

    [Fact]
    public void Scenario4_LargeScaleStandbyBenchCoverageUncoveredAlertsAndPayroll()
    {
        const int storeCount = 60;
        const int planCount = 6;
        const int healthyStandbyCount = 500;
        const int sickStandbyCount = 24;
        const int scheduledAbsenceCount = 350;

        var city = BuildEmpireCity(residentCount: 1200, playerStoreCount: storeCount, out var storeIds, seed: 404);
        var standbyBridge = new StandbyBridgeLogic();

        string[] skills = { CustomerService, Cleaning, Logistics };
        var snapshots = new List<StandbyEmployeeSnapshot>(healthyStandbyCount + sickStandbyCount + scheduledAbsenceCount);
        var standbyHomeStoreById = new Dictionary<string, string>(healthyStandbyCount, StringComparer.Ordinal);
        var standbyWageById = new Dictionary<string, double>(healthyStandbyCount, StringComparer.Ordinal);
        var sickStandbyIds = new HashSet<string>(StringComparer.Ordinal);
        var localStandbyAvailability = new Dictionary<string, int>(StringComparer.Ordinal);

        for (int i = 0; i < healthyStandbyCount; i++)
        {
            string empId = "sb-" + i.ToString("D4", CultureInfo.InvariantCulture);
            int storeIdx = i % 30;
            string storeId = storeIds[storeIdx];
            string hrPlanId = "hr-plan-" + (storeIdx % planCount).ToString(CultureInfo.InvariantCulture);
            string skill = skills[(i / 30 + i) % skills.Length];
            bool explicitStandby = (i % 2) == 0;
            if (explicitStandby) city.Labour.SetStandbyEmployee(empId, true);

            double wage = 16.0 + (i % 12);
            double skillVal = 45.0 + (i % 35);
            standbyHomeStoreById[empId] = storeId;
            standbyWageById[empId] = wage;

            string localKey = storeId + "|" + skill;
            localStandbyAvailability.TryGetValue(localKey, out int count);
            localStandbyAvailability[localKey] = count + 1;

            snapshots.Add(new StandbyEmployeeSnapshot(
                empId,
                "res-sb-" + i.ToString("D4", CultureInfo.InvariantCulture),
                "Standby " + i.ToString(CultureInfo.InvariantCulture),
                storeId,
                "Empire Store " + storeIdx.ToString("D2", CultureInfo.InvariantCulture),
                hrPlanId,
                skill,
                skillVal,
                wage,
                assignedWeeklyHours: explicitStandby ? 16 : 0,
                scheduledHoursToday: 0.0,
                isAbsentToday: false,
                isTrainingDay: false));
        }

        for (int i = 0; i < sickStandbyCount; i++)
        {
            string empId = "sb-sick-" + i.ToString("D3", CultureInfo.InvariantCulture);
            int storeIdx = i % storeCount;
            string storeId = storeIds[storeIdx];
            string hrPlanId = "hr-plan-" + (storeIdx % planCount).ToString(CultureInfo.InvariantCulture);
            if ((i % 2) == 0) city.Labour.SetStandbyEmployee(empId, true);
            sickStandbyIds.Add(empId);

            snapshots.Add(new StandbyEmployeeSnapshot(
                empId,
                "res-sbs-" + i.ToString("D3", CultureInfo.InvariantCulture),
                "Sick Standby " + i.ToString(CultureInfo.InvariantCulture),
                storeId,
                "Empire Store " + storeIdx.ToString("D2", CultureInfo.InvariantCulture),
                hrPlanId,
                CustomerService,
                65.0,
                20.0,
                assignedWeeklyHours: 0,
                scheduledHoursToday: 0.0,
                isAbsentToday: true,
                isTrainingDay: false));
        }

        for (int i = 0; i < scheduledAbsenceCount; i++)
        {
            string empId = "abs-" + i.ToString("D4", CultureInfo.InvariantCulture);
            int storeIdx = i % storeCount;
            string storeId = storeIds[storeIdx];
            string hrPlanId = i < 300
                ? "hr-plan-" + (storeIdx % planCount).ToString(CultureInfo.InvariantCulture)
                : "hr-plan-isolated";
            string skill = i < 320 ? skills[(i / 60 + i) % skills.Length] : Marketing;
            bool isTrainingDay = (i % 4) == 0;

            snapshots.Add(new StandbyEmployeeSnapshot(
                empId,
                "res-abs-" + i.ToString("D4", CultureInfo.InvariantCulture),
                "Absent Worker " + i.ToString(CultureInfo.InvariantCulture),
                storeId,
                "Empire Store " + storeIdx.ToString("D2", CultureInfo.InvariantCulture),
                hrPlanId,
                skill,
                60.0,
                22.0,
                assignedWeeklyHours: 40,
                scheduledHoursToday: 8.0,
                isAbsentToday: !isTrainingDay,
                isTrainingDay: isTrainingDay));
        }

        var sw = Stopwatch.StartNew();
        var resolution = standbyBridge.ResolveDailyStandby(city, snapshots, day: 25);
        sw.Stop();

        PerfGate.Under(sw.Elapsed.TotalMilliseconds, 250, "large-scale standby bench resolution (60 stores, 500 standby, 350 absences)");
        Assert.Equal(healthyStandbyCount, standbyBridge.LastStandbyBenchCount);
        Assert.Equal(scheduledAbsenceCount, resolution.Assignments.Count + resolution.UncoveredAlerts.Count);
        Assert.True(resolution.Assignments.Count > 0);
        Assert.True(resolution.UncoveredAlerts.Count > 0);
        Assert.Equal(healthyStandbyCount - resolution.Assignments.Count, resolution.Retainers.Count);

        var usedStandby = new HashSet<string>(StringComparer.Ordinal);
        int localMatches = 0;
        int hrPlanFallbacks = 0;
        var localCoveredByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var hrFallbackKeys = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < resolution.Assignments.Count; i++)
        {
            var a = resolution.Assignments[i];
            Assert.DoesNotContain(a.StandbyEmployeeId, sickStandbyIds);
            Assert.True(usedStandby.Add(a.StandbyEmployeeId));

            Assert.True(standbyBridge.IsCoveredAbsent(a.AbsentEmployeeId));
            Assert.Equal(0.0, standbyBridge.CalculateDailyPayrollOverride(a.AbsentEmployeeId, vanillaWage: 250.0));

            double expectedPay = a.ShiftHours * standbyWageById[a.StandbyEmployeeId];
            Assert.Equal(expectedPay, a.CalledInPay);
            Assert.Equal(expectedPay, standbyBridge.CalculateDailyPayrollOverride(a.StandbyEmployeeId, vanillaWage: 0.0));

            string localKey = a.BusinessPlaceId + "|" + a.SkillName;
            if (string.Equals(standbyHomeStoreById[a.StandbyEmployeeId], a.BusinessPlaceId, StringComparison.Ordinal))
            {
                localMatches++;
                localCoveredByKey.TryGetValue(localKey, out int c);
                localCoveredByKey[localKey] = c + 1;
            }
            else
            {
                hrPlanFallbacks++;
                hrFallbackKeys.Add(localKey);
            }
        }

        foreach (string key in hrFallbackKeys)
        {
            localStandbyAvailability.TryGetValue(key, out int availableLocal);
            localCoveredByKey.TryGetValue(key, out int usedLocal);
            Assert.True(usedLocal >= availableLocal,
                $"HR-plan fallback occurred for {key} while local standby workers remained unused ({usedLocal}/{availableLocal}).");
        }

        Assert.True(localMatches > 0);
        Assert.True(hrPlanFallbacks > 0);

        for (int i = 0; i < resolution.Retainers.Count; i++)
        {
            var r = resolution.Retainers[i];
            Assert.DoesNotContain(r.StandbyEmployeeId, sickStandbyIds);
            Assert.DoesNotContain(r.StandbyEmployeeId, usedStandby);
            Assert.Equal(StandbyBench.DefaultRetainerHours, r.RetainerHours);
            Assert.Equal(StandbyBench.DefaultRetainerFraction, r.RetainerRateFraction);
            double expectedRetainer = 8.0 * 0.25 * standbyWageById[r.StandbyEmployeeId];
            Assert.Equal(expectedRetainer, r.RetainerPay);
            Assert.Equal(expectedRetainer, standbyBridge.CalculateDailyPayrollOverride(r.StandbyEmployeeId, vanillaWage: 0.0));
        }

        for (int i = 0; i < resolution.UncoveredAlerts.Count; i++)
        {
            var u = resolution.UncoveredAlerts[i];
            Assert.DoesNotContain(u.AbsentEmployeeId, sickStandbyIds);
            Assert.Null(standbyBridge.CalculateDailyPayrollOverride(u.AbsentEmployeeId, vanillaWage: 176.0));
        }

        foreach (string sickId in sickStandbyIds)
        {
            Assert.False(standbyBridge.TryGetCalledInAssignment(sickId, out _));
            Assert.False(standbyBridge.TryGetIdleRetainer(sickId, out _));
            Assert.Null(standbyBridge.CalculateDailyPayrollOverride(sickId, vanillaWage: 0.0));
        }

        output.WriteLine($"Scenario 4: 60 stores, 500 standby + 24 sick standby, 350 absences resolved in {sw.ElapsedMilliseconds} ms (Local={localMatches}, HrFallback={hrPlanFallbacks}, Uncovered={resolution.UncoveredAlerts.Count}, IdleRetainers={resolution.Retainers.Count}).");
    }

    [Fact]
    public void Scenario5_ThreeThousandEmployeeSchemaOneSaveReloadAndSnapshotFidelity()
    {
        const int employeeCount = 3000;
        const int standbyCount = 500;
        const int autoTrainCount = 1000;
        const int sentimentCount = 500;
        const int saveDay = 42;

        Assert.Equal(1, CityState.CurrentSchema);

        var city = BuildEmpireCity(residentCount: 3600, playerStoreCount: 60, out var storeIds, seed: 505);
        string[] skills = { CustomerService, Cleaning, Logistics, Marketing };

        city.Labour.Employer.SetHealthInsuranceCoverage(0.20, 0.30, 0.50);
        city.Labour.Employer.RecordFiring(saveDay - 3);
        city.Labour.Employer.RecordBonus(saveDay - 1, 1.5);
        city.Labour.AdvanceToDay(saveDay);

        for (int i = 0; i < employeeCount; i++)
        {
            string resId = city.Citizens[i].Identity.Id;
            string storeId = storeIds[i % storeIds.Count];
            string skill = skills[i % skills.Length];
            double initialSkill = 30.0 + (i % 45);

            city.Labour.RecordPlayerHire(resId, skill, initialSkill, day: 1, businessPlaceId: storeId);
            var rec = city.Labour.GetSkill(resId, skill)!;
            LabourSkills.ApplyTraining(rec, day: 10 + (i % 20), intensity: 1.0 + (i % 3) * 0.25);
            for (int t = 0; t < (i % 6); t++)
                LabourSkills.ApplyTenureDay(rec, day: 30 + t);

            if (i % 100 == 0)
            {
                var secondary = city.Labour.GetOrCreateSkill(resId, Cleaning, 40.0, day: 5, everPlayerHired: true);
                secondary.PoachedByRival = true;
            }

            if (i < standbyCount)
                city.Labour.SetStandbyEmployee("emp-" + i.ToString("D4", CultureInfo.InvariantCulture), true);

            if (i < autoTrainCount)
                city.Labour.RecordAutoTrainingDay("emp-" + i.ToString("D4", CultureInfo.InvariantCulture), saveDay - (i % 28));
        }

        for (int h = 0; h < sentimentCount; h++)
        {
            double delta = (h % 2 == 0) ? 0.375 : -0.5;
            city.Labour.RecordHouseholdSentiment("home-sent-" + h.ToString("D4", CultureInfo.InvariantCulture), delta, saveDay - (h % 5));
        }

        for (int p = 0; p < 25; p++)
        {
            city.Labour.MarkPendingCandidate("res-pending-" + p.ToString("D3", CultureInfo.InvariantCulture), saveDay + 5);
        }

        string originalWire = city.Labour.ToWire();

        var swWrite = Stopwatch.StartNew();
        string writtenJson = SaveCodec.Write(city);
        swWrite.Stop();

        var swRead = Stopwatch.StartNew();
        var readResult = SaveCodec.Read(writtenJson);
        swRead.Stop();

        var swSnap = Stopwatch.StartNew();
        var snapshot = SaveCodec.Capture(city);
        string snapshotJson = SaveCodec.Encode(snapshot);
        swSnap.Stop();

        Assert.Equal(SaveReadStatus.Loaded, readResult.Status);
        Assert.NotNull(readResult.State);
        Assert.Equal(1, readResult.State!.Schema);
        Assert.Equal(originalWire, readResult.State.Labour.ToWire());
        Assert.Equal(writtenJson, snapshotJson);
        Assert.Equal(writtenJson, SaveCodec.Write(readResult.State));

        Assert.Equal(employeeCount, readResult.State.Labour.PlayerEmployerCount);
        Assert.Equal(city.Labour.SkillCount, readResult.State.Labour.SkillCount);
        Assert.Equal(standbyCount, readResult.State.Labour.StandbyEmployeeCount);
        Assert.Equal(autoTrainCount, readResult.State.Labour.LastAutoTrainingCount);
        Assert.Equal(sentimentCount, readResult.State.Labour.HouseholdSentimentCount);
        Assert.Equal(city.Labour.Employer.CurrentRating(saveDay), readResult.State.Labour.Employer.CurrentRating(saveDay));

        double totalMs = swWrite.Elapsed.TotalMilliseconds + swRead.Elapsed.TotalMilliseconds + swSnap.Elapsed.TotalMilliseconds;
        PerfGate.Under(totalMs, 10000, "3,000-employee Schema-1 save/reload/snapshot round-trip");

        output.WriteLine($"Scenario 5: 3,000-employee Schema-1 persistence round-trip — Write={swWrite.ElapsedMilliseconds} ms, Read={swRead.ElapsedMilliseconds} ms, Capture+Encode={swSnap.ElapsedMilliseconds} ms, PayloadChars={writtenJson.Length}.");
    }

    private static CitizenState? FindResidentInHome(CityState city, string homeId)
    {
        for (int i = 0; i < city.Citizens.Count; i++)
        {
            if (string.Equals(city.Citizens[i].HomeId, homeId, StringComparison.Ordinal))
                return city.Citizens[i];
        }
        return null;
    }

    private static CitizenState? FindResidentById(CityState city, string residentId)
    {
        for (int i = 0; i < city.Citizens.Count; i++)
        {
            if (string.Equals(city.Citizens[i].Identity.Id, residentId, StringComparison.Ordinal))
                return city.Citizens[i];
        }
        return null;
    }
}
