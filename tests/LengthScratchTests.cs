using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class LengthScratchTests
{
    [Fact]
    public void ScratchReusesALengthAndEvictsTheLeastRecentlyUsedOneAtTheBudget()
    {
        var scratch = BlendshapeBakePlan.NewScratch<(float X, float Y, float Z)>();
        int third = (int)(BlendshapeBakePlan.ScratchBudgetBytes / scratch.CostOf(1) / 3);
        var first = scratch.Take(third);
        var second = scratch.Take(third - 1);
        scratch.Take(third - 2);
        Assert.Equal(scratch.CostOf(3 * third - 3), scratch.Bytes);
        Assert.Same(first, scratch.Take(third));
        Assert.Equal(3, scratch.Allocations);

        scratch.Take(third - 3);

        Assert.Equal(1, scratch.Evictions);
        Assert.Equal(scratch.CostOf(3 * third - 5), scratch.Bytes);
        Assert.Same(first, scratch.Take(third));
        Assert.NotSame(second, scratch.Take(third - 1));
    }
}
