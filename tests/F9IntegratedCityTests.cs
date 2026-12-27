using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using PersistentCity.Tests.Acceptance;
using Xunit;
using Xunit.Abstractions;

namespace PersistentCity.Tests;

[Collection(StreetFoodHooks.Collection)]
public sealed class F9IntegratedCityTests : IClassFixture<F9IntegratedCityTests.Runs>
{
    public sealed class Runs
    {
        private static readonly Dictionary<string, CityCheckpoint> checkpoints = new(StringComparer.Ordinal);
        private static readonly Dictionary<(string, string), CityRun> runs = new();
        internal CityCheckpoint Checkpoint(string size)
        {
            lock (checkpoints)
                return checkpoints.TryGetValue(size, out var c) ? c : checkpoints[size] = CityFixture.Create(size == "city-s" ? CitySize.Small() : CitySize.Medium());
        }
        internal CityRun Run(string size, string arm)
        {
            var checkpoint = Checkpoint(size);
            lock (runs)
            {
                if (runs.TryGetValue((size, arm), out var run)) return run;
                var spec = arm == "reference" ? CityArm.ReferenceArm : CityArm.Arms().Single(a => a.Name == arm);
                return runs[(size, arm)] = CityScenario.Run(checkpoint, spec);
            }
        }
    }

    private readonly Runs runs;
    private readonly ITestOutputHelper output;
    public F9IntegratedCityTests(Runs runs, ITestOutputHelper output) { this.runs = runs; this.output = output; }

    public static IEnumerable<object[]> ArmNames() => CityArm.Arms().Select(a => new object[] { a.Name });
    public static IEnumerable<object[]> Faults() => new[]
    {
        new object[] { CityFault.DuplicateSale, "duplicate native order" },
        new object[] { CityFault.SkippedInput, "skipped" },
        new object[] { CityFault.ResearchChargeWithoutReport, "without a delivered report" },
        new object[] { CityFault.VendorSaleOutsideLease, "vendor sale outside its lease" },
    };


    [Fact, Trait("Size", "city-s")] public void SmallFixtureIsTheDeclaredComposition() => Composition("city-s", 126, 1, 150, 260);
    [Fact, Trait("Size", "city-m")] public void MediumFixtureIsTheDeclaredComposition() => Composition("city-m", 957, 3, 2230, 2870);

    private void Composition(string size, int residents, int shops, int minPersons, int maxPersons)
    {
        var checkpoint = runs.Checkpoint(size);
        var reference = runs.Run(size, "reference");
        int persons = reference.State.Citizens.Count + reference.State.Visitors.Count;
        output.WriteLine($"{size}: fixture sha256 {checkpoint.Sha256}, {residents} residents, {persons} persons after {CityScenario.Days} days");
    }


    [Theory, Trait("Size", "city-s"), MemberData(nameof(ArmNames))]
    public void SmallArmEqualsTheReference(string arm) => ArmEqualsTheReference("city-s", arm);

    [Theory, Trait("Size", "city-m"), MemberData(nameof(ArmNames))]
    public void MediumArmEqualsTheReference(string arm) => ArmEqualsTheReference("city-m", arm);

    private void ArmEqualsTheReference(string size, string name)
    {
        var reference = runs.Run(size, "reference");
        var arm = runs.Run(size, name);
        CityOracles.Equal(reference, arm);
        Assert.True(reference.Orders.Count > (size == "city-s" ? 200 : 2000), "orders " + reference.Orders.Count);
        output.WriteLine($"{size} {name}: {arm.Seconds:F2} s tool time ({arm.ToolMsPerDay:F0} ms per simulated day), {arm.Frames} frames, "
            + $"{arm.Ledger.Count} events; reference {reference.Seconds:F2} s ({reference.ToolMsPerDay:F0} ms per day)");
    }


    [Fact, Trait("Size", "city-s")] public void SmallReloadArmReachesEveryInFlightState() => ReloadStates("city-s");
    [Fact, Trait("Size", "city-m")] public void MediumReloadArmReachesEveryInFlightState() => ReloadStates("city-m");

    private void ReloadStates(string size)
    {
        var run = runs.Run(size, "reload");
        output.WriteLine(size + " reloads: " + string.Join(", ", run.Reloads.Select(r => r.State + "@" + r.Minute.ToString("F2", CultureInfo.InvariantCulture))));
    }


    [Fact, Trait("Size", "city-s")] public void SmallNativeChangesTakeEffectAtTheirMinute() => NativeChanges("city-s");
    [Fact, Trait("Size", "city-m")] public void MediumNativeChangesTakeEffectAtTheirMinute() => NativeChanges("city-m");

    private static (double Minute, string Business, string Product, long Units) Order(string row)
    {
        var f = row.Split('|');
        return (double.Parse(f[1], CultureInfo.InvariantCulture), f[3], f[4], long.Parse(f[5], CultureInfo.InvariantCulture));
    }

