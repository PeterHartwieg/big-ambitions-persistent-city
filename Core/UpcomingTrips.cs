using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct UpcomingTrip
    {
        public UpcomingTrip(CitizenState person, Place from, Place to) { Person = person; From = from; To = to; }
        public CitizenState Person { get; }
        public Place From { get; }
        public Place To { get; }
    }

    public sealed partial class CitySimulator
    {
        public const double UpcomingEventMinutes = 90, UpcomingPlanMinutes = 180;
        private int upcomingCursor;

        public int CollectUpcomingTrips(int people, List<UpcomingTrip> trips)
        {
            if (people < 1) throw new ArgumentOutOfRangeException(nameof(people));
            if (trips == null) throw new ArgumentNullException(nameof(trips));
            int residents = State.Citizens.Count, total = residents + State.VisitorRoutines.Count;
            int seen = Math.Min(people, total);
            for (int i = 0; i < seen; i++)
            {
                if (upcomingCursor >= total) upcomingCursor = 0;
                int index = upcomingCursor++;
                AddUpcomingTrips(index < residents ? State.Citizens[index] : State.VisitorRoutines[index - residents], trips);
            }
            return seen;
        }

        private void AddUpcomingTrips(CitizenState person, List<UpcomingTrip> trips)
        {
            double now = State.Minute;
            if (person.NextEventMinute > now + UpcomingEventMinutes) return;
            string here = person.Phase == CitizenPhase.Travelling ? person.DestinationId : person.PlaceId;
            if (!places.TryGetValue(here, out var from)) return;
            int first = trips.Count;
            if (here == person.HomeId)
            {
                var work = person.Plan?.NextWork;
                if (work != null && work.EarliestStart > now && work.EarliestStart <= now + UpcomingPlanMinutes) AddUpcomingTrip(person, from, work.VenueId, trips, first);
            }
            else AddUpcomingTrip(person, from, person.HomeId, trips, first);
            if (person.Plan == null) return;
            foreach (var item in person.Plan.Items)
                if (item.EndsAt > now && item.EarliestStart <= now + UpcomingPlanMinutes) AddUpcomingTrip(person, from, item.VenueId, trips, first);
        }

        private void AddUpcomingTrip(CitizenState person, Place from, string to, List<UpcomingTrip> trips, int first)
        {
            if (to.Length == 0 || to == from.Id || !places.TryGetValue(to, out var destination)) return;
            for (int i = first; i < trips.Count; i++) if (ReferenceEquals(trips[i].To, destination)) return;
            trips.Add(new UpcomingTrip(person, from, destination));
        }
    }
}
