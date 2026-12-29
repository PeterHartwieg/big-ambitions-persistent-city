using System;
using System.Collections.Generic;
using System.Linq;
using Entities;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    public sealed partial class NativeFoodMarket
    {
        private readonly Dictionary<string, Place> routinePlaces = new Dictionary<string, Place>(StringComparer.Ordinal);
        private readonly Dictionary<string, Place> leisurePlaces = new Dictionary<string, Place>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> leisureKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        private double lastHoursRefreshMinute = double.NegativeInfinity;
        public long HoursRefreshPasses { get; private set; }

        public void RefreshRoutineHours(double minute, bool force = false)
        {
            if (!ReferenceEquals(save, SaveGameManager.Current) || (!force && Math.Floor(minute) == lastHoursRefreshMinute)) return;
            lastHoursRefreshMinute = Math.Floor(minute);
            HoursRefreshPasses++;
            foreach (var pair in registrations)
            {
                if (!routinePlaces.TryGetValue(pair.Key, out var place)) continue;
                var reg = pair.Value;
                bool shut = reg.temporarilyClosed || !reg.HasEstablishedBusiness, leisure = GamePlaces.IsLeisureActivity(reg.businessTypeName);
                if (!leisureKeys.TryGetValue(pair.Key, out var leisureKey)) leisureKeys.Add(pair.Key, leisureKey = pair.Key.Substring(0, pair.Key.Length - ":shop".Length) + ":leisure");
                if (leisurePlaces.TryGetValue(leisureKey, out var venue)) RefreshHours(reg, venue, shut || !leisure);
                bool closed = shut || (leisure ? venue != null : !GamePlaces.IsRetailShopActivity(reg.businessTypeName));
                RefreshHours(reg, place, closed);
                if (!closed) ObserveJournalHours(pair.Key, place, minute);
            }
        }
        private static void RefreshHours(BuildingRegistration reg, Place place, bool closed)
        {
            int count = 0; bool same = place.OpenMinute == 0 && place.CloseMinute == 0;
            if (!closed)
            foreach (var day in reg.scheduleDays)
            {
                if (!day.isOpen) continue;
                foreach (var slot in day.openingHourSlots)
                {
                    int weekday = (int)day.day - 1, from = slot.startingHour * 60, to = slot.endingHour * 60;
                    if (!Usable(weekday, from, to)) continue;
                    if (count >= place.WeeklyHours.Count || place.WeeklyHours[count].Day != weekday
                        || place.WeeklyHours[count].FromMinute != from || place.WeeklyHours[count].ToMinute != to) same = false;
                    count++;
                }
            }
            if (same && count == place.WeeklyHours.Count)
                return;
            var hours = new List<OpeningWindow>();
            if (!closed)
            foreach (var day in reg.scheduleDays)
                if (day.isOpen)
                    foreach (var slot in day.openingHourSlots)
                        if (Usable((int)day.day - 1, slot.startingHour * 60, slot.endingHour * 60))
                            hours.Add(new OpeningWindow { Day = (int)day.day - 1, FromMinute = slot.startingHour * 60, ToMinute = slot.endingHour * 60 });
            place.OpenMinute = place.CloseMinute = 0; place.WeeklyHours = hours;
        }
        private static bool Usable(int weekday, int from, int to) => weekday >= 0 && weekday <= 6 && from >= 0 && to <= 1440 && from < to;
        private void ObserveJournalHours(string placeId, Place place, double minute)
        {
            if (journalReady && scopesByPlace.TryGetValue(placeId, out var scope) && candidateBusinesses.Contains(scope.BusinessId))
                changeJournal?.ObserveHours(scope.BusinessId, placeId, checked((int)Math.Floor(minute)), place.WeeklyHours);
        }
    }
}
