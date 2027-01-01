using System;
using System.Collections.Generic;
using System.Globalization;

namespace PersistentCity.Core
{
    public static class OutdoorVenues
    {
        public const string ParkPrefix = "scene-park:", BeachPrefix = "scene-beach:", PierPrefix = "scene-party-pier:";

        public static bool Is(Place place) => place.Kind == PlaceKind.Leisure && IsId(place.Id);
        public static bool IsId(string id) => id.StartsWith(ParkPrefix, StringComparison.Ordinal)
            || id.StartsWith(BeachPrefix, StringComparison.Ordinal) || id.StartsWith(PierPrefix, StringComparison.Ordinal);
    }

    public static class RainReactions
    {
        public const double ShelterFromMinutes = 10, ShelterSpreadMinutes = 25;
        public const double TurnBackFromMinutes = 3, TurnBackSpreadMinutes = 7;
        public const double ResumeFromMinutes = 2, ResumeSpreadMinutes = 18;
        public const double LeastTimeSaved = 10, LeastIndoorMinutes = 45, LeastResumedMinutes = 30;

        internal static double Fraction(uint key, string use) => (StableRandom.Finish(StableRandom.Append(key, use)) + .5) / 4294967296.0;
        internal static double ShelterAt(uint key, double now) => now + ShelterFromMinutes + ShelterSpreadMinutes * Fraction(key, ":rain-shelter");
        internal static double TurnBackAt(uint key, double now) => now + TurnBackFromMinutes + TurnBackSpreadMinutes * Fraction(key, ":rain-shelter");
        internal static double ResumeAt(uint key, double now) => now + ResumeFromMinutes + ResumeSpreadMinutes * Fraction(key, ":rain-resume");
        internal static bool HoldsCalledOffOuting(CitizenState person, double now)
        {
            var capture = person.W;
            return capture != null && (capture.RainedOff || capture.Kind == WeatherCaptureKind.Resume && capture.Awaiting)
                && now < person.ActivityUntilMinute && ResidentLifecycle.IsSafelyHome(person) && DayPlanExecutor.IsCalledOff(person, person.ActivityUntilMinute);
        }
    }

    public static class RainWords
    {
        public const string StayedIn = "stayed in because of the rain", GoingOutSoon = "going out soon now that the rain has stopped",
            LeavingSoon = "leaving soon because of the rain", GettingOut = "getting out of the rain",
            ChoseIndoors = "chose somewhere indoors because of the rain", RainStopped = "the rain has stopped";

        public static string For(CitizenState person, double now)
        {
            var capture = person.W;
            if (capture == null || capture.Queue || person.MealOuting != null) return "";
            if (person.Phase == CitizenPhase.AtPlace)
            {
                if (now >= person.ActivityUntilMinute) return "";
                if (person.Activity == Activity.Leisure && OutdoorVenues.IsId(person.PlaceId))
                    return capture.Kind == WeatherCaptureKind.Shelter && capture.Awaiting ? LeavingSoon : "";
                return !RainReactions.HoldsCalledOffOuting(person, now) ? "" : capture.RainedOff ? StayedIn : GoingOutSoon;
            }
            if (person.Phase != CitizenPhase.Travelling || person.DepartureMinute != capture.Boundary) return "";
            return capture.Kind == WeatherCaptureKind.Shelter ? GettingOut : capture.Kind == WeatherCaptureKind.Resume ? RainStopped
                : capture.Value == WeatherCommitment.IndoorsOnly ? ChoseIndoors : "";
        }
    }

    public enum RainOutcome { None, StayedIn, ChoseIndoors, ShelteredIndoors, WentHome, WentOutAfterRain, MissedAfterRain }

    public struct RainTally
    {
        public long StayedIn, ChoseIndoors, ShelteredIndoors, WentHome, WentOutAfterRain, MissedAfterRain;

        internal void Count(RainOutcome outcome)
        {
            switch (outcome)
            {
                case RainOutcome.StayedIn: StayedIn++; break;
                case RainOutcome.ChoseIndoors: ChoseIndoors++; break;
                case RainOutcome.ShelteredIndoors: ShelteredIndoors++; break;
                case RainOutcome.WentHome: WentHome++; break;
                case RainOutcome.WentOutAfterRain: WentOutAfterRain++; break;
                case RainOutcome.MissedAfterRain: MissedAfterRain++; break;
            }
        }

