using System.Linq;

namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        public object? RainReactions()
        {
            if(simulation==null) return null;
            var people=simulation.State.Citizens.Concat(simulation.State.VisitorRoutines);
            int outdoors=0,leaving=0,rainedOff=0,resuming=0;
            foreach(var person in people)
            {
                if(person.Phase==Core.CitizenPhase.AtPlace && person.Activity==Core.Activity.Leisure && Core.OutdoorVenues.IsId(person.PlaceId)) outdoors++;
                string words=Core.RainWords.For(person,simulation.State.Minute);
                if(words==Core.RainWords.LeavingSoon) leaving++;
                else if(words==Core.RainWords.StayedIn) rainedOff++;
                else if(words==Core.RainWords.GoingOutSoon) resuming++;
            }
            var rain=simulation.Rain;
            return new {simulation.State.Minute,Weather=simulation.SettledWeather.ToString(),PeopleAtOutdoorPlaces=outdoors,LeavingSoon=leaving,
                StayedInNow=rainedOff,GoingOutSoon=resuming,SinceLoading=new {rain.StayedIn,rain.ChoseIndoors,rain.ShelteredIndoors,rain.WentHome,rain.WentOutAfterRain,rain.MissedAfterRain}};
        }

        public object? Weather(string residentId)
        {
            var state=simulation?.State;if(state==null) return null;
            var person=simulation!.FindCitizen(residentId);if(person==null) return null;
            return new {state.Minute,state.WeatherStartsDay,ResidentId=residentId,
                OutingOrQueue=person.W,UnknownMeaning="unknown weather is neutral",
                Consumers=state.Food?.Residents.Where(m=>m.HostId==residentId).Select(m=>new {m.ResidentId,
                    CapturedWeather=m.Memory.Weather,m.ContextAttempts,Held=m.Decision==null ? null : new {
                        m.Decision.ContextKey,m.Decision.OriginAt,m.Decision.Weather,m.Decision.WeatherTravelMultiplier,m.Decision.QuotesDone}}).ToArray()};
        }
    }
}
