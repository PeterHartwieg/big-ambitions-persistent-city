using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class FoodHookTeardownTests
{
    [Fact]
    public void ANullAddressOrAClosedSaveLeavesTheDrawToNative()
    {
        object key = new object(), save = new object(), data = new object();
        Assert.True(FoodHookTeardown.LeaveToNative(null, save, data));
        Assert.True(FoodHookTeardown.LeaveToNative(key, null, null));
        Assert.True(FoodHookTeardown.LeaveToNative(key, save, null));
        Assert.False(FoodHookTeardown.LeaveToNative(key, save, data));
    }
}
