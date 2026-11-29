using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class FoodShopStatusTests
{
    private static FoodShopFacts OpenOwnerStaffedBurgerShop() => new()
    {
        CheckoutEligible = true, RentedByPlayer = true, Established = true, AvailableForRent = false,
        TypeKnown = true, FullService = true, EntranceFee = false, Bags = FoodBagPolicy.PaperBags,
        MenuCount = 1, MenuLimit = FoodMenuPolicy.LiveMaximumOffers,
        Contract = FoodContractImageState.Serving, ContractFailure = "", CanServe = true
    };

    [Fact]
    public void ValidOpenOwnerStaffedFastFoodBurgerShopIsIncluded()
    {
        var shop = OpenOwnerStaffedBurgerShop();
        Assert.True(FoodShopStatus.SupportedBusiness(shop));
        Assert.Equal("", FoodShopStatus.Explain(shop));
        Assert.Equal(FoodLiveMenuRefusal.None, FoodMenuPolicy.LiveMenu(new[] { FoodProducts.Burger }, null));
    }

    [Fact]
    public void NewlyOpenedBurgerShopIsNeverReportedAsAnUnsupportedType()
    {
        var shop = OpenOwnerStaffedBurgerShop();
        shop.Bags = FoodBagPolicy.Unknown;
        Assert.Equal(FoodShopStatus.BagPolicyPending, FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.Contract = FoodContractImageState.Pending;
        Assert.Equal(FoodShopStatus.ContractPending, FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.CanServe = false;
        Assert.Equal(FoodShopStatus.AccountingBoundary, FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.Established = false;
        Assert.Equal(FoodShopStatus.NotEstablished, FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.ContractRefused = true;
        Assert.Equal(FoodShopStatus.ContractRefused, FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.Contract = FoodContractImageState.Failed; shop.ContractFailure = "CargoShape";
        Assert.Equal("Excluded: food contract refused (CargoShape); waiting for a recovery boundary", FoodShopStatus.Explain(shop));
    }

    [Fact]
    public void AFreshBurgerRegistrationReadsItsBagPolicyOnFirstSightAndIsAdmitted()
    {
        var shop = OpenOwnerStaffedBurgerShop(); shop.Bags = FoodBagPolicy.Unknown;
        var reads = new List<string>();
        Assert.True(FoodShopStatus.AdmitsBusiness(shop, "burger", id => { reads.Add(id); return FoodBagPolicy.PaperBags; }));
        Assert.Equal(new[] { "burger" }, reads);
        shop.Bags = FoodBagPolicy.PaperBags;
        Assert.True(FoodShopStatus.AdmitsBusiness(shop, "burger", id => { reads.Add(id); return FoodBagPolicy.Unknown; }));
        Assert.Single(reads);
    }

    private sealed class AuthoredType { public AuthoredType(params string[] tags) { Tags = tags; } public readonly string[] Tags; }

    [Fact]
    public void TheFirstSightCacheReadsAuthoredTagsOnceAndAdmitsBurgerButNotABaglessType()
    {
        var burger = new AuthoredType("ba:businesstag_fastfood", AuthoredBagPolicyCache.PaperBagTag);
        var bagless = new AuthoredType("ba:businesstag_fastfood");
        var reads = new List<object>();
        var cache = new AuthoredBagPolicyCache(t => { reads.Add(t); return ((AuthoredType)t).Tags; });
        Assert.Equal(FoodBagPolicy.Unknown, cache.Cached(burger));
        var shop = OpenOwnerStaffedBurgerShop(); shop.Bags = cache.Cached(burger);
        Assert.True(FoodShopStatus.AdmitsBusiness<object>(shop, burger, cache.FirstSight));
        Assert.Equal(FoodBagPolicy.PaperBags, cache.Cached(burger));
        shop.Bags = cache.Cached(burger);
        Assert.True(FoodShopStatus.AdmitsBusiness<object>(shop, burger, cache.FirstSight));
        Assert.Equal(FoodBagPolicy.PaperBags, cache.FirstSight(burger));
        Assert.Equal(new object[] { burger }, reads);
        shop = OpenOwnerStaffedBurgerShop(); shop.Bags = cache.Cached(bagless);
        Assert.False(FoodShopStatus.AdmitsBusiness<object>(shop, bagless, cache.FirstSight));
        Assert.Equal(FoodBagPolicy.NoPaperBags, cache.Cached(bagless));
        shop.Bags = cache.Cached(bagless);
        Assert.Equal(FoodShopStatus.Unsupported, FoodShopStatus.Explain(shop));
        Assert.Equal(2, cache.Reads);
        var blank = new AuthoredType(" ", AuthoredBagPolicyCache.PaperBagTag);
        Assert.Equal(FoodBagPolicy.NoPaperBags, cache.FirstSight(blank));
        Assert.Equal(FoodBagPolicy.Unknown, cache.FirstSight(null));
        cache.Forget(burger);
        Assert.Equal(FoodBagPolicy.Unknown, cache.Cached(burger));
        cache.Clear();
        Assert.Equal(FoodBagPolicy.Unknown, cache.Cached(bagless));
    }

    [Theory]
    [InlineData("no paper bags")]
    [InlineData("entrance fee")]
    [InlineData("self service")]
    [InlineData("unread policy")]
    public void AFreshUnsupportedRegistrationIsRefusedAndKeepsItsExclusion(string variant)
    {
        var shop = OpenOwnerStaffedBurgerShop(); shop.Bags = FoodBagPolicy.Unknown;
        var read = FoodBagPolicy.PaperBags;
        switch (variant)
        {
            case "no paper bags": read = FoodBagPolicy.NoPaperBags; break;
            case "entrance fee": shop.EntranceFee = true; break;
            case "self service": shop.FullService = false; break;
            default: read = FoodBagPolicy.Unknown; break;
        }
        Assert.False(FoodShopStatus.AdmitsBusiness(shop, 0, _ => read));
        shop.Bags = read;
        Assert.Equal(variant == "unread policy" ? FoodShopStatus.BagPolicyPending : FoodShopStatus.Unsupported, FoodShopStatus.Explain(shop));
    }

    [Theory]
    [InlineData("no paper bags")]
    [InlineData("entrance fee")]
    [InlineData("self service")]
    [InlineData("unknown type")]
    public void GenuinelyUnsupportedBusinessTypesKeepTheUnsupportedReason(string variant)
    {
        var shop = OpenOwnerStaffedBurgerShop();
        switch (variant)
        {
            case "no paper bags": shop.Bags = FoodBagPolicy.NoPaperBags; break;
            case "entrance fee": shop.EntranceFee = true; break;
            case "self service": shop.FullService = false; break;
            default: shop.TypeKnown = false; shop.FullService = false; break;
        }
        Assert.False(FoodShopStatus.SupportedBusiness(shop));
        Assert.Equal(FoodShopStatus.Unsupported, FoodShopStatus.Explain(shop));
        Assert.Equal("Excluded: unsupported menu or business type", FoodShopStatus.Unsupported);
    }

    [Fact]
    public void UnsupportedMenusStayExcluded()
    {
        Assert.Equal(FoodLiveMenuRefusal.OriginalThreeGuard, FoodMenuPolicy.LiveMenu(new[] { FoodProducts.Burger, "ba:itemname_kabob" }, null));
        Assert.Equal(FoodLiveMenuRefusal.Empty, FoodMenuPolicy.LiveMenu(System.Array.Empty<string>(), null));
        var shop = OpenOwnerStaffedBurgerShop(); shop.MenuCount = shop.MenuLimit + 1;
        Assert.StartsWith("Excluded: more than", FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.RentedByPlayer = false;
        Assert.Equal(FoodShopStatus.NotPlayerBusiness, FoodShopStatus.Explain(shop));
        shop = OpenOwnerStaffedBurgerShop(); shop.CheckoutEligible = false;
        Assert.Equal(FoodShopStatus.CheckoutUnavailable, FoodShopStatus.Explain(shop));
    }
    [Fact]
    public void ARefusedShopSaysWhatItsRecoveryWaitsFor()
    {
        var shop = OpenOwnerStaffedBurgerShop(); shop.CanServe = false; shop.ContractRefused = true;
        Assert.Equal(FoodShopStatus.ContractRefused, FoodShopStatus.Explain(shop));
        shop.Recovery = FoodRecoveryRefusal.SameHour;
        Assert.Equal("Excluded: food contract refused this hour; checked again at the next hour boundary", FoodShopStatus.Explain(shop));
        shop.Recovery = FoodRecoveryRefusal.LiveNativeCustomers;
        Assert.Contains("no native customers inside", FoodShopStatus.Explain(shop));
        shop.Recovery = FoodRecoveryRefusal.HandoffPending;
        Assert.Contains("hand-back", FoodShopStatus.Explain(shop));
        shop.Recovery = FoodRecoveryRefusal.NoFreshImage; shop.Contract = FoodContractImageState.Failed; shop.ContractFailure = "Stock";
        Assert.Equal("Excluded: food contract refused (Stock); waiting for a recovery boundary", FoodShopStatus.Explain(shop));
        shop.Recovery = FoodRecoveryRefusal.Closed; shop.ContractFailure = ""; shop.RecoveryDetail = "";
        Assert.Equal("Excluded: food contract refused; recovery stopped: the business is temporarily closed; checked again at each hour boundary",
            FoodShopStatus.Explain(shop));
    }
}
