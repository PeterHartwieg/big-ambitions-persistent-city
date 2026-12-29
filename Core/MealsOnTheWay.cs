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

        internal string NextStopAfter(CitizenState person, double departure)
            => person.PlaceId == person.HomeId && CommutingNext(person, departure) ? person.DayPlaceId
                : DailyRoutine.At(person, State.Seed, departure, State.Places, places.TryGetValue(person.HomeId, out var home) ? home : null, places).PlaceId;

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
        internal const double CommuteMealLeadMinutes = 30;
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
            return city.NextStopAfter(person, departure) == person.PlaceId ? null : at;
        }

        private bool EatOnTheWay(ResidentMeal meal, CitizenState person)
        {
            var at = OnwardAt(meal, person);
            if (!at.HasValue) return false;
            if (at.Value > city.State.Minute) meal.DueAt = at.Value;
            else BeginFoodDecision(meal, person, false, true);
            return true;
        }

        private double OnwardDeadline(ResidentMeal meal, CitizenState person, FoodRoutineStop stop)
        {
            double latest = meal.ExpiresAt + MealRhythm.ReturnAllowanceMinutes;
            if (person.PlaceId != person.HomeId || !city.CommutingNext(person, stop.DepartureAt)) return latest;
            var commute = person.CommutePreparation;
            return Math.Max(city.State.Minute, Math.Min(latest, commute.WorkStartsAt + CitySimulator.OnwardWorkGraceMinutes - commute.TravelMinutes));
        }

        private double OnwardDetourMinutes(CitizenState person, FoodRoutineStop stop, string shopId, double walked)
        {
            var next = city.FindPlace(city.NextStopAfter(person, stop.DepartureAt)).Position;
            var from = city.FindPlace(stop.PlaceId).Position; var shop = city.FindPlace(shopId).Position;
            return DetourMinutes(from, shop, next, walked);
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
