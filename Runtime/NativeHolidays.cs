using System;
using PersistentCity.Core;
using UI.Notification;

namespace PersistentCity.Runtime
{
    internal static class NativeHolidays
    {
        private static HolidayCalendar? calendar;
        private static int minute, day;

        internal static string Attach(CitySimulator simulation, int sundayTourists)
        {
            calendar = new HolidayCalendar(SaveGameManager.Current?.gameVariables.daysPerYear ?? HolidayCalendar.UsualDaysPerYear, sundayTourists);
            simulation.AttachHolidays(calendar);
            minute = (int)simulation.State.Minute; day = minute / 1440;
            return calendar.Next(day) is { } next ? "Holidays attached: " + next.Holiday.Name + " on day " + next.Day + ", " + calendar.DaysPerYear + " days a year." : "No holiday found.";
        }

        internal static void Detach() => calendar = null;

        internal static bool Today() => calendar?.On(SaveGameManager.Current.Day) != null;

        internal static string? Next(int from)
            => calendar?.Next(from) is { } next ? HolidayNews.Upcoming(next.Holiday, next.Day - from) : null;

        internal static void Step(double now, Action<string>? warn)
        {
            if (calendar == null || (int)now == minute) return;
            int before = minute;
            minute = (int)now;
            try
            {
                if (minute / 1440 != day)
                {
                    int yesterday = day;
                    day = minute / 1440;
                    if (calendar.On(day) != null || calendar.On(yesterday) != null) NativeOfficeClients.Refresh();
                }
                if (HolidayNews.Between(calendar, before, minute) is { } notice)
                    Notifications.Show(NotificationType.Info, notice.Key, null, 12, notice.Key);
            }
            catch (Exception error) { warn?.Invoke("Holiday announcement failed: " + error.Message); }
        }
    }
}
