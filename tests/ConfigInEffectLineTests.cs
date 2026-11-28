using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;
public sealed class ConfigInEffectLineTests
{
    private static readonly string[] GateKeys = { "GameClockFactor", "PhysicalEnabled", "MaximumPedestrians", "MaximumVehicles", "PhysicalRadiusMetres" };

    private static Dictionary<string, string> Parse(string line)
    {
        Assert.StartsWith(PrototypeSettings.ConfigInEffectPrefix + " ", line);
        Assert.DoesNotContain('\n', line);
        return line.Substring(PrototypeSettings.ConfigInEffectPrefix.Length + 1).Split(' ')
            .Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
    }

    [Fact]
    public void StagedGateConfigReadsBackAllFiveKeysAtTheirExactValues()
    {
        var settings = JsonConvert.DeserializeObject<PrototypeSettings>(
            "{\"GameClockFactor\":0.3333333333333333,\"PhysicalEnabled\":true,\"MaximumPedestrians\":256,\"MaximumVehicles\":64,\"PhysicalRadiusMetres\":120}")!;
        var rows = Parse(settings.ConfigInEffectLine());
        Assert.All(GateKeys, key => Assert.True(rows.ContainsKey(key), key));
        Assert.Equal("0.3333333333333333", rows["GameClockFactor"]);
        Assert.Equal(1d / 3, double.Parse(rows["GameClockFactor"], CultureInfo.InvariantCulture));
        Assert.Equal("true", rows["PhysicalEnabled"]);
        Assert.Equal("256", rows["MaximumPedestrians"]);
        Assert.Equal("64", rows["MaximumVehicles"]);
        Assert.Equal("120", rows["PhysicalRadiusMetres"]);
        Assert.Equal("24", rows["InteriorMaximumPedestrians"]);
        Assert.Equal("12", rows["InteriorMaximumVehicles"]);
    }

    [Fact]
    public void LineReportsAdjustedInteriorCapsAndDisabledPhysical()
    {
        var settings = JsonConvert.DeserializeObject<PrototypeSettings>(
            "{\"GameClockFactor\":1,\"PhysicalEnabled\":false,\"MaximumPedestrians\":16,\"MaximumVehicles\":8,\"PhysicalRadiusMetres\":87.5,\"InteriorMaximumPedestrians\":48,\"InteriorMaximumVehicles\":99}")!;
        var rows = Parse(settings.ConfigInEffectLine());
        Assert.Equal("1", rows["GameClockFactor"]);
        Assert.Equal("false", rows["PhysicalEnabled"]);
        Assert.Equal("16", rows["MaximumPedestrians"]);
        Assert.Equal("8", rows["MaximumVehicles"]);
        Assert.Equal("87.5", rows["PhysicalRadiusMetres"]);
        Assert.Equal("16", rows["InteriorMaximumPedestrians"]);
        Assert.Equal("8", rows["InteriorMaximumVehicles"]);
    }

    [Theory]
    [InlineData(1d / 3, "0.3333333333333333")] [InlineData(0.1, "0.1")] [InlineData(0.30000000000000004, "0.30000000000000004")]
    [InlineData(299.99999999999994, "299.99999999999994")] [InlineData(120, "120")]
    public void NumbersRoundTripExactlyInShortestForm(double value, string expected)
    {
        string text = PrototypeSettings.RoundTrip(value);
        Assert.Equal(expected, text);
        Assert.Equal(value, double.Parse(text, CultureInfo.InvariantCulture));
    }
}
