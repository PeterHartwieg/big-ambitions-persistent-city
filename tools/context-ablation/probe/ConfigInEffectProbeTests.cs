using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ConfigInEffectProbeTests
{
    const string Gate = "{\"GameClockFactor\":0.3333333333333333,\"PhysicalEnabled\":true,\"MaximumPedestrians\":256,\"MaximumVehicles\":64,\"PhysicalRadiusMetres\":120}";
    static readonly string[] Keys = { "GameClockFactor", "PhysicalEnabled", "MaximumPedestrians", "MaximumVehicles", "PhysicalRadiusMetres", "InteriorMaximumPedestrians", "InteriorMaximumVehicles" };

    static PrototypeSettings Settings(string json) => JsonConvert.DeserializeObject<PrototypeSettings>(json)!;

    static List<KeyValuePair<string, string>> Pairs(string line)
    {
        Assert.StartsWith(PrototypeSettings.ConfigInEffectPrefix + " ", line);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        return line.Substring(PrototypeSettings.ConfigInEffectPrefix.Length + 1).Split(' ')
            .Select(p => { var kv = p.Split('='); Assert.Equal(2, kv.Length); return new KeyValuePair<string, string>(kv[0], kv[1]); }).ToList();
    }

    [Fact]
    public void ThePrefixIsExact() => Assert.Equal("pc_config in effect:", PrototypeSettings.ConfigInEffectPrefix);

    [Fact]
    public void TheGateConfigLineIsExact() => Assert.Equal(
        "pc_config in effect: GameClockFactor=0.3333333333333333 PhysicalEnabled=true MaximumPedestrians=256 MaximumVehicles=64 PhysicalRadiusMetres=120 InteriorMaximumPedestrians=24 InteriorMaximumVehicles=12",
        Settings(Gate).ConfigInEffectLine());

    [Fact]
    public void TheLineHasTheSevenKeysInOrderOnce() => Assert.Equal(Keys, Pairs(Settings(Gate).ConfigInEffectLine()).Select(p => p.Key));

    [Fact]
    public void AdjustedInteriorCapsAndDisabledPhysicalAreReportedAsInEffect()
    {
        var rows = Pairs(Settings("{\"GameClockFactor\":1,\"PhysicalEnabled\":false,\"MaximumPedestrians\":16,\"MaximumVehicles\":8,\"PhysicalRadiusMetres\":87.5,\"InteriorMaximumPedestrians\":48,\"InteriorMaximumVehicles\":99}").ConfigInEffectLine()).ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("1", rows["GameClockFactor"]);
        Assert.Equal("false", rows["PhysicalEnabled"]);
        Assert.Equal("16", rows["MaximumPedestrians"]);
        Assert.Equal("8", rows["MaximumVehicles"]);
        Assert.Equal("87.5", rows["PhysicalRadiusMetres"]);
        Assert.Equal("16", rows["InteriorMaximumPedestrians"]);
        Assert.Equal("8", rows["InteriorMaximumVehicles"]);
    }

    [Theory]
    [InlineData(0.1, "0.1")] [InlineData(0.30000000000000004, "0.30000000000000004")] [InlineData(299.99999999999994, "299.99999999999994")]
    [InlineData(1d / 3, "0.3333333333333333")] [InlineData(2.5, "2.5")] [InlineData(1e-7, "1E-07")]
    public void DoublesUseTheShortestRoundTripForm(double value, string expected)
    {
        var settings = new PrototypeSettings { GameClockFactor = value, PhysicalRadiusMetres = value };
        var rows = Pairs(settings.ConfigInEffectLine()).ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(value, double.Parse(rows["GameClockFactor"], CultureInfo.InvariantCulture));
        Assert.Equal(value, double.Parse(rows["PhysicalRadiusMetres"], CultureInfo.InvariantCulture));
        if (value >= 1e-4) Assert.Equal(expected, rows["GameClockFactor"]);
    }

    [Fact]
    public void TheLineIgnoresTheThreadCulture()
    {
        var before = Thread.CurrentThread.CurrentCulture;
        string invariant = Settings("{\"GameClockFactor\":0.5,\"PhysicalRadiusMetres\":87.5}").ConfigInEffectLine();
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(invariant, Settings("{\"GameClockFactor\":0.5,\"PhysicalRadiusMetres\":87.5}").ConfigInEffectLine());
            Assert.Contains("GameClockFactor=0.5 ", invariant);
        }
        finally { Thread.CurrentThread.CurrentCulture = before; }
    }

    [Fact]
    public void DefaultsReadBackAsTheirEffectiveValues()
    {
        var settings = new PrototypeSettings();
        var rows = Pairs(settings.ConfigInEffectLine()).ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(settings.GameClockFactor, double.Parse(rows["GameClockFactor"], CultureInfo.InvariantCulture));
        Assert.Equal(settings.MaximumPedestrians.ToString(CultureInfo.InvariantCulture), rows["MaximumPedestrians"]);
        Assert.Equal(settings.MaximumVehicles.ToString(CultureInfo.InvariantCulture), rows["MaximumVehicles"]);
        Assert.Equal(settings.InteriorMaximumPedestrians.ToString(CultureInfo.InvariantCulture), rows["InteriorMaximumPedestrians"]);
        Assert.Equal(settings.InteriorMaximumVehicles.ToString(CultureInfo.InvariantCulture), rows["InteriorMaximumVehicles"]);
        Assert.Equal(settings.PhysicalEnabled ? "true" : "false", rows["PhysicalEnabled"]);
    }
}
