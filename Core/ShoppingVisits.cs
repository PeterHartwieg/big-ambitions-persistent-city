using System;
using System.Collections.Generic;
using System.Linq;

namespace PersistentCity.Core
{
    public readonly struct ShoppingVisit
    {
        public ShoppingVisit(string personId, string venueId, string type, long minute, bool served, bool bought, int items, Money paid)
        { PersonId = personId; VenueId = venueId; Type = type; Minute = minute; Served = served; Bought = bought; Items = items; Paid = paid; }
        public string PersonId { get; }
        public string VenueId { get; }
        public string Type { get; }
        public long Minute { get; }
        public bool Served { get; }
        public bool Bought { get; }
        public int Items { get; }
        public Money Paid { get; }
    }

    public sealed partial class CitySimulator
    {
        private bool shopping;
        internal bool ShoppingActive => shopping && (purchases == null || purchases is IShopOffers);
        public Action<ShoppingVisit>? ShoppingObserver { get; set; }

        public void AttachShoppingRules(bool enabled = true) { shopping = enabled; planning = null; essentials = null; }

        private double WakeToPlan(CitizenState person, double next, double now)
        {
            if (!ShoppingActive || person.Activity != Activity.Home || person.PlaceId != person.HomeId) return next;
            bool tourist = CitySpending.Tourist(person);
            bool commuter = person.IsVisitor && !tourist;
            if (commuter && Holidays == null) return next;
            int from = Math.Max(DayPlanner.PlanDay(now), person.Plan == null ? 0 : person.Plan.Day + 1);
            for (int day = from; day <= from + 9; day++)
            {
                double wake = day * 1440.0 + DayPlanner.DayBoundaryMinute + 1 + RoutineKeys.EmploymentTimeFor(person) % 240;
                if (wake >= next) return next;
                if (wake > now && (commuter ? DayPlanner.HolidayTrip(person, RoutineKeys.For(person, State.Seed), day, places) : !tourist || VisitorSchedules.VisitsOn(person, State.Seed, day))) return wake;
            }
            return next;
        }

        internal bool CooksOwnGroceries(CitizenState person)
        {
            if (!ShoppingActive || person.IsVisitor) return false;
            var need = person.Needs?.Find(ShoppingRules.Supermarket);
            return need != null && need.LastVenue.Length != 0 && need.Deferrals == 0 && need.NextDueDay >= (int)(State.Minute / 1440);
        }

        private void CommitShopping(CitizenState live, VisitRecord visit)
        {
            var wallet = live.Wallet;
            int day = DayPlanner.PlanDay(State.Minute);
            var view = NeedPlanningNow()!.Shops!.Find(visit.PlaceId);
            if (wallet == null || day < 0 || view == null) return;
            var profile = view.Profile;
            double level = ShoppingTrips.Level(live);
            var holiday = Holidays?.On(day);
            NeedState? need = null;
            if (live.IsVisitor)
            {
                if (!ShoppingRules.VisitorWants(profile, live, level, NeedPlanningNow()!.Shops!.DemandGain(profile.Type), day, State.Seed, ShoppingRules.PassingVisitorGain, holiday)) return;
            }
            else
            {
                need = live.Needs?.Find(profile.Type);
                if (need == null || !ShoppingTrips.SoonDue(need, day))
                {
                    if (holiday == null || !HolidayRules.Wants(holiday, profile, live, level, day, State.Seed)) return;
                    need = null;
                }
            }
            Money paid; int items; bool bought, full = false;
            var market = purchases;
            bool served = view.Served && market != null && market.Serves(visit.PlaceId);
            if (served)
            {
                var basket = Fill(live, wallet, view, level, day);
                if (basket != null && market is IShopFloor floor && floor.Receive(Request(live, view, basket, HouseholdFinance.SpendingLimit(wallet) + Helped(wallet, basket)), () => ShoppingGuest(live, view, basket)) is IFloorVisit body)
                { floorVisits.Add(new ShopFloorVisit(live, visit, live.ActivityUntilMinute, view, need, basket, body)); return; }
                bought = Buy(live, wallet, view, basket, null, out paid, out items, out full);
            }
            else bought = BuyElsewhere(live, wallet, view, level, day, out paid, out items);
            CloseShopping(live, visit, live.ActivityUntilMinute, view, need, served, bought, full, items, paid);
        }

        private void CloseShopping(CitizenState live, VisitRecord visit, double until, ShopView view, NeedState? need, bool served, bool bought, bool full, int items, Money paid)
        {
            var profile = view.Profile;
            int day = DayPlanner.PlanDay(State.Minute);
            ShoppingObserver?.Invoke(new ShoppingVisit(live.Identity.Id, visit.PlaceId, profile.Type, (long)State.Minute, served, bought, items, paid));
            bool here = live.Phase == CitizenPhase.AtPlace && live.PlaceId == visit.PlaceId && live.ActivityUntilMinute == until;
            if (full && here && ShoppingTrips.GoElsewhere(live, profile, NeedPlanningNow()!.Shops!, places[visit.PlaceId], need?.LastVenue ?? "", State.Minute + 1, State.Seed))
            {
                if (need != null) need.LastVenue = "";
                return;
            }
            if (need == null) return;
            if (bought)
            {
                NeedModel.Satisfy(live, need, profile.Need, visit.PlaceId, day, State.Seed);
                if (view.DemandGain > 0)
                    need.NextDueDay = day + Math.Max(1, (int)Math.Round((need.NextDueDay - day) / (1 + view.DemandGain)));
                return;
            }
            need.LastVenue = "";
            NeedModel.Defer(need, profile.Need, day);
            DayPlanExecutor.Mark(live, visit.Activity, until, PlanItemState.Missed, PlanMissCause.Refused);
        }

