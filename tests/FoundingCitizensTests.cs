using System;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class FoundingCitizensTests
{
    [Fact]
    public void TheSameCityAlwaysDrawsTheSamePeopleAndAnotherCityDrawsOthers()
    {
        var first = FoundingCitizens.For("one"); var again = FoundingCitizens.For("one"); var other = FoundingCitizens.For("two");
        Assert.Equal(first.PopulationKey, again.PopulationKey);
        Assert.Equal(first.Identities.Select(Describe), again.Identities.Select(Describe));
        Assert.NotEqual(first.PopulationKey, other.PopulationKey);
        Assert.True(first.Identities.Zip(other.Identities).Count(pair => pair.First.Name != pair.Second.Name) > 380);
    }

    [Theory]
    [InlineData("one")] [InlineData("two")] [InlineData("FT Test City|7")]
    public void ThePeopleAreFourHundredDistinctResidentsWithFittingAges(string city)
    {
        var people = FoundingCitizens.For(city).Identities;
        Assert.Equal(FoundingCitizens.Count, people.Count);
        Assert.Equal(people.Count, people.Select(p => p.Id).Distinct().Count());
        Assert.Equal(people.Count, people.Select(p => p.Name).Distinct().Count());
        Assert.InRange(people.Count(p => p.Female), 160, 240);
        Assert.All(people, p =>
        {
            Assert.StartsWith("p", p.Id); Assert.False(p.Id.StartsWith("pc:", StringComparison.Ordinal));
            Assert.Equal(2, p.Name.Split(' ').Length); Assert.NotEqual(0, p.AppearanceSeed);
            var (youngest, oldest) = p.Persona switch
            { Persona.Student => (18, 25), Persona.Parent => (27, 50), Persona.Retiree => (65, 82), _ => (20, 64) };
            Assert.InRange(p.Age, youngest, oldest);
        });
        Assert.All(people.GroupBy(p => p.Persona), group => Assert.Equal(50, group.Count()));
    }

    [Fact]
    public void ACityFoundedOnThemSavesAndLoads()
    {
        var own = FoundingCitizens.For("one");
        var homes = Enumerable.Range(0, 60).Select(i => new Place { Id = "home" + i, Name = "Home " + i, Kind = PlaceKind.Home, Capacity = 12,
            Position = new Position(i * 30, 0, 0) }).ToArray();
        var state = Population.CreateFromHousing(own.Identities, homes, own.PopulationKey, FoundingCitizens.Source, own.Seed, 600);
        string text = SaveCodec.Write(state);
        var loaded = SaveCodec.Read(text);
        Assert.Equal(SaveReadStatus.Loaded, loaded.Status);
        Assert.Equal(text, SaveCodec.Write(loaded.State!));
        Assert.Equal(FoundingCitizens.Count, loaded.State!.SourceIdentities.Count);
    }

    private static string Describe(CitizenIdentity p) => p.Id + "|" + p.Name + "|" + p.Age + "|" + p.Female + "|" + p.Persona + "|" + p.AppearanceSeed;
}
