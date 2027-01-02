using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class StandbyRuntimeBridgeTests
{
    private const string CustomerService = "ba:skill_customerservice";
    private const string Cleaning = "ba:skill_cleaning";

    [Fact]
    public void StandbyWorkersEnabled_DefaultsTrueAndShipsOnInConfig()
    {
        var defaults = new PrototypeSettings();
        Assert.True(defaults.StandbyWorkersEnabled);

        string configPath = Path.Combine(Root(), "config", "persistent-city.json");
        string raw = File.ReadAllText(configPath);
        var json = JObject.Parse(raw);
        Assert.NotNull(json["StandbyWorkersEnabled"]);
        Assert.True((bool)json["StandbyWorkersEnabled"]!);

        var parsed = JsonConvert.DeserializeObject<PrototypeSettings>(raw);
        Assert.NotNull(parsed);
        Assert.True(parsed!.StandbyWorkersEnabled);

        var disabled = JsonConvert.DeserializeObject<PrototypeSettings>("{\"StandbyWorkersEnabled\":false}");
        Assert.NotNull(disabled);
        Assert.False(disabled!.StandbyWorkersEnabled);
    }

    [Fact]
    public void ResolveDailyStandby_ExplicitAndZeroWeeklyHoursStandbyCoverAbsencesAndOverridePayroll()
    {
        var city = CreateCity();
        city.Labour.SetStandbyEmployee("emp-standby-explicit", true);
        var logic = new StandbyBridgeLogic();

        var snapshots = new List<StandbyEmployeeSnapshot>
        {
            new StandbyEmployeeSnapshot("emp-sick", "res-1", "Alice", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 60.0, 20.0, assignedWeeklyHours: 40, scheduledHoursToday: 8.0, isAbsentToday: true, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-standby-explicit", "res-2", "Bob", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 68.0, 22.0, assignedWeeklyHours: 16, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-zero-weekly-idle", "res-3", "Cara", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", Cleaning, 50.0, 16.0, assignedWeeklyHours: 0, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-regular", "res-4", "Dan", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 55.0, 18.0, assignedWeeklyHours: 40, scheduledHoursToday: 8.0, isAbsentToday: false, isTrainingDay: false)
        };

        var resolution = logic.ResolveDailyStandby(city, snapshots, day: 12);

        Assert.Equal(12, logic.LastResolvedDay);
        Assert.Equal(2, logic.LastStandbyBenchCount);
        Assert.Single(resolution.Assignments);
        Assert.Empty(resolution.UncoveredAlerts);
        Assert.Single(resolution.Retainers);

        Assert.True(logic.IsCoveredAbsent("emp-sick"));
        Assert.Equal(0.0, logic.CalculateDailyPayrollOverride("emp-sick", vanillaWage: 240.0));

        Assert.True(logic.TryGetCalledInAssignment("emp-standby-explicit", out var assignment));
        Assert.Equal("emp-sick", assignment.AbsentEmployeeId);
        Assert.Equal(176.0, assignment.CalledInPay);
        Assert.Equal(176.0, logic.CalculateDailyPayrollOverride("emp-standby-explicit", vanillaWage: 0.0));

        Assert.True(logic.TryGetIdleRetainer("emp-zero-weekly-idle", out var retainer));
        Assert.Equal(32.0, retainer.RetainerPay);
        Assert.Equal(32.0, logic.CalculateDailyPayrollOverride("emp-zero-weekly-idle", vanillaWage: 0.0));

        Assert.Null(logic.CalculateDailyPayrollOverride("emp-regular", vanillaWage: 144.0));
        Assert.False(logic.TryGetPayrollOverride("emp-regular", out _));
    }

    [Fact]
    public void ResolveDailyStandby_RegularDayOffAndScheduledExplicitStandbyAndUnassignedAreExcluded()
    {
        var city = CreateCity();
        city.Labour.SetStandbyEmployee("emp-explicit-working", true);
        var logic = new StandbyBridgeLogic();

        var snapshots = new List<StandbyEmployeeSnapshot>
        {
            new StandbyEmployeeSnapshot("emp-day-off", "res-1", "Alice", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 60.0, 20.0, assignedWeeklyHours: 32, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-explicit-working", "res-2", "Bob", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 70.0, 22.0, assignedWeeklyHours: 16, scheduledHoursToday: 8.0, isAbsentToday: false, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-unassigned", "res-3", "Cara", "", "Your business", "", CustomerService, 55.0, 18.0, assignedWeeklyHours: 0, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-sick", "res-4", "Dan", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 50.0, 18.0, assignedWeeklyHours: 40, scheduledHoursToday: 8.0, isAbsentToday: true, isTrainingDay: false)
        };

        var resolution = logic.ResolveDailyStandby(city, snapshots, day: 14);

        Assert.Equal(0, logic.LastStandbyBenchCount);
        Assert.Empty(resolution.Assignments);
        Assert.Empty(resolution.Retainers);
        Assert.Single(resolution.UncoveredAlerts);
        Assert.Equal("emp-sick", resolution.UncoveredAlerts[0].AbsentEmployeeId);

        Assert.Null(logic.CalculateDailyPayrollOverride("emp-day-off", vanillaWage: 0.0));
        Assert.Null(logic.CalculateDailyPayrollOverride("emp-explicit-working", vanillaWage: 176.0));
        Assert.Null(logic.CalculateDailyPayrollOverride("emp-unassigned", vanillaWage: 0.0));
    }

    [Fact]
    public void ResolveDailyStandby_TrainingDayEmitsUncoveredAlertWhenNoMatchingStandby()
    {
        var city = CreateCity();
        var logic = new StandbyBridgeLogic();

        var snapshots = new List<StandbyEmployeeSnapshot>
        {
            new StandbyEmployeeSnapshot("emp-train", "res-1", "Elena", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 45.0, 18.0, assignedWeeklyHours: 40, scheduledHoursToday: 8.0, isAbsentToday: false, isTrainingDay: true),
            new StandbyEmployeeSnapshot("emp-other-skill", "res-2", "Frank", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", Cleaning, 55.0, 16.0, assignedWeeklyHours: 0, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false)
        };

        var resolution = logic.ResolveDailyStandby(city, snapshots, day: 15);

        Assert.Empty(resolution.Assignments);
        Assert.Single(resolution.UncoveredAlerts);
        Assert.Equal("emp-train", resolution.UncoveredAlerts[0].AbsentEmployeeId);
        Assert.Equal(AbsenceReason.Training, resolution.UncoveredAlerts[0].Reason);
        Assert.Single(resolution.Retainers);
        Assert.Equal("emp-other-skill", resolution.Retainers[0].StandbyEmployeeId);
        Assert.Null(logic.CalculateDailyPayrollOverride("emp-train", vanillaWage: 144.0));
    }

    [Fact]
    public void ResolveDailyStandby_SickExplicitStandbyWorkerExcludedWithoutFalseAlertOrRetainer()
    {
        var city = CreateCity();
        city.Labour.SetStandbyEmployee("emp-sb-sick", true);
        var logic = new StandbyBridgeLogic();

        var snapshots = new List<StandbyEmployeeSnapshot>
        {
            new StandbyEmployeeSnapshot("emp-sb-sick", "res-1", "Grace", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 60.0, 20.0, assignedWeeklyHours: 0, scheduledHoursToday: 0.0, isAbsentToday: true, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-cand", "", "Candidate", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 50.0, 15.0, assignedWeeklyHours: 0, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false, isCandidate: true)
        };

        var resolution = logic.ResolveDailyStandby(city, snapshots, day: 20);

        Assert.Equal(0, logic.LastStandbyBenchCount);
        Assert.Empty(resolution.Assignments);
        Assert.Empty(resolution.UncoveredAlerts);
        Assert.Empty(resolution.Retainers);
    }

    [Fact]
    public void SelectHrAutoTrainees_DoesNotPersistUntilRecordAutoTrainingCompleted()
    {
        var city = CreateCity();
        var logic = new StandbyBridgeLogic();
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
                EmployeeId = "emp-low",
                ResidentId = "res-1",
                BusinessPlaceId = "address:Broadway:10:shop",
                SkillName = CustomerService,
                PermanentMastery = 40.0,
                EffectiveSkill = 40.0,
                LastTrainingDay = -1
            },
            new HrTrainableEmployee
            {
                EmployeeId = "emp-high",
                ResidentId = "res-2",
                BusinessPlaceId = "address:Broadway:10:shop",
                SkillName = CustomerService,
                PermanentMastery = 70.0,
                EffectiveSkill = 70.0,
                LastTrainingDay = -1
            }
        };

        var day10 = logic.SelectHrAutoTrainees(city, plan, employees, day: 10);
        Assert.Single(day10);
        Assert.Equal("emp-low", day10[0].EmployeeId);
        Assert.Equal(-1, city.Labour.GetLastAutoTrainingDay("emp-low"));

        logic.RecordAutoTrainingCompleted(city, "emp-low", day: 10);
        Assert.Equal(10, city.Labour.GetLastAutoTrainingDay("emp-low"));
        Assert.Equal(-1, city.Labour.GetLastAutoTrainingDay("emp-high"));

        employees[0].LastTrainingDay = city.Labour.GetLastAutoTrainingDay("emp-low");
        var day20 = logic.SelectHrAutoTrainees(city, plan, employees, day: 20);
        Assert.Single(day20);
        Assert.Equal("emp-high", day20[0].EmployeeId);
        logic.RecordAutoTrainingCompleted(city, "emp-high", day: 20);
        Assert.Equal(20, city.Labour.GetLastAutoTrainingDay("emp-high"));
    }

    [Fact]
    public void EmployeeRemovalAndResignation_ClearPersistedStandbyFlag()
    {
        var city = CreateCity();
        var labourBridge = new LabourBridgeLogic(city);

        city.Labour.SetStandbyEmployee("emp-fired", true);
        city.Labour.SetStandbyEmployee("emp-resigned", true);
        Assert.True(city.Labour.IsStandbyEmployee("emp-fired"));
        Assert.True(city.Labour.IsStandbyEmployee("emp-resigned"));

        labourBridge.OnEmployeeRemoved("emp-fired", isPlayerFiring: true, day: 5);
        labourBridge.OnEmployeeResigned("emp-resigned", CustomerService, poachedByRival: false);

        Assert.False(city.Labour.IsStandbyEmployee("emp-fired"));
        Assert.False(city.Labour.IsStandbyEmployee("emp-resigned"));
        Assert.Equal(0, city.Labour.StandbyEmployeeCount);
    }

    [Fact]
    public void ToggleStandby_FlipsPersistentFlagAndPreformatsEntryLabels()
    {
        var city = CreateCity();
        var logic = new StandbyBridgeLogic();

        Assert.False(city.Labour.IsStandbyEmployee("emp-toggle"));
        Assert.True(logic.ToggleStandby(city, "emp-toggle"));
        Assert.True(city.Labour.IsStandbyEmployee("emp-toggle"));

        var onEntry = new StandbyToggleEntry("emp-toggle", "Bob", "Customer Service", "Broadway Cafe", isStandby: true);
        Assert.Equal("Standby: ON", onEntry.ButtonLabel);
        Assert.Equal("Bob (Customer Service) — Broadway Cafe", onEntry.RowLabel);

        Assert.False(logic.ToggleStandby(city, "emp-toggle"));
        Assert.False(city.Labour.IsStandbyEmployee("emp-toggle"));

        var offEntry = new StandbyToggleEntry("emp-toggle", "Bob", "Customer Service", "Broadway Cafe", isStandby: false);
        Assert.Equal("Standby: OFF", offEntry.ButtonLabel);
    }

    [Fact]
    public void BuildLabourPanelLines_SummarizesRatingStandbyAndDailyEvents()
    {
        var city = CreateCity();
        city.Labour.SetStandbyEmployee("emp-sb", true);
        city.Labour.RecordPlayerHire("res-1", CustomerService, 60.0, 5, "address:Broadway:10:shop");
        var logic = new StandbyBridgeLogic();

        var snapshots = new List<StandbyEmployeeSnapshot>
        {
            new StandbyEmployeeSnapshot("emp-sick", "res-1", "Alice", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 60.0, 20.0, assignedWeeklyHours: 40, scheduledHoursToday: 8.0, isAbsentToday: true, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-sb", "res-2", "Bob", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", CustomerService, 65.0, 20.0, assignedWeeklyHours: 0, scheduledHoursToday: 0.0, isAbsentToday: false, isTrainingDay: false),
            new StandbyEmployeeSnapshot("emp-uncovered", "res-3", "Cara", "address:Broadway:10:shop", "Broadway Cafe", "hr-1", Cleaning, 50.0, 16.0, assignedWeeklyHours: 32, scheduledHoursToday: 6.0, isAbsentToday: true, isTrainingDay: false)
        };
        logic.ResolveDailyStandby(city, snapshots, day: 8);

        var rating = new EmployerRatingSummary(
            rating: 62.5,
            firingPenalty: 4.0,
            bonusBoost: 2.5,
            bonusWageDiscount: 0.05,
            insuranceBoost: 14.0,
            bronzeShare: 0.25,
            silverShare: 0.5,
            goldShare: 0.25,
            boundEmployeeCount: 3);

        var lines = logic.BuildLabourPanelLines(city, 8, rating);
        string joined = string.Join("\n", lines);

        Assert.Contains("Living Labour Market & Standby", joined);
        Assert.Contains("62.5 / 100", joined);
        Assert.Contains("insurance +14.0", joined);
        Assert.Contains("bonuses +2.5", joined);
        Assert.Contains("firing -4.0", joined);
        Assert.Contains("explicit standby: 1", joined);
        Assert.Contains("1 covered, 1 uncovered, 0 idle retainers", joined);
        Assert.Contains("Bob covered Alice's customer service shift", joined);
        Assert.Contains("Cara's cleaning shift at Broadway Cafe had no standby worker", joined);
    }

    [Fact]
    public void ResidentInsight_ShowsWordBasedEmploymentAndSkills()
    {
        var city = CreateCity();
        var alice = city.Citizens[0];
        var bob = city.Citizens[1];
        city.Labour.RecordPlayerHire(alice.Identity.Id, CustomerService, 64.0, 3, "address:Broadway:10:shop");

        var places = city.Places.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var aliceInsight = ResidentInsight.Capture(city, alice, null, id => places.TryGetValue(id, out var p) ? p : null);
        var bobInsight = ResidentInsight.Capture(city, bob, null, id => places.TryGetValue(id, out var p) ? p : null);

        Assert.Contains("Employed by your business", aliceInsight.LabourWords);
        Assert.Contains("Experienced in customer service", aliceInsight.LabourWords);
        Assert.DoesNotContain(aliceInsight.LabourWords, line => line.Contains("64", StringComparison.Ordinal));

        var card = ResidentInspectorCard.Build(aliceInsight);
        Assert.Contains("WORK & SKILLS", card.PlainBody);
        Assert.Contains("Employed by your business", card.PlainBody);
        Assert.Contains("Experienced in customer service", card.PlainBody);

        Assert.Empty(bobInsight.LabourWords);
    }

    [Fact]
    public void LocalizationEnJson_ContainsStandbyNotificationKeys()
    {
        string path = Path.Combine(Root(), "Runtime", "Localization", "en.json");
        var json = JObject.Parse(File.ReadAllText(path));

        string? uncovered = (string?)json["persistentcity_standby_uncovered"];
        string? calledIn = (string?)json["persistentcity_standby_called_in"];

        Assert.False(string.IsNullOrWhiteSpace(uncovered));
        Assert.Contains("{business}", uncovered!);
        Assert.Contains("{employee}", uncovered!);
        Assert.Contains("{skill}", uncovered!);

        Assert.False(string.IsNullOrWhiteSpace(calledIn));
        Assert.Contains("{business}", calledIn!);
        Assert.Contains("{standby}", calledIn!);
        Assert.Contains("{employee}", calledIn!);
        Assert.Contains("{skill}", calledIn!);
    }

    private static CityState CreateCity()
    {
        var places = new List<Place>
        {
            new Place { Id = "home-1", Name = "Apt 1", District = "Midtown", Kind = PlaceKind.Home, Position = new Position(100, 0, 0), Capacity = 20 },
            new Place { Id = "address:Broadway:10:shop", Name = "Broadway Cafe", District = "Midtown", Kind = PlaceKind.Shop, Position = new Position(0, 0, 0), Capacity = 20, BusinessType = "ba:businesstype_coffeeshop" },
            new Place { Id = "work-1", Name = "Office 1", District = "Midtown", Kind = PlaceKind.Work, Position = new Position(300, 0, 0), Capacity = 20 },
            new Place { Id = "leisure-1", Name = "Park", District = "Midtown", Kind = PlaceKind.Leisure, Position = new Position(200, 0, 0), Capacity = 20 }
        };
        var identities = new List<CitizenIdentity>
        {
            new CitizenIdentity { Id = "res-1", Name = "Alice", District = "Midtown", Age = 28, Female = true, Persona = Persona.Commuter, AppearanceSeed = 1 },
            new CitizenIdentity { Id = "res-2", Name = "Bob", District = "Midtown", Age = 32, Female = false, Persona = Persona.Commuter, AppearanceSeed = 2 },
            new CitizenIdentity { Id = "res-3", Name = "Cara", District = "Midtown", Age = 25, Female = true, Persona = Persona.Foodie, AppearanceSeed = 3 },
            new CitizenIdentity { Id = "res-4", Name = "Dan", District = "Midtown", Age = 35, Female = false, Persona = Persona.Commuter, AppearanceSeed = 4 }
        };
        return Population.Create(identities, places, "standby-runtime-test", "rlo-1", 42, 480);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
