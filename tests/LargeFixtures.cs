using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

[assembly: TestCollectionOrderer("PersistentCity.Tests.LongestCollectionsFirst", "PersistentCity.Tests")]

namespace PersistentCity.Tests;

[CollectionDefinition(Collection)]
public sealed class LargeFixtures
{
    public const string Collection = "Large fixtures";
}

public sealed class LongestCollectionsFirst : ITestCollectionOrderer
{
    private static readonly string[] Long = { LargeFixtures.Collection, StreetFoodHooks.Collection };

    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> collections)
        => collections.OrderBy(c => Long.Contains(c.DisplayName) ? 0 : 1);
}
