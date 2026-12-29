using System;

namespace PersistentCity.Core
{
    public sealed partial class CitySimulator
    {
        internal const double OnwardWorkGraceMinutes = 15;

        internal bool CommutingNext(CitizenState person, double from)
        {
            var next = person.CommutePreparation;
            return next.PlaceId.Length > 0 && next.PlaceId == person.DayPlaceId && next.TravelMinutes > 0
                && from < next.WorkStartsAt && from >= next.WorkStartsAt - next.TravelMinutes - .01;
        }

        internal const double LeastVisitAfterMealMinutes = 30;

        internal (string PlaceId, double ArriveBy) NextStopAfter(CitizenState person, double departure)
        {
            if (person.PlaceId == person.HomeId && CommutingNext(person, departure))
                return (person.DayPlaceId, person.CommutePreparation.WorkStartsAt + OnwardWorkGraceMinutes);
            var slot = DailyRoutine.At(person, State.Seed, departure, State.Places, places.TryGetValue(person.HomeId, out var home) ? home : null, places);
            return (slot.PlaceId, slot.Activity == Activity.Work || slot.Activity == Activity.Study ? slot.EndsAt - LeastVisitAfterMealMinutes : double.PositiveInfinity);
        }

        internal bool TryBeginMealOnTheWay(CitizenState person, string shopId, Route outward, double stayMinutes, Place? capturedHours)
        {
            var item = citizenEvents[person.Identity.Id]; var shop = places[shopId]; double now = State.Minute;
            if (!CurrentCitizenSlot(item, person) || InProgress(item) || person.Phase != CitizenPhase.AtPlace || person.MealOuting != null
                || person.PlaceId == shopId || trafficCitizens.ContainsKey(person.Identity.Id)) return false;
            ValidateRoute(outward, places[person.PlaceId].Position, shop.Position);
            var hours = capturedHours ?? shop;
            double arrival = now + outward.Minutes, leave = arrival + stayMinutes;
            if (!AllWalking(outward) || !DailyRoutine.Open(hours, arrival) || DailyRoutine.NextClose(hours, arrival) < leave) return false;
            DepartForMeal(item, new MealOuting { OriginId = person.PlaceId, OriginActivity = person.Activity, ResumeUntil = now, ResumeEvent = now },
                shopId, outward, leave);
            if (person.Visitor != null) VisitorSchedules.Sync(person.Visitor);
            SynchronizeSnapshot(); return true;
        }

        private bool ContinueToWork(EventSteps s)
        {
            var person = s.Person; var next = person.CommutePreparation;
            if (!s.LeftMeal || s.CommittedWait || person.PlaceId == person.HomeId || next.PlaceId != person.DayPlaceId || next.TravelMinutes <= 0
                || s.Now >= next.WorkStartsAt || s.Now < next.WorkStartsAt - next.TravelMinutes - FoodCommerce.CommuteMealLeadMinutes) return false;
            var window = DailyRoutine.WorkOnDay(person, State.Seed, next.WorkStartsAt, places);
            if (!window.HasValue || window.Value.StartsAt != next.WorkStartsAt || window.Value.PlaceId != next.PlaceId) return false;
            s.Slot = new RoutineSlot(window.Value.PlaceId, window.Value.Activity, window.Value.EndsAt);
            s.EarlyCommute = true;
            return true;
        }
    }

    public sealed partial class FoodCommerce
    {
        internal const double CommuteMealLeadMinutes = 60;
        private const double RideWaitMinutes = 20;
        private const double LeavingSoonMinutes = 60;
        private const string OnwardPrefix = "onward:";
        private static bool Onward(FoodDecisionState d) => d.ContextKey.StartsWith(OnwardPrefix, StringComparison.Ordinal);

        private double? OnwardAt(ResidentMeal meal, CitizenState person, bool afterTrip = false)
        {
            if (meal.HostSlot > 0 || meal.Kind == MealKind.Legacy || !NewChoice(meal)
                || person.Phase != CitizenPhase.AtPlace || person.MealOuting != null) return null;
            double now = city.State.Minute, departure = Math.Min(person.NextEventMinute, person.ActivityUntilMinute);
            double from = Math.Max(now, meal.DesiredAt);
            if (departure <= now) return null;
            bool commuting = person.PlaceId == person.HomeId && city.CommutingNext(person, departure);
            double at = Math.Max(from, departure - (commuting ? CommuteMealLeadMinutes : 1));
            if (at >= meal.ExpiresAt || at >= departure) return null;
            if (!afterTrip && !commuting && departure - from > LeavingSoonMinutes && !(person.IsVisitor && VisitorSchedules.Dormant(person))) return null;
            return city.NextStopAfter(person, departure).PlaceId == person.PlaceId ? null : at;
        }

        private bool EatOnTheWay(ResidentMeal meal, CitizenState person)
        {
            var at = OnwardAt(meal, person);
            if (!at.HasValue) return false;
            if (at.Value > city.State.Minute) meal.DueAt = at.Value;
            else BeginFoodDecision(meal, person, false, true);
            return true;
        }

        private double OnwardMinutes(CitizenState person, FoodRoutineStop stop, string shopId, Position next)
        {
            double pace = routes is IFoodWalkingPace walking ? walking.WalkingMetresPerMinute : 120;
            var from = city.FindPlace(stop.PlaceId).Position;
            double ahead = Position.Distance(city.FindPlace(shopId).Position, next), walk = ahead / pace, whole = Position.Distance(from, next);
            if (stop.PlaceId != person.HomeId || whole <= .01 || !city.CommutingNext(person, stop.DepartureAt)) return walk;
            double commute = person.CommutePreparation.TravelMinutes;
            double ride = Math.Max(commute, commute * ahead / whole) + RideWaitMinutes;
            return commute < .95 * whole / pace ? Math.Min(walk, ride) : walk;
        }

        internal static double DetourMinutes(Position from, Position shop, Position next, double walked)
        {
            double straight = Position.Distance(from, shop);
            if (straight <= .01) return walked;
            double detour = straight + Position.Distance(shop, next) - Position.Distance(from, next);
            return Math.Max(0, Math.Min(2, detour / straight)) * walked / 2;
        }
    }
}
