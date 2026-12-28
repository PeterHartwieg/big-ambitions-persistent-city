using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

public sealed class BalanceRoutes : ICitizenRoutePlanner, ICommuteTimingPlanner, IFoodWalkingPace, IWalkingTimeBound
{
    public const double NativeWalkMetresPerSecond = 2;
    private const int NearbyStations = 2;
    private const double StationReachMetres = 1200;
    private readonly TravelSpec travel;
    private readonly double subwayPace, carPace;
    private readonly Place[] stations;
    private readonly Dictionary<string, Place> places;
    public double WalkingMetresPerMinute { get; }

    public BalanceRoutes(CityState state, TravelSpec travel, double clockRate)
    {
        this.travel = travel;
        WalkingMetresPerMinute = TravelTiming.WalkingMetresPerMinute(NativeWalkMetresPerSecond, clockRate);
        subwayPace = TravelTiming.SubwayMetresPerMinute(clockRate);
        carPace = travel.CarKilometresPerHour / 3.6 / TravelTiming.LegClockRate(clockRate);
        stations = state.Places.Where(PortalPlaces.Is).ToArray();
        places = state.Places.ToDictionary(p => p.Id, StringComparer.Ordinal);
    }

    public double MinimumWalkingMinutes(Place from, Place to) => Position.Distance(from.Position, to.Position) / WalkingMetresPerMinute;

    public Route? Plan(Place from, Place to, double minute, TravelPreferences preferences) => Walk(from.Position, to.Position, preferences);

    public Route? Plan(Place from, Place to, double minute, CitizenState person)
    {
        var preferences = person.Preferences;
        if (person.Car == null && preferences.OwnsCar && person.Phase == CitizenPhase.AtPlace && person.PlaceId == person.HomeId
            && from.Id == person.HomeId && places.TryGetValue(person.HomeId, out var home))
        {
            var curb = Curb(home.Position);
            var access = Walk(home.Position, curb, preferences);
            if (access != null) TransportComposition.TryAllocateHomeCar(person, from, home, curb, access);
        }
        var best = new RouteCandidates();
        Position a = from.Position, b = to.Position;
        var parked = person.Car?.ParkedPosition;
        best.Consider(Walk(a, b, preferences), a, b, preferences, parked);
        if (preferences.AllowTransit && best.BestScore > TransportComposition.SubwayWaitMinutes + Position.Distance(a, b) / Math.Max(subwayPace, WalkingMetresPerMinute))
        {
            var ends = Nearest(b);
            foreach (var on in Nearest(a))
            {
                var first = Walk(a, on.Position, preferences);
                if (first == null) continue;
                foreach (var off in ends)
                    if (!ReferenceEquals(on, off)) best.ConsiderJoined(first, Train(on.Position, off.Position), Walk(off.Position, b, preferences), a, b, preferences, parked);
            }
        }
        if (preferences.OwnsCar && parked is { } car)
        {
            var curb = Curb(b);
            var first = Walk(a, car, preferences); var last = Walk(curb, b, preferences);
            double metres = Position.Distance(car, curb) * travel.RoadDetour;
            if (first != null && last != null && metres > 0
                && (Position.Distance(a, car) + Position.Distance(curb, b)) * travel.WalkDetour <= preferences.WalkingToleranceMetres)
                best.ConsiderJoined(first, Leg(car, car, TravelMode.Car, TransportComposition.CarPreparationMinutes), Leg(car, curb, TravelMode.Car, metres / carPace),
                    Leg(curb, curb, TravelMode.Car, TransportComposition.CarParkingMinutes), last, a, b, preferences, parked);
        }
        return best.Publish();
    }

    private static Position Curb(Position at) => new(at.X + 5, at.Y, at.Z);
    private IEnumerable<Place> Nearest(Position at) => stations.Select(s => (Station: s, Metres: Position.Distance(at, s.Position))).Where(s => s.Metres <= StationReachMetres)
        .OrderBy(s => s.Metres).ThenBy(s => s.Station.Id, StringComparer.Ordinal).Take(NearbyStations).Select(s => s.Station).ToArray();
    private Route? Walk(Position from, Position to, TravelPreferences preferences)
    {
        double metres = Position.Distance(from, to) * travel.WalkDetour;
        return metres > preferences.WalkingToleranceMetres ? null : Leg(from, to, TravelMode.Walk, Math.Max(.01, metres / WalkingMetresPerMinute));
    }
    private Route Train(Position from, Position to) => new() { Legs = {
        new RouteLeg { From = from, To = from, Mode = TravelMode.Subway, Minutes = TransportComposition.SubwayWaitMinutes, ServiceId = "native:subway" },
        new RouteLeg { From = from, To = to, Mode = TravelMode.Subway, Minutes = Math.Max(.01, Position.Distance(from, to) / subwayPace), ServiceId = "native:subway" } } };
    private static Route Leg(Position from, Position to, TravelMode mode, double minutes) => new() { Legs = { new RouteLeg { From = from, To = to, Mode = mode, Minutes = minutes } } };
}
