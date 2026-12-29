using System;

namespace PersistentCity.Core
{
    public readonly struct QuietWindow
    {
        public QuietWindow(double startsAt, double endsAt) { StartsAt = startsAt; EndsAt = endsAt; }
        public double StartsAt { get; }
        public double EndsAt { get; }
    }

    public static class DailyRhythm
    {
        public static QuietWindow OnDay(CitizenState person, int citySeed, int day)
        {
            var lookup = new Lookup(person, citySeed);
            return lookup.OnDay(day);
        }

        internal struct Lookup
        {
            private readonly RoutineKeys keys;
            private readonly double bed;
            private readonly double wake;
            private readonly bool holiday;
            private bool hasFirst, hasSecond;
            private int firstDay, secondDay;
            private QuietWindow first, second;

            internal Lookup(CitizenState person, int seed)
                : this(person, RoutineKeys.For(person ?? throw new ArgumentNullException(nameof(person)), seed)) { }

            internal Lookup(CitizenState person, RoutineKeys keys)
            {
                this.keys = keys;
                bool earlier = person.Identity.Persona == Persona.Parent || person.Identity.Persona == Persona.Retiree;
                bool student = person.Identity.Persona == Persona.Student;
                bool late = person.Identity.Persona == Persona.NightOwl;
                bed = late ? 1430 : earlier ? 1290 : student ? 1350 : 1380;
                wake = late ? 1980 : earlier ? 1830 : student ? 1860 : 1890;
                holiday = person.Visitor?.Stay.Pattern == VisitorPattern.DayVisit;
                hasFirst = hasSecond = false; firstDay = secondDay = 0;
                first = second = default;
            }

            internal QuietWindow OnDay(int day)
            {
                if (hasFirst && firstDay == day) return first;
                if (hasSecond && secondDay == day) return second;
                int personal = keys.QuietPersonal;
                int daily = (int)(RoutineKeys.Draw(keys.QuietDay, day) % 31) - 15;
                bool weekendWake = holiday || WeekendWake(day);
                double midnight = day * 1440.0;
                var window = new QuietWindow(midnight + bed + personal + daily + (weekendWake ? 30 : 0),
                    midnight + wake + personal + daily + (weekendWake ? 60 : 0));
                secondDay = firstDay; second = first; hasSecond = hasFirst;
                firstDay = day; first = window; hasFirst = true;
                return window;
            }

            internal double OptionalEndsAt(double from, double until)
            {
                int day = (int)Math.Floor(from / 1440);
                for (int offset = -1; offset <= 0; offset++)
                {
                    int quietDay = day + offset;
                    bool weekendWake = holiday || WeekendWake(quietDay);
                    double midnight = quietDay * 1440.0;
                    double earliestBed = midnight + bed - 60 + (weekendWake ? 30 : 0);
                    double latestWake = midnight + wake + 60 + (weekendWake ? 60 : 0);
                    if (until <= earliestBed || from >= latestWake) continue;
                    var quiet = OnDay(quietDay);
                    if (from >= quiet.StartsAt && from < quiet.EndsAt) return from;
                    if (quiet.StartsAt > from) until = Math.Min(until, quiet.StartsAt);
                }
                return until;
            }

            private static bool WeekendWake(int day) => ((day % 7) + 7) % 7 >= 4;
        }
    }
}
