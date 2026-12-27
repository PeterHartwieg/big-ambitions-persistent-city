using System;
using System.IO;
using System.Linq;
using PersistentCity.EconomyInterventions;
using Xunit;
using Xunit.Abstractions;

namespace PersistentCity.Tests;

public sealed class F6fSustainabilityTests
{
    private readonly ITestOutputHelper output;
    public F6fSustainabilityTests(ITestOutputHelper output) { this.output = output; }
    [Theory]
    [InlineData("control")]
    [InlineData("workplaces-closed-10pct")]
    [InlineData("worker-routes-blocked-5pct")]
    public void F6aArmsMeasureOrdinaryOutflowAndDailySustainability(string name)
    {
        var arm = name == "control" ? null : InterventionArms.All().Single(a => a.Name == name);
        var options = new RunOptions { Seed = 3, Residents = 8, Days = 42, OrdinaryVisits = true,
            Family = arm?.Family ?? "control", Arm = name, Inputs = arm?.Inputs ?? Array.Empty<InterventionInput>() };
        var run = EconomyRun.Run(options);
        Assert.All(run.Days, d => {
            Assert.True(d.P10BalanceUnits >= 0);
        });
        Assert.True(run.Days.Last().OrdinaryDiscretionaryUnits > 0);
        Assert.True(run.Days.Last().OrdinaryWindowUnits > 0);
        foreach (var week in run.Days.GroupBy(d => (d.Day - 1) / 7 + 1))
        {
            var last = week.Last();
            string row = $"{name} week {week.Key}: owners={last.Owners}, arrears={last.ArrearsOwners}, unfed={week.Sum(d => d.UnfedDays)}, "
                + $"p10Units={last.P10BalanceUnits}, medianUnits={last.MedianBalanceUnits}, ordinaryLifetimeUnits={last.OrdinaryDiscretionaryUnits}";
            output.WriteLine(row);
            if (PerfGate.Variable("PC_F6F_SUSTAINABILITY") is string path) File.AppendAllText(path, row + Environment.NewLine);
        }
    }

}