        public long Total => StayedIn + ChoseIndoors + ShelteredIndoors + WentHome + WentOutAfterRain + MissedAfterRain;

        public string Text()
        {
            if (Total == 0) return "";
            string N(long value) => value.ToString(CultureInfo.InvariantCulture);
            return "Rain since loading: " + N(StayedIn) + " outings called off, " + N(ChoseIndoors) + " moved indoors before leaving, "
                + N(ShelteredIndoors) + " parks or beaches left for somewhere indoors, " + N(WentHome) + " left for home, "
                + N(WentOutAfterRain) + " outings resumed after the rain.";
        }
    }

    public sealed partial class CitySimulator
    {
        private readonly HashSet<string> outdoorPlaces = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Place> indoorPlaces = new List<Place>();
        internal const int ReactionsPerUnit = 32;
        private WeatherSample settledWeather, reactingTo;
        private int reactionCursor;
        private RainOutcome rainOutcome;
        private RainTally rainTally;
        public RainTally Rain => rainTally;
        public WeatherSample SettledWeather => settledWeather;

        private readonly List<Place> leisurePlaces = new List<Place>();

        private void CatalogueOptionalPlace(Place place)
        {
            optionalPlaces.Add(place);
            if (place.Kind == PlaceKind.Leisure) leisurePlaces.Add(place);
            if (OutdoorVenues.Is(place)) outdoorPlaces.Add(place.Id); else indoorPlaces.Add(place);
        }

        private bool MindsNoRain(uint key) => RainReactions.Fraction(key, ":rain-outdoors") < weatherSettings.RainOutdoorShare;

