using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class LabourMarketTests
{
    private static CityState BuildTestCity(int residentCount, int seed = 42, bool withBackgroundOffices = true)
    {
        var places = new List<Place>
        {
            new Place { Id = "home-near", Name = "Near Apt", District = "Midtown", Kind = PlaceKind.Home, Position = new Position(100, 0, 0), Capacity = residentCount },
            new Place { Id = "home-far", Name = "Far Apt", District = "Queens", Kind = PlaceKind.Home, Position = new Position(3500, 0, 0), Capacity = residentCount },
            new Place { Id = "player-shop", Name = "Player Cafe", District = "Midtown", Kind = PlaceKind.Shop, Position = new Position(0, 0, 0), Capacity = 100, BusinessType = "ba:businesstype_coffeeshop" },
            new Place { Id = "school-1", Name = "City College", District = "Midtown", Kind = PlaceKind.Study, Position = new Position(500, 0, 0), Capacity = residentCount },
            new Place { Id = "leisure-1", Name = "Park", District = "Midtown", Kind = PlaceKind.Leisure, Position = new Position(400, 0, 0), Capacity = residentCount },
        };
        if (withBackgroundOffices)
        {
            places.Add(new Place { Id = "bg-office", Name = "Skyscraper HQ", District = "Midtown", Kind = PlaceKind.Work, Position = new Position(600, 0, 0), Capacity = residentCount, BusinessType = "ba:businesstype_headquarters" });
            places.Add(new Place { Id = "bg-factory", Name = "Harbor Factory", District = "Midtown", Kind = PlaceKind.Work, Position = new Position(800, 0, 0), Capacity = residentCount, BusinessType = "ba:businesstype_factory" });
        }
        else
        {
            places.Add(new Place { Id = "work-generic", Name = "Generic Work", District = "Midtown", Kind = PlaceKind.Work, Position = new Position(600, 0, 0), Capacity = residentCount });
        }

        var personas = new[] { Persona.Commuter, Persona.Foodie, Persona.Parent, Persona.Student, Persona.Retiree, Persona.Sporty, Persona.NightOwl };
        var identities = new List<CitizenIdentity>(residentCount);
        for (int i = 0; i < residentCount; i++)
        {
            var persona = personas[i % personas.Length];
            int age = persona == Persona.Student ? 21 : persona == Persona.Retiree ? 70 : 25 + (i % 35);
            identities.Add(new CitizenIdentity
            {
                Id = "res-" + i.ToString("D5"),
                Name = "Resident " + i,
                District = "Midtown",
                Age = age,
                Female = (i & 1) == 0,
                Persona = persona,
                AppearanceSeed = i + 1
            });
        }
        return Population.Create(identities, places, "labour-test", "rlo-1", seed, 480);
    }

    [Fact]
    public void SkillAsymptoticCapNeverReachesHundredAndHasDiminishingReturns()
    {
        var record = new ResidentSkillRecord { ResidentId = "r1", SkillName = "CustomerService", PermanentMastery = 20.0 };
        double beforeEarly = record.PermanentMastery;
        LabourSkills.ApplyTraining(record, 1, 1.0);
        double earlyGain = record.PermanentMastery - beforeEarly;
        Assert.True(earlyGain > 2.5 && earlyGain < 5.0);
        Assert.True(record.TempBoost >= 14.0);

        double effDay1 = LabourSkills.EffectiveSkill(record, 1);
        double effDay15 = LabourSkills.EffectiveSkill(record, 15);
        double effDay31 = LabourSkills.EffectiveSkill(record, 31);
        Assert.True(effDay1 > effDay15);
        Assert.True(effDay15 > effDay31);
        Assert.Equal(record.PermanentMastery, effDay31);

        record.PermanentMastery = 88.0;
        double beforeLate = record.PermanentMastery;
        LabourSkills.ApplyTraining(record, 30, 1.0);
        double lateGain = record.PermanentMastery - beforeLate;
        Assert.True(lateGain > 0.0 && lateGain < earlyGain * 0.15);

        for (int day = 31; day < 400; day++)
            LabourSkills.ApplyTraining(record, day, 3.0);

        double peak = LabourSkills.EffectiveSkill(record, 400);
        Assert.True(peak < 100.0);
        Assert.True(peak <= LabourSkills.MaxEffectiveSkill);
        Assert.True(record.PermanentMastery <= LabourSkills.MaxPermanentMastery);
    }

    [Fact]
    public void LinearDecayIsBitExactBetweenDailySteppingAndSingleJump()
    {
        var steppedSkill = new ResidentSkillRecord { ResidentId = "r1", SkillName = "Sales", PermanentMastery = 50.0 };
        var jumpedSkill = new ResidentSkillRecord { ResidentId = "r2", SkillName = "Sales", PermanentMastery = 50.0 };
        LabourSkills.ApplyTraining(steppedSkill, 0, 1.0);
        LabourSkills.ApplyTraining(jumpedSkill, 0, 1.0);
        for (int d = 1; d <= 15; d++) LabourSkills.ApplyTenureDay(steppedSkill, d);
        Assert.Equal(LabourSkills.DecayedTempBoost(jumpedSkill, 15), steppedSkill.TempBoost);
        for (int d = 16; d <= 30; d++) LabourSkills.ApplyTenureDay(steppedSkill, d);
        Assert.Equal(0.0, steppedSkill.TempBoost);
        Assert.Equal(0.0, LabourSkills.DecayedTempBoost(jumpedSkill, 30));

        var steppedEmployer = new EmployerRatingState();
        var jumpedEmployer = new EmployerRatingState();
        steppedEmployer.RecordFiring(0);
        jumpedEmployer.RecordFiring(0);
        steppedEmployer.RecordBonus(0, 1.0);
        jumpedEmployer.RecordBonus(0, 1.0);

        for (int d = 1; d <= 12; d++) steppedEmployer.AdvanceToDay(d);
        Assert.Equal(jumpedEmployer.CurrentRating(12), steppedEmployer.CurrentRating(12));
        Assert.Equal(jumpedEmployer.CurrentBonusWageDiscount(12), steppedEmployer.CurrentBonusWageDiscount(12));

        for (int d = 13; d <= 24; d++) steppedEmployer.AdvanceToDay(d);
        Assert.Equal(0.0, steppedEmployer.CurrentBonusWageDiscount(24));
        Assert.Equal(0.0, jumpedEmployer.CurrentBonusWageDiscount(24));
        Assert.Equal(0.0, steppedEmployer.BonusBoost);
        Assert.Equal(jumpedEmployer.CurrentRating(24), steppedEmployer.CurrentRating(24));

        for (int d = 25; d <= 32; d++) steppedEmployer.AdvanceToDay(d);
        Assert.Equal(0.0, steppedEmployer.FiringPenalty);
        Assert.Equal(EmployerRating.NeutralRating, steppedEmployer.CurrentRating(32));
        Assert.Equal(EmployerRating.NeutralRating, jumpedEmployer.CurrentRating(32));

        var steppedLabour = new LabourMarketState();
        var jumpedLabour = new LabourMarketState();
        steppedLabour.RecordHouseholdSentiment("home-near", 0.5, 0);
        jumpedLabour.RecordHouseholdSentiment("home-near", 0.5, 0);
        for (int d = 1; d <= 10; d++) steppedLabour.RecordHouseholdSentiment("home-near", 0.0, d);
        Assert.Equal(jumpedLabour.GetHouseholdSentiment("home-near", 10), steppedLabour.GetHouseholdSentiment("home-near", 10));
        Assert.Equal(0.0, jumpedLabour.GetHouseholdSentiment("home-near", 16));
    }

    [Fact]
    public void NonPlayerInitialSkillIsCappedButRememberedPlayerTrainedSkillIsPreserved()
    {
        Assert.Equal(LabourSkills.MaxNonPlayerInitialSkill, LabourSkills.CapInitialSkill(100.0, null, 10));
        Assert.Equal(50.0, LabourSkills.CapInitialSkill(50.0, null, 10));

        var labour = new LabourMarketState();
        var rec = labour.GetOrCreateSkill("r1", "Sales", 70.0, 1, true);
        rec.PermanentMastery = 86.0;
        LabourSkills.ApplyTraining(rec, 10, 1.0);
        labour.MarkPoachedByRival("r1", "Sales");

        double reappliedDay15 = LabourSkills.CapInitialSkill(60.0, labour.GetSkill("r1", "Sales"), 15);
        Assert.True(reappliedDay15 > 86.0 && reappliedDay15 < 100.0);
        Assert.True(labour.GetSkill("r1", "Sales")!.PoachedByRival);
    }

    [Fact]
    public void TenureBuildsPermanentMasteryUpToSoftCapAndSaturatesTenureDays()
    {
        var rec = new ResidentSkillRecord { ResidentId = "r1", SkillName = "Logistics", PermanentMastery = 30.0 };
        double firstYearStart = rec.PermanentMastery;
        for (int d = 1; d <= 60; d++) LabourSkills.ApplyTenureDay(rec, d);
        double firstYearGain = rec.PermanentMastery - firstYearStart;
        Assert.True(firstYearGain > 2.0);

        double secondYearStart = rec.PermanentMastery;
        for (int d = 61; d <= 120; d++) LabourSkills.ApplyTenureDay(rec, d);
        double secondYearGain = rec.PermanentMastery - secondYearStart;
        Assert.True(secondYearGain > 0.0 && secondYearGain < firstYearGain);

        for (int d = 121; d <= 5000; d++) LabourSkills.ApplyTenureDay(rec, d);
        Assert.True(rec.PermanentMastery <= LabourSkills.TenureSoftCap);
        Assert.True(rec.PermanentMastery > LabourSkills.TenureSoftCap - 1.0);
        Assert.Equal(5000, rec.TenureDaysWorked);

        var high = new ResidentSkillRecord
        {
            ResidentId = "r2",
            SkillName = "Logistics",
            PermanentMastery = 90.0,
            TenureDaysWorked = LabourSkills.MaxTenureDaysWorked
        };
        LabourSkills.ApplyTenureDay(high, 1);
        Assert.Equal(90.0, high.PermanentMastery);
        Assert.Equal(LabourSkills.MaxTenureDaysWorked, high.TenureDaysWorked);
    }

    [Fact]
    public void WagesScaleNonLinearlyAndReflectStudentCommuteNightAndBonusFactors()
    {
        double m0 = LabourWages.SkillMultiplier(0);
        double m25 = LabourWages.SkillMultiplier(25);
        double m50 = LabourWages.SkillMultiplier(50);
        double m75 = LabourWages.SkillMultiplier(75);
        double m95 = LabourWages.SkillMultiplier(95);
        Assert.True(m0 < m25 && m25 < m50 && m50 < m75 && m75 < m95);
        double lowSlope = (m50 - m0) / 50.0;
        double highSlope = (m95 - m75) / 20.0;
        Assert.True(highSlope > lowSlope * 2.0);

        double baseAdult = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, false, true, 0.5, false, false, 0.0));
        double studentPartTime = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, true, true, 0.5, false, false, 0.0));
        Assert.True(studentPartTime < baseAdult * 0.88);

        double closeCommute = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, false, false, 1.0, false, false, 0.0));
        double farCommute = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, false, false, 0.0, false, false, 0.0));
        Assert.True(closeCommute < baseAdult);
        Assert.True(farCommute > baseAdult);

        double nightNonOwl = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, false, false, 0.5, true, false, 0.0));
        double nightOwl = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, false, false, 0.5, true, true, 0.0));
        Assert.True(nightNonOwl > baseAdult * 1.15);
        Assert.True(nightOwl <= baseAdult);
        Assert.True(LabourWages.NightShiftDailyQuitRisk(true, false) > 0.0);
        Assert.Equal(0.0, LabourWages.NightShiftDailyQuitRisk(true, true));

        var employer = new EmployerRatingState();
        employer.RecordBonus(10, 1.0);
        double discDay10 = employer.CurrentBonusWageDiscount(10);
        double discDay22 = employer.CurrentBonusWageDiscount(22);
        double discDay34 = employer.CurrentBonusWageDiscount(34);
        Assert.True(discDay10 > discDay22 && discDay22 > 0.0 && discDay34 == 0.0);
        double bonusDiscounted = LabourWages.CalculateHourlyWage(new WageRequest(20.0, 50.0, false, false, 0.5, false, false, discDay10));
        Assert.True(bonusDiscounted < baseAdult);
    }

    [Fact]
    public void EmployerRatingRespondsToFiringBonusesInsuranceAndDrivesConsequences()
    {
        var rating = new EmployerRatingState();
        Assert.Equal(50.0, rating.CurrentRating(0));

        rating.RecordFiring(1);
        double afterOneFire = rating.CurrentRating(1);
        Assert.True(afterOneFire < 45.0);
        Assert.True(rating.CurrentRating(17) > afterOneFire);
        Assert.Equal(50.0, rating.CurrentRating(33));

        var bonusState = new EmployerRatingState();
        bonusState.RecordBonus(1, 1.0);
        double afterOneBonus = bonusState.CurrentRating(1);
        Assert.True(afterOneBonus > 52.0);
        bonusState.RecordBonus(1, 1.0);
        double secondGain = bonusState.CurrentRating(1) - afterOneBonus;
        Assert.True(secondGain > 0.0 && secondGain < (afterOneBonus - 50.0));
        Assert.True(bonusState.CurrentRating(25) < bonusState.CurrentRating(1));
        Assert.Equal(50.0, bonusState.CurrentRating(50));

        var ins = new EmployerRatingState();
        ins.SetHealthInsuranceCoverage(1.0, 0.0, 0.0);
        Assert.Equal(58.0, ins.CurrentRating(0), 5);
        ins.SetHealthInsuranceCoverage(0.0, 1.0, 0.0);
        Assert.Equal(66.0, ins.CurrentRating(0), 5);
        ins.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        Assert.Equal(75.0, ins.CurrentRating(0), 5);

        Assert.True(EmployerRating.HighSkillApplicantWillingness(20.0, 80.0) < 0.4);
        Assert.True(EmployerRating.HighSkillApplicantWillingness(85.0, 80.0) > 1.2);

        Assert.Equal(0.0, EmployerRating.BackgroundSwitcherWillingness(50.0));
        Assert.True(EmployerRating.BackgroundSwitcherWillingness(75.0) > 0.4);
        Assert.Equal(1.0, EmployerRating.BackgroundSwitcherWillingness(100.0), 5);

        Assert.Equal(0.0, EmployerRating.DailyPoachRisk(60.0, 85.0));
        Assert.Equal(0.0, EmployerRating.DailyPoachRisk(20.0, 40.0));
        Assert.True(EmployerRating.DailyPoachRisk(20.0, 85.0) > EmployerRating.DailyPoachRisk(40.0, 60.0));

        Assert.Equal(1.0, EmployerRating.WealthyCustomerPreference(80.0, 0.0));
        Assert.True(EmployerRating.WealthyCustomerPreference(80.0, 3.0) > EmployerRating.WealthyCustomerPreference(80.0, 1.0));
        Assert.True(EmployerRating.WealthyCustomerPreference(20.0, 3.0) < 1.0);
    }

    [Fact]
    public void BadEmployerRatingDetersSkilledApplicantsWithActualDeclines()
    {
        var badCity = BuildTestCity(120, seed: 31);
        HiringPool.EnsureUnemployedBaseline(badCity, 0.15);
        for (int i = 0; i < 8; i++) badCity.Labour.Employer.RecordFiring(1);
        Assert.Equal(0.0, badCity.Labour.Employer.CurrentRating(1));

        var goodCity = BuildTestCity(120, seed: 31);
        HiringPool.EnsureUnemployedBaseline(goodCity, 0.15);
        goodCity.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        Assert.Equal(75.0, goodCity.Labour.Employer.CurrentRating(1));

        int badFound = 0;
        int goodFound = 0;
        double badSkillSum = 0.0;
        double goodSkillSum = 0.0;
        var req = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "Law",
            RequestedSkill = 75.0,
            BaseHourlyWage = 30.0
        };

        for (int salt = 0; salt < 40; salt++)
        {
            req.SeedSalt = salt;
            badCity.Labour.ClearPendingCandidates();
            var badCand = HiringPool.SelectCandidate(badCity, req, 1);
            if (badCand != null) { badFound++; badSkillSum += badCand.EffectiveSkill; }

            goodCity.Labour.ClearPendingCandidates();
            var goodCand = HiringPool.SelectCandidate(goodCity, req, 1);
            if (goodCand != null) { goodFound++; goodSkillSum += goodCand.EffectiveSkill; }
        }

        Assert.Equal(40, goodFound);
        Assert.True(badFound < goodFound, "Bad rating should cause skilled applicants to decline");
        Assert.True(badFound == 0 || badSkillSum / badFound <= goodSkillSum / goodFound);
    }

    [Fact]
    public void EnsureUnemployedBaselineResetsAccrualAndPassesSaveValidation()
    {
        var city = BuildTestCity(40, seed: 19);
        foreach (var c in city.Citizens)
        {
            if (ResidentLifecycle.IsWorker(c) && c.DayPlaceId.Length > 0)
            {
                c.Accrual = new EmploymentAccrual { AttendedMinutes = 120, UnpostedWage = Money.FromCents(2500), Day = 0 };
                c.EmploymentStartDay = 0;
            }
        }

        int cleared = HiringPool.EnsureUnemployedBaseline(city, 0.25);
        Assert.True(cleared > 0);
        foreach (var c in city.Citizens.Where(p => p.DayPlaceId.Length == 0))
        {
            Assert.Equal(default(EmploymentAccrual), c.Accrual);
            Assert.Equal(0, c.EmploymentStartDay);
        }

        string json = SaveCodec.Write(city);
        var read = SaveCodec.Read(json);
        Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
    }

    [Fact]
    public void HiringPoolExcludesStudentsFromDaytimeFullTimeAndTracksHiredStudentsExplicitly()
    {
        var city = BuildTestCity(210, seed: 7);
        var playerPlaces = new HashSet<string>(StringComparer.Ordinal) { "player-shop" };
        HiringPool.EnsureUnemployedBaseline(city, 0.15, playerPlaces);

        var daytimeReq = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "CustomerService",
            RequestedSkill = 60.0,
            BaseHourlyWage = 18.0,
            PlayerBusinessPlaceIds = playerPlaces
        };
        for (int i = 0; i < 25; i++)
        {
            daytimeReq.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, daytimeReq, 1);
            if (cand != null) Assert.NotEqual(Persona.Student, cand.Persona);
        }

        city.Labour.ClearPendingCandidates();
        var partTimeReq = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "CustomerService",
            RequestedSkill = 40.0,
            BaseHourlyWage = 15.0,
            PartTime = true,
            PlayerBusinessPlaceIds = playerPlaces
        };

        HiringCandidate? studentCandidate = null;
        for (int i = 0; i < 60; i++)
        {
            partTimeReq.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, partTimeReq, 1);
            if (cand != null && cand.Tier == HiringPoolTier.Student)
            {
                studentCandidate = cand;
                break;
            }
        }
        Assert.NotNull(studentCandidate);

        var studentCitizen = city.Citizens.Single(c => c.Identity.Id == studentCandidate!.ResidentId);
        Assert.Equal("school-1", studentCitizen.DayPlaceId);
        city.Labour.RecordPlayerHire(studentCandidate!.ResidentId, "CustomerService", studentCandidate.EffectiveSkill, 1, "player-shop");
        Assert.True(city.Labour.IsPlayerEmployed(studentCandidate.ResidentId));
        Assert.Equal("player-shop", city.Labour.GetPlayerEmployer(studentCandidate.ResidentId));

        var index = HiringPool.BuildIndex(city, playerPlaces);
        for (int i = 0; i < 100; i++)
        {
            city.Labour.ClearPendingCandidates();
            partTimeReq.SeedSalt = 1000 + i;
            var next = HiringPool.SelectCandidate(city, index, partTimeReq, 2);
            if (next != null) Assert.NotEqual(studentCandidate.ResidentId, next.ResidentId);
        }

        Assert.True(city.Labour.RecordPlayerRelease(studentCandidate.ResidentId));
        Assert.False(city.Labour.IsPlayerEmployed(studentCandidate.ResidentId));
    }

    [Fact]
    public void PendingCandidatesExpireAndCapReturnsNullWithoutThrowing()
    {
        var city = BuildTestCity(30, seed: 11);
        HiringPool.EnsureUnemployedBaseline(city, 0.30);
        var req = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "Cleaning",
            RequestedSkill = 30.0,
            BaseHourlyWage = 14.0
        };

        var cand = HiringPool.SelectCandidate(city, req, 10);
        Assert.NotNull(cand);
        Assert.True(city.Labour.IsPendingCandidate(cand!.ResidentId, 10));
        Assert.True(city.Labour.IsPendingCandidate(cand.ResidentId, 16));
        Assert.False(city.Labour.IsPendingCandidate(cand.ResidentId, 17));

        int pruned = city.Labour.PruneExpiredPendingCandidates(17);
        Assert.Equal(1, pruned);
        Assert.Equal(0, city.Labour.PendingCandidateCount);

        for (int i = 0; i < LabourMarketState.MaxPendingCandidates; i++)
            Assert.True(city.Labour.TryMarkPendingCandidate("cap-" + i, 100));

        Assert.False(city.Labour.TryMarkPendingCandidate("cap-overflow", 100));
        var atCap = HiringPool.SelectCandidate(city, req, 20);
        Assert.Null(atCap);
    }

    [Fact]
    public void HiringPoolRespondsToCommuteDirectSubwayNightShiftAndHouseholdSentiment()
    {
        double close = HiringPool.ComputeCommuteFit(new Position(100, 0, 0), new Position(0, 0, 0));
        double far = HiringPool.ComputeCommuteFit(new Position(3500, 0, 0), new Position(0, 0, 0));
        double farWithTwoStations = HiringPool.ComputeCommuteFit(
            new Position(3500, 0, 0),
            new Position(0, 0, 0),
            new[] { new Position(3400, 0, 0), new Position(50, 0, 0) });
        Assert.True(close > 0.9);
        Assert.Equal(0.0, far);
        Assert.True(farWithTwoStations >= 0.80);

        double singleStationNearBoth = HiringPool.ComputeCommuteFit(
            new Position(250, 0, 0),
            new Position(700, 0, 0),
            new[] { new Position(475, 0, 0) });
        double noStationSameDist = HiringPool.ComputeCommuteFit(
            new Position(250, 0, 0),
            new Position(700, 0, 0));
        Assert.Equal(noStationSameDist, singleStationNearBoth);

        double delegateSaysFalse = HiringPool.ComputeCommuteFit(
            new Position(3500, 0, 0),
            new Position(0, 0, 0),
            new[] { new Position(3400, 0, 0), new Position(50, 0, 0) },
            true,
            (h, w) => false);
        Assert.Equal(0.0, delegateSaysFalse);

        double duplicateStationPosition = HiringPool.ComputeCommuteFit(
            new Position(250, 0, 0),
            new Position(700, 0, 0),
            new[] { new Position(475, 0, 0), new Position(475, 0, 0) });
        Assert.Equal(noStationSameDist, duplicateStationPosition);

        var city = BuildTestCity(140, seed: 99);
        HiringPool.EnsureUnemployedBaseline(city, 0.25);

        int nightOwlsDay = 0;
        int nightOwlsNight = 0;
        for (int salt = 0; salt < 40; salt++)
        {
            city.Labour.ClearPendingCandidates();
            var dayCand = HiringPool.SelectCandidate(city, new HiringRequest
            {
                TargetPlaceId = "player-shop",
                SkillName = "Cleaning",
                RequestedSkill = 40.0,
                BaseHourlyWage = 15.0,
                IsNightShift = false,
                SeedSalt = salt
            }, 5);
            if (dayCand != null && dayCand.Persona == Persona.NightOwl) nightOwlsDay++;

            city.Labour.ClearPendingCandidates();
            var nightCand = HiringPool.SelectCandidate(city, new HiringRequest
            {
                TargetPlaceId = "player-shop",
                SkillName = "Cleaning",
                RequestedSkill = 40.0,
                BaseHourlyWage = 15.0,
                IsNightShift = true,
                SeedSalt = salt
            }, 5);
            if (nightCand != null && nightCand.Persona == Persona.NightOwl) nightOwlsNight++;
        }
        Assert.True(nightOwlsNight > nightOwlsDay);

        city.Labour.ClearPendingCandidates();
        city.Labour.RecordHouseholdSentiment("home-near", 0.9, 5);
        city.Labour.RecordHouseholdSentiment("home-far", -0.9, 5);
        int nearPicks = 0;
        for (int salt = 0; salt < 30; salt++)
        {
            city.Labour.ClearPendingCandidates();
            var cand = HiringPool.SelectCandidate(city, new HiringRequest
            {
                TargetPlaceId = "player-shop",
                SkillName = "Sales",
                RequestedSkill = 40.0,
                BaseHourlyWage = 15.0,
                SeedSalt = salt
            }, 5);
            if (cand != null && cand.HomeId == "home-near") nearPicks++;
        }
        Assert.True(nearPicks > 20);
    }

    [Fact]
    public void HiringPoolScalesCleanlyWithFifteenThousandResidentsAndFiveThousandSkills()
    {
        var city = BuildTestCity(15000, seed: 123);
        var playerPlaces = new HashSet<string>(StringComparer.Ordinal) { "player-shop" };
        HiringPool.EnsureUnemployedBaseline(city, 0.05, playerPlaces);
        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);

        for (int i = 0; i < 5000; i++)
        {
            city.Labour.GetOrCreateSkill(city.Citizens[i].Identity.Id, "CustomerService", 35.0 + (i % 30), 5, false);
        }

        var index = HiringPool.BuildIndex(city, playerPlaces);
        var hired = new HashSet<string>(StringComparer.Ordinal);
        var req = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "CustomerService",
            RequestedSkill = 60.0,
            BaseHourlyWage = 16.0,
            PartTime = true,
            PlayerBusinessPlaceIds = playerPlaces
        };

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 500; i++)
        {
            req.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, index, req, 10);
            Assert.NotNull(cand);
            Assert.True(hired.Add(cand!.ResidentId));
        }
        sw.Stop();
        Assert.Equal(500, hired.Count);
        PerfGate.Under(sw.ElapsedMilliseconds, 5000, "500 indexed hiring picks across 15,000 residents and 5,000 skills");
    }

    [Fact]
    public void SchemaOnePersistencePreservesBitExactDoublesAndRefusesMalformedWire()
    {
        var city = BuildTestCity(20, seed: 5);
        string emptyJson = SaveCodec.Write(city);
        Assert.DoesNotContain("\"Labour\"", emptyJson);

        city.Labour.Employer.LastUpdatedDay = 13;
        city.Labour.Employer.FiringPenalty = 7.123456789012345;
        city.Labour.Employer.BonusBoost = 3.987654321098765;
        city.Labour.Employer.BonusWageDiscount = 0.0912345678912345;
        city.Labour.Employer.SetHealthInsuranceCoverage(0.2000000001, 0.3000000002, 0.4999999997);

        var rec = city.Labour.GetOrCreateSkill("res-00001", "CustomerService", 65.12345678901234, 12, true);
        rec.TempBoost = 14.98765432109876;
        rec.TempBoostUpdatedDay = 12;
        rec.TenureDaysWorked = 42;
        city.Labour.RecordPlayerHire("res-00003", "Sales", 55.00123456789123, 12, "player-shop");
        city.Labour.MarkPoachedByRival("res-00001", "CustomerService");
        city.Labour.RecordHouseholdSentiment("home-near", 0.751234567891234, 13);
        city.Labour.MarkPendingCandidate("res-00002", 20);

        string fullJson = SaveCodec.Write(city);
        Assert.Contains("\"Labour\"", fullJson);

        var read = SaveCodec.Read(fullJson);
        Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
        Assert.Equal(CityState.CurrentSchema, read.State!.Schema);
        Assert.Equal(city.Labour.ToWire(), read.State.Labour.ToWire());

        Assert.Equal(city.Labour.Employer.FiringPenalty, read.State.Labour.Employer.FiringPenalty);
        Assert.Equal(city.Labour.Employer.BonusBoost, read.State.Labour.Employer.BonusBoost);
        Assert.Equal(city.Labour.Employer.BonusWageDiscount, read.State.Labour.Employer.BonusWageDiscount);
        Assert.Equal(city.Labour.Employer.BronzeCoverageShare, read.State.Labour.Employer.BronzeCoverageShare);
        Assert.Equal(city.Labour.Employer.SilverCoverageShare, read.State.Labour.Employer.SilverCoverageShare);
        Assert.Equal(city.Labour.Employer.GoldCoverageShare, read.State.Labour.Employer.GoldCoverageShare);

        var loadedSkill = read.State.Labour.GetSkill("res-00001", "CustomerService");
        Assert.NotNull(loadedSkill);
        Assert.Equal(rec.PermanentMastery, loadedSkill!.PermanentMastery);
        Assert.Equal(rec.TempBoost, loadedSkill.TempBoost);
        Assert.True(loadedSkill.EverPlayerHired);
        Assert.True(loadedSkill.PoachedByRival);
        Assert.Equal(42, loadedSkill.TenureDaysWorked);

        Assert.Equal(0.751234567891234, read.State.Labour.GetHouseholdSentiment("home-near", 13));
        Assert.True(read.State.Labour.IsPendingCandidate("res-00002", 19));
        Assert.False(read.State.Labour.IsPendingCandidate("res-00002", 20));
        Assert.True(read.State.Labour.IsPlayerEmployed("res-00003"));
        Assert.Equal("player-shop", read.State.Labour.GetPlayerEmployer("res-00003"));

        var snapshot = SaveCodec.Capture(city);
        Assert.Equal(fullJson, SaveCodec.Encode(snapshot));

        Assert.Throws<FormatException>(() => LabourMarketState.FromWire(""));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("2|0|0|0|0|0|0|0;;;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0.6|0.6|0;;;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;r1,Sales,100,0,0,0,1,0;;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;r1,Sales,50,0,0,1000001,1,0;;;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;r2,Sales,50,0,0,0,1,0|r1,Sales,50,0,0,0,1,0;;;;;"));

        string corrupted = fullJson.Replace("\"Labour\":\"1|", "\"Labour\":\"9|");
        var bad = SaveCodec.Read(corrupted);
        Assert.Equal(SaveReadStatus.Invalid, bad.Status);
    }

    [Fact]
    public void EnsureUnemployedBaselineRefillsAfterHiringAndLifecycleSkipsPlayerEmployed()
    {
        var city = BuildTestCity(100, seed: 55);
        int initial = HiringPool.EnsureUnemployedBaseline(city, 0.10);
        Assert.True(initial > 0);

        var initialUnemployed = city.Citizens
            .Where(c => ResidentLifecycle.IsWorker(c) && c.DayPlaceId.Length == 0)
            .ToList();
        Assert.Equal(initial, initialUnemployed.Count);

        foreach (var person in initialUnemployed)
        {
            int beforeDay = person.LastEmploymentCheckDay;
            city.Labour.RecordPlayerHire(person.Identity.Id, "Sales", 45.0, 1, "player-shop");
            Assert.Null(ResidentLifecycle.BeginEmploymentCheck(city, person, 2880));
            Assert.Equal(beforeDay + 1, person.LastEmploymentCheckDay);
            double nextWake = ResidentLifecycle.NextHomeEvent(person, 100000, 1500);
            Assert.True(nextWake >= (person.LastEmploymentCheckDay + 1) * 1440.0);
        }

        var skillRec = new ResidentSkillRecord { ResidentId = "r1", SkillName = "Sales", PermanentMastery = 40.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => LabourSkills.ApplyTraining(skillRec, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LabourSkills.ApplyTenureDay(skillRec, -1));

        int refilled = HiringPool.EnsureUnemployedBaseline(city, 0.10);
        Assert.Equal(initial, refilled);
        int availableUnemployed = city.Citizens.Count(c =>
            ResidentLifecycle.IsWorker(c) && c.DayPlaceId.Length == 0 && !city.Labour.IsPlayerEmployed(c.Identity.Id));
        Assert.Equal(initial, availableUnemployed);
    }

    [Fact]
    public void IndexedSelectionHonorsRequestPlayerBusinessExclusions()
    {
        var city = BuildTestCity(80, seed: 77);
        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        var indexWithoutPlayerPlaces = HiringPool.BuildIndex(city);

        var requestExclusions = new HashSet<string>(StringComparer.Ordinal) { "bg-office", "bg-factory" };
        var req = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "Sales",
            RequestedSkill = 50.0,
            BaseHourlyWage = 18.0,
            PlayerBusinessPlaceIds = requestExclusions
        };

        for (int i = 0; i < 20; i++)
        {
            req.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, indexWithoutPlayerPlaces, req, 1);
            if (cand != null)
            {
                var citizen = city.Citizens.Single(c => c.Identity.Id == cand.ResidentId);
                Assert.DoesNotContain(citizen.DayPlaceId, requestExclusions);
            }
        }
    }

    [Fact]
    public void MutatorsEnforceWireBoundsAndPruneDecayedHouseholdSentiments()
    {
        var labour = new LabourMarketState();
        string oversized = new string('x', LabourMarketState.MaxIdLength + 1);

        Assert.Throws<ArgumentException>(() => labour.GetOrCreateSkill("", "Sales", 10, 0));
        Assert.Throws<ArgumentException>(() => labour.GetOrCreateSkill(oversized, "Sales", 10, 0));
        Assert.Throws<ArgumentException>(() => labour.GetOrCreateSkill("r1", oversized, 10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.GetOrCreateSkill("r1", "Sales", double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.GetOrCreateSkill("r1", "Sales", 10, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.RecordPlayerHire("r1", "Sales", double.PositiveInfinity, 0, "shop"));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.RecordPlayerHire("r1", "Sales", 50, -1, "shop"));
        Assert.Throws<ArgumentException>(() => labour.RecordPlayerHire("r1", "Sales", 50, 0, oversized));
        Assert.Throws<ArgumentException>(() => labour.RecordPlayerRelease(oversized));
        Assert.Throws<ArgumentException>(() => labour.MarkPoachedByRival(oversized, "Sales"));
        Assert.Throws<ArgumentException>(() => labour.MarkPendingCandidate(oversized, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.MarkPendingCandidate("r1", -1));
        Assert.Throws<ArgumentException>(() => labour.RecordHouseholdSentiment(oversized, 0.5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.RecordHouseholdSentiment("h1", 0.5, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.RecordHouseholdSentiment("h1", double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.Employer.AdvanceToDay(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.Employer.SetHealthInsuranceCoverage(double.NaN, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => labour.AdvanceToDay(-1));

        labour.RecordHouseholdSentiment("h-old", 0.5, 0);
        labour.RecordHouseholdSentiment("h-fresh", 0.5, 25);
        labour.AdvanceToDay(32);
        Assert.Equal(1, labour.HouseholdSentimentCount);
        Assert.Equal(0.0, labour.GetHouseholdSentiment("h-old", 32));
        Assert.True(labour.GetHouseholdSentiment("h-fresh", 32) > 0.0);
    }
}
