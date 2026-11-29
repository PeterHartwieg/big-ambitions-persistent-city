using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace PersistentCity.Core
{
    public enum FoodBagPolicy { Unknown, PaperBags, NoPaperBags }

    public enum FoodContractImageState { NotRequired, Serving, Pending, Failed }

    public enum FoodContractEffect { None, Invalidated, Refused }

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
        public FoodRecoveryRefusal Recovery;
        public string RecoveryDetail;
        public bool CanServe;
    }

    public sealed class AuthoredBagPolicyCache
    {
        public const string PaperBagTag = "ba:businesstag_customersneedpaperbags";
        public const int MaximumTags = 128;
        private sealed class Entry { internal Entry(bool bags) { Bags = bags; } internal readonly bool Bags; }
        private readonly Func<object, IReadOnlyList<string>?> readTags;
        private ConditionalWeakTable<object, Entry> policies = new ConditionalWeakTable<object, Entry>();

        public AuthoredBagPolicyCache(Func<object, IReadOnlyList<string>?> readTags)
            => this.readTags = readTags ?? throw new ArgumentNullException(nameof(readTags));

        public long Reads { get; private set; }

        public FoodBagPolicy Cached(object? type)
            => type != null && policies.TryGetValue(type, out var known) ? known.Bags ? FoodBagPolicy.PaperBags : FoodBagPolicy.NoPaperBags : FoodBagPolicy.Unknown;

        public FoodBagPolicy FirstSight(object? type)
        {
            if (type == null) return FoodBagPolicy.Unknown;
            if (policies.TryGetValue(type, out _)) return Cached(type);
            Reads++;
            var tags = readTags(type);
            bool bags = false;
            if (tags != null && tags.Count <= MaximumTags)
            {
                bool valid = true;
                for (int i = 0; i < tags.Count && valid; i++) valid = !string.IsNullOrWhiteSpace(tags[i]);
                if (valid) for (int i = 0; i < tags.Count && !bags; i++) bags = tags[i] == PaperBagTag;
            }
            policies.Add(type, new Entry(bags));
            return Cached(type);
        }

        public void Forget(object? type) { if (type != null) policies.Remove(type); }

        public void Clear() => policies = new ConditionalWeakTable<object, Entry>();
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
        public const string NativeCustomersInside = "Waiting: native customers are inside; ownership moves at the first hour boundary without them";

        public static string CustomersHeldBoundary(long boundaryHour)
            => "Waiting: native customers were still being served at the "
               + (boundaryHour % 24).ToString("00", CultureInfo.InvariantCulture) + ":00 boundary; ownership moves at the first hour boundary without them";

        public static bool SupportedBusiness(in FoodShopFacts facts)
            => facts.RentedByPlayer && facts.Established && !facts.AvailableForRent
                && facts.TypeKnown && facts.FullService && !facts.EntranceFee && facts.Bags == FoodBagPolicy.PaperBags;

        public static bool AdmitsBusiness<T>(FoodShopFacts facts, T shop, Func<T, FoodBagPolicy> readBagsOnFirstSight)
        {
            if (!facts.RentedByPlayer || !facts.Established || facts.AvailableForRent || !facts.TypeKnown) return false;
            if (facts.Bags == FoodBagPolicy.Unknown) facts.Bags = readBagsOnFirstSight(shop);
            return SupportedBusiness(facts);
        }

        public static FoodShopFacts After(FoodShopFacts facts, FoodContractEffect effect)
        {
            if (effect == FoodContractEffect.Refused) facts.ContractRefused = true;
            else if (effect == FoodContractEffect.Invalidated && facts.Contract == FoodContractImageState.Serving) facts.Contract = FoodContractImageState.Pending;
            return facts;
        }

        public static string Explain(in FoodShopFacts facts)
        {
            if (!facts.CheckoutEligible) return CheckoutUnavailable;
            if (facts.ContractRefused) return Refused(facts);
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

        private static string Refused(in FoodShopFacts facts)
        {
            string why = string.IsNullOrEmpty(facts.ContractFailure) ? "" : " (" + facts.ContractFailure + ")";
            switch (facts.Recovery)
            {
                case FoodRecoveryRefusal.SameHour:
                    return "Excluded: food contract refused" + why + " this hour; checked again at the next hour boundary";
                case FoodRecoveryRefusal.HandoffPending:
                    return "Excluded: food contract refused" + why + "; recovery waits for the hand-back to native at the next hour boundary";
                case FoodRecoveryRefusal.LiveNativeCustomers:
                    return "Excluded: food contract refused" + why + "; recovery waits for an hour boundary with no native customers inside";
                default:
                    string? stopped = RecoveryStop(facts.Recovery);
                    if (stopped != null)
                        return "Excluded: food contract refused" + why + "; recovery stopped: " + stopped
                            + (string.IsNullOrEmpty(facts.RecoveryDetail) ? "" : " (" + facts.RecoveryDetail + ")") + "; checked again at each hour boundary";
                    return why.Length == 0 ? ContractRefused : "Excluded: food contract refused" + why + "; waiting for a recovery boundary";
            }
        }

        private static string? RecoveryStop(FoodRecoveryRefusal refusal) => refusal switch
        {
            FoodRecoveryRefusal.NativeSupply => "the game's own shop setup leaves out a stocked menu holder",
            FoodRecoveryRefusal.NativeHolders => "the game's own shop holders differ from the contract image",
            FoodRecoveryRefusal.SupplyUnverified => "the menu stock could not be verified",
            FoodRecoveryRefusal.Unsupported => "the business is not a supported food business",
            FoodRecoveryRefusal.Closed => "the business is temporarily closed",
            FoodRecoveryRefusal.Inaccessible => "the building is not accessible",
            FoodRecoveryRefusal.BagPolicy => "the business type's paper-bag policy is unverified",
            FoodRecoveryRefusal.Stamp => "the shop changed after its contract image was built",
            FoodRecoveryRefusal.Structure => "the live menu holders differ from the contract image",
            FoodRecoveryRefusal.Price => "a menu price differs from the contract image",
            FoodRecoveryRefusal.Catalogue => "the complete menu or its stock could not be read",
            _ => null,
        };
    }
}