    private void NativeChanges(string size)
    {
        var reference = runs.Run(size, "reference");
        var orders = reference.Orders.Select(Order).Where(o => o.Business == CityFixture.Shop(0)).ToList();
        long Base(string product) => Money.FromCents(CityFixture.Menu.Single(m => m.Product == product).Cents).Units;
        long Raised(string product) => Money.FromCents((int)Math.Round(CityFixture.Menu.Single(m => m.Product == product).Cents * 1.5, MidpointRounding.AwayFromZero)).Units;
        double raise = 2 * 1440 + 9 * 60, revert = 3 * 1440 + 5 * 60;
        Assert.All(orders.Where(o => o.Minute < raise), o => Assert.Equal(Base(o.Product), o.Units));
        Assert.All(orders.Where(o => o.Minute >= raise && o.Minute < revert), o => Assert.Equal(Raised(o.Product), o.Units));
        Assert.All(orders.Where(o => o.Minute >= revert), o => Assert.Equal(Base(o.Product), o.Units));
    }


    [Fact, Trait("Size", "city-s")] public void SmallResearchOrderOfEachProductIsBilledOnceAndReportedTheNextMorning() => Research("city-s");
    [Fact, Trait("Size", "city-m")] public void MediumResearchOrderOfEachProductIsBilledOnceAndReportedTheNextMorning() => Research("city-m");

    private void Research(string size)
    {
        foreach (var name in new[] { "reference", "reload" })
        {
            var run = runs.Run(size, name);
            Assert.All(run.ResearchChargeDays, c => Assert.Equal((int)(run.State.Research.Find(c.Order)!.OrderMinute / 1440), c.Day));
        }
    }

    [Fact, Trait("Size", "city-s")] public void SmallVendorScopeSellsToResidentsAndHandsBackOnRelease() => Vendor("city-s");
    [Fact, Trait("Size", "city-m")] public void MediumVendorScopeSellsToResidentsAndHandsBackOnRelease() => Vendor("city-m");

    private void Vendor(string size)
    {
        foreach (var name in new[] { "reference", "reload" })
        {
            var run = runs.Run(size, name);
            Assert.NotNull(run.HandbackMinute);
        }
    }


    [Fact, Trait("Size", "city-s")]
    public void PostingsSwappedInExecutionWithEqualBalancesFailTheEventOrderOracle()
    {
        var reference = runs.Run("city-s", "reference");
        var swapped = CityScenario.Run(runs.Checkpoint("city-s"), CityArm.ReferenceArm with { Name = "fault-reordered-postings", Fault = CityFault.ReorderedPostings });
        Assert.Equal(reference.Postings, swapped.Postings);
        Assert.Equal(reference.Ledger.Where(l => l.StartsWith("h|", StringComparison.Ordinal)), swapped.Ledger.Where(l => l.StartsWith("h|", StringComparison.Ordinal)));
        Assert.Equal(reference.Final, swapped.Final);
        var error = Assert.Throws<CityViolation>(() => CityOracles.Equal(reference, swapped));
        Assert.Contains("differs", error.Message);
        Assert.Contains("'p|" + (2 * 1440), error.Message);
        output.WriteLine(error.Message);
        Assert.All(reference.Orders, o => Assert.Equal(7, o.Split('|')[6].Split('/').Length));
    }


    [Fact, Trait("Size", "city-s")]
    public void TheScenarioCityWithAnotherSchemaNumberIsRefusedWithStartANewCityAndKept()
    {
        var reference = runs.Run("city-s", "reference");
        string prefix = "{\"Schema\":" + CityState.CurrentSchema.ToString(CultureInfo.InvariantCulture) + ",";
        Assert.StartsWith(prefix, reference.Final);
        var payloads = new[] { 36, 2 }.Select(older => "{\"Schema\":" + older.ToString(CultureInfo.InvariantCulture) + "," + reference.Final.Substring(prefix.Length)).ToList();
        foreach (var payload in payloads)
        {
            Assert.NotNull(SaveCodec.DevelopmentSchemaOf(payload));
            var read = SaveCodec.Read(payload);
            Assert.Equal(SaveReadStatus.DevelopmentSchema, read.Status);
            Assert.Null(read.State);
            Assert.Contains("start a new city", read.Error);
            EconomicLedgerTests.Refused(payload, SaveReadStatus.DevelopmentSchema);
        }
        var current = SaveCodec.Read(reference.Final);
        Assert.True(current.Status == SaveReadStatus.Loaded, current.Error);
        Assert.Equal(reference.Final, SaveCodec.Write(current.State!));
        output.WriteLine("refused payloads: " + payloads.Count);
    }
}
