using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PersistentCity.Core
{
    public interface IWalkingQuoteValidity
    {
        bool IsWalkingQuoteValid(Place from, Place to, Route route, TravelPreferences preferences);
    }

    public interface IWalkingQuoteRevision
    {
        long WalkingQuoteRevision { get; }
    }

    public interface IWalkingQuoteOperation
    {
        void BeginWalkingQuote();
        void EndWalkingQuote();
    }

    public static class FoodRepresentation
    {
        public static string ConsumerId(string anchorId, int slot) => slot == 0 ? anchorId
            : "consumer:" + Uri.EscapeDataString(anchorId) + ":" + slot.ToString(CultureInfo.InvariantCulture);
    }

    public sealed class FoodRoutineStop
    {
        public string AnchorId { get; set; } = "";
        public string PlaceId { get; set; } = "";
        public Activity Activity { get; set; }
        public double CapturedAt { get; set; }
        public double DepartureAt { get; set; }
    }

    public sealed class MealExcursion
    {
        public string OriginId { get; set; } = "";
        public string DestinationId { get; set; } = "";
        public Activity OriginActivity { get; set; }
        public Position OriginPosition { get; set; }
        public Position DestinationPosition { get; set; }
        public double DepartedAt { get; set; }
        public double ArrivesAt { get; set; }
        public double AdmissionAt { get; set; }
        public double SharedDepartureAt { get; set; }
        public double ReturnStartsAt { get; set; }
        public double ReturnsAt { get; set; }
        public int MaximumQueueMinutes { get; set; }
        public string ReturnGeometry { get; set; } = "";
        public bool Returning { get; set; }
        internal FoodMoneyCounters? counters;
        private bool unresolved;
        public bool Unresolved { get => unresolved; set { var c = counters; if (c == null) unresolved = value; else { bool old = unresolved; unresolved = value; c.Unresolve(old, value); } } }
        public string UnresolvedReason { get; set; } = "";
    }

    public sealed partial class FoodCommerce
    {
        private readonly Dictionary<string, FoodRoutineStop> routineStops = new Dictionary<string, FoodRoutineStop>(StringComparer.Ordinal);
        private readonly Dictionary<(string From, string To), Route> walkingQuotes = new Dictionary<(string From, string To), Route>();
        private readonly Queue<(string From, string To)> walkingQuoteOrder = new Queue<(string From, string To)>();
        private const int WalkingQuoteLimit = 512;
        private const int LocalFoodCandidates = 8;

        private FoodBusiness? ReadBusiness(string businessId, double now)
            => market is ILocalFoodMarket local ? local.ReadBusiness(businessId, now)
                : market.Read(now).SingleOrDefault(b => b.Id == businessId);

        private List<FoodBusiness> ReadLocalBusinesses(Place origin, double now, double tolerance)
        {
            var offers = market is ILocalFoodMarket local
                ? local.ReadLocal(origin, now, tolerance, LocalFoodCandidates) : market.Read(now);
            var eligible = offers.Where(b => state.Shops.Any(s => s.PlaceId == b.PlaceId && s.BusinessId == b.Id)).ToList();
            if (eligible.Count <= LocalFoodCandidates) return eligible;
            return eligible.Where(b => Position.Distance(origin.Position, city.FindPlace(b.PlaceId).Position) <= tolerance)
                .OrderBy(b => Position.Distance(origin.Position, city.FindPlace(b.PlaceId).Position))
                .ThenBy(b => b.Id, StringComparer.Ordinal).Take(LocalFoodCandidates).ToList();
        }

        private int representation = 1;

        private void InitializeRepresentation() => InitializePersons();

        private void InitializePersons()
        {
            representation = 1;
            var city = this.city.State;
            if (state.RepresentationFactor < 1 || state.RepresentationFactor > 3)
                throw new InvalidOperationException("Representation factor must be fixed between one and three at city initialization.");
            if (state.RoutineStops.Count != 0) throw new InvalidOperationException("A city has no represented routine stops.");
            if (records.Count != 0 && state.RepresentationFactor != 1) throw new InvalidOperationException("A saved roster has one own record per person.");
            if (records.Count == 0 && city.Visitors.Count == 0
                && VisitorSchedules.Create(city, VisitorSchedules.FreshVisitors(city.Citizens.Count, state.RepresentationFactor)).Count != 0)
            { this.city.ScheduleVisitors(); this.city.SpreadQueued(city.VisitorRoutines); }
            state.RepresentationFactor = 1;
            var persons = new HashSet<string>(StringComparer.Ordinal);
            foreach (var person in city.Citizens)
                if (!persons.Add(person.Identity.Id)) throw new InvalidOperationException("Duplicate person " + person.Identity.Id + ".");
            foreach (var visitor in city.Visitors)
                if (!persons.Add(visitor.Id)) throw new InvalidOperationException("Duplicate person " + visitor.Id + ".");
            foreach (var meal in records.Values)
            {
                if (!persons.Contains(meal.ResidentId) || meal.AnchorId != meal.ResidentId || meal.Slot != 0 || meal.Excursion != null)
                    throw new InvalidOperationException("Saved meal record is not its own person's: " + meal.ResidentId + ".");
                meal.AssignHost(meal.ResidentId, 0);
            }
            foreach (var person in city.Citizens) if (!records.ContainsKey(person.Identity.Id)) Enrol(person);
            foreach (var routine in city.VisitorRoutines) if (!records.ContainsKey(routine.Identity.Id)) Enrol(routine);
        }

        private void CaptureRoutineStop(CitizenState person)
        {
            if (representation == 1 || person.MealOuting != null || person.Phase != CitizenPhase.AtPlace
                || person.Activity == Activity.Shop) return;
            double end = Math.Min(person.NextEventMinute, person.ActivityUntilMinute);
            if (end <= city.State.Minute) return;
            if (!routineStops.TryGetValue(person.Identity.Id, out var stop))
            {
                stop = new FoodRoutineStop { AnchorId = person.Identity.Id };
                routineStops.Add(stop.AnchorId, stop); state.RoutineStops.Add(stop);
            }
            if (stop.PlaceId == person.PlaceId && stop.DepartureAt == end && stop.Activity == person.Activity) return;
            stop.PlaceId = person.PlaceId; stop.Activity = person.Activity;
            stop.CapturedAt = city.State.Minute; stop.DepartureAt = end;
        }

        private bool SharedStopAvailable(CitizenState person, FoodRoutineStop stop)
        {
            if (city.State.Minute >= stop.DepartureAt) return false;
            if (person.MealOuting != null)
                return person.MealOuting.OriginId == stop.PlaceId && person.MealOuting.OriginActivity == stop.Activity;
            return person.Phase == CitizenPhase.AtPlace && person.PlaceId == stop.PlaceId && person.Activity == stop.Activity;
        }

        private void DecideRepresented(ResidentMeal meal, CitizenState person)
        {
            CaptureRoutineStop(person);
            if (meal.NeedsHomeResync && person.MealOuting == null && person.Phase == CitizenPhase.AtPlace
                && person.PlaceId == person.HomeId && person.Activity == Activity.Home)
                meal.NeedsHomeResync = false;
            if (!meal.NeedsHomeResync && routineStops.TryGetValue(person.Identity.Id, out var stop)
                && SharedStopAvailable(person, stop) && stop.DepartureAt - city.State.Minute >= 25)
            { Decide(meal, person); return; }
            meal.DueAt = Math.Min(meal.ExpiresAt, Math.Max(city.State.Minute + 1, city.RoutineRetryMinute(person)));
        }

        private int RepresentedBreak(CitizenState person, FoodRoutineStop stop, MealKind kind)
        {
            int available = FoodRoutinePlanning.BreakMinutes(person.Identity.Id, city.State.Seed, stop.Activity);
            if (kind == MealKind.Legacy || kind == MealKind.Lunch) return available;
            if (CoffeeRuns.Is(kind)) return 20;
            if (kind == MealKind.Breakfast) return Math.Min(45, available);
            return stop.Activity == Activity.Work || stop.Activity == Activity.Study ? available : 90;
        }

        private void ScheduleReturn(ResidentMeal meal)
        {
            var excursion = meal.Excursion!;
            double eating = meal.Status == MealStatus.Paid || meal.Status == MealStatus.Uncertain
                ? MealRhythm.EatingMinutes(meal.Kind) : 0;
            excursion.ReturnStartsAt = Math.Max(city.State.Minute, excursion.ArrivesAt) + eating;
            meal.DueAt = Math.Max(city.State.Minute + .001, excursion.ReturnStartsAt);
        }

        private bool StepExcursion(ResidentMeal meal, CitizenState person)
        {
            var excursion = meal.Excursion;
            if (meal.HostSlot == 0 || excursion == null || Active(meal)) return false;
            double now = city.State.Minute;
            if (excursion.Unresolved)
            {
                meal.DueAt = (Math.Floor(now / 1440) + 1) * 1440;
                return true;
            }
            if (!excursion.Returning)
            {
                if (now < excursion.ReturnStartsAt) { meal.DueAt = excursion.ReturnStartsAt; return true; }
                var origin = city.FindPlace(excursion.OriginId); var shop = city.FindPlace(excursion.DestinationId);
                var preferences = new TravelPreferences { AllowTransit = false, OwnsCar = false,
                    WalkingToleranceMetres = ReturnPreferences(person,meal).WalkingToleranceMetres };
                var back = Position.Distance(origin.Position, excursion.OriginPosition) > .01
                    || Position.Distance(shop.Position, excursion.DestinationPosition) > .01 ? null
                    : WalkingQuote(shop, origin, now, preferences);
                string geometry = back == null ? "" : GeometrySignature(back);
                double minutes = back == null || geometry == excursion.ReturnGeometry
                    ? meal.ReturnMinutes : back.Minutes;
                if (back == null || back.Legs.Any(l => l.Mode != TravelMode.Walk)
                    || now + minutes > meal.Deadline || now + minutes > excursion.SharedDepartureAt)
                {
                    excursion.Unresolved = true;
                    excursion.UnresolvedReason = "Return unavailable or exceeds the saved opportunity";
                    meal.DueAt = (Math.Floor(now / 1440) + 1) * 1440;
                    return true;
                }
                meal.ReturnMinutes = minutes; excursion.ReturnGeometry = geometry;
                excursion.Returning = true; excursion.ReturnsAt = now + minutes;
                meal.DueAt = Math.Max(now + .001, excursion.ReturnsAt);
                return true;
            }
            if (now < excursion.ReturnsAt) { meal.DueAt = excursion.ReturnsAt; return true; }
            CaptureRoutineStop(person);
            bool matching = routineStops.TryGetValue(person.Identity.Id, out var stop)
                && stop.PlaceId == excursion.OriginId && stop.Activity == excursion.OriginActivity
                && stop.DepartureAt == excursion.SharedDepartureAt && SharedStopAvailable(person, stop);
            meal.NeedsHomeResync = !matching;
            meal.Excursion = null;
            meal.DueAt = now + .001;
            return true;
        }

        private static bool WalkLegs(Route route)
        {
            foreach (var l in route.Legs)
                if (l.Mode != TravelMode.Walk || !l.From.IsFinite || !l.To.IsFinite || !Position.Finite(l.Minutes) || l.Minutes < 0) return false;
            return true;
        }

        private static Route CopyWalkingRoute(Route source)
        {
            var copy = new Route(new RouteLegs(source.Legs.Count));
            foreach (var leg in source.Legs) copy.Legs.Add(leg.Frozen ? leg : new RouteLeg {
                From = leg.From, To = leg.To, Minutes = leg.Minutes, Mode = leg.Mode, ServiceId = leg.ServiceId });
            return copy;
        }

        private static string GeometrySignature(Route route)
        {
            var text = TextDigest.Begin();
            foreach (var leg in route.Legs) { Signature(text, leg.From); Signature(text, leg.To); }
            return text.Base64();
        }

        private static void Signature(TextDigest text, Position point) =>
            text.AppendRoundTrip(point.X).Append(',').AppendRoundTrip(point.Y).Append(',').AppendRoundTrip(point.Z).Append(';');

        private Route? WalkingQuote(Place from, Place to, double at, TravelPreferences preferences, FoodDecisionTrace? trace = null)
        {
            if (representation == 1)
            {
                if (trace != null) trace.RouteCalls++;
                return routes.Plan(from, to, at, preferences);
            }
            var validator = representation > 1 ? routes as IWalkingQuoteValidity : null;
            var operation = validator != null ? routes as IWalkingQuoteOperation : null;
            operation?.BeginWalkingQuote();
            try { return SharedWalkingQuote(from, to, at, preferences, validator, trace); }
            finally { operation?.EndWalkingQuote(); }
        }

        private Route? SharedWalkingQuote(Place from, Place to, double at, TravelPreferences preferences,
            IWalkingQuoteValidity? validator, FoodDecisionTrace? trace)
        {
            var key = (from.Id, to.Id);
            if (validator != null && walkingQuotes.TryGetValue(key, out var cached)
                && validator.IsWalkingQuoteValid(from, to, cached, preferences)) return CopyWalkingRoute(cached);
            if (trace != null) trace.RouteCalls++;
            var planned = routes.Plan(from, to, at, preferences);
            if (planned == null || planned.Legs.Count == 0 || planned.Legs.Count > 512
                || !WalkLegs(planned)
                || !Position.Finite(planned.Minutes) || planned.Minutes <= 0 || planned.Minutes > 1440
                || Position.Distance(planned.Legs[0].From, from.Position) > .01
                || Position.Distance(planned.Legs[planned.Legs.Count - 1].To, to.Position) > .01) return null;
            for (int i = 1; i < planned.Legs.Count; i++)
                if (Position.Distance(planned.Legs[i - 1].To, planned.Legs[i].From) > .01) return null;
            if (validator != null)
            {
                if (!validator.IsWalkingQuoteValid(from, to, planned, preferences)) return null;
                if (!walkingQuotes.ContainsKey(key))
                {
                    if (walkingQuotes.Count >= WalkingQuoteLimit) walkingQuotes.Remove(walkingQuoteOrder.Dequeue());
                    walkingQuoteOrder.Enqueue(key);
                }
                walkingQuotes[key] = CopyWalkingRoute(planned);
            }
            return planned;
        }
    }
}
