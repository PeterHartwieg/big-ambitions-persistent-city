using System;
using System.Collections.Generic;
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
        double effDay29 = LabourSkills.EffectiveSkill(record, 29);
        Assert.True(effDay1 > effDay15);
        Assert.True(effDay15 > effDay29);
        Assert.Equal(record.PermanentMastery, effDay29, 6);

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
    public void TenureBuildsPermanentMasteryUpToSoftCapWithDiminishingReturns()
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

        var high = new ResidentSkillRecord { ResidentId = "r2", SkillName = "Logistics", PermanentMastery = 90.0 };
        LabourSkills.ApplyTenureDay(high, 1);
        Assert.Equal(90.0, high.PermanentMastery);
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
        double discDay19 = employer.CurrentBonusWageDiscount(19);
        double discDay30 = employer.CurrentBonusWageDiscount(30);
        Assert.True(discDay10 > discDay19 && discDay19 > 0.0 && discDay30 == 0.0);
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
        Assert.True(rating.CurrentRating(16) > afterOneFire);
        Assert.Equal(50.0, rating.CurrentRating(31), 5);

        var bonusState = new EmployerRatingState();
        bonusState.RecordBonus(1, 1.0);
        double afterOneBonus = bonusState.CurrentRating(1);
        Assert.True(afterOneBonus > 52.0);
        bonusState.RecordBonus(1, 1.0);
        double secondGain = bonusState.CurrentRating(1) - afterOneBonus;
        Assert.True(secondGain > 0.0 && secondGain < (afterOneBonus - 50.0));
        Assert.Equal(50.0, bonusState.CurrentRating(25), 5);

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
    public void HiringPoolExcludesPlayerEmployedAndSupportsThreeTiersAndFitSignals()
    {
        var city = BuildTestCity(210, seed: 7);
        var playerPlaces = new HashSet<string>(StringComparer.Ordinal) { "player-shop" };

        int playerEmployedCount = 0;
        foreach (var c in city.Citizens)
        {
            if (ResidentLifecycle.IsWorker(c) && playerEmployedCount < 20)
            {
                c.DayPlaceId = "player-shop";
                playerEmployedCount++;
            }
        }

        int madeUnemployed = HiringPool.EnsureUnemployedBaseline(city, 0.05, playerPlaces);
        Assert.True(madeUnemployed > 0);
        Assert.Equal(20, city.Citizens.Count(c => c.DayPlaceId == "player-shop"));

        var req = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "CustomerService",
            RequestedSkill = 100.0,
            BaseHourlyWage = 18.0,
            PlayerBusinessPlaceIds = playerPlaces
        };

        var pickedIds = new HashSet<string>(StringComparer.Ordinal);
        bool sawUnemployed = false;
        bool sawStudent = false;
        bool sawSwitcher = false;

        for (int i = 0; i < 15; i++)
        {
            req.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, req, 1);
            Assert.NotNull(cand);
            Assert.True(pickedIds.Add(cand!.ResidentId));
            Assert.NotEqual(Persona.Retiree, cand.Persona);
            Assert.True(cand.EffectiveSkill <= LabourSkills.MaxNonPlayerInitialSkill);
            var citizen = city.Citizens.Single(c => c.Identity.Id == cand.ResidentId);
            Assert.NotEqual("player-shop", citizen.DayPlaceId);
            if (cand.Tier == HiringPoolTier.Unemployed) sawUnemployed = true;
            if (cand.Tier == HiringPoolTier.Student) sawStudent = true;
            Assert.NotEqual(HiringPoolTier.BackgroundSwitcher, cand.Tier);
        }
        Assert.True(sawUnemployed);
        Assert.True(sawStudent);

        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);
        Assert.True(city.Labour.Employer.CurrentRating(1) >= 75.0);
        for (int i = 15; i < 60; i++)
        {
            req.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, req, 1);
            Assert.NotNull(cand);
            if (cand!.Tier == HiringPoolTier.BackgroundSwitcher) { sawSwitcher = true; break; }
        }
        Assert.True(sawSwitcher);
    }

    [Fact]
    public void HiringPoolRespondsToCommuteSubwayNightShiftAndHouseholdSentiment()
    {
        double close = HiringPool.ComputeCommuteFit(new Position(100, 0, 0), new Position(0, 0, 0));
        double far = HiringPool.ComputeCommuteFit(new Position(3500, 0, 0), new Position(0, 0, 0));
        double farWithSubway = HiringPool.ComputeCommuteFit(
            new Position(3500, 0, 0),
            new Position(0, 0, 0),
            new[] { new Position(3400, 0, 0), new Position(50, 0, 0) });
        Assert.True(close > 0.9);
        Assert.Equal(0.0, far);
        Assert.True(farWithSubway >= 0.80);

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
    public void HiringPoolScalesCleanlyToTwoThousandEmployees()
    {
        var city = BuildTestCity(3500, seed: 123);
        var playerPlaces = new HashSet<string>(StringComparer.Ordinal) { "player-shop" };
        HiringPool.EnsureUnemployedBaseline(city, 0.05, playerPlaces);
        city.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 1.0);

        var index = HiringPool.BuildIndex(city, playerPlaces);
        var hired = new HashSet<string>(StringComparer.Ordinal);
        var req = new HiringRequest
        {
            TargetPlaceId = "player-shop",
            SkillName = "CustomerService",
            RequestedSkill = 60.0,
            BaseHourlyWage = 16.0,
            PlayerBusinessPlaceIds = playerPlaces
        };

        for (int i = 0; i < 2000; i++)
        {
            req.SeedSalt = i;
            var cand = HiringPool.SelectCandidate(city, index, req, 10);
            Assert.NotNull(cand);
            Assert.True(hired.Add(cand!.ResidentId));
        }
        Assert.Equal(2000, hired.Count);
        Assert.Equal(2000, city.Labour.PendingCandidateCount);
    }

    [Fact]
    public void SchemaOnePersistenceOmitsEmptyLabourAndRoundTripsFullStateAndRefusesMalformedWire()
    {
        var city = BuildTestCity(20, seed: 5);
        string emptyJson = SaveCodec.Write(city);
        Assert.DoesNotContain("\"Labour\"", emptyJson);

        city.Labour.Employer.RecordFiring(10);
        city.Labour.Employer.RecordBonus(12, 1.5);
        city.Labour.Employer.SetHealthInsuranceCoverage(0.2, 0.3, 0.5);
        var rec = city.Labour.GetOrCreateSkill("res-00001", "CustomerService", 65.0, 12, true);
        LabourSkills.ApplyTraining(rec, 12, 1.0);
        LabourSkills.ApplyTenureDay(rec, 13);
        city.Labour.MarkPoachedByRival("res-00001", "CustomerService");
        city.Labour.RecordHouseholdSentiment("home-near", 0.75, 13);
        city.Labour.MarkPendingCandidate("res-00002");

        string fullJson = SaveCodec.Write(city);
        Assert.Contains("\"Labour\"", fullJson);

        var read = SaveCodec.Read(fullJson);
        Assert.True(read.Status == SaveReadStatus.Loaded, read.Error);
        Assert.Equal(CityState.CurrentSchema, read.State!.Schema);
        Assert.Equal(city.Labour.ToWire(), read.State.Labour.ToWire());

        var loadedSkill = read.State.Labour.GetSkill("res-00001", "CustomerService");
        Assert.NotNull(loadedSkill);
        Assert.True(loadedSkill!.EverPlayerHired);
        Assert.True(loadedSkill.PoachedByRival);
        Assert.Equal(1, loadedSkill.TenureDaysWorked);
        Assert.Equal(0.75, read.State.Labour.GetHouseholdSentiment("home-near", 13), 4);
        Assert.True(read.State.Labour.IsPendingCandidate("res-00002"));

        var snapshot = SaveCodec.Capture(city);
        Assert.Equal(fullJson, SaveCodec.Encode(snapshot));

        Assert.Throws<FormatException>(() => LabourMarketState.FromWire(""));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("2|0|0|0|0|0|0|0;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|6000|6000|0;;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;r1,Sales,1000000,0,0,0,1,0;;"));
        Assert.Throws<FormatException>(() => LabourMarketState.FromWire("1|0|0|0|0|0|0|0;r2,Sales,500000,0,0,0,1,0|r1,Sales,500000,0,0,0,1,0;;"));

        string corrupted = fullJson.Replace("\"Labour\":\"1|", "\"Labour\":\"9|");
        var bad = SaveCodec.Read(corrupted);
        Assert.Equal(SaveReadStatus.Invalid, bad.Status);
    }
}