        private uint RainKey(CitizenState person, Activity activity, double endsAt)
        {
            var item = DayPlanExecutor.OptionalItem(person, activity, endsAt);
            return item?.Kind == PlanItemKind.Outing
                ? StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Begin(State.Seed), HouseholdOf(person)?.Key ?? person.HomeId), ":outing-rain:"),
                    endsAt.ToString("R", CultureInfo.InvariantCulture))
                : OptionalKeyState(person.Identity.Id, activity, endsAt, State.Seed);
        }

        private bool OutInTheOpen(CitizenState person) => person.Phase == CitizenPhase.AtPlace && person.MealOuting == null
            && person.Activity == Activity.Leisure && outdoorPlaces.Contains(person.PlaceId);

        private bool WeatherUnsettled(WeatherSample weather) => reactionCursor > 0 || weather != settledWeather && food?.HasPendingDecision != true;

        private const int WeatherInspectPerUnit = 512;

        private void SettleWeather(WeatherSample weather)
        {
            if (reactionCursor == 0) reactingTo = weather;
            int residents = State.Citizens.Count, people = reactingTo == WeatherSample.Unknown ? 0 : residents + State.VisitorRoutines.Count, reacted = 0, inspected = 0;
            while (reactionCursor < people)
            {
                var person = reactionCursor < residents ? State.Citizens[reactionCursor] : State.VisitorRoutines[reactionCursor - residents];
                reactionCursor++;
                inspected++;
                bool didReact = React(person, reactingTo);
                if (didReact) reacted++;
                if ((reacted == ReactionsPerUnit || inspected == WeatherInspectPerUnit) && reactionCursor < people) return;
            }
            settledWeather = reactingTo; reactionCursor = 0;
        }

        private bool React(CitizenState person, WeatherSample weather)
        {
            if (weather == WeatherSample.Rain ? !PlanShelter(person, false) : !PlanResume(person)) return false;
            if (person.Phase != CitizenPhase.AtPlace || person.MealOuting != null || person.W!.Boundary >= person.NextEventMinute) return true;
            var item = citizenEvents[person.Identity.Id];
            if (!due.Remove(item)) throw new InvalidOperationException("Resident has no queued event.");
            if (weather == WeatherSample.Rain) { CancelOptionalStop(person.Identity.Id); FileOptionalStop(person); }
            person.NextEventMinute = person.W.Boundary; item.Minute = ScheduledMinute(person);
            if (!due.Add(item)) throw new InvalidOperationException("Duplicate citizen event.");
            if (person.Visitor != null) VisitorSchedules.Sync(person.Visitor);
            food?.ObserveStop(person);
            return true;
        }

        private bool PlanShelter(CitizenState person, bool arriving)
        {
            if (!OutInTheOpen(person) || person.W?.Kind == WeatherCaptureKind.Shelter && (person.W.Awaiting || person.W.Boundary >= State.Minute)) return false;
            uint key = RainKey(person, Activity.Leisure, person.ActivityUntilMinute);
            if (MindsNoRain(key)) return false;
            double at = arriving ? RainReactions.TurnBackAt(key, State.Minute) : RainReactions.ShelterAt(key, State.Minute);
            if (at + RainReactions.LeastTimeSaved > person.ActivityUntilMinute) return false;
            person.W = WeatherCommitment.Shelter(at);
            return true;
        }

        private bool PlanResume(CitizenState person)
        {
            if (person.W?.RainedOff != true) return false;
            var outing = person.MealOuting;
            if (outing == null ? !ResidentLifecycle.IsSafelyHome(person) : outing.OriginActivity != Activity.Home || outing.OriginId != person.HomeId) return false;
            var item = DayPlanExecutor.CalledOff(person, person.W.Boundary, outing?.ResumeUntil ?? person.ActivityUntilMinute);
            if (item == null) return false;
            double at = RainReactions.ResumeAt(RainKey(person, item.Activity, item.EndsAt), State.Minute);
            if (at + RainReactions.LeastResumedMinutes > item.EndsAt || item.Kind == PlanItemKind.Outing && at > item.LatestStart) return false;
            person.W = WeatherCommitment.Resume(at);
            return true;
        }

        private void AnticipateWeather(CitizenState live, CitizenState working)
        {
            if (working.Phase != CitizenPhase.AtPlace || working.MealOuting != null) return;
            if (live.Phase == CitizenPhase.Travelling && OutInTheOpen(working) && CaptureWeather(State.Minute) == WeatherSample.Rain)
                PlanShelter(working, true);
            else if (live.Phase == CitizenPhase.Travelling && outdoorPlaces.Count != 0 && working.W?.RainedOff == true
                && ResidentLifecycle.IsSafelyHome(working) && CaptureWeather(State.Minute) == WeatherSample.Dry)
                PlanResume(working);
            var capture = working.W;
            if (capture == null || !capture.Awaiting) return;
            if (capture.Kind == WeatherCaptureKind.Shelter ? OutInTheOpen(working) : ResidentLifecycle.IsSafelyHome(working))
                working.NextEventMinute = Math.Min(working.NextEventMinute, Math.Max(State.Minute + 1, capture.Boundary));
        }

        private bool TakeRainReaction(EventSteps s)
        {
            var person = s.Person; double now = s.Now; var capture = person.W;
            if (capture == null || !capture.Reaction || (capture.Awaiting ? now < capture.Boundary : now != capture.Boundary)) return false;
            bool shelter = capture.Kind == WeatherCaptureKind.Shelter;
            if (capture.Awaiting)
            {
                bool applies = now < person.ActivityUntilMinute && (shelter ? OutInTheOpen(person) : ResidentLifecycle.IsSafelyHome(person));
                var sample = applies ? CaptureWeather(now) : WeatherSample.Unknown;
                if (sample != (shelter ? WeatherSample.Rain : WeatherSample.Dry))
                {
                    CommitCapture(person, new WeatherCommitment(now, sample, shelter || sample != WeatherSample.Rain));
                    return false;
                }
                CommitCapture(person, capture = shelter ? WeatherCommitment.Shelter(now, ShelterChoice(person, now)) : WeatherCommitment.Resume(now, WeatherCommitment.GoesOutAgain));
            }
            if (shelter)
            {
                s.Slot = new RoutineSlot(person.PlaceId, Activity.Leisure, person.ActivityUntilMinute);
                DayPlanExecutor.Mark(person, Activity.Leisure, person.ActivityUntilMinute, PlanItemState.Done);
                return true;
            }
            var item = DayPlanExecutor.Reopen(person, person.ActivityUntilMinute, now);
            if (item == null) return false;
            s.Slot = new RoutineSlot(item.VenueId, item.Activity, item.EndsAt);
            return true;
        }

        private int ShelterChoice(CitizenState person, double now)
        {
            uint key = StableRandom.Append(RainKey(person, Activity.Leisure, person.ActivityUntilMinute), ":shelter");
            return person.ActivityUntilMinute - now >= RainReactions.LeastIndoorMinutes
                && WeatherPolicy.Admit(WeatherPolicy.AdmissionDraw(key), WeatherSample.Rain, weatherSettings.RainOptionalOutingMultiplier)
                ? WeatherCommitment.SeeksIndoors : WeatherCommitment.HeadsHome;
        }
    }
}
