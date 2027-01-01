using System;
using System.Collections.Generic;
using System.Linq;

namespace PersistentCity.Core
{
    public enum FloorStage { Shopping, Served, LeftQueue, Released }

    public interface IFloorVisit
    {
        FloorStage Stage { get; }
        IPurchaseNative Checkout { get; }
        Money OwnPaid { get; }
    }

    public interface IShopFloor
    {
        IFloorVisit? Receive(PurchaseRequest request, Func<ShopGuest> guest);
    }

    public enum FoodFloorStage { None, Waiting, Served, LeftQueue }

    public interface IFoodFloor
    {
        void Seat(ResidentMeal meal, Func<(ShopGuest Guest, FoodMealTicket? Ticket)> guest);
        FoodFloorStage Stage(ResidentMeal meal);
        FoodMealTicket? Ticket(ResidentMeal meal);
        void Release(ResidentMeal meal);
    }

    public sealed class FloorCheckout : IPurchaseNative
    {
        private readonly Action<int> sold;
        public FloorCheckout(PurchaseFamily family, IReadOnlyList<PurchaseLine> asked, IReadOnlyList<PurchaseLine> paid, Action<int> sold)
        { Family = family; Paid = paid; Basket = paid.Count > 0 ? paid : asked; this.sold = sold; }
        public PurchaseFamily Family { get; }
        public IReadOnlyList<PurchaseLine> Basket { get; }
        public IReadOnlyList<PurchaseLine> Paid { get; }
        public int ServedThisHour => 0;
        public int CapacityThisHour => int.MaxValue;
        public int? NativeHourlyCount => null;
        public PurchaseNativeOutcome Sell(IReadOnlyList<PurchaseLine> lines) => PurchaseNativeOutcome.Processed(Paid);
        public void Undo() { }
        public void Commit() => sold(PurchaseContract.Guests(Paid));

        public static IReadOnlyList<PurchaseLine> Took(IReadOnlyList<PurchaseLine> asked, IEnumerable<(string Item, Money Price)> paid)
        {
            var open = asked.ToList();
            var took = new List<PurchaseLine>();
            foreach (var (item, price) in paid)
            {
                int at = open.FindIndex(line => line.ItemId == item && price <= line.Price);
                if (at < 0 || price <= Money.Zero) continue;
                open.RemoveAt(at); took.Add(new PurchaseLine(item, price, true));
            }
            return took;
        }

        public static IReadOnlyList<IReadOnlyList<PurchaseLine>> People(IReadOnlyList<PurchaseLine> basket, string? entry)
        {
            var people = new List<List<PurchaseLine>>();
            foreach (var line in basket)
            {
                if (people.Count == 0 || entry != null && line.Mandatory && line.ItemId == entry && people[people.Count - 1].Any(l => l.ItemId == entry)) people.Add(new List<PurchaseLine>());
                people[people.Count - 1].Add(line);
            }
            return people;
        }
    }

    public sealed partial class CitySimulator
    {
        private sealed class ShopFloorVisit
        {
            internal ShopFloorVisit(CitizenState person, VisitRecord record, double until, List<Errand> errands, Basket basket, IFloorVisit body)
            { Person = person; Record = record; Until = until; Errands = errands; Basket = basket; Body = body; }
            internal readonly CitizenState Person;
            internal readonly VisitRecord Record;
            internal readonly double Until;
            internal readonly List<Errand> Errands;
            internal readonly Basket Basket;
            internal readonly IFloorVisit Body;
        }

        private readonly List<ShopFloorVisit> floorVisits = new List<ShopFloorVisit>();
        internal int FloorVisits => floorVisits.Count;

        private bool floorResumed;
        private void ResumeShopFloor()
        {
            floorResumed = true;
            var waiting = State.FloorShoppers.ToArray();
            State.FloorShoppers.Clear();
            if (purchases == null || !ShoppingActive) return;
            foreach (string id in waiting)
            {
                var person = FindCitizen(id);
                if (person == null || person.Phase != CitizenPhase.AtPlace || person.RecentVisits.Count == 0) continue;
                var visit = person.RecentVisits[person.RecentVisits.Count - 1];
                if (visit.PlaceId == person.PlaceId) CommitShopping(person, visit);
            }
        }