        private sealed class Basket
        {
            internal Basket(IReadOnlyList<PurchaseLine> lines, Money others) { Lines = lines; Others = others; Total = Money.Sum(lines.Select(l => l.Price)); }
            internal readonly IReadOnlyList<PurchaseLine> Lines;
            internal readonly Money Others, Total;
        }

        private Basket? Fill(CitizenState live, ResidentBudget wallet, ShopView view, double level, int day)
        {
            var limit = HouseholdFinance.SpendingLimit(wallet);
            var holiday = Holidays?.On(day);
            var savings = limit == Money.Zero ? Money.Zero : Money.FromCents((long)wallet.BaseIncomeCents * Math.Max(view.Profile.SavingDays, holiday?.SavingDays ?? 0));
            var lines = ShoppingRules.PartyBasket(view.Profile, ((IShopOffers)purchases!).Offers(view.Place.Id), live.Identity.Id, level, CitySpending.Tourist(live), limit + savings, day, State.Seed, out var others, holiday);
            return lines.Count == 0 ? null : new Basket(lines, others);
        }

        private static Money Helped(ResidentBudget wallet, Basket basket) => basket.Others + Money.Max(Money.Zero, basket.Total - basket.Others - HouseholdFinance.SpendingLimit(wallet));

        private PurchaseRequest Request(CitizenState live, ShopView view, Basket basket, Money ceiling)
            => new PurchaseRequest(live.Identity.Id, view.Place.Id, PurchaseIntention.Need(view.Profile.Type), ceiling, (long)Math.Floor(State.Minute), basket.Lines,
                ShopQueues.Patience(live, Regular(live, view), view.Profile.VisitMinutes));

        private static bool Regular(CitizenState live, ShopView view) => live.Needs?.Find(view.Profile.Type)?.LastVenue == view.Place.Id;

        private ShopGuest ShoppingGuest(CitizenState live, ShopView view, Basket basket)
        {
            var guest = Guest(live, view.Place, Regular(live, view), basket.Lines, view.Ratio, CompetitorsNear(view.Place, place => purchases!.Serves(place.Id)));
            guest.WideRange = view.Range >= view.Profile.FullRange * 2; guest.NarrowRange = view.Range * 2 <= view.Profile.FullRange;
            return guest;
        }

        private bool Buy(CitizenState live, ResidentBudget wallet, ShopView view, Basket? basket, IFloorVisit? body, out Money paid, out int items, out bool full)
        {
            paid = Money.Zero; items = 0; full = false;
            var market = purchases!;
            if (basket == null) { PurchasesRefused++; return false; }
            var total = basket.Total;
            var added = Helped(wallet, basket);
            var request = Request(live, view, basket, HouseholdFinance.SpendingLimit(wallet) + added);
            HouseholdFinance.ChipIn(wallet, added);
            PurchaseResult? result = null;
            market.Guarded(() =>
            {
                if (body != null && body.Stage == FloorStage.LeftQueue)
                { result = PurchaseResultFor(request, PurchaseRefusal.VenueFull, "The queue was too long"); return; }
                if (body != null && body.Stage == FloorStage.Served)
                { result = PurchaseContract.Run(request, wallet, market.Receipts, body.Checkout); return; }
                var native = market.Open(request, out var refusal, out var reason);
                result = native == null ? PurchaseResultFor(request, refusal, reason) : PurchaseContract.Run(request, wallet, market.Receipts, native);
                if (native != null) Calibrate(view.Place.Id, request.Minute / 60, native.NativeHourlyCount, result.IsBought);
            });
            var spent = result != null && result.IsBought ? result.Total : Money.Zero;
            HouseholdFinance.HandBack(wallet, added - Money.Max(Money.Zero, spent - (total - added)));
            if (result == null) return false;
            LastPurchase = result;
            RecordPurchase(live, result, view.Place.Id);
            if (result.IsBought) { PurchasesBought++; paid = result.Total; items = result.Lines.Count; return true; }
            PurchasesRefused++;
            full = result.Refusal == PurchaseRefusal.VenueFull;
            if (result.Refusal == PurchaseRefusal.Uncertain) { PurchaseFault = result.Key + ": " + result.Reason; purchases = null; }
            return false;
        }

        private bool BuyElsewhere(CitizenState live, ResidentBudget wallet, ShopView view, double level, int day, out Money paid, out int items)
        {
            items = 0;
            paid = Money.Min(ShoppingRules.TypicalSpend(view.Profile, live.Identity.Id, level, day, State.Seed), HouseholdFinance.SpendingLimit(wallet));
            bool bought = OrdinaryExchanges.TryPay(wallet, State.Economy, view.Profile.Kind == PlaceKind.Leisure ? OrdinaryVisitClass.Leisure : OrdinaryVisitClass.Retail, paid, State.Minute);
            if (!bought) paid = Money.Zero; else items = 1;
            return bought;
        }
    }
}
