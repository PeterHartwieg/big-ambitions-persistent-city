using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class AddressKeyCacheTests
{
    private sealed class Controller { }

    private static List<Place> City(int buildings)
    {
        var places = new List<Place>();
        for (int i = 0; i < buildings; i++)
        {
            string street = (i % 3 == 0 ? "Fourth Avenue" : "Main St") + (i % 7).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string address = AddressKeyCache.BuildingKey(street, i);
            places.Add(new Place { Id = address + ":shop", Kind = PlaceKind.Shop });
            places.Add(new Place { Id = address + ":work", Kind = PlaceKind.Work });
        }
        places.Add(new Place { Id = "outdoor:park:1", Kind = PlaceKind.Leisure });
        return places;
    }

    [Fact]
    public void BuildingKeysMatchTheUncachedFormatAndRebuildOnlyWhenTheAddressChanges()
    {
        var keys = new AddressKeyCache();
        var owner = new Controller();
        string first = keys.BuildingKey(owner, "Fourth Avenue", 21);
        Assert.Equal("address:Fourth%20Avenue:21", first);
        Assert.Same(first, keys.BuildingKey(owner, "Fourth Avenue", 21));
        Assert.Same(first, keys.BuildingKey(owner, new string("Fourth Avenue".ToCharArray()), 21));
        Assert.Equal(1, keys.BuildingKeyBuilds);
        Assert.Equal("address:Fourth%20Avenue:22", keys.BuildingKey(owner, "Fourth Avenue", 22));
        Assert.Equal("address:Main%20St:22", keys.BuildingKey(owner, "Main St", 22));
        Assert.Equal(3, keys.BuildingKeyBuilds);
        Assert.Equal("address:Main%20St:22", keys.BuildingKey(new Controller(), "Main St", 22));
        Assert.Equal(4, keys.BuildingKeyBuilds);
    }

    [Fact]
    public void CachedRefreshGivesTheSameChangesAsTheUncachedRefreshEveryHour()
    {
        var cachedPlaces = City(400); var plainPlaces = City(400);
        var keys = new AddressKeyCache();
        var live = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int hour = 0; hour < 6; hour++)
        {
            live.Clear();
            for (int i = hour; i < 400; i += 2)
            {
                string street = (i % 3 == 0 ? "Fourth Avenue" : "Main St") + (i % 7).ToString(System.Globalization.CultureInfo.InvariantCulture);
                live[AddressKeyCache.BuildingKey(street, i)] = hour % 2 == 0 ? "ba:businesstype_fastfoodrestaurant" : "ba:businesstype_bakery";
            }
            var cached = BusinessTypeRefresh.Apply(cachedPlaces, live, keys);
            var plain = BusinessTypeRefresh.Apply(plainPlaces, live);
            Assert.Equal(plain.ToString(), cached.ToString());
            Assert.Equal(plainPlaces.Select(p => p.BusinessType), cachedPlaces.Select(p => p.BusinessType));
        }
        Assert.Equal(cachedPlaces.Count, keys.PlaceKeyBuilds);
        Assert.Null(keys.PlaceKey("outdoor:park:1"));
        Assert.Null(keys.PlaceKey("address:"));
    }

    [Fact]
    public void AHourlyRefreshAllocatesNoAddressKeysOnceWarm()
    {
        const int buildings = 1500;
        var places = City(buildings);
        var owners = Enumerable.Range(0, buildings).Select(_ => new Controller()).ToArray();
        var streets = Enumerable.Range(0, buildings).Select(i => (i % 3 == 0 ? "Fourth Avenue" : "Main St") + (i % 7).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var live = new Dictionary<string, string>(buildings * 2, StringComparer.Ordinal);
        var keys = new AddressKeyCache();
        void Hour(AddressKeyCache? cache)
        {
            live.Clear();
            for (int i = 0; i < buildings; i++)
                live[cache != null ? cache.BuildingKey(owners[i], streets[i], i) : AddressKeyCache.BuildingKey(streets[i], i)] = "ba:businesstype_bakery";
            BusinessTypeRefresh.Apply(places, live, cache);
        }
        Hour(null); Hour(keys);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Hour(null);
        long plain = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        Hour(keys);
        long cached = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine("business-type refresh, " + buildings + " buildings: " + plain + " B per game hour before, " + cached + " B after");
        Assert.True(cached * 20 < plain, plain + " -> " + cached);
        Assert.Equal(buildings, keys.BuildingKeyBuilds);
    }
}
