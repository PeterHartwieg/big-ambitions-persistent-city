using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PersistentCity.Core
{
    public sealed partial class RivalFoodSettings
    {
        public double RivalChoiceWeight { get; set; } = 1;
        public int RivalAssumedServiceMinutes { get; set; } = 5;
        public int RivalRefreshGameMinutes { get; set; } = 60;
        public int RivalReadsPerUnit { get; set; } = 16;
        public void Clamp(Action<string>? log = null)
        {
            double Value(double v, double min, double max, double fallback, string key)
            {
                double result = double.IsNaN(v) ? fallback : Math.Max(min, Math.Min(max, v));
                if (result != v) log?.Invoke(key + " clamped/defaulted to " + result.ToString(CultureInfo.InvariantCulture));
                return result;
            }
            int Integer(int v, int min, int max, int fallback, string key)
            {
                if (v == int.MinValue) { log?.Invoke(key + " defaulted to " + fallback); return fallback; }
                return (int)Value(v, min, max, fallback, key);
            }
            RivalChoiceWeight = Value(RivalChoiceWeight, 0, 2, 1, nameof(RivalChoiceWeight));
            RivalAssumedServiceMinutes = Integer(RivalAssumedServiceMinutes, 1, 30, 5, nameof(RivalAssumedServiceMinutes));
            RivalRefreshGameMinutes = Integer(RivalRefreshGameMinutes, 15, 240, 60, nameof(RivalRefreshGameMinutes));
            RivalReadsPerUnit = Integer(RivalReadsPerUnit, 1, 64, 16, nameof(RivalReadsPerUnit));
            ClampServiceLimits(Integer, log);
        }
    }

    public interface IRivalFoodMarket
    {
        long RivalRevision { get; }
        void CloseRivals();
        bool NeedsRivalRefresh(double minute);
        void ContinueRivalRefresh(double minute);
        IEnumerable<FoodScope> RivalScopes { get; }
        bool IsRivalCandidate(FoodScope scope);
        bool RivalAtPlace(string place);
        FoodAlternativeObservation? ReadRival(string businessId);
    }

    public static class RivalFoodMenu
    {
        private static readonly HashSet<string> FoodTypes = new HashSet<string>(StringComparer.Ordinal)
        { "ba:businesstype_fastfoodrestaurant", "ba:businesstype_fastfood", "ba:businesstype_coffeeshop", "ba:businesstype_bakery" };
        public static bool Sells(string? businessType, string? product, IFoodProductPolicy policy)
            => product != null && (FoodProducts.Known(product) || businessType != null && FoodTypes.Contains(businessType) && policy.Executable(product));
    }

    public static class RivalFoodTerms
    {
        public static string Fingerprint(FoodAlternativeObservation observation)
        {
            var text = TextDigest.Begin().Append(observation.OwnerId.Length).Append(':').Append(observation.OwnerId);
            var hours = observation.Hours;
            for (int i = 0; i < hours.Count; i++)
                text.Append('|').Append(hours[i].Day).Append(':').Append(hours[i].FromMinute).Append(':').Append(hours[i].ToMinute);
            var hash = text.Hash();
            return Convert.ToBase64String(hash, 0, 14).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        internal static bool TermsMatch(FoodAlternativeObservation observation, string terms, int start)
        {
            string current = Fingerprint(observation);
            return terms.Length - start == current.Length && string.CompareOrdinal(terms, start, current, 0, current.Length) == 0;
        }
        internal static void RequireService(int serviceMinutes)
        {
            if (serviceMinutes < 1 || serviceMinutes > 30) throw new ArgumentException("Invalid estimated rival service.");
        }
        internal static List<OpeningWindow> CopyHours(FoodAlternativeObservation observation)
        {
            var hours = observation.Hours;
            var copy = new List<OpeningWindow>(hours.Count);
            for (int i = 0; i < hours.Count; i++) copy.Add(new OpeningWindow { Day = hours[i].Day, FromMinute = hours[i].FromMinute, ToMinute = hours[i].ToMinute });
            return copy;
        }
        internal static Place HoursPlace(FoodAlternativeObservation observation)
            => new Place { WeeklyHours = CopyHours(observation), OpenMinute = 0, CloseMinute = 0 };
        public static bool Canonical(string value)
        {
            if (value == null || value.Length != 19) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9' || c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c == '-' || c == '_')) return false;
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
            return (alphabet.IndexOf(value[18]) & 3) == 0;
        }
        public static bool Eligible(FoodAlternativeObservation? o) => o != null && o.Kind == FoodAlternativeKind.Rival
            && o.Accessible && o.HasReadableDoor && !o.TemporarilyClosed && o.Hours.Count > 0 && o.Hours.Count <= 64 && o.Offers.Count > 0 && o.Offers.Count <= FoodChoicePolicy.MaximumOffersPerShop;
        public static FoodBusiness Capture(FoodAlternativeObservation o, int serviceMinutes)
        {
            if(!Eligible(o) || serviceMinutes < 1 || serviceMinutes > 30) throw new ArgumentException("Invalid estimated rival service.");
            return new FoodBusiness {
            Id = o.Id, PlaceId = o.PlaceId, AlternativeKind = FoodAlternativeKind.Rival, RivalTerms = Fingerprint(o),
            RivalServiceMinutes = serviceMinutes, CustomerServicePercent = o.CustomerServicePercent,
            ServiceEvidence = "Estimated availability from advertised price/hours with modeled service limits (estimated lanes and meal-period sell-out); native stock and capacity unknown",
            Hours = o.Hours.Select(h => new OpeningWindow { Day = h.Day, FromMinute = h.FromMinute, ToMinute = h.ToMinute }).ToList(),
            Offers = o.Offers.Select(p => new FoodOffer { ProductId = p.ProductId, Price = p.Price, Units = null }).ToList()
            };
        }
    }

    public static class ExternalFoodSettlement
    {
        public static bool CanPay(ResidentMeal meal, Money price)
        {
            if (price <= Money.Zero || price > Money.FromCents(Money.MaximumNativePriceCents)
                || meal.Purchases == long.MaxValue || meal.ExistingStop && meal.ExistingStopPurchases == long.MaxValue
                || !Money.TryAdd(meal.Spent, price, out _)) return false;
            if (meal.Budget == null) return price <= Money.Max(Money.Zero, meal.Allowance - meal.DayAllowanceUsed)
                && Money.TryAdd(meal.DayAllowanceUsed, price, out _) && Money.TryAdd(meal.LegacyExternalFoodSpent, price, out _);
            return price <= HouseholdFinance.SpendingLimit(meal.Budget)
                && Money.TryAdd(meal.Budget.ExternalFoodSpent, price, out _);
        }
        public static bool TryPay(ResidentMeal meal) => TryPay(meal, null, 0);
        public static bool TryPay(ResidentMeal meal, RivalOutflowHistory? history, double minute)
        {
            if (history != null && (!Position.Finite(minute) || minute < history.StartDay * 1440.0 || minute > 1000000000)) return false;
            if (meal.TargetKind != FoodAlternativeKind.Rival || meal.External.Length != 21 || meal.External[1] != '0'
                || !RivalFoodTerms.Canonical(meal.External.Substring(2))
                || meal.Status != MealStatus.Serving || !CanPay(meal, meal.Price)) return false;
            if (meal.Budget != null) HouseholdFinance.CheckCash(meal.Budget);
            var spent = meal.Spent + meal.Price;
            var external = (meal.Budget == null ? meal.LegacyExternalFoodSpent : meal.Budget.ExternalFoodSpent) + meal.Price;
            var used = meal.Budget == null ? meal.DayAllowanceUsed + meal.Price : meal.DayAllowanceUsed;
            var balance = meal.Budget == null ? Money.Zero : meal.Budget.Balance - meal.Price;
            string watermark = "11" + meal.External.Substring(2);
            if (meal.Budget != null) { meal.Budget.Balance = balance; meal.Budget.ExternalFoodSpent = external; HouseholdFinance.CheckCash(meal.Budget); }
            else meal.LegacyExternalFoodSpent = external;
            meal.DayAllowanceUsed = used; meal.Spent = spent; meal.Purchases++;
            if (meal.ExistingStop) meal.ExistingStopPurchases++;
            history?.Record(meal.Price, (int)(minute / 1440));
            meal.External = watermark; meal.Status = MealStatus.Paid;
            return true;
        }
    }

    public sealed partial class FoodCommerce
    {
        internal RivalFoodSettings RivalSettings { get; private set; } = new RivalFoodSettings();
        private long RivalChoices, RivalSettlements, RivalRefusals, RivalLaneRefusals, RivalSellOutRefusals, RivalSellOutExclusions;
        private RivalServiceLoad rivalLoad = new RivalServiceLoad();
        private bool SoldOut(string place, string businessType, double finish)
            => rivalLoad.Count(place, RivalServiceCalibration.Period(finish)) >= RivalSettings.MealPeriodUnits(businessType);
        private readonly Dictionary<string, string> rivalTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<FoodDecisionShop> rivalSoldOutShops = new HashSet<FoodDecisionShop>();
        private void RivalStopStockout(ResidentMeal meal, CitizenState person, FoodDecisionShop shop, FoodDecisionState decision)
        {
            if (!city.State.Capabilities.Active || person.PlaceId != shop.PlaceId) return;
            memoryStore.CommitStage(meal, ExperienceStage.Committed, shop.BusinessId);
            memoryStore.CommitStage(meal, ExperienceStage.Reached, shop.BusinessId);
            memoryStore.Experience(meal, ShopExperience.Stockout, (int)(decision.OriginAt / 1440), Traits(meal, person), MemorySettings, shop.BusinessId, shop.PlaceId);
        }
        private string RivalType(FoodDecisionShop shop)
        {
            if (RivalSettings.RivalServiceProfiles.Count == 0) return "";
            if (rivalTypes.TryGetValue(shop.PlaceId, out var type)) return type;
            var observation = ObserveRival(shop.BusinessId);
            if (observation == null || observation.PlaceId != shop.PlaceId) return "";
            rivalTypes[shop.PlaceId] = observation.BusinessType; return observation.BusinessType;
        }
        private double RivalNextService(FoodDecisionShop shop, double at)
            => Math.Max(at, rivalLoad.NextFree(shop.PlaceId, at, RivalSettings.Lanes(RivalType(shop))));
        private bool rivalResumeNeedsRefresh;
        private bool NeedsRivalPreparation(double minute) => (rivalResumeNeedsRefresh
            || RivalSettings.RivalChoiceWeight > 0 && minute / 1440 >= state.RivalStartsDay)
            && market is IRivalFoodMarket rivals && rivals.NeedsRivalRefresh(minute);
        private IEnumerable<FoodScope> AwarenessScopes()
        {
            var rivals = RivalSettings.RivalChoiceWeight > 0 && city.State.Minute / 1440 >= state.RivalStartsDay ? market as IRivalFoodMarket : null;
            foreach (var scope in state.Shops) yield return rivals != null && rivals.RivalAtPlace(scope.PlaceId) ? null! : scope;
            if (rivals != null) foreach (var scope in rivals.RivalScopes) yield return scope;
        }
        private IEnumerable<FoodAwarenessCatalogue.Entry> AwarenessEntries()
        {
            int visited = 0;
            foreach (var scope in AwarenessScopes())
            {
                if (++visited > FoodAwarenessCatalogue.MaximumAlternatives + 1024) throw new InvalidOperationException("Oversized combined metadata source.");
                var point = scope == null ? (Position?)null : city.FindPosition(scope.PlaceId);
                yield return point.HasValue && point.Value.IsFinite ? new FoodAwarenessCatalogue.Entry(scope!,point.Value) : null!;
            }
        }
        private bool RivalCandidate(FoodScope scope) => market is IRivalFoodMarket rival && rival.IsRivalCandidate(scope);
        private FoodAlternativeObservation? ObserveRival(string id)
        {
            try { return city.State.RivalMoves.Apply((market as IRivalFoodMarket)?.ReadRival(id), city.State.Seed); }
            catch (Exception) { return null; }
        }
        private FoodAlternativeObservation? CaptureRival(string id, double minute, double deadline)
        {
            var observation = ObserveRival(id);
            if (!RivalFoodTerms.Eligible(observation)) return null;
            rivalTypes[observation!.PlaceId] = observation.BusinessType;
            double earliest = minute + RivalSettings.RivalAssumedServiceMinutes;
            if (SoldOut(observation.PlaceId, observation.BusinessType, earliest)
                && RivalServiceCalibration.Period(Math.Max(earliest, deadline)) == RivalServiceCalibration.Period(earliest))
            { RivalSellOutExclusions++; return null; }
            RivalFoodTerms.RequireService(RivalSettings.RivalAssumedServiceMinutes);
            return observation;
        }
        private static bool Advertises(FoodAlternativeObservation observation, string product, Money price)
        {
            var offers = observation.Offers;
            for (int i = 0; i < offers.Count; i++) if (offers[i].ProductId == product && offers[i].Price == price) return true;
            return false;
        }
        internal bool OwnsRivalMealVisit(CitizenState person, string place) => person.MealOuting != null
            && !person.MealOuting.Returning && records.TryGetValue(person.Identity.Id, out var meal)
            && meal.TargetKind == FoodAlternativeKind.Rival && meal.PlaceId == place;
        private bool RivalCommitAllowed(ResidentMeal meal, FoodDecisionShop shop, Money price, double minute)
            => ExternalFoodSettlement.CanPay(meal, price) && RivalMatches(shop.BusinessId, shop.PlaceId, shop.RivalTerms, shop.Offers, null, minute, out _, out _, out _, requireOpen: false);
        private bool RivalMatches(string id, string place, string terms, IEnumerable<FoodDecisionOffer>? offers, ResidentMeal? meal, double minute,
            out Place? hours, out ShopExperience? failure, out string businessType, bool requireOpen = true, bool captureHours = false, int termsStart = 0)
        {
            hours = null; failure = null; businessType = ""; matchedRival = null;
            var observation = ObserveRival(id);
            if (observation == null || observation.Kind != FoodAlternativeKind.Rival
                || observation.Id != id || observation.PlaceId != place) return false;
            if (meal != null && !Advertises(observation, meal.ProductId, meal.Price)) return false;
            if (offers != null) foreach (var p in offers) if (!Advertises(observation, p.ProductId, p.Price)) return false;
            if (requireOpen && RivalFoodMemory.Closed(observation, minute)) failure = ShopExperience.Closed;
            if (!RivalFoodTerms.Eligible(observation) || failure.HasValue
                || !RivalFoodTerms.TermsMatch(observation, terms, termsStart)) return false;
            businessType = observation.BusinessType; rivalTypes[place] = businessType;
            matchedRival = observation;
            if (!requireOpen) return true;
            if (captureHours) hours = RivalFoodTerms.HoursPlace(observation);
            return true;
        }
        private void ArriveRival(ResidentMeal meal, CitizenState person, double now)
        {
            if (!RivalMatches(meal.BusinessId, meal.PlaceId, meal.External, null, meal, now, out var hours, out var failure, out var type, captureHours: true, termsStart: 2))
            { RivalRefusals++; RivalExperience(meal, failure, now); Finish(meal, MealStatus.Missed, "Business no longer accepts this commitment"); return; }
            if (city.State.Capabilities.Active) memoryStore.CommitStage(meal, ExperienceStage.Reached);
            double eating = MealRhythm.EatingMinutes(meal.Kind), close = DailyRoutine.NextClose(hours!, now) ?? double.NegativeInfinity;
            double alone = now + meal.ServiceMinutes;
            if (alone + eating + meal.ReturnMinutes > meal.Deadline || alone >= close)
            {
                if (alone + eating + meal.ReturnMinutes <= meal.Deadline)
                    RivalExperience(meal, ShopExperience.Closed, now);
                Finish(meal, MealStatus.Missed, "Service no longer fits shop opening hours"); return;
            }
            double start = rivalLoad.NextFree(meal.PlaceId, now, RivalSettings.Lanes(type)), finish = start + meal.ServiceMinutes;
            if (SoldOut(meal.PlaceId, type, finish))
            { RivalSellOutRefusals++; RivalExperience(meal, ShopExperience.Stockout, now); Finish(meal, MealStatus.Missed, "Service unavailable on arrival"); return; }
            if (QueueTooLongOnArrival(meal, person, start - now))
            { RivalLaneRefusals++; RivalExperience(meal, ShopExperience.Queue, now); if (!LookElsewhere(meal)) Finish(meal, MealStatus.Missed, "Queue exceeds patience on arrival"); return; }
            if (finish + eating + meal.ReturnMinutes > meal.Deadline || finish >= close)
            { RivalLaneRefusals++; RivalExperience(meal, ShopExperience.Queue, now); Finish(meal, MealStatus.Missed, "Arrival or queue no longer fits the break"); return; }
            if (meal.HostSlot == 0)
            {
                VisitorSchedules.RecordArrival(person, now, meal.PlaceId, Activity.Shop);
                if (person.Visitor != null) VisitorSchedules.Sync(person.Visitor);
                city.ExtendMealStay(person, finish + MealRhythm.EatingMinutes(meal.Kind));
            }
            meal.ServiceAt = finish; meal.Status = MealStatus.Serving; meal.DueAt = finish;
            rivalLoad.Admit(meal);
        }
        private void CompleteRival(ResidentMeal meal, double now)
        {
            if (!RivalMatches(meal.BusinessId, meal.PlaceId, meal.External, null, meal, now, out _, out var failure, out _, termsStart: 2))
            { RivalRefusals++; RivalExperience(meal, failure, now); Finish(meal, MealStatus.Missed, "Business no longer accepts this commitment"); return; }
            var mainPrice = meal.Price;
            var limit = CurrentAllowance(meal);
            var ticket = RivalTicket(meal);
            if (ticket != null && ExternalFoodSettlement.CanPay(meal, ticket.Total)) meal.Price = ticket.Total;
            if (!ExternalFoodSettlement.TryPay(meal, state.Outflow, now))
            { meal.Price = mainPrice; Finish(meal, MealStatus.Missed, "Household funds no longer available at checkout"); return; }
            if (meal.Price > mainPrice) meal.Allowance = Money.Max(meal.Allowance, limit);
            RivalSettlements++; city.State.RivalMoves.Kept(meal.PlaceId); meal.ServiceAt = now; rivalLoad.Paid(meal);
            RivalExperience(meal, ShopExperience.Served, now);
            Finish(meal, MealStatus.Paid, "Modeled rival food purchase; availability estimated");
            RecordOutcome(meal, now, true);
        }
        internal object RivalDiagnostics() => new { RivalChoices, RivalSettlements, RivalRefusals,
            RivalLaneRefusals, RivalSellOutRefusals, RivalSellOutExclusions,
            ServiceLimits = RivalServiceCalibration.Label, ServiceLimitTerms = RivalSettings.ServiceLimitsText(),
            SellOut = RivalServiceCalibration.SellOutLabel, LoadPlaces = rivalLoad.Places,
            Load = rivalLoad.Image(city.State.Minute),
            FreeOutflow = city.FreeRivalOutflow(),
            Availability = "EstimatedFromPriceAndHours", NativeRivalCheckout = "Unsupported",
            ExternalFoodSpentUnits = Money.TotalUnits(state.Residents.Select(m => m.Budget?.ExternalFoodSpent ?? m.LegacyExternalFoodSpent)).ToString(CultureInfo.InvariantCulture) };
    }
    public sealed class RivalMenu
    {
        public string BusinessId { get; set; } = "";
        public string PlaceId { get; set; } = "";
        public int ServicePercent { get; set; } = 50;
        public SortedDictionary<string, int> PricesCents { get; set; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
        public List<RivalMenuHours> Hours { get; set; } = new List<RivalMenuHours>();
    }
    public sealed class RivalMenuHours
    {
        public int Day { get; set; }
        public int From { get; set; }
        public int To { get; set; }
    }
    public sealed class RivalMenuList
    {
        public double Minute { get; set; }
        public int Listed { get; set; }
        public int Unread { get; set; }
        public List<RivalMenu> RivalMenus { get; set; } = new List<RivalMenu>();
    }
    public sealed partial class FoodCommerce
    {
        internal RivalMenuList RivalMenus()
        {
            var list = new RivalMenuList { Minute = city.State.Minute };
            if (!(market is IRivalFoodMarket rivals)) return list;
            foreach (var scope in rivals.RivalScopes.ToArray())
            {
                if (scope == null) continue;
                list.Listed++;
                var seen = ObserveRival(scope.BusinessId);
                if (!RivalFoodTerms.Eligible(seen)) { list.Unread++; continue; }
                var menu = new RivalMenu { BusinessId = seen!.Id, PlaceId = seen.PlaceId, ServicePercent = seen.CustomerServicePercent ?? 50 };
                foreach (var offer in seen.Offers) menu.PricesCents[offer.ProductId] = (int)offer.Price.ApproximateCents();
                foreach (var hours in seen.Hours) menu.Hours.Add(new RivalMenuHours { Day = hours.Day, From = hours.FromMinute, To = hours.ToMinute });
                list.RivalMenus.Add(menu);
            }
            return list;
        }
        internal string RivalLoadImage() => rivalLoad.Image(city.State.Minute);
        internal string ReconstructedRivalLoadImage() => RivalServiceLoad.Reconstruct(state.Residents, city.State.Minute).Image(city.State.Minute);
    }
    public sealed partial class CitySimulator
    {
        public object? DumpRivalFood() => food?.RivalDiagnostics();
        public RivalMenuList? DumpRivalMenus() => food?.RivalMenus();
        internal string? RivalLoadImage() => food?.RivalLoadImage();
        internal string? ReconstructedRivalLoadImage() => food?.ReconstructedRivalLoadImage();
    }
}
