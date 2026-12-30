using System;
using System.Linq;

namespace PersistentCity.Core
{
    public interface IFoodFailureMarket
    {
        FoodBusiness? ReadFailureBusiness(string businessId, string placeId, double minute);
    }

    public interface IFoodClosedStandMarket
    {
        FoodBusiness? ReadClosedStand(string businessId, string placeId, double minute);
    }

    public sealed partial class FoodCommerce
    {
        internal FoodMemorySettings MemorySettings { get; }
        private readonly FoodMemoryStore memoryStore;
        private readonly IFoodAwarenessProvider storedMemoryProvider;

        private sealed class StoredMemoryAwareness : IFoodAwarenessProvider
        {
            private readonly FoodCommerce owner;
            internal StoredMemoryAwareness(FoodCommerce owner) { this.owner = owner; }
            public string? Reference(string consumer, int day, int slot)
            {
                if (!owner.city.State.Capabilities.Active || !owner.records.TryGetValue(consumer, out var meal)
                    || slot < 0 || slot >= meal.Memory.Entries.Count) return null;
                var entry = meal.Memory.Entries[slot];
                return !FoodMemoryPolicy.SuppliesAwareness(entry, day, owner.MemorySettings) ? null
                    : owner.memoryStore.Reference(entry.BusinessRef)?.BusinessId;
            }
        }

        private double MemoryContribution(ResidentMeal meal, CitizenState person, string business)
            => city.State.Capabilities.Active && MemorySettings.FoodMemoryWeight != 0 ? FoodMemoryPolicy.Contribution(meal.Memory, memoryStore.Find(business),
                (int)(city.State.Minute / 1440), Traits(meal, person), MemorySettings) : 0;

        private double WaitShare(ResidentMeal meal, CitizenState person, string business)
        {
            if (!city.State.Capabilities.Active) return ShopQueues.Known;
            int shop = memoryStore.Find(business), day = (int)(city.State.Minute / 1440);
            if (shop >= 0)
                foreach (var entry in meal.Memory.Entries)
                {
                    if (entry.BusinessRef != shop) continue;
                    int affinity = FoodMemoryPolicy.EffectiveAffinity(entry, day, Traits(meal, person), MemorySettings);
                    return RegularsProjection.IsRegular(entry, day, affinity, MemorySettings) ? ShopQueues.Regular
                        : entry.Served > 0 && affinity > 0 ? ShopQueues.Known : ShopQueues.Stranger;
                }
            return ShopQueues.Stranger;
        }

        private bool LookElsewhere(ResidentMeal meal)
        {
            double now = city.State.Minute;
            if (meal.HostSlot > 0 || !NewChoice(meal) || meal.ContextAttempts >= FoodChoicePolicy.MaximumContextsPerMeal || now + 1 >= meal.ExpiresAt) return false;
            Reserve(meal, -1);
            meal.Status = MealStatus.Pending; meal.Reason = ""; meal.PlaceId = meal.BusinessId = meal.ProductId = ""; meal.External = "";
            meal.ExistingStop = false; meal.Decision = null; meal.LastContextKey = ResidentMeal.LeftQueue;
            meal.Price = Money.Zero; meal.ServiceAt = meal.ServiceMinutes = 0;
            meal.DueAt = now + .001;
            if (Owner(meal) is CitizenState person && person.MealOuting != null) city.ExtendMealStay(person, now + .001);
            return true;
        }

        private void Experience(ResidentMeal meal, ShopExperience cause, double at, int? servicePercent = null)
        {
            if (meal.TargetKind == FoodAlternativeKind.Player && cause == ShopExperience.Stockout)
                ShopDay(meal.PlaceId, meal.BusinessId, (int)(at / 1440)).StockoutObserved = true;
            if (meal.TargetKind == FoodAlternativeKind.Player && city.State.Capabilities.Active)
                memoryStore.Experience(meal, cause, (int)(at / 1440), Traits(meal, Owner(meal)!), MemorySettings, servicePercent: servicePercent);
        }

        private FoodBusiness? FailureEvidence(string businessId, string placeId, double minute, FoodBusiness? observed = null)
        {
            try { return market is IFoodFailureMarket evidence ? evidence.ReadFailureBusiness(businessId, placeId, minute)
                : observed ?? ReadBusiness(businessId, minute); }
            catch (Exception) { return null; }
        }

