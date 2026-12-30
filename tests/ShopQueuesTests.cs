using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;
using Xunit;

public sealed class ShopQueuesTests
{
    private const string Shop = "shop-a";

    private static CitizenState Person(char queuePatience)
    {
        var traits = ResidentTraits.Generate(1, "p");
        var bands = traits.Bands.ToCharArray(); bands[(int)ResidentTrait.QueuePatience] = queuePatience; traits.Bands = new string(bands);
        return new CitizenState { Traits = traits };
    }

    [Fact]
    public void ALineGrowsWhenServiceIsSlowAndEmptiesAgain()
    {
        var queues = new ShopQueues();
        for (int i = 0; i < 3; i++) queues.Join(Shop, 600, 1, 15);
        Assert.Equal(12, queues.Wait(Shop, 600));
        Assert.Equal(2, queues.Wait(Shop, 610));
        Assert.Equal(0, queues.Wait(Shop, 613));
        for (int i = 0; i < 3; i++) queues.Join("fast", 600, 1, 60);
        Assert.Equal(3, queues.Wait("fast", 600));
    }

    [Fact]
    public void RegularsWaitLongerThanStrangersAndPatientPeopleLongerThanImpatientOnes()
    {
        Assert.Equal(6, ShopQueues.Patience(Person('2'), false));
        Assert.Equal(15, ShopQueues.Patience(Person('2'), true));
        Assert.True(ShopQueues.Patience(Person('0'), false) < ShopQueues.Patience(Person('4'), false));
    }

    [Fact]
    public void LoadingACityKeepsTheLine()
    {
        var receipts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (int minute in new[] { 600, 601, 601, 602 })
            receipts[new PurchaseRequest("p" + receipts.Count.ToString(CultureInfo.InvariantCulture), Shop, PurchaseIntention.Need(ShoppingRules.Gifts), Money.FromCents(100), minute).Key] = "paid|1.00|x";
        var played = new ShopQueues(); var loaded = new ShopQueues();
        foreach (int minute in new[] { 600, 601, 601, 602 }) played.Join(Shop, minute, 1, 15);
        loaded.Restore(receipts, _ => 15);
        Assert.Equal(14, loaded.Wait(Shop, 602));
        Assert.Equal(played.Wait(Shop, 602), loaded.Wait(Shop, 602));
    }

    [Fact]
    public void OfficeClientsFollowTheAreaAndAreSharedByYourOwnOffices()
    {
        Assert.Equal(20, OfficeClients.Local(2000, 1));
        Assert.Equal(OfficeClients.Local(2000, 1), 2 * OfficeClients.Local(2000, 2));
        Assert.Equal(0, OfficeClients.Local(0, 1));
    }
}
