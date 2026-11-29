using System;
using System.Globalization;

namespace PersistentCity.Core
{
    public enum FoodBagPolicy { Unknown, PaperBags, NoPaperBags }

    public enum FoodContractImageState { NotRequired, Serving, Pending, Failed }

    public struct FoodShopFacts
    {
        public bool CheckoutEligible;
        public bool ContractRefused;
        public bool RentedByPlayer;
        public bool Established;
        public bool AvailableForRent;
        public bool TypeKnown;
        public bool FullService;
        public bool EntranceFee;
        public FoodBagPolicy Bags;
        public int MenuCount;
        public int MenuLimit;
        public FoodContractImageState Contract;
        public string ContractFailure;
        public bool CanServe;
    }

    public static class FoodShopStatus
    {
        public const string Unsupported = "Excluded: unsupported menu or business type";
        public const string ContractRefused = "Excluded: food contract refused; waiting for a recovery boundary";
        public const string CheckoutUnavailable = "Excluded: native checkout is not eligible for resident sales";
        public const string NotPlayerBusiness = "Excluded: not an established player business";
        public const string NotEstablished = "Waiting: business is not open yet (rented, not established)";
        public const string BagPolicyPending = "Waiting: business type policy is read at the next ownership refresh";
        public const string ContractPending = "Waiting: food contract image is being built for this shop";
        public const string NotObserved = "Waiting: shop not yet observed by the food market";
        public const string AccountingBoundary = "Waiting for a safe native accounting boundary";

        public static bool SupportedBusiness(in FoodShopFacts facts)
            => facts.RentedByPlayer && facts.Established && !facts.AvailableForRent
                && facts.TypeKnown && facts.FullService && !facts.EntranceFee && facts.Bags == FoodBagPolicy.PaperBags;

        public static bool AdmitsBusiness<T>(FoodShopFacts facts, T shop, Func<T, FoodBagPolicy> readBagsOnFirstSight)
        {
            if (!facts.RentedByPlayer || !facts.Established || facts.AvailableForRent || !facts.TypeKnown) return false;
            if (facts.Bags == FoodBagPolicy.Unknown) facts.Bags = readBagsOnFirstSight(shop);
            return SupportedBusiness(facts);
        }

        public static string Explain(in FoodShopFacts facts)
        {
            if (!facts.CheckoutEligible) return CheckoutUnavailable;
            if (facts.ContractRefused) return ContractRefused;
            if (!facts.RentedByPlayer || facts.AvailableForRent) return NotPlayerBusiness;
            if (!facts.Established) return NotEstablished;
            if (!facts.TypeKnown || !facts.FullService || facts.EntranceFee || facts.Bags == FoodBagPolicy.NoPaperBags) return Unsupported;
            if (facts.Bags == FoodBagPolicy.Unknown) return BagPolicyPending;
            if (facts.MenuCount > facts.MenuLimit)
                return "Excluded: more than " + facts.MenuLimit.ToString(CultureInfo.InvariantCulture) + " menu products";
            if (facts.Contract == FoodContractImageState.Pending) return ContractPending;
            if (facts.Contract == FoodContractImageState.Failed)
                return "Excluded: food contract refused"
                    + (string.IsNullOrEmpty(facts.ContractFailure) ? "" : " (" + facts.ContractFailure + ")") + "; waiting for a recovery boundary";
            if (!facts.CanServe) return AccountingBoundary;
            return "";
        }
    }
}