        private FoodBusiness? ClosedStand(ResidentMeal meal, double minute)
        {
            try
            {
                var closed = (market as IFoodClosedStandMarket)?.ReadClosedStand(meal.BusinessId, meal.PlaceId, minute);
                return closed?.Id == meal.BusinessId && closed.PlaceId == meal.PlaceId
                    && !DailyRoutine.Open(closed.OpeningPlace, minute) ? closed : null;
            }
            catch (Exception) { return null; }
        }

        private void FailedVisit(ResidentMeal meal, string reason)
        {
            ShopExperience? cause = reason == "Shop closed before admission" || reason == "Service no longer fits shop opening hours"
                ? ShopExperience.Closed : reason == "Queue exceeds patience on arrival" ? ShopExperience.Queue : (ShopExperience?)null;
            if (cause.HasValue) Experience(meal, cause.Value, city.State.Minute);
        }

        private void FailedExistingStop(ResidentMeal meal, CitizenState person, FoodDecisionState decision)
        {
            if (!city.State.Capabilities.Active || decision.Shops.Count != 1 || person.PlaceId != decision.Shops[0].PlaceId) return;
            var shop = decision.Shops[0];
            if (shop.AlternativeKind == FoodAlternativeKind.Rival)
            {
                if (rivalSoldOutShops.Contains(shop)) RivalStopStockout(meal, person, shop, decision);
                return;
            }
            if (!shop.Offers.Any(o => o.Price > Money.Zero && o.Price <= AvailableForMeal(meal))) return;
            var business = CapturedBusiness(shop);
            var hours = business.OpeningPlace;
            var allowance = AvailableForMeal(meal);
            bool affordableStockout = AffordableStockout(business, allowance);
            double finish = Math.Max(decision.OriginAt, shop.NextServiceAt) + (shop.MealsPerHour > 0 ? 60 / shop.MealsPerHour : 0);
            bool fitsVisit = Math.Max(0, shop.NextServiceAt - decision.OriginAt) <= MealRhythm.QueueMinutes(meal.Kind, Activity.Shop)
                && finish + MealRhythm.EatingMinutes(meal.Kind) <= decision.Deadline
                && finish < (DailyRoutine.NextClose(hours, decision.OriginAt) ?? double.NegativeInfinity);
            bool stockout = !shop.ServiceUnavailable && shop.MealsPerHour > 0 && affordableStockout && fitsVisit;
            if (!stockout && shop.ServiceUnavailable && shop.MealsPerHour == 0 && affordableStockout && fitsVisit
                && finish + MealRhythm.EatingMinutes(meal.Kind) < decision.Deadline)
            {
                var live = FailureEvidence(shop.BusinessId, shop.PlaceId, decision.OriginAt);
                stockout = live?.Id == shop.BusinessId && live.PlaceId == shop.PlaceId && live.ServiceUnavailableReason == "Out of stock"
                    && AffordableStockout(live, allowance);
            }
            ShopExperience? cause = !DailyRoutine.Open(hours, decision.OriginAt) ? ShopExperience.Closed
                : stockout ? ShopExperience.Stockout
                : decision.Reason == MealReasonCode.QueueTooLong && !shop.ServiceUnavailable && shop.MealsPerHour > 0
                    && decision.OriginAt + 60 / shop.MealsPerHour + MealRhythm.EatingMinutes(meal.Kind) <= decision.Deadline
                    && decision.OriginAt + 60 / shop.MealsPerHour < (DailyRoutine.NextClose(hours, decision.OriginAt) ?? double.NegativeInfinity)
                    ? ShopExperience.Queue : (ShopExperience?)null;
            if (!cause.HasValue) return;
            memoryStore.CommitStage(meal, ExperienceStage.Committed, shop.BusinessId);
            memoryStore.CommitStage(meal, ExperienceStage.Reached, shop.BusinessId);
            memoryStore.Experience(meal, cause.Value, (int)(decision.OriginAt / 1440), Traits(meal, person), MemorySettings, shop.BusinessId, shop.PlaceId);
        }

