using System;

namespace PersistentCity.Core
{
    public static class EstimatedRoutes
    {
        public const string WalkService = "native:estimate";
        public const double WalkDetour = 1.24, DriveDetour = 1.2, DriveMetresPerSecond = 10.5,
            DrivableShare = .45, DriveExtraMetres = 50, DriveSpreadMetres = 1400;

        public static bool IsWalk(RouteLeg leg) => leg.Mode == TravelMode.Walk && string.Equals(leg.ServiceId, WalkService, StringComparison.Ordinal);
        public static bool IsWalk(PhysicalJourneySample sample) => sample.Mode == TravelMode.Walk && string.Equals(sample.ServiceId, WalkService, StringComparison.Ordinal);

        public static Route? Walk(Position from, Position to, double metresPerMinute, double toleranceMetres)
        {
            double metres = Position.Distance(from, to) * WalkDetour;
            if (!(metres <= toleranceMetres)) return null;
            return Single(from, to, TravelMode.Walk, metres / metresPerMinute, WalkService);
        }

        public static Route? Drive(Position from, Position to, double clockRate)
        {
            double metres = Position.Distance(from, to);
            double road = Road(from, to);
            if (!(metres > 1) || road > DrivableShare) return null;
            return Single(from, to, TravelMode.Car, (metres * DriveDetour + DriveExtraMetres + road * DriveSpreadMetres) / (DriveMetresPerSecond / TravelTiming.LegClockRate(clockRate)), "");
        }

        private static double Road(Position from, Position to)
        {
            ulong mixed = 1469598103934665603;
            foreach (double part in new[] { from.X, from.Z, to.X, to.Z }) { mixed = (mixed ^ (ulong)(long)Math.Round(part)) * 1099511628211; mixed ^= mixed >> 29; }
            return (mixed >> 11) / 9007199254740992.0;
        }

        private static Route Single(Position from, Position to, TravelMode mode, double minutes, string service)
            => TransportComposition.Shared(TransportComposition.Single(new RouteLeg { From = from, To = to, Mode = mode, Minutes = Math.Max(.01, minutes), ServiceId = service }));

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
    }
}