        private void SettleShopFloor()
        {
            for (int i = floorVisits.Count - 1; i >= 0; i--)
            {
                var visit = floorVisits[i];
                if (visit.Body.Stage == FloorStage.Shopping || pending != null && ReferenceEquals(pending.Item.Citizen, visit.Person)) continue;
                floorVisits.RemoveAt(i); State.FloorShoppers.Remove(visit.Person.Identity.Id);
                var wallet = visit.Person.Wallet;
                if (purchases == null || wallet == null || !ReferenceEquals(FindCitizen(visit.Person.Identity.Id), visit.Person)) continue;
                bool bought = Buy(visit.Person, wallet, visit.Basket.View, visit.Basket, visit.Body, out var sold, out bool full);
                CloseShopping(visit.Person, visit.Record, visit.Until, visit.Errands, true, bought, full, sold, Money.Sum(sold.Select(l => l.Price)));
            }
        }

        private static bool Entrance(string item) => item.EndsWith("ticket", StringComparison.Ordinal) || item.EndsWith("covercharge", StringComparison.Ordinal)
            || item.EndsWith("fee", StringComparison.Ordinal) && !item.EndsWith("coffee", StringComparison.Ordinal);

        private ShopGuest Guest(CitizenState person, Place here, bool regular, IEnumerable<PurchaseLine> basket, double ratio, int competitors)
        {
            string product = ""; var dearest = Money.Zero;
            foreach (var line in basket) if (line.Price > dearest && !Entrance(line.ItemId)) { dearest = line.Price; product = line.ItemId; }
            return new ShopGuest(person.Identity, DayPlanner.PlanDay(State.Minute), State.Seed)
            {
                Traits = person.Traits, Regular = regular, Loves = regular, Tourist = CitySpending.Tourist(person), Product = product, PriceRatio = ratio, Competitors = competitors,
                HomeMetres = person.IsVisitor || !places.TryGetValue(person.HomeId, out var home) ? 0 : Position.Distance(home.Position, here.Position),
            };
        }

        private readonly Dictionary<string, List<Place>> placesByBusinessType = new Dictionary<string, List<Place>>(StringComparer.Ordinal);
        private long businessTypeIndexRevision = long.MinValue;
        internal const double CompetitorMetres = 1000;

        private void EnsureBusinessTypeIndex()
        {
            long current = BusinessTypeRefresh.Revision;
            if (current == businessTypeIndexRevision) return;
            foreach (var list in placesByBusinessType.Values) list.Clear();
            var all = State.Places;
            for (int i = 0; i < all.Count; i++)
            {
                var place = all[i];
                if (string.IsNullOrEmpty(place.BusinessType)) continue;
                if (!placesByBusinessType.TryGetValue(place.BusinessType, out var sameType))
                    placesByBusinessType.Add(place.BusinessType, sameType = new List<Place>());
                sameType.Add(place);
            }
            businessTypeIndexRevision = current;
        }

        internal int CompetitorsNear(Place here, Func<Place, bool> own)
        {
            IReadOnlyList<Place> candidates;
            if (string.IsNullOrEmpty(here.BusinessType)) candidates = State.Places;
            else
            {
                EnsureBusinessTypeIndex();
                if (!placesByBusinessType.TryGetValue(here.BusinessType, out var typed) || typed.Count == 0) return 0;
                candidates = typed;
            }
            int count = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                var place = candidates[i];
                if (place.BusinessType == here.BusinessType && place.Id != here.Id && Position.Distance(place.Position, here.Position) <= CompetitorMetres && !own(place)) count++;
            }
            return count;
        }

        internal ShopGuest FoodGuest(CitizenState person, Place here, bool regular, string product, Money price, double ratio, int competitors)
            => Guest(person, here, regular, new[] { new PurchaseLine(product, price, false) }, ratio, competitors);
    }
}
