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

        private sealed class Errand
        {
            internal Errand(ShopView view, NeedState? need) { View = view; Need = need; }
            internal readonly ShopView View;
            internal readonly NeedState? Need;
            internal readonly HashSet<string> Items = new HashSet<string>(StringComparer.Ordinal);
        }

        private List<Errand> Errands(CitizenState live, IReadOnlyList<ShopView> store, double level, int day, Holiday? holiday)
        {
            var errands = new List<Errand>(store.Count);
            foreach (var view in store)
            {
                var profile = view.Profile;
                if (view.Department && !GrandShops.BuysInDepartments(profile, live.Identity.Id, State.Seed)) continue;
                if (live.IsVisitor)
                {
                    if (ShoppingRules.VisitorWants(profile, live, level, NeedPlanningNow()!.Shops!.DemandGain(profile.Type), day, State.Seed, view.Department ? 1 : ShoppingRules.PassingVisitorGain, holiday)) errands.Add(new Errand(view, null));
                    continue;
                }
                var need = live.Needs?.Find(profile.Type);
                if (need != null && (store.Count == 1 || !view.Department ? ShoppingTrips.SoonDue(need, day) : GrandShops.Ready(profile, need, day))) errands.Add(new Errand(view, need));
                else if (holiday != null && HolidayRules.Wants(holiday, profile, live, level, day, State.Seed)) errands.Add(new Errand(view, null));
            }
            return errands;
        }

        private void CommitShopping(CitizenState live, VisitRecord visit)
        {
            if (IsStoreManager(live) && StoreManagers.ActiveErrandKind(live, State.Seed, places, State.Minute) != StoreManagerErrandKind.None)
            {
                string type = places.TryGetValue(visit.PlaceId, out var place) ? place.BusinessType : "";
                ShoppingObserver?.Invoke(new ShoppingVisit(live.Identity.Id, visit.PlaceId, type, (long)State.Minute, false, true, 1, Money.Zero));
                return;
            }
            var wallet = live.Wallet;
            int day = DayPlanner.PlanDay(State.Minute);
            if (wallet == null || day < 0) return;
            double level = ShoppingTrips.Level(live);
            var errands = Errands(live, NeedPlanningNow()!.Shops!.Store(visit.PlaceId), level, day, Holidays?.On(day));
            if (errands.Count == 0) return;
            var view = errands[0].View;
            Money paid; bool bought, full = false;
            IReadOnlyList<PurchaseLine> sold = Array.Empty<PurchaseLine>();
            var market = purchases;
            bool served = view.Served && market != null && market.Serves(visit.PlaceId);
            if (served)
            {
                var basket = Fill(live, wallet, errands, level, day);
                if (basket != null && market is IShopFloor floor && floor.Receive(Request(live, basket.View, basket, HouseholdFinance.SpendingLimit(wallet) + Helped(wallet, basket)), () => ShoppingGuest(live, basket.View, basket)) is IFloorVisit body)
                { floorVisits.Add(new ShopFloorVisit(live, visit, live.ActivityUntilMinute, errands, basket, body)); State.FloorShoppers.Add(live.Identity.Id); return; }
                bought = Buy(live, wallet, view, basket, null, out sold, out full);
                paid = Money.Sum(sold.Select(l => l.Price));
            }
            else bought = BuyElsewhere(live, wallet, view, level, day, out paid);
            CloseShopping(live, visit, live.ActivityUntilMinute, errands, served, bought, full, sold, paid);
        }

        private void CloseShopping(CitizenState live, VisitRecord visit, double until, List<Errand> errands, bool served, bool bought, bool full, IReadOnlyList<PurchaseLine> sold, Money paid)
        {
            int day = DayPlanner.PlanDay(State.Minute);
            var got = new bool[errands.Count];
            for (int i = 0; i < errands.Count; i++)
            {
                var own = errands.Count == 1 ? sold : sold.Where(l => errands[i].Items.Contains(l.ItemId)).ToArray();
                got[i] = bought && (errands.Count == 1 || own.Count > 0);
                if (got[i] && served) State.RivalMoves.Sold(visit.PlaceId, errands[i].View.Profile.Type); else if (got[i]) State.RivalMoves.Kept(visit.PlaceId);
                ShoppingObserver?.Invoke(new ShoppingVisit(live.Identity.Id, visit.PlaceId, errands[i].View.Profile.Type, (long)State.Minute, served, got[i], served ? own.Count : got[i] ? 1 : 0,
                    errands.Count == 1 ? paid : Money.Sum(own.Select(l => l.Price))));
            }
            bool here = live.Phase == CitizenPhase.AtPlace && live.PlaceId == visit.PlaceId && live.ActivityUntilMinute == until;
            if (full && here && ShoppingTrips.GoElsewhere(live, errands[0].View.Profile, NeedPlanningNow()!.Shops!, places[visit.PlaceId], errands[0].Need?.LastVenue ?? "", State.Minute + 1, State.Seed))
            {
                foreach (var errand in errands) if (errand.Need != null) errand.Need.LastVenue = "";
                return;
            }
            bool missed = false;
            for (int i = 0; i < errands.Count; i++)
            {
                var need = errands[i].Need; var view = errands[i].View;
                if (need == null) continue;
                if (got[i])
                {
                    NeedModel.Satisfy(live, need, view.Profile.Need, visit.PlaceId, day, State.Seed);
                    double gain = view.DemandGain;
                    if (view.Extras.Count > 0 && given.Count > 0)
                        gain += FreeExtras.DemandGain * Math.Max(0, FreeExtras.Appeal(given, view.Luxury, live.Identity, live.Traits, ShoppingTrips.Level(live), State.Seed));
                    if (gain > 0)
                        need.NextDueDay = day + Math.Max(1, (int)Math.Round((need.NextDueDay - day) / (1 + gain)));
                    continue;
                }
                need.LastVenue = ""; missed = true;
                if (errands.Count == 1 || NeedModel.Due(need, day)) NeedModel.Defer(need, view.Profile.Need, day);
            }
            if (missed && !bought) DayPlanExecutor.Mark(live, visit.Activity, until, PlanItemState.Missed, PlanMissCause.Refused);
        }

        private sealed class Basket
        {
            internal Basket(ShopView view, IReadOnlyList<PurchaseLine> lines, Money others) { View = view; Lines = lines; Others = others; Total = Money.Sum(lines.Select(l => l.Price)); }
            internal readonly ShopView View;
            internal readonly IReadOnlyList<PurchaseLine> Lines;
            internal readonly Money Others, Total;
        }

        private Basket? Fill(CitizenState live, ResidentBudget wallet, List<Errand> errands, double level, int day)
        {
            var limit = HouseholdFinance.SpendingLimit(wallet);
            var holiday = Holidays?.On(day);
            var lines = new List<PurchaseLine>();
            Money others = Money.Zero, spent = Money.Zero;
            ShopView? first = null;
            foreach (var errand in errands)
            {
                var view = errand.View;
                var savings = limit == Money.Zero ? Money.Zero : Money.FromCents((long)wallet.BaseIncomeCents * Math.Max(view.Profile.SavingDays, holiday?.SavingDays ?? 0));
                var ceiling = limit + savings;
                if (ceiling <= spent && errands.Count > 1) continue;
                var offers = view.Department ? ((IGrandShops)purchases!).Department(view.Place.Id, view.Profile.Type) : ((IShopOffers)purchases!).Offers(view.Place.Id);
                var basket = ShoppingRules.PartyBasket(view.Profile, offers, live.Identity.Id, level, CitySpending.Tourist(live), ceiling - spent, day, State.Seed, out var company, holiday, view.PriceEase, view.HelpNow);
                others += company;
                var taken = lines.Count == 0 ? null : new HashSet<string>(lines.Select(l => l.ItemId), StringComparer.Ordinal);
                foreach (var line in basket)
                {
                    if (taken != null && taken.Contains(line.ItemId)) continue;
                    lines.Add(new PurchaseLine(line.ItemId, line.Price, line.Mandatory && (first == null || ReferenceEquals(first, view))));
                    errand.Items.Add(line.ItemId); spent += line.Price; first ??= view;
                }
            }
            return first == null ? null : new Basket(first, lines, others);
        }

        private static Money Helped(ResidentBudget wallet, Basket basket) => basket.Others + Money.Max(Money.Zero, basket.Total - basket.Others - HouseholdFinance.SpendingLimit(wallet));

        private PurchaseRequest Request(CitizenState live, ShopView view, Basket basket, Money ceiling)
            => new PurchaseRequest(live.Identity.Id, view.Place.Id, PurchaseIntention.Need(view.Profile.Type), ceiling, (long)Math.Floor(State.Minute), basket.Lines,
                ShopQueues.Patience(live, Regular(live, view), view.Profile.VisitMinutes)) { Adult = live.Identity.Age >= FreeExtras.AdultAge };

        private static bool Regular(CitizenState live, ShopView view) => live.Needs?.Find(view.Profile.Type)?.LastVenue == view.Place.Id;

        private ShopGuest ShoppingGuest(CitizenState live, ShopView view, Basket basket)
        {
            var guest = Guest(live, view.Place, Regular(live, view), basket.Lines, view.Ratio, CompetitorsNear(view.Place, place => purchases!.Serves(place.Id)));
            guest.WideRange = view.Range >= view.Profile.FullRange * 2; guest.NarrowRange = view.Range * 2 <= view.Profile.FullRange;
            return guest;
        }

        private IReadOnlyList<FreeExtra> given = Array.Empty<FreeExtra>();

        private bool Buy(CitizenState live, ResidentBudget wallet, ShopView view, Basket? basket, IFloorVisit? body, out IReadOnlyList<PurchaseLine> sold, out bool full)
        {
            sold = Array.Empty<PurchaseLine>(); full = false; given = Array.Empty<FreeExtra>();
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
            Money own = total - basket.Others, mine = body != null && spent > Money.Zero ? body.OwnPaid : Money.Min(spent, own);
            HouseholdFinance.HandBack(wallet, added - Money.Min(basket.Others, spent - mine) - Money.Max(Money.Zero, mine - (total - added)));
            if (result == null) return false;
            LastPurchase = result;
            RecordPurchase(live, result, view.Place.Id);
            if (result.IsBought) { PurchasesBought++; sold = result.Lines; if (view.Extras.Count > 0 && market is IGrandShops grand) given = grand.GivenOut; return true; }
            PurchasesRefused++;
            full = result.Refusal == PurchaseRefusal.VenueFull;
            if (result.Refusal == PurchaseRefusal.Uncertain) { PurchaseFault = result.Key + ": " + result.Reason; purchases = null; }
            return false;
        }

        private bool BuyElsewhere(CitizenState live, ResidentBudget wallet, ShopView view, double level, int day, out Money paid)
        {
            paid = Money.Min(Money.FromCents((long)Math.Round(view.Ratio * ShoppingRules.TypicalSpend(view.Profile, live.Identity.Id, level, day, State.Seed).Units / Money.FromCents(1).Units)), HouseholdFinance.SpendingLimit(wallet));
            bool bought = OrdinaryExchanges.TryPay(wallet, State.Economy, view.Profile.Kind == PlaceKind.Leisure ? OrdinaryVisitClass.Leisure : OrdinaryVisitClass.Retail, paid, State.Minute);
            if (!bought) paid = Money.Zero;
            return bought;
        }
    }
}
