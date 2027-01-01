using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PersistentCity.Core
{
    public static class EstimatedRoutes
    {
        public const string Service = "native:estimate";
        public const double WalkDetour = 1.24, DriveDetour = 1.2, DriveMetresPerSecond = 10.5,
            DrivableShare = .45, DriveExtraMetres = 50, DriveSpreadMetres = 1400;

        public static bool IsWalk(RouteLeg leg) => leg.Mode == TravelMode.Walk && string.Equals(leg.ServiceId, Service, StringComparison.Ordinal);
        public static bool IsDrive(RouteLeg leg) => leg.Mode == TravelMode.Car && string.Equals(leg.ServiceId, Service, StringComparison.Ordinal);
        public static bool Has(Route journey, bool driving = false)
        {
            foreach (var leg in journey.Legs) if (IsDrive(leg) || !driving && IsWalk(leg)) return true;
            return false;
        }
        public static bool IsWalk(PhysicalJourneySample sample) => sample.Mode == TravelMode.Walk && string.Equals(sample.ServiceId, Service, StringComparison.Ordinal);

        public static Route? Walk(Position from, Position to, double metresPerMinute, double toleranceMetres)
        {
            double metres = Position.Distance(from, to) * WalkDetour;
            if (!(metres <= toleranceMetres)) return null;
            return Single(from, to, TravelMode.Walk, metres / metresPerMinute);
        }

        public static Route? Drive(Position from, Position to, double clockRate)
        {
            double metres = Position.Distance(from, to);
            double road = Road(from, to);
            if (!(metres > 1) || road > DrivableShare) return null;
            return Single(from, to, TravelMode.Car, (metres * DriveDetour + DriveExtraMetres + road * DriveSpreadMetres) / (DriveMetresPerSecond / TravelTiming.LegClockRate(clockRate)));
        }

        private static double Road(Position from, Position to)
        {
            ulong mixed = 1469598103934665603;
            for (int i = 0; i < 4; i++)
            {
                double part = i == 0 ? from.X : i == 1 ? from.Z : i == 2 ? to.X : to.Z;
                mixed = (mixed ^ (ulong)(long)Math.Round(part)) * 1099511628211; mixed ^= mixed >> 29;
            }
            return (mixed >> 11) / 9007199254740992.0;
        }

        private static Route Single(Position from, Position to, TravelMode mode, double minutes)
            => TransportComposition.Shared(TransportComposition.Single(new RouteLeg { From = from, To = to, Mode = mode, Minutes = Math.Max(.01, minutes), ServiceId = Service }));

        public static Route? WithRealWalks(Route journey, Func<Position, Position, Route?> walk)
        {
            var legs = new RouteLegs(journey.Legs.Count);
            foreach (var leg in journey.Legs)
            {
                if (!IsWalk(leg)) { legs.Add(leg); continue; }
                var real = walk(leg.From, leg.To);
                if (real == null || !(real.Minutes > 0)) return null;
                double scale = leg.Minutes / real.Minutes, left = leg.Minutes;
                for (int i = 0; i < real.Legs.Count; i++)
                {
                    var step = real.Legs[i];
                    double minutes = i == real.Legs.Count - 1 ? left : step.Minutes * scale;
                    if (!(minutes > 0)) return null;
                    legs.Add(new RouteLeg { From = step.From, To = step.To, Mode = TravelMode.Walk, Minutes = minutes });
                    left -= minutes;
                }
            }
            return legs.Count > TransportComposition.MaximumLegs ? null : new Route(legs);
        }
    }

    public sealed class EstimatedTripRefit
    {
        private readonly List<CitizenState> trips = new List<CitizenState>();
        private CitySimulator? city;
        private bool due = true, last, further;
        private readonly HashSet<CitizenState> unreachable = new HashSet<CitizenState>();
        private CitizenState? person;
        private Route? estimate;
        private IRoutePlanningJob? job;
        public int Replaced { get; private set; }
        public int Unreachable { get; private set; }

        public void Request() { Drop(); trips.Clear(); unreachable.Clear(); due = true; last = false; }

        public bool Continue(CitySimulator current, IResumableRoutePlanner planner, Func<Position, Position, Route?> walk, Position focus, double milliseconds)
        {
            if (!ReferenceEquals(city, current)) { Request(); city = current; }
            if (due && (!last || !current.PlanningPending))
            {
                due = false; current.EstimatedTrips(focus, trips);
                if (last) trips.RemoveAll(unreachable.Contains);
            }
            long started = Stopwatch.GetTimestamp();
            double Left() => milliseconds - (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            do
            {
                if (job == null && !Next(current, planner, walk)) { if (trips.Count > 0) continue; if (last) return !due; last = due = true; return false; }
                try { if (!job!.Continue(Math.Max(0, Left()))) return false; }
                catch (RoutePlanningRestartRequired) { trips.Add(person!); Drop(); return false; }
                var route = job.Result; job.Dispose(); job = null;
                if (!ReferenceEquals(person!.Journey, estimate))
                {
                    if (person.Phase == CitizenPhase.Travelling && person.Journey != null && EstimatedRoutes.Has(person.Journey)) trips.Add(person);
                    continue;
                }
                if (route != null) { if (current.ReplaceEstimatedTrip(person, route, further)) Replaced++; }
                else if (further) { Unreachable++; unreachable.Add(person); }
                else { further = true; job = planner.Begin(current.EstimatedTripRequest(person, true)); }
            }
            while (Left() > 0);
            return false;
        }

        private bool Next(CitySimulator current, IResumableRoutePlanner planner, Func<Position, Position, Route?> walk)
        {
            if (trips.Count == 0) return false;
            person = trips[trips.Count - 1]; trips.RemoveAt(trips.Count - 1);
            if (person.Phase != CitizenPhase.Travelling || person.Journey == null || !EstimatedRoutes.Has(person.Journey)) return false;
            if (!EstimatedRoutes.Has(person.Journey, driving: true) && current.GiveRealWalks(person, walk)) { Replaced++; return false; }
            estimate = person.Journey; further = false;
            job = planner.Begin(current.EstimatedTripRequest(person, false));
            return true;
        }

        private void Drop() { job?.Dispose(); job = null; }
    }

    public sealed partial class CitySimulator
    {
        public bool GiveRealWalks(CitizenState person, Func<Position, Position, Route?> walk)
        {
            if (person.Phase != CitizenPhase.Travelling || person.Journey == null) return false;
            var journey = EstimatedRoutes.WithRealWalks(person.Journey, walk);
            if (journey == null) return false;
            person.Journey = journey.Commit();
            activeJourneys.File(person);
            return true;
        }

        internal void EstimatedTrips(Position focus, List<CitizenState> trips)
        {
            var far = new List<(double Metres, CitizenState Person)>();
            var candidates = activeJourneys.BodyCandidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                var person = candidates[i];
                if (person.Phase != CitizenPhase.Travelling || person.Journey == null || person.MealOuting != null) continue;
                if (EstimatedRoutes.Has(person.Journey)) far.Add((Position.Distance(PositionOf(person), focus), person));
            }
            far.Sort((a, b) =>
            {
                int order = b.Metres.CompareTo(a.Metres);
                return order != 0 ? order : StringComparer.Ordinal.Compare(a.Person.Identity.Id, b.Person.Identity.Id);
            });
            foreach (var trip in far) trips.Add(trip.Person);
        }

        internal RouteRequest EstimatedTripRequest(CitizenState person, bool further)
        {
            Place from = places[person.PlaceId], to = places[person.DestinationId];
            return further ? FurtherRequest(person, from, to, person.DepartureMinute, person.DestinationActivity == Activity.Home ? HomewardWalkingMetres : FurtherWalkingMetres)
                : CitizenRequest(from, to, person.DepartureMinute, person);
        }

        internal bool ReplaceEstimatedTrip(CitizenState person, Route route, bool further)
        {
            string id = person.Identity.Id;
            if (person.Phase != CitizenPhase.Travelling || !citizenEvents.TryGetValue(id, out var item) || !ReferenceEquals(item.Citizen, person)
                || InProgress(item) || trafficCitizens.ContainsKey(id)) return false;
            ValidateRoute(route, places[person.PlaceId].Position, places[person.DestinationId].Position);
            ValidateCarRoute(route, person);
            if (!due.Remove(item)) return false;
            if (further && person.DestinationActivity == Activity.Home) person.Car = null;
            person.Journey = route.Commit();
            person.DepartureMinute = Math.Max(person.DepartureMinute, State.Minute + Math.Min(1, route.Minutes / 2) - route.Minutes);
            person.NextEventMinute = person.DepartureMinute + route.Minutes;
            item.Minute = ScheduledMinute(person); due.Add(item);
            activeJourneys.File(person);
            return true;
        }
    }
}
