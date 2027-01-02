using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class LabourRuntimeBridgeTests
{
    private const string CustomerService = "ba:skill_customerservice";

    [Fact]
    public void LabourMarketEnabled_DefaultsTrueAndShipsOnInConfig()
    {
        var defaults = new PrototypeSettings();
        Assert.True(defaults.LabourMarketEnabled);

        string configPath = Path.Combine(Root(), "config", "persistent-city.json");
        string raw = File.ReadAllText(configPath);
        var json = JObject.Parse(raw);
        Assert.NotNull(json["LabourMarketEnabled"]);
        Assert.True((bool)json["LabourMarketEnabled"]!);

        var parsed = JsonConvert.DeserializeObject<PrototypeSettings>(raw);
        Assert.NotNull(parsed);
        Assert.True(parsed!.LabourMarketEnabled);

        var disabled = JsonConvert.DeserializeObject<PrototypeSettings>("{\"LabourMarketEnabled\":false}");
        Assert.NotNull(disabled);
        Assert.False(disabled!.LabourMarketEnabled);
    }

    [Fact]
    public void CandidateGeneration_SelectsRealCityResidentAndBindsOnHire()
    {
        var city = CreateCity(unemployedCount: 6, nightOwlCount: 1, studentCount: 2);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var result = bridge.OnCandidateGenerated(
            employeeId: "emp-1",
            targetPlaceId: shopId,
            skillName: CustomerService,
            requestedSkill: 100.0,
            baseHourlyWage: 15.0,
            demands: null,
            isNightShift: false,
            playerBusinessPlaceIds: new[] { shopId },
            day: 5);

        Assert.True(result.BoundToResident);
        Assert.False(string.IsNullOrEmpty(result.ResidentId));
        Assert.False(string.IsNullOrEmpty(result.Name));
        Assert.True(result.AgeInDays >= 18 * 365);
        Assert.True(result.EffectiveSkill <= LabourSkills.MaxNonPlayerInitialSkill);
        Assert.True(result.HourlyWage >= LabourWages.MinimumHourlyWage);
        Assert.True(city.Labour.IsPendingCandidate(result.ResidentId, 5));
        Assert.True(bridge.TryGetResidentId("emp-1", out var pendingRes));
        Assert.Equal(result.ResidentId, pendingRes);

        bool hired = bridge.OnCandidateHired("emp-1", CustomerService, result.EffectiveSkill, shopId, 82f, 5);
        Assert.True(hired);
        Assert.Equal(1, bridge.BoundEmployeeCount);
        Assert.Equal(0, bridge.PendingBindingCount);
        Assert.True(city.Labour.IsPlayerEmployed(result.ResidentId));
        Assert.Equal(shopId, city.Labour.GetPlayerEmployer(result.ResidentId));
        Assert.False(city.Labour.IsPendingCandidate(result.ResidentId, 5));

        var citizen = city.Citizens.Find(c => c.Identity.Id == result.ResidentId)!;
        Assert.True(city.Labour.GetHouseholdSentiment(citizen.HomeId, 5) > 0.0);
    }

    [Fact]
    public void CandidateDiscard_ClearsPendingBindingAndReleasesResident()
    {
        var city = CreateCity(unemployedCount: 4, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var result = bridge.OnCandidateGenerated("emp-discard", shopId, CustomerService, 50.0, 15.0, null, false, new[] { shopId }, 3);
        Assert.True(result.BoundToResident);
        Assert.Equal(1, bridge.PendingBindingCount);
        Assert.True(city.Labour.IsPendingCandidate(result.ResidentId, 3));

        Assert.True(bridge.OnCandidateDiscarded("emp-discard"));
        Assert.Equal(0, bridge.PendingBindingCount);
        Assert.False(bridge.TryGetResidentId("emp-discard", out _));
        Assert.False(city.Labour.IsPendingCandidate(result.ResidentId, 3));
    }

    [Fact]
    public void CandidateGeneration_FallbackStillCapsSkillAndAppliesNonLinearWage()
    {
        var city = CreateCity(unemployedCount: 0, nightOwlCount: 0, studentCount: 0, retireeCount: 3);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var result = bridge.OnCandidateGenerated("emp-fallback", shopId, CustomerService, 100.0, 15.0, null, false, new[] { shopId }, 2);

        Assert.False(result.BoundToResident);
        Assert.Equal(LabourSkills.MaxNonPlayerInitialSkill, result.EffectiveSkill);
        double expectedWage = LabourWages.CalculateHourlyWage(new WageRequest(15.0, LabourSkills.MaxNonPlayerInitialSkill, false, false, 0.5, false, false, 0.0));
        Assert.Equal(expectedWage, result.HourlyWage);
    }

    [Fact]
    public void HeadhunterReplacement_ReleasesPreviousResidentWithoutFiringPenalty()
    {
        var city = CreateCity(unemployedCount: 6, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var first = bridge.OnCandidateGenerated("emp-slot", shopId, CustomerService, 60.0, 15.0, null, false, new[] { shopId }, 4);
        Assert.True(first.BoundToResident);
        Assert.True(bridge.OnCandidateHired("emp-slot", CustomerService, first.EffectiveSkill, shopId, 70f, 4));

        var replacement = bridge.OnCandidateGenerated("emp-slot", shopId, CustomerService, 60.0, 15.0, null, false, new[] { shopId }, 6);
        Assert.True(replacement.BoundToResident);
        Assert.NotEqual(first.ResidentId, replacement.ResidentId);
        Assert.False(city.Labour.IsPlayerEmployed(first.ResidentId));
        Assert.Equal(0.0, city.Labour.Employer.FiringPenalty);
        Assert.True(bridge.OnCandidateHired("emp-slot", CustomerService, replacement.EffectiveSkill, shopId, 70f, 6));
        Assert.True(city.Labour.IsPlayerEmployed(replacement.ResidentId));
    }

    [Fact]
    public void FiringLowersRatingAndSoursHousehold_ResignationPreservesSkillWithoutPenalty()
    {
        var city = CreateCity(unemployedCount: 6, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var first = bridge.OnCandidateGenerated("emp-fire", shopId, CustomerService, 55.0, 15.0, null, false, new[] { shopId }, 2);
        var second = bridge.OnCandidateGenerated("emp-resign", shopId, CustomerService, 55.0, 15.0, null, false, new[] { shopId }, 2);
        Assert.True(first.BoundToResident && second.BoundToResident);
        Assert.True(bridge.OnCandidateHired("emp-fire", CustomerService, first.EffectiveSkill, shopId, 60f, 2));
        Assert.True(bridge.OnCandidateHired("emp-resign", CustomerService, second.EffectiveSkill, shopId, 60f, 2));

        double trainedSkill = bridge.OnTrainingFinished("emp-resign", CustomerService, second.EffectiveSkill, 5);
        Assert.True(trainedSkill > second.EffectiveSkill);

        double ratingBefore = bridge.GetEmployerRatingSummary(10).Rating;
        Assert.True(bridge.OnEmployeeRemoved("emp-fire", isPlayerFiring: true, day: 10));
        double ratingAfterFire = bridge.GetEmployerRatingSummary(10).Rating;
        Assert.True(ratingAfterFire < ratingBefore);
        Assert.False(city.Labour.IsPlayerEmployed(first.ResidentId));

        var firedCitizen = city.Citizens.Find(c => c.Identity.Id == first.ResidentId)!;
        Assert.True(city.Labour.GetHouseholdSentiment(firedCitizen.HomeId, 10) < 0.0);

        Assert.True(bridge.OnEmployeeResigned("emp-resign", CustomerService, poachedByRival: false));
        Assert.Equal(ratingAfterFire, bridge.GetEmployerRatingSummary(10).Rating);
        Assert.False(city.Labour.IsPlayerEmployed(second.ResidentId));

        var remembered = city.Labour.GetSkill(second.ResidentId, CustomerService);
        Assert.NotNull(remembered);
        Assert.True(remembered!.EverPlayerHired);
        Assert.True(LabourSkills.EffectiveSkill(remembered, 10) > second.EffectiveSkill);
    }

    [Fact]
    public void BonusRaisesEmployerRatingBoostsHouseholdAndDiscountsNewHireWages()
    {
        var city = CreateCity(unemployedCount: 4, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var candidate = bridge.OnCandidateGenerated("emp-bonus", shopId, CustomerService, 50.0, 15.0, null, false, new[] { shopId }, 3);
        Assert.True(bridge.OnCandidateHired("emp-bonus", CustomerService, candidate.EffectiveSkill, shopId, 65f, 3));

        double ratingBefore = bridge.GetEmployerRatingSummary(3).Rating;
        double wageBefore = bridge.AdjustHourlyWageForSkill(22.5, 50.0, 3);

        bridge.OnBonusGiven("emp-bonus", 3);

        double ratingAfter = bridge.GetEmployerRatingSummary(3).Rating;
        double wageAfter = bridge.AdjustHourlyWageForSkill(22.5, 50.0, 3);
        var citizen = city.Citizens.Find(c => c.Identity.Id == candidate.ResidentId)!;

        Assert.True(ratingAfter > ratingBefore);
        Assert.True(wageAfter < wageBefore);
        Assert.True(city.Labour.GetHouseholdSentiment(citizen.HomeId, 3) > 0.0);
    }

    [Fact]
    public void NonLinearWageAdjustment_UsesVanillaPower105Baseline()
    {
        var city = CreateCity(unemployedCount: 2, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);

        double baseWage = 15.0;
        double vanillaZero = baseWage * LabourBridgeLogic.VanillaSkillWageMultiplier(0.0);
        double vanillaMid = baseWage * LabourBridgeLogic.VanillaSkillWageMultiplier(50.0);
        double vanillaHigh = baseWage * LabourBridgeLogic.VanillaSkillWageMultiplier(95.0);

        double atZero = bridge.AdjustHourlyWageForSkill(vanillaZero, 0.0, 1);
        double atMid = bridge.AdjustHourlyWageForSkill(vanillaMid, 50.0, 1);
        double atHigh = bridge.AdjustHourlyWageForSkill(vanillaHigh, 95.0, 1);

        Assert.Equal(15.0, atZero);
        Assert.Equal(Math.Round(baseWage * LabourWages.SkillMultiplier(50.0), 2, MidpointRounding.AwayFromZero), atMid);
        Assert.Equal(Math.Round(baseWage * LabourWages.SkillMultiplier(95.0), 2, MidpointRounding.AwayFromZero), atHigh);
        Assert.True(atMid < vanillaMid);
        Assert.True(atHigh > vanillaHigh);
    }

    [Fact]
    public void TrainingFinished_AppliesPermanentPlusDecayingBoostAndNeverReaches100()
    {
        var city = CreateCity(unemployedCount: 3, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var candidate = bridge.OnCandidateGenerated("emp-train", shopId, CustomerService, 70.0, 15.0, null, false, new[] { shopId }, 1);
        Assert.True(bridge.OnCandidateHired("emp-train", CustomerService, candidate.EffectiveSkill, shopId, 70f, 1));

        double skill = candidate.EffectiveSkill;
        for (int i = 0; i < 20; i++)
        {
            skill = bridge.OnTrainingFinished("emp-train", CustomerService, skill, 2 + i);
            Assert.True(skill < 100.0);
            Assert.True(skill <= LabourSkills.MaxEffectiveSkill);
        }

        double peakSkill = skill;
        var laterActions = bridge.RunDaily(new[]
        {
            new DailyEmployeeSnapshot("emp-train", CustomerService, peakSkill, 70f, 0, false, true, false, false, shopId, HealthInsuranceTier.None, candidate.Name, candidate.AgeInDays, candidate.Female)
        }, day: 60);

        Assert.Single(laterActions);
        Assert.True(laterActions[0].ShouldUpdateSkill);
        Assert.True(laterActions[0].UpdatedEffectiveSkill < peakSkill);
    }

    [Fact]
    public void RunDaily_SyncsInsuranceCoverageAndTenureMastery()
    {
        var city = CreateCity(unemployedCount: 6, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var hired = new List<(string EmpId, CandidateSelectionResult Candidate)>();
        for (int i = 0; i < 4; i++)
        {
            string empId = "emp-ins-" + i;
            var cand = bridge.OnCandidateGenerated(empId, shopId, CustomerService, 40.0, 15.0, null, false, new[] { shopId }, 1);
            Assert.True(cand.BoundToResident);
            Assert.True(bridge.OnCandidateHired(empId, CustomerService, cand.EffectiveSkill, shopId, 70f, 1));
            hired.Add((empId, cand));
        }

        var tiers = new[] { HealthInsuranceTier.Bronze, HealthInsuranceTier.Silver, HealthInsuranceTier.Gold, HealthInsuranceTier.None };
        var snapshots = new List<DailyEmployeeSnapshot>();
        for (int i = 0; i < hired.Count; i++)
        {
            var item = hired[i];
            snapshots.Add(new DailyEmployeeSnapshot(
                item.EmpId, CustomerService, item.Candidate.EffectiveSkill, 82f, 8, false, false, false, false,
                shopId, tiers[i], item.Candidate.Name, item.Candidate.AgeInDays, item.Candidate.Female));
        }

        var actions = bridge.RunDaily(snapshots, day: 2);
        Assert.Equal(4, actions.Count);

        var summary = bridge.GetEmployerRatingSummary(2);
        Assert.Equal(0.25, summary.BronzeShare, 6);
        Assert.Equal(0.25, summary.SilverShare, 6);
        Assert.Equal(0.25, summary.GoldShare, 6);
        double expectedBoost = 0.25 * (EmployerRating.BronzeInsuranceBoost + EmployerRating.SilverInsuranceBoost + EmployerRating.GoldInsuranceBoost);
        Assert.Equal(expectedBoost, summary.InsuranceBoost, 6);
        Assert.Equal(EmployerRating.NeutralRating + expectedBoost, summary.Rating, 6);

        var firstRecord = city.Labour.GetSkill(hired[0].Candidate.ResidentId, CustomerService)!;
        Assert.Equal(1, firstRecord.TenureDaysWorked);
        Assert.True(actions[0].UpdatedEffectiveSkill > hired[0].Candidate.EffectiveSkill);

        var firstCitizen = city.Citizens.Find(c => c.Identity.Id == hired[0].Candidate.ResidentId)!;
        Assert.True(city.Labour.GetHouseholdSentiment(firstCitizen.HomeId, 2) > 0.0);
    }

    [Fact]
    public void RunDaily_NightShiftPressuresNonNightOwlButNotNightOwl()
    {
        var city = CreateCity(unemployedCount: 2, nightOwlCount: 1, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var regular = city.Citizens.Find(c => c.Identity.Persona != Persona.NightOwl)!;
        var owl = city.Citizens.Find(c => c.Identity.Persona == Persona.NightOwl)!;
        bridge.BindEmployee("emp-reg", regular.Identity.Id, shopId);
        bridge.BindEmployee("emp-owl", owl.Identity.Id, shopId);
        city.Labour.RecordPlayerHire(regular.Identity.Id, CustomerService, 50.0, 1, shopId);
        city.Labour.RecordPlayerHire(owl.Identity.Id, CustomerService, 50.0, 1, shopId);

        bool regularQuitSeen = false;
        bool owlQuitSeen = false;
        bool regularPenaltySeen = false;
        bool owlPenaltySeen = false;

        for (int day = 2; day <= 400; day++)
        {
            var actions = bridge.RunDaily(new[]
            {
                new DailyEmployeeSnapshot("emp-reg", CustomerService, 50.0, 60f, 8, false, false, false, true, shopId, HealthInsuranceTier.None, regular.Identity.Name, regular.Identity.Age * 365, regular.Identity.Female),
                new DailyEmployeeSnapshot("emp-owl", CustomerService, 50.0, 60f, 8, false, false, false, true, shopId, HealthInsuranceTier.None, owl.Identity.Name, owl.Identity.Age * 365, owl.Identity.Female)
            }, day);

            foreach (var action in actions)
            {
                if (action.EmployeeId == "emp-reg")
                {
                    if (action.SatisfactionDelta < 0f) regularPenaltySeen = true;
                    if (action.TriggerNightShiftQuit) regularQuitSeen = true;
                }
                else if (action.EmployeeId == "emp-owl")
                {
                    if (action.SatisfactionDelta < 0f) owlPenaltySeen = true;
                    if (action.TriggerNightShiftQuit) owlQuitSeen = true;
                }
            }
        }

        Assert.True(regularPenaltySeen);
        Assert.True(regularQuitSeen);
        Assert.False(owlPenaltySeen);
        Assert.False(owlQuitSeen);
    }

    [Fact]
    public void RunDaily_RivalPoachingTriggersAtLowRatingAndNeverAtSafeRating()
    {
        var city = CreateCity(unemployedCount: 2, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);

        var worker = city.Citizens[0];
        bridge.BindEmployee("emp-poach", worker.Identity.Id, shopId);
        city.Labour.RecordPlayerHire(worker.Identity.Id, CustomerService, 75.0, 1, shopId);

        for (int day = 2; day <= 120; day++)
        {
            var safeActions = bridge.RunDaily(new[]
            {
                new DailyEmployeeSnapshot("emp-poach", CustomerService, 75.0, 70f, 8, false, false, false, false, shopId, HealthInsuranceTier.Gold, worker.Identity.Name, worker.Identity.Age * 365, worker.Identity.Female)
            }, day);
            Assert.DoesNotContain(safeActions, a => a.TriggerRivalPoach);
        }

        bool poached = false;
        int poachRaise = 0;
        int poachDeadline = 0;
        for (int day = 121; day <= 320; day++)
        {
            city.Labour.Employer.RecordFiring(day);
            city.Labour.Employer.RecordFiring(day);
            city.Labour.Employer.RecordFiring(day);
            var actions = bridge.RunDaily(new[]
            {
                new DailyEmployeeSnapshot("emp-poach", CustomerService, 80.0, 40f, 8, false, false, false, false, shopId, HealthInsuranceTier.None, worker.Identity.Name, worker.Identity.Age * 365, worker.Identity.Female)
            }, day);

            foreach (var action in actions)
            {
                if (action.TriggerRivalPoach)
                {
                    poached = true;
                    poachRaise = action.PoachPercentageRaise;
                    poachDeadline = action.PoachDeadlineDays;
                    break;
                }
            }
            if (poached) break;
        }

        Assert.True(poached);
        Assert.InRange(poachRaise, 15, 35);
        Assert.True(poachDeadline > 0);

        Assert.True(bridge.OnEmployeeResigned("emp-poach", CustomerService, poachedByRival: true));
        var skill = city.Labour.GetSkill(worker.Identity.Id, CustomerService);
        Assert.NotNull(skill);
        Assert.True(skill!.PoachedByRival);
    }

    [Fact]
    public void ReconcileHiredEmployees_RebuildsBindingsAfterSaveLoad()
    {
        var city = CreateCity(unemployedCount: 5, nightOwlCount: 0, studentCount: 0);
        var bridgeBefore = new LabourBridgeLogic(city);
        string shopId = bridgeBefore.ResolvePlaceId("Broadway", 10);

        var first = bridgeBefore.OnCandidateGenerated("emp-a", shopId, CustomerService, 55.0, 15.0, null, false, new[] { shopId }, 2);
        var second = bridgeBefore.OnCandidateGenerated("emp-b", shopId, CustomerService, 60.0, 15.0, null, false, new[] { shopId }, 2);
        Assert.True(bridgeBefore.OnCandidateHired("emp-a", CustomerService, first.EffectiveSkill, shopId, 70f, 2));
        Assert.True(bridgeBefore.OnCandidateHired("emp-b", CustomerService, second.EffectiveSkill, shopId, 70f, 2));

        var bridgeAfterLoad = new LabourBridgeLogic(city);
        Assert.Equal(0, bridgeAfterLoad.BoundEmployeeCount);

        int reconciled = bridgeAfterLoad.ReconcileHiredEmployees(new[]
        {
            new DailyEmployeeSnapshot("emp-a", CustomerService, first.EffectiveSkill, 70f, 8, false, false, false, false, shopId, HealthInsuranceTier.None, first.Name, first.AgeInDays, first.Female),
            new DailyEmployeeSnapshot("emp-b", CustomerService, second.EffectiveSkill, 70f, 8, false, false, false, false, shopId, HealthInsuranceTier.None, second.Name, second.AgeInDays, second.Female)
        });

        Assert.Equal(2, reconciled);
        Assert.True(bridgeAfterLoad.TryGetResidentId("emp-a", out var resA));
        Assert.True(bridgeAfterLoad.TryGetResidentId("emp-b", out var resB));
        Assert.Equal(first.ResidentId, resA);
        Assert.Equal(second.ResidentId, resB);
    }

    [Fact]
    public void ReconcileEmployees_PreservesPreExistingSkilledStaffAt95()
    {
        var city = CreateCity(unemployedCount: 3, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);
        string shopId = bridge.ResolvePlaceId("Broadway", 10);
        var veteran = city.Citizens[0];

        int reconciled = bridge.ReconcileEmployees(new[]
        {
            new DailyEmployeeSnapshot("emp-vet", CustomerService, 95.0, 80f, 8, false, false, false, false,
                shopId, HealthInsuranceTier.Gold, veteran.Identity.Name, veteran.Identity.Age * 365, veteran.Identity.Female)
        }, day: 10);

        Assert.Equal(1, reconciled);
        Assert.True(bridge.TryGetResidentId("emp-vet", out var boundRes));
        Assert.Equal(veteran.Identity.Id, boundRes);

        var skill = city.Labour.GetSkill(veteran.Identity.Id, CustomerService);
        Assert.NotNull(skill);
        Assert.True(skill!.EverPlayerHired);
        Assert.Equal(95.0, skill.PermanentMastery, 6);
        Assert.Equal(95.0, LabourSkills.EffectiveSkill(skill, 10), 6);
    }

    [Fact]
    public void OnTrainingFinished_UnboundEmployeeGetsPermanentOnlyDiminishingGain()
    {
        var city = CreateCity(unemployedCount: 1, nightOwlCount: 0, studentCount: 0);
        var bridge = new LabourBridgeLogic(city);

        double start = 60.0;
        double after = bridge.OnTrainingFinished("emp-unbound", CustomerService, start, day: 5);
        double headroom = 1.0 - start / LabourSkills.MaxEffectiveSkill;
        double expected = start + LabourSkills.BaseTrainingPermanentGain * headroom * headroom;

        Assert.Equal(expected, after, 6);
        Assert.True(after > start);
        Assert.True(after <= LabourSkills.MaxPermanentMastery);

        double nearCap = bridge.OnTrainingFinished("emp-unbound", CustomerService, 99.0, day: 5);
        Assert.Equal(LabourSkills.MaxPermanentMastery, nearCap, 6);
    }

    [Fact]
    public void ReconcileEmployees_BindsPendingCandidatesAndNeverStealsReservations()
    {
        var city = CreateCity(unemployedCount: 4, nightOwlCount: 0, studentCount: 0);
        var bridgeBefore = new LabourBridgeLogic(city);
        string shopId = bridgeBefore.ResolvePlaceId("Broadway", 10);

        var pending = bridgeBefore.OnCandidateGenerated("cand-1", shopId, CustomerService, 55.0, 15.0, null, false, new[] { shopId }, day: 4);
        Assert.True(pending.BoundToResident);

        var bridgeAfterLoad = new LabourBridgeLogic(city);
        int reconciled = bridgeAfterLoad.ReconcileEmployees(new[]
        {
            new DailyEmployeeSnapshot("cand-1", CustomerService, pending.EffectiveSkill, 60f, 0, false, false, false, false,
                shopId, HealthInsuranceTier.None, pending.Name, pending.AgeInDays, pending.Female, isCandidate: true),
            new DailyEmployeeSnapshot("emp-same-name", CustomerService, 50.0, 70f, 8, false, false, false, false,
                shopId, HealthInsuranceTier.None, pending.Name, pending.AgeInDays, pending.Female, isCandidate: false)
        }, day: 4);

        Assert.Equal(1, reconciled);
        Assert.Equal(1, bridgeAfterLoad.PendingBindingCount);
        Assert.Equal(0, bridgeAfterLoad.BoundEmployeeCount);
        Assert.True(bridgeAfterLoad.TryGetResidentId("cand-1", out var pendingRes));
        Assert.Equal(pending.ResidentId, pendingRes);
        Assert.False(bridgeAfterLoad.TryGetResidentId("emp-same-name", out _));
        Assert.True(city.Labour.IsPendingCandidate(pending.ResidentId, 4));
    }

    [Fact]
    public void CandidateSalt_IsDeterministicAcrossBridgeReconstruction()
    {
        var city = CreateCity(unemployedCount: 5, nightOwlCount: 0, studentCount: 0);
        var bridgeA = new LabourBridgeLogic(city);
        var bridgeB = new LabourBridgeLogic(city);

        int saltA = bridgeA.ComputeDeterministicSalt("emp-42", 12);
        int saltB = bridgeB.ComputeDeterministicSalt("emp-42", 12);
        int saltOther = bridgeA.ComputeDeterministicSalt("emp-43", 12);

        Assert.Equal(saltA, saltB);
        Assert.NotEqual(saltA, saltOther);
    }

    [Fact]
    public void AddPlacesForAddress_CollectsAllPlaceKindsAtSameBuilding()
    {
        var city = CreateCity(unemployedCount: 1, nightOwlCount: 0, studentCount: 0);
        city.Places.Add(new Place { Id = "address:Broadway:10:work", Name = "Player Work", Kind = PlaceKind.Work, Position = new Position(100, 0, 100) });
        var bridge = new LabourBridgeLogic(city);

        var places = new HashSet<string>(StringComparer.Ordinal);
        bridge.AddPlacesForAddress("Broadway", 10, places);

        Assert.Contains("address:Broadway:10:shop", places);
        Assert.Contains("address:Broadway:10:work", places);
    }

    private static CityState CreateCity(int unemployedCount, int nightOwlCount, int studentCount, int retireeCount = 0)
    {
        var city = new CityState { Seed = 4242, Minute = 1440.0 * 2 };
        city.Places.Add(new Place { Id = "address:Broadway:10:shop", Name = "Player Shop", Kind = PlaceKind.Shop, Position = new Position(100, 0, 100) });
        city.Places.Add(new Place { Id = "address:Main:1:home", Name = "Home 1", Kind = PlaceKind.Home, Position = new Position(120, 0, 120) });
        city.Places.Add(new Place { Id = "address:Main:2:home", Name = "Home 2", Kind = PlaceKind.Home, Position = new Position(140, 0, 140) });
        city.Places.Add(new Place { Id = "portal:subway:1", Name = "Subway 1", Kind = PlaceKind.Work, Position = new Position(110, 0, 110) });
        city.Places.Add(new Place { Id = "portal:subway:2", Name = "Subway 2", Kind = PlaceKind.Work, Position = new Position(500, 0, 500) });
        city.Portals.Add("portal:subway:1");
        city.Portals.Add("portal:subway:2");

        int seq = 1;
        for (int i = 0; i < unemployedCount; i++)
        {
            city.Citizens.Add(new CitizenState
            {
                Identity = new CitizenIdentity
                {
                    Id = "res-" + seq,
                    Name = "Worker " + seq,
                    Age = 24 + i,
                    Female = i % 2 == 0,
                    Persona = Persona.Commuter
                },
                HomeId = i % 2 == 0 ? "address:Main:1:home" : "address:Main:2:home",
                DayPlaceId = ""
            });
            seq++;
        }
        for (int i = 0; i < nightOwlCount; i++)
        {
            city.Citizens.Add(new CitizenState
            {
                Identity = new CitizenIdentity
                {
                    Id = "res-" + seq,
                    Name = "NightOwl " + seq,
                    Age = 28 + i,
                    Female = i % 2 == 1,
                    Persona = Persona.NightOwl
                },
                HomeId = "address:Main:1:home",
                DayPlaceId = ""
            });
            seq++;
        }
        for (int i = 0; i < studentCount; i++)
        {
            city.Citizens.Add(new CitizenState
            {
                Identity = new CitizenIdentity
                {
                    Id = "res-" + seq,
                    Name = "Student " + seq,
                    Age = 20 + i,
                    Female = i % 2 == 0,
                    Persona = Persona.Student
                },
                HomeId = "address:Main:2:home",
                DayPlaceId = ""
            });
            seq++;
        }
        for (int i = 0; i < retireeCount; i++)
        {
            city.Citizens.Add(new CitizenState
            {
                Identity = new CitizenIdentity
                {
                    Id = "res-" + seq,
                    Name = "Retiree " + seq,
                    Age = 70 + i,
                    Female = i % 2 == 0,
                    Persona = Persona.Retiree
                },
                HomeId = "address:Main:1:home",
                DayPlaceId = ""
            });
            seq++;
        }
        return city;
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "comment-excuses.txt"))) root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }
}
