using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

internal static class ContractRecoveryTestPaths
{
    internal static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

public sealed class FoodContractRecoveryTests
{
    private const string Burger = ContractWorld.Burger, HotDog = ContractWorld.HotDog;

    private static void BreakStockName(ContractWorld.Shop shop) => shop.Holder(shop.Key + ":shelf:" + Burger).cargoInstances[0].itemName = HotDog;
    private static void RepairStockName(ContractWorld.Shop shop) => shop.Holder(shop.Key + ":shelf:" + Burger).cargoInstances[0].itemName = Burger;

    [Fact]
    public void ARefusedShopIsNeverRecoveredInItsRefusedHour()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger, HotDog);
        world.Own(shop);
        long hour = world.Hour;
        var capture = world.Select(shop)!;
        BreakStockName(shop);
        Assert.Null(world.Checkout(capture, Burger, "a"));
        Assert.Equal(hour, world.Refused[shop.Key]);
        RepairStockName(shop);
        world.Requeue(shop); world.Drain(); world.VisitAll();
        Assert.True(world.Coordinator.Image(shop.Key)!.Passed);
        Assert.Equal(FoodContractPhase.Refused, world.Coordinator.Phase(shop.Key));
        Assert.Equal(FoodRecoveryRefusal.SameHour, world.Coordinator.RecoveryGate(shop.Key, hour, true, false));
        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.False(shop.Row.Desired);
        Assert.Equal(0, world.RecoveryUnits);
    }

    [Fact]
    public void AnInPlaceRepairAfterHandbackGetsAFreshImageNextHourAndAcquiresOnlyThroughTheGates()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.Own(shop);
        world.Items[ContractWorld.ShelfItem].consumes = false;
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        long refused = world.Refused[shop.Key];
        Assert.False(shop.Row.Desired);
        Assert.True(shop.Row.Managed);
        world.Items[ContractWorld.ShelfItem].consumes = true;
        world.Requeue(shop); world.Drain();
        Assert.Equal(FoodRecoveryRefusal.SameHour, world.Coordinator.RecoveryGate(shop.Key, world.Hour, false, false));
        var handback = world.Boundary(world.Hour + 1);
        Assert.Contains(handback, o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.HandedBack);
        world.Drain(); world.VisitAll();
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(world.Coordinator.Image(shop.Key)!.BuiltHour > refused);
        Assert.Equal(FoodContractPhase.Published, world.Coordinator.Phase(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.Equal(world.Hour, shop.Row.RequestedHour);
        Assert.False(shop.Row.Managed);
        int gates = world.GateRuns;
        Assert.Contains(world.Boundary(world.Hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
        Assert.Equal(gates + 1, world.GateRuns);
    }

    [Fact]
    public void AnInitiallyFailedShopRecoversAfterAnInPlacePriceRepair()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        shop.PriceOf(Burger).price = 0;
        world.VisitAll(); world.Drain(); world.VisitAll();
        Assert.Equal(FoodEligibilityRefusal.Price, world.Coordinator.Image(shop.Key)!.Eligibility.Refusal);
        Assert.False(shop.Row.Desired);
        Assert.True(world.Refused.ContainsKey(shop.Key));
        shop.PriceOf(Burger).price = 5;
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.True(world.Coordinator.Image(shop.Key)!.Passed);
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.Contains(world.Boundary(world.Hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
    }

    [Fact]
    public void ARestoredBagTagRefreshesTheCachedPolicyAndTheShopReacquires()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.Own(shop);
        var tags = world.Types[ContractWorld.ShopType].tags;
        tags.Remove(ContractWorld.NeedsBags);
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.False(world.SupportedBusiness(shop));
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.False(shop.Row.Managed);
        tags.Add(ContractWorld.NeedsBags);
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.True(world.SupportedBusiness(shop));
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.Contains(world.Boundary(world.Hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
    }

    [Fact]
    public void RecoveryWaitsForTheCompletedHandoff()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.Own(shop);
        var capture = world.Select(shop)!;
        BreakStockName(shop);
        Assert.Null(world.Checkout(capture, Burger, "a"));
        RepairStockName(shop);
        var gate = world.Coordinator.RecoveryGate(shop.Key, world.Hour + 1, false, false);
        Assert.NotEqual(FoodRecoveryRefusal.None, gate);
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.False(shop.Row.Managed);
        Assert.False(world.Refused.ContainsKey(shop.Key));
    }

    [Fact]
    public void LiveNativeCustomersKeepARepairedShopNative()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.Own(shop);
        var capture = world.Select(shop)!;
        BreakStockName(shop);
        Assert.Null(world.Checkout(capture, Burger, "a"));
        world.Boundary(world.Hour + 1);
        RepairStockName(shop);
        shop.LiveCustomers = true;
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.Equal(FoodRecoveryRefusal.LiveNativeCustomers, world.Coordinator.RecoveryGate(shop.Key, world.Hour, true, true));
        shop.LiveCustomers = false;
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
    }

    [Fact]
    public void AnImageBuiltBeforeTheRefusalNeverRecovers()
    {
        var coordinator = new FoodContractCoordinator();
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.VisitAll(); world.Drain();
        var image = world.Coordinator.Image(shop.Key)!;
        coordinator.Publish(image);
        coordinator.Refuse(shop.Key, image.BuiltHour);
        Assert.Equal(FoodRecoveryRefusal.NoFreshImage, coordinator.RecoveryGate(shop.Key, image.BuiltHour + 1, true, false));
        Assert.False(coordinator.RequeueRecovery(shop.Key));
        Assert.Equal(0, coordinator.PendingRecoveries);
    }

    [Fact]
    public void ARecoveryStormDrainsInBoundedUnitsWithNoDuplicateOrder()
    {
        var world = new ContractWorld();
        var shops = Enumerable.Range(0, 64).Select(i => world.AddShop("address:storm:" + i.ToString("00") + ":shop", Burger, HotDog)).ToArray();
        world.Own(shops);
        var captures = shops.Select(s => world.Select(s)!).ToArray();
        int intent = 0;
        foreach (var c in captures) Assert.NotNull(world.Checkout(c, HotDog, "paid-" + intent++));
        foreach (var s in shops) BreakStockName(s);
        for (int i = 0; i < captures.Length; i++) Assert.Null(world.Checkout(captures[i], Burger, "broken-" + i));
        foreach (var s in shops) RepairStockName(s);
        for (int hour = 0; hour < 6; hour++)
        {
            world.Boundary(world.Hour + 1);
            for (int f = 0; f < 200; f++) { world.Frame(); world.VisitAll(); }
        }
        Assert.True(world.MaxRecoveriesInFrame <= FoodContractCoordinator.RecoveriesPerFrame);
        Assert.Equal(64, world.RecoveryUnits);
        Assert.Empty(world.Refused);
        Assert.All(shops, s => Assert.True(s.Row.CanServe));
        for (int i = 0; i < captures.Length; i++) world.Checkout(world.Select(shops[i])!, HotDog, "paid-" + i);
        Assert.Equal(world.Orders.Count, world.Orders.Distinct().Count());
        Assert.Equal(64, world.Orders.Count);
        Assert.DoesNotContain(world.Orders, o => o.StartsWith("broken-", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRecoveryQueueTakesAtMostSixtyFourUnitsAndEachShopOncePerHour()
    {
        var world = new ContractWorld();
        var coordinator = world.Coordinator;
        var shops = Enumerable.Range(0, 130).Select(i => world.AddShop("address:q:" + i.ToString("000") + ":shop", Burger)).ToArray();
        world.VisitAll(); world.Drain();
        foreach (var s in shops) coordinator.Refuse(s.Key, world.Hour - 1);
        foreach (var s in shops) { coordinator.RequeueRecovery(s.Key); coordinator.RequeueRecovery(s.Key); }
        Assert.Equal(130, coordinator.PendingRecoveries);
        var due = new List<string>();
        Assert.Equal(64, coordinator.TakeRecoveries(world.Hour, due, 500));
        Assert.Equal(64, coordinator.TakeRecoveries(world.Hour, due));
        Assert.Equal(2, coordinator.TakeRecoveries(world.Hour, due));
        foreach (var s in shops) coordinator.RequeueRecovery(s.Key);
        Assert.Equal(0, coordinator.TakeRecoveries(world.Hour, due));
        foreach (var s in shops) coordinator.RequeueRecovery(s.Key);
        Assert.Equal(64, coordinator.TakeRecoveries(world.Hour + 1, due));
        string skipped = due[63];
        coordinator.Requeue(skipped, world.Hour + 1); coordinator.Requeue(skipped, world.Hour + 1);
        var rest = new List<string>();
        while (coordinator.TakeRecoveries(world.Hour + 1, rest) > 0) if (rest.Contains(skipped)) break;
        Assert.Single(rest, skipped);
    }

    [Fact]
    public void ThePhaseMachineCoversEveryState()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        var c = world.Coordinator;
        Assert.Equal(FoodContractPhase.Clean, c.Phase(shop.Key));
        c.Prepare(shop.Key);
        Assert.Equal(FoodContractPhase.Dirty, c.Phase(shop.Key));
        world.Drain();
        Assert.Equal(FoodContractPhase.Published, c.Phase(shop.Key));
        c.Prepare(shop.Key);
        Assert.Equal(FoodContractPhase.Rebuilding, c.Phase(shop.Key));
        Assert.NotNull(c.Serving(shop.Key));
        world.Drain();
        Assert.True(c.Admit(shop.Key, true));
        Assert.False(c.Admit(shop.Key, false));
        Assert.Equal(FoodContractPhase.Dirty, c.Phase(shop.Key));
        world.Requeue(shop); world.Drain();
        c.Refuse(shop.Key, world.Hour);
        Assert.Equal(FoodContractPhase.Refused, c.Phase(shop.Key));
        Assert.Null(c.Serving(shop.Key));
        world.Hour++; world.Requeue(shop); world.Drain();
        Assert.Equal(FoodContractPhase.Recovering, c.Phase(shop.Key));
        c.Recovered(shop.Key);
        Assert.Equal(FoodContractPhase.Published, c.Phase(shop.Key));
    }
    [Fact]
    public void AShopRefusedWhileItsOwnerSetsItUpRecoversInThatHourAndIsAcquiredAtTheNextBoundary()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:third:32:shop", Burger);
        shop.PriceOf(Burger).price = 0;
        world.VisitAll(); world.Drain(); world.VisitAll();
        long hour = world.Hour;
        Assert.Equal(hour, world.Refused[shop.Key]);
        Assert.False(shop.Row.Desired);
        Assert.False(world.Coordinator.RefusedOwned(shop.Key));
        shop.PriceOf(Burger).price = 5;
        world.Requeue(shop); world.Drain(); world.VisitAll();
        Assert.Equal(hour, world.Hour);
        Assert.True(world.Coordinator.Image(shop.Key)!.Passed);
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.False(shop.Row.Managed);
        Assert.Contains(world.Boundary(hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
        Assert.True(shop.Row.CanServe);
    }

    [Fact]
    public void ANeverOwnedShopRecoversWithNativeCustomersInsideButIsAcquiredOnlyAtABoundaryWithoutThem()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:third:36:shop", Burger);
        shop.LiveCustomers = true;
        shop.PriceOf(Burger).price = 0;
        world.VisitAll(); world.Drain(); world.VisitAll();
        Assert.True(world.Refused.ContainsKey(shop.Key));
        shop.PriceOf(Burger).price = 5;
        world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll();
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.DoesNotContain(world.Boundary(world.Hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
        world.Drain(); world.VisitAll();
        Assert.False(shop.Row.Managed);
        shop.LiveCustomers = false;
        Assert.Contains(world.Boundary(world.Hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
    }

    [Fact]
    public void ANewerPassingImageSupersedesAStaleSameHourAttemptForANeverOwnedShop()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:third:32:shop", Burger);
        shop.PriceOf(Burger).price = 0;
        world.VisitAll(); world.Drain(); world.VisitAll();
        long hour = world.Hour;
        Assert.True(world.Refused.ContainsKey(shop.Key));
        shop.PriceOf(Burger).price = 5;
        world.Requeue(shop);
        while (world.PendingRebuilds > 0) world.Step();
        Assert.Equal(1, world.Coordinator.PendingRecoveries);
        var row = shop.Prices[0]; shop.Prices.RemoveAt(0); shop.Prices.Add(row);
        int units = world.RecoveryUnits;
        world.Frame();
        Assert.Equal(units + 1, world.RecoveryUnits);
        Assert.True(world.Refused.ContainsKey(shop.Key));
        world.VisitAll(); world.Drain(); world.VisitAll();
        Assert.Equal(hour, world.Hour);
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.Contains(world.Boundary(hour + 1), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
    }

    [Fact]
    public void AnOwnedShopStillWaitsForTheNextHourAfterASameHourRepair()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger, HotDog);
        world.Own(shop);
        var capture = world.Select(shop)!;
        BreakStockName(shop);
        Assert.Null(world.Checkout(capture, Burger, "a"));
        Assert.True(world.Coordinator.RefusedOwned(shop.Key));
        RepairStockName(shop);
        world.Requeue(shop); world.Drain(); world.VisitAll();
        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.Equal(FoodContractPhase.Refused, world.Coordinator.Phase(shop.Key));
        Assert.Equal(FoodRecoveryRefusal.SameHour, world.Coordinator.RecoveryStatus(shop.Key, world.Hour));
    }

    [Fact]
    public void AGenuinelyIneligibleShopStaysRefusedWithItsReason()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:third:40:shop", Burger);
        shop.PriceOf(Burger).price = 0;
        world.VisitAll(); world.Drain(); world.VisitAll();
        for (int i = 0; i < 3; i++) { world.Boundary(world.Hour + 1); world.Drain(); world.VisitAll(); }
        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.False(shop.Row.Desired);
        Assert.False(shop.Row.Managed);
        var image = world.Coordinator.Image(shop.Key)!;
        Assert.False(image.Passed);
        Assert.Equal(FoodEligibilityRefusal.Price, image.Eligibility.Refusal);
        Assert.Equal(FoodContractPhase.Refused, world.Coordinator.Phase(shop.Key));
        Assert.Equal(0, world.Coordinator.PendingRecoveries);
    }

    [Fact]
    public void ANeverOwnedRefusalNeedsAnImagePublishedAfterIt()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.VisitAll(); world.Drain();
        var c = world.Coordinator;
        c.Refuse(shop.Key, world.Hour, false);
        Assert.Equal(FoodRecoveryRefusal.NoFreshImage, c.RecoveryGate(shop.Key, world.Hour, true, false));
        Assert.False(c.RequeueRecovery(shop.Key));
        world.Requeue(shop); world.Drain();
        Assert.Equal(FoodContractPhase.Recovering, c.Phase(shop.Key));
        Assert.Equal(FoodRecoveryRefusal.None, c.RecoveryGate(shop.Key, world.Hour, true, true));
        c.Refuse(shop.Key, world.Hour, false);
        Assert.Equal(FoodRecoveryRefusal.NoFreshImage, c.RecoveryGate(shop.Key, world.Hour, true, false));
        c.Refuse(shop.Key, world.Hour, true);
        Assert.True(c.RefusedOwned(shop.Key));
        world.Requeue(shop); world.Drain();
        Assert.Equal(FoodRecoveryRefusal.SameHour, c.RecoveryGate(shop.Key, world.Hour, true, false));
        world.Hour++; world.Requeue(shop); world.Drain();
        Assert.Equal(FoodRecoveryRefusal.LiveNativeCustomers, c.RecoveryGate(shop.Key, world.Hour, true, true));
        Assert.Equal(FoodRecoveryRefusal.None, c.RecoveryGate(shop.Key, world.Hour, true, false));
    }

    [Fact]
    public void Rig29eOwnerStaffedBurgerShopNamesTheHolderNativeLeavesOutAndIsAdmittedOnceNativeUsesIt()
    {
        const string Grill = "ba:itemname_industrialgrill", Requirement = "FurnitureRequirementUnderTest";
        var world = new ContractWorld(hour: 63);
        world.Add(new ContractWorld.Item { itemName = Grill, showcase = true, itemsThatCanShowcase = new[] { Burger } });
        world.RebuildCatalogue();
        var shop = world.AddShop("address:ba%3Astreet_thirdstreet:32:shop", Burger);
        shop.Holders.Remove(shop.Key + ":shelf:" + Burger);
        var grill = new ContractWorld.Holder { id = "grill", itemName = Grill };
        shop.Holders.Add(grill);
        shop.Holder(shop.Key + ":counter").cargoInstances[0].amount = 160;
        shop.PriceOf(Burger).price = 8;
        world.UnmetRequirements[grill.id] = Requirement;
        world.VisitAll(); world.Drain(); world.VisitAll();
        Assert.Equal(FoodEligibilityRefusal.NoHolder, world.Coordinator.Image(shop.Key)!.Eligibility.Refusal);
        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.False(world.Coordinator.RefusedOwned(shop.Key));
        Assert.Equal(63, world.Coordinator.RefusedHour(shop.Key));

        grill.cargoInstances.Add(new ContractWorld.Cargo { itemName = Burger, amount = 80 });
        world.Requeue(shop); world.Drain(); world.VisitAll();
        var image = world.Coordinator.Image(shop.Key)!;
        Assert.True(image.Passed);
        Assert.Single(image.Eligibility.Offers);
        Assert.True(shop.Stamp().Matches((PersistentCity.Runtime.ShopContractStamp)image.Stamp!));
        Assert.Equal(FoodContractPhase.Recovering, world.Coordinator.Phase(shop.Key));

        string expected = "Excluded: food contract refused; recovery stopped: the game's own shop setup leaves out a stocked menu holder"
            + " (OmittedPositiveHolder: " + Grill + " has an unmet furniture requirement " + Requirement + "); checked again at each hour boundary";
        int units = world.RecoveryUnits;
        Assert.DoesNotContain(shop.Key + ":counter", world.UnstaffedCounters);
        world.Boundary(64); world.Drain(); world.VisitAll();
        Assert.True(world.RecoveryUnits > units);
        Assert.Equal(FoodRecoveryRefusal.NativeSupply, world.Coordinator.RecoveryStatus(shop.Key, world.Hour));
        Assert.Equal(expected, FoodShopStatus.Explain(Facts(world, shop)));
        Assert.False(shop.Row.Desired);

        world.UnstaffedCounters.Add(shop.Key + ":counter");
        units = world.RecoveryUnits;
        world.Boundary(65); world.Drain(); world.VisitAll();
        Assert.True(world.RecoveryUnits > units);

        Assert.True(world.Refused.ContainsKey(shop.Key));
        Assert.Equal(FoodContractPhase.Recovering, world.Coordinator.Phase(shop.Key));
        Assert.Equal(65, world.Coordinator.Image(shop.Key)!.BuiltHour);
        Assert.True(shop.Stamp().Matches((PersistentCity.Runtime.ShopContractStamp)world.Coordinator.Image(shop.Key)!.Stamp!));
        Assert.False(shop.Row.Desired);
        Assert.False(shop.Row.Managed);
        Assert.Equal(FoodRecoveryRefusal.NativeSupply, world.Coordinator.RecoveryStatus(shop.Key, world.Hour));
        string panel = FoodShopStatus.Explain(Facts(world, shop));
        Assert.NotEqual(FoodShopStatus.ContractRefused, panel);
        Assert.Equal(expected, panel);

        world.UnmetRequirements.Remove(grill.id);
        world.Boundary(66); world.Drain(); world.VisitAll();
        Assert.False(world.Refused.ContainsKey(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.Contains(world.Boundary(67), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
        Assert.True(shop.Row.CanServe);
    }

    [Fact]
    public void Rig29fOwnerStaffedBurgerShopDesiredMidHourIsAcquiredAtTheFirstBoundaryWithoutUnservedCustomers()
    {
        const string Grill = "ba:itemname_industrialgrill", Requirement = "HasItemTypeAttached";
        var world = new ContractWorld(hour: 64);
        world.Add(new ContractWorld.Item { itemName = Grill, showcase = true, itemsThatCanShowcase = new[] { Burger } });
        world.RebuildCatalogue();
        var shop = world.AddShop("address:ba%3Astreet_thirdstreet:32:shop", Burger);
        shop.Holders.Remove(shop.Key + ":shelf:" + Burger);
        var grill = new ContractWorld.Holder { id = "grill", itemName = Grill };
        shop.Holders.Add(grill);
        shop.Holder(shop.Key + ":counter").cargoInstances[0].amount = 160;
        shop.PriceOf(Burger).price = 8;
        world.UnmetRequirements[grill.id] = Requirement;
        world.VisitAll(); world.Drain(); world.VisitAll();
        Assert.True(world.Refused.ContainsKey(shop.Key));
        grill.cargoInstances.Add(new ContractWorld.Cargo { itemName = Burger, amount = 80 });
        world.Requeue(shop); world.Drain(); world.VisitAll();
        world.Boundary(65); world.Drain(); world.VisitAll();
        Assert.Equal(FoodRecoveryRefusal.NativeSupply, world.Coordinator.RecoveryStatus(shop.Key, world.Hour));
        Assert.False(shop.Row.Desired);

        world.UnmetRequirements.Remove(grill.id);
        world.Coordinator.Requeue(shop.Key, world.Hour); world.Drain(); world.VisitAll();
        Assert.Equal(-1, world.Coordinator.RefusedHour(shop.Key));
        Assert.True(shop.Row.Desired);
        Assert.Equal(65, shop.Row.RequestedHour);
        Assert.False(shop.Row.Managed);
        Assert.Equal(-1, LastBoundary(world, shop));

        var waiting = new[] { Diner, Queued };
        Assert.Empty(world.NativeTick(66, _ => waiting));
        world.Drain(); world.VisitAll();
        Assert.False(shop.Row.Managed);
        Assert.Equal(66, world.Coordinator.Image(shop.Key)!.BuiltHour);
        Assert.Equal(FoodContractReadiness.Ready, world.Coordinator.Ready(shop.Key, 67, shop.Row.RequestedHour, world.Catalogue.Revision));
        Assert.Equal(FoodContractReadiness.NativeCustomers, world.Coordinator.LastReadiness(shop.Key, out long blocked));
        Assert.Equal(66, blocked);
        Assert.Equal("Waiting: native customers were still being served at the 18:00 boundary; ownership moves at the first hour boundary without them",
            FoodShopStatus.CustomersHeldBoundary(blocked));

        var dinersAndOwner = new[] { Diner, Player };
        Assert.Contains(world.NativeTick(67, _ => dinersAndOwner), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
        Assert.True(shop.Row.CanServe);
        Assert.Equal(67, shop.Row.FromHour);
        Assert.Equal(FoodContractReadiness.Ready, world.Coordinator.LastReadiness(shop.Key, out long acquired));
        Assert.Equal(67, acquired);
    }

    private static readonly FoodIndoorCustomer Diner = new FoodIndoorCustomer(false, true, true, 2, 2);
    private static readonly FoodIndoorCustomer Queued = new FoodIndoorCustomer(false, false, false, 2, 0);
    private static readonly FoodIndoorCustomer Player = new FoodIndoorCustomer(true, false, false, 0, 0);
    private static readonly FoodIndoorCustomer ReusedWithFreshOrder = new FoodIndoorCustomer(false, true, false, 2, 0);

    [Fact]
    public void OnlyAServedCustomerWithACompletedProcessedOrderOrThePlayerLeavesTheBoundaryFree()
    {
        Assert.False(FoodBoundaryGate.CustomerBlocks(Diner));
        Assert.False(FoodBoundaryGate.CustomerBlocks(Player));
        Assert.True(FoodBoundaryGate.CustomerBlocks(Queued));
        Assert.True(FoodBoundaryGate.CustomerBlocks(ReusedWithFreshOrder));
        Assert.True(FoodBoundaryGate.CustomerBlocks(new FoodIndoorCustomer(false, true, true, 2, 1)));
        Assert.True(FoodBoundaryGate.CustomerBlocks(new FoodIndoorCustomer(false, true, true, 0, 0)));
        var census = new FoodBoundaryCensus();
        foreach (var c in new[] { Diner, Player, Queued, ReusedWithFreshOrder }) census.Add(c);
        Assert.Equal((1, 1, 1, 1, true), (census.Players, census.ServedComplete, census.ServedOpenOrder, census.Unserved, census.Blocked));
    }

    [Fact]
    public void ACompletedBurgerOrderWithAPaidPaperBagLeftUnprocessedIsSettled()
    {
        int settled = new[] { (Processed: true, Paid: true, Bag: false), (Processed: false, Paid: true, Bag: true) }
            .Count(e => FoodBoundaryGate.EntrySettled(e.Processed, e.Paid, e.Bag));
        var diner = new FoodIndoorCustomer(false, true, true, 2, settled);
        Assert.False(FoodBoundaryGate.CustomerBlocks(diner));
        Assert.False(FoodBoundaryGate.EntrySettled(false, false, true));
        Assert.False(FoodBoundaryGate.EntrySettled(false, true, false));
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.VisitAll(); world.Drain(); world.VisitAll();
        Assert.Contains(world.NativeTick(world.Hour + 1, _ => new[] { diner }), o => o.Key == shop.Key && o.Outcome == FoodContractBoundary.Outcome.Acquired);
        int unpaidBag = new[] { (Processed: true, Paid: true, Bag: false), (Processed: false, Paid: false, Bag: true) }
            .Count(e => FoodBoundaryGate.EntrySettled(e.Processed, e.Paid, e.Bag));
        Assert.True(FoodBoundaryGate.CustomerBlocks(new FoodIndoorCustomer(false, true, true, 2, unpaidBag)));
        Assert.True(FoodBoundaryGate.CustomerBlocks(new FoodIndoorCustomer(false, true, false, 2, settled)));
    }

    [Fact]
    public void AReusedCustomerStillMarkedServedWithAFreshPendingOrderHoldsTheAcquisition()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.VisitAll(); world.Drain(); world.VisitAll();
        long first = world.Hour + 1;
        Assert.Empty(world.NativeTick(first, _ => new[] { Diner, ReusedWithFreshOrder }));
        Assert.False(shop.Row.Managed);
        Assert.Equal(FoodContractReadiness.NativeCustomers, world.Coordinator.LastReadiness(shop.Key, out long at));
        Assert.Equal(first, at);
        world.Drain(); world.VisitAll();
        Assert.Contains(world.NativeTick(first + 1, _ => new[] { Diner }), o => o.Outcome == FoodContractBoundary.Outcome.Acquired);
    }

    [Fact]
    public void BlockedBoundariesAreRecordedUntilTheFirstClearOneAndAHandBackIgnoresCustomers()
    {
        var world = new ContractWorld();
        var shop = world.AddShop("address:main:1:shop", Burger);
        world.VisitAll(); world.Drain(); world.VisitAll();
        var unserved = new[] { Queued };
        long first = world.Hour + 1;
        Assert.Empty(world.NativeTick(first, _ => unserved));
        Assert.Equal(FoodContractReadiness.NativeCustomers, world.Coordinator.LastReadiness(shop.Key, out long at));
        Assert.Equal(first, at);
        world.Drain(); world.VisitAll();
        Assert.Empty(world.NativeTick(first + 1, _ => unserved));
        Assert.Equal(first + 1, LastBoundary(world, shop));
        world.Drain(); world.VisitAll();
        Assert.Contains(world.NativeTick(first + 2, _ => Array.Empty<FoodIndoorCustomer>()), o => o.Outcome == FoodContractBoundary.Outcome.Acquired);
        world.Drain(); world.VisitAll();
        shop.Closed = true; world.VisitAll();
        Assert.False(shop.Row.Desired);
        Assert.Contains(world.NativeTick(world.Hour + 1, _ => unserved), o => o.Outcome == FoodContractBoundary.Outcome.HandedBack);
    }

    private static long LastBoundary(ContractWorld world, ContractWorld.Shop shop)
    {
        world.Coordinator.LastReadiness(shop.Key, out long at);
        return at;
    }

    [Theory]
    [InlineData(FoodReconciliationRefusal.Workstation, FoodRecoveryRefusal.NativeHolders, "Workstation")]
    [InlineData(FoodReconciliationRefusal.UnvalidatedProducer, FoodRecoveryRefusal.NativeHolders, "UnvalidatedProducer")]
    [InlineData(FoodReconciliationRefusal.NativeCounterNotInImage, FoodRecoveryRefusal.NativeHolders, "NativeCounterNotInImage")]
    [InlineData(FoodReconciliationRefusal.None, FoodRecoveryRefusal.SupplyUnverified, "Counter stock is malformed or unobserved")]
    public void OnlyAnOmittedStockedHolderIsBlamedOnTheHolderNativeLeftOut(FoodReconciliationRefusal reconciliation, FoodRecoveryRefusal expected, string detail)
    {
        var stop = FoodRecoverySupply.Stop(reconciliation, "ba:itemname_industrialgrill", new[] { "Unmet" }, "Counter stock is malformed or unobserved", out string written);
        Assert.Equal(expected, stop);
        Assert.Equal(detail, written);
        string panel = FoodShopStatus.Explain(new FoodShopFacts { CheckoutEligible = true, ContractRefused = true, ContractFailure = "",
            Recovery = stop, RecoveryDetail = written });
        Assert.DoesNotContain("leaves out a stocked menu holder", panel);
        Assert.Contains(written, panel);
    }

    private static FoodShopFacts Facts(ContractWorld world, ContractWorld.Shop shop) => new FoodShopFacts
    {
        CheckoutEligible = true, ContractRefused = world.Refused.ContainsKey(shop.Key), RentedByPlayer = true, Established = true,
        TypeKnown = true, FullService = true, Bags = FoodBagPolicy.PaperBags, MenuCount = shop.Menu.Count, MenuLimit = world.MenuLimit,
        Contract = FoodContractImageState.Pending, ContractFailure = "",
        Recovery = world.Coordinator.RecoveryStatus(shop.Key, world.Hour), RecoveryDetail = world.Coordinator.RecoveryDetail(shop.Key),
    };
}