        private static bool AffordableStockout(FoodBusiness business, Money allowance)
        {
            bool affordable = false;
            foreach (var offer in business.Offers)
                if (offer.Price > Money.Zero && offer.Price <= allowance)
                {
                    affordable = true;
                    if (offer.Units != 0) return false;
                }
            return affordable;
        }

        internal BusinessReference? MemoryReference(int slot) => memoryStore.Reference(slot);
        internal RegularsProjection Regulars(Func<FoodScope, bool>? currentOwnShop = null)
            => new RegularsProjection(state, (int)(city.State.Minute / 1440), (m, e, day) =>
            {
                var traits = m.RepresentedTraits ?? Owner(m)?.Traits;
                return traits == null ? 0 : FoodMemoryPolicy.EffectiveAffinity(e, day, traits, MemorySettings);
            }, MemorySettings, currentOwnShop);

        internal object[] DumpRegulars(Func<FoodScope, bool>? currentOwnShop = null)
        {
            var projection = Regulars(currentOwnShop);
            return state.Shops.Where(s => currentOwnShop == null || currentOwnShop(s))
                .Select(s => (object)new { s.BusinessId, s.PlaceId, Regulars = projection.CountOwnShop(s.BusinessId) }).ToArray();
        }

        internal object? DumpMemory(string consumerId, Func<FoodScope, bool>? currentOwnShop = null)
        {
            if (!records.TryGetValue(consumerId, out var meal)) return null;
            int day = (int)(city.State.Minute / 1440);
            var traits = Traits(meal, Owner(meal)!);
            var projection = Regulars(currentOwnShop);
            var own = state.Shops.Where(s => currentOwnShop == null || currentOwnShop(s)).ToDictionary(s => s.BusinessId, StringComparer.Ordinal);
            var entries = meal.Memory.Entries.Select(e =>
            {
                var reference = memoryStore.Reference(e.BusinessRef)!;
                bool ownCurrent = own.TryGetValue(reference.BusinessId, out var scope) && scope.PlaceId == reference.PlaceId;
                int effective = FoodMemoryPolicy.EffectiveAffinity(e, day, traits, MemorySettings);
                return new { BusinessId = reference.BusinessId, e.BusinessRef, e.Day, e.Served, e.Affinity, e.Outcome,
                    EffectiveAffinity = effective, OwnCurrent = ownCurrent,
                    Regular = ownCurrent && RegularsProjection.IsRegular(e, day, effective, MemorySettings),
                    Expired = FoodMemoryPolicy.Expired(e, day, MemorySettings) };
            }).ToArray();
            return new { ConsumerId = consumerId, Day = day, Active = city.State.Capabilities.Active,
                Represented = meal.HostSlot > 0,
                StoryKind = meal.HostSlot > 0 ? "Represented consumer; no physical body" : "Resident's own consumer",
                Words = ResidentMemoryWords.Capture(state, meal, traits, day, MemorySettings, memoryStore.Reference,
                    id => ResidentAddress.From(city.FindPlace(id)).Label, currentOwnShop),
                OwnShopRegulars = own.Values.Select(s => new { s.BusinessId, s.PlaceId, Regulars = projection.CountOwnShop(s.BusinessId) }).ToArray(),
                PolicyRevision = 1, memoryStore.CapacityMisses, memoryStore.ProtectedInsertions,
                Watermark = meal.Memory.Watermark == null ? null : new ExperienceWatermark { Day = meal.Memory.Watermark.Day,
                    Meal = meal.Memory.Watermark.Meal, Context = meal.Memory.Watermark.Context, Stage = meal.Memory.Watermark.Stage },
                Regular = entries.Any(e => e.Regular), Entries = entries };
        }
    }
    public sealed partial class CitySimulator
    {
        public object? DumpFoodMemory(string consumerId, Func<FoodScope, bool>? currentOwnShop = null) => food?.DumpMemory(consumerId, currentOwnShop);
        public object[] DumpFoodRegulars(Func<FoodScope, bool>? currentOwnShop = null)
            => food?.DumpRegulars(currentOwnShop) ?? Array.Empty<object>();
        public RegularsProjection? ProjectRegulars(Func<FoodScope, bool>? currentOwnShop = null) => food?.Regulars(currentOwnShop);
    }
}
