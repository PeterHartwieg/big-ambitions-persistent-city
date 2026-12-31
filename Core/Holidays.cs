using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PersistentCity.Core
{
    public sealed class Holiday
    {
        private readonly Dictionary<string, double> demand = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> favourites = new Dictionary<string, double>(StringComparer.Ordinal);

        internal Holiday(string id, string name, double yearShare, int weekday, params (string BusinessType, double Times)[] demand)
        {
            Id = id; Name = name; YearShare = yearShare; Weekday = weekday;
            foreach (var (type, times) in demand) this.demand.Add(type, times);
        }

        public string Id { get; }
        public string Name { get; }
        public double YearShare { get; }
        public int Weekday { get; }
        public int TouristPercent { get; internal set; } = 200;
        public int SundayTourists { get; private set; } = HolidayRules.SundayTouristPercent;
        public double SundayShare => Math.Min(1, (double)SundayTourists / TouristPercent);
        public double EatingOut { get; internal set; } = 1;
        public double Snacks { get; internal set; } = 1;
        public double PriceCare { get; internal set; } = 1;
        public double Budget { get; internal set; } = 1;
        public int SavingDays { get; internal set; }
        public IReadOnlyDictionary<string, double> Demand => demand;

        internal Holiday Against(int sundayTourists)
        {
            if (sundayTourists == SundayTourists) return this;
            var copy = (Holiday)MemberwiseClone();
            copy.SundayTourists = sundayTourists;
            return copy;
        }

        internal Holiday Favours(double times, params string[] products)
        {
            foreach (string product in products) favourites.Add("ba:itemname_" + product, times);
            return this;
        }

        public bool Themed(string businessType) => demand.ContainsKey(businessType);
        public double DemandFor(string businessType) => demand.TryGetValue(businessType, out double times) ? times : SundayShare;
        public double Favour(string product) => favourites.TryGetValue(product, out double times) ? times : 1;
    }

    public static class HolidayRules
    {
        public const int CommutersInTownPercent = 40, BrowsingMinutes = 20, SundayTouristPercent = 125, Sunday = 6;
        public const double OfficeClientShare = .02, PaidDays = 7.0 / ShoppingRules.CommuterWorkdaysPerWeek;
        private const int Friday = 4;

        public static readonly Holiday Valentines = new Holiday("valentines", "Valentine's Day", .123, -1,
            (ShoppingRules.Florist, 7), (ShoppingRules.Jewelry, 4), (ShoppingRules.Gifts, 2), (ShoppingRules.Theater, 1.25), (ShoppingRules.Cinema, 1.25),
            (ShoppingRules.Liquor, 1.75), (ShoppingRules.Hairdresser, 1.5), (ShoppingRules.Clothing, 1), (ShoppingRules.Nightclub, 1.5))
        { TouristPercent = 150, EatingOut = 2, Snacks = 1.4, PriceCare = .7, Budget = 1.5, SavingDays = 2 }
            .Favours(2, "bottleofwine", "cupcake", "martini").Favours(1.5, "pizza", "icecream");

        public static readonly Holiday Independence = new Holiday("independence", "Independence Day", .507, -1,
            (ShoppingRules.Supermarket, 2), (ShoppingRules.FruitAndVegetables, 1.5), (ShoppingRules.Liquor, 3), (ShoppingRules.Gifts, .75), (ShoppingRules.Nightclub, 2))
        { TouristPercent = 200, EatingOut = 1.6, Snacks = 2, Budget = 1.25, SavingDays = 1 }
            .Favours(2.5, "hotdog", "icecream", "beer").Favours(1.75, "burger", "sodacan", "slushi", "cottoncandy", "frenchfries");

        public static readonly Holiday BlackFriday = new Holiday("blackfriday", "Black Friday", .907, Friday,
            (ShoppingRules.Electronics, 3.5), (ShoppingRules.Clothing, 2.25), (ShoppingRules.Jewelry, 1.75), (ShoppingRules.Gifts, 2), (ShoppingRules.Books, 2))
        { TouristPercent = 190, EatingOut = 1.6, Snacks = 1.75, PriceCare = 1.5, Budget = 2, SavingDays = 3 };

        public static readonly IReadOnlyList<Holiday> All = new[] { Valentines, Independence, BlackFriday };

        private static readonly HashSet<string> ClosedTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "", "ba:businesstype_bank", "ba:businesstype_clinic", "ba:businesstype_irs", "ba:businesstype_interiorinstallationfirm", "ba:businesstype_movingservice",
            "ba:businesstype_officesupplystore", "ba:businesstype_travelagency", "reallife:businesstype_construction", WorkSchedules.School,
        };

        public static bool Closes(Place place) => place.Kind == PlaceKind.Study || place.Kind == PlaceKind.Work
            && (ClosedTypes.Contains(place.BusinessType) || WorkplaceStaffing.KindOf(place.BusinessType) != WorkforceKind.None);

        public static bool Wants(Holiday holiday, ShoppingProfile profile, CitizenState person, double incomeLevel, int day, int seed)
        {
            double extra = holiday.DemandFor(profile.Type) - 1;
            if (extra <= 0 || person.Identity.Age < profile.MinimumAge || person.Identity.Age > profile.MaximumAge) return false;
            double usual = Math.Min(1, profile.SharePercent / 100.0 * Math.Pow(2, profile.IncomeLean * incomeLevel)) / profile.Need.IntervalDays;
            return ShoppingRules.Uniform(seed, person.Identity.Id, profile.Type, "holiday", day) < extra * usual;
        }
    }

    public sealed class HolidayCalendar
    {
        public const int UsualDaysPerYear = 60;
        private readonly IReadOnlyDictionary<int, Holiday>? chosen;
        private readonly Holiday[] holidays;

        public HolidayCalendar(int daysPerYear = UsualDaysPerYear, int sundayTourists = HolidayRules.SundayTouristPercent)
        {
            DaysPerYear = Math.Max(1, daysPerYear);
            holidays = HolidayRules.All.Select(h => h.Against(sundayTourists)).ToArray();
        }

        public HolidayCalendar(IReadOnlyDictionary<int, Holiday> days, int sundayTourists = HolidayRules.SundayTouristPercent) : this()
        {
            if (days == null) throw new ArgumentNullException(nameof(days));
            chosen = days.ToDictionary(d => d.Key, d => d.Value.Against(sundayTourists));
        }

        public int DaysPerYear { get; }

        public Holiday? On(int day)
        {
            if (day < 1) return null;
            if (chosen != null) return chosen.TryGetValue(day, out var fixedDay) ? fixedDay : null;
            int year = (day - 1) / DaysPerYear;
            foreach (var holiday in holidays)
                for (int y = Math.Max(0, year - 1); y <= year + 1; y++)
                    if (DayIn(holiday, y) == day) return holiday;
            return null;
        }

        public int DayIn(Holiday holiday, int year)
        {
            int day = year * DaysPerYear + Math.Min(DaysPerYear, 1 + (int)Math.Round(holiday.YearShare * DaysPerYear));
            if (holiday.Weekday < 0) return day;
            int shift = ((holiday.Weekday - DayPlanner.Weekday(day)) % 7 + 7) % 7;
            day += shift > 3 ? shift - 7 : shift;
            return day < 1 ? day + 7 : day;
        }

        public (Holiday Holiday, int Day)? Next(int from)
        {
            for (int day = Math.Max(1, from); day <= from + 2 * DaysPerYear + 7; day++)
                if (On(day) is Holiday holiday) return (holiday, day);
            return null;
        }

        internal bool SundayHours(Place place, int day) => place.Kind == PlaceKind.Leisure && !place.OwnersHours && DayPlanner.Weekday(day) != HolidayRules.Sunday && On(day) != null;

        internal bool Closed(Place? place, int day) => place != null && HolidayRules.Closes(place) && On(day) != null;
    }

    public readonly struct HolidayNotice
    {
        internal HolidayNotice(Holiday holiday, int daysAhead) { Holiday = holiday; DaysAhead = daysAhead; }
        public Holiday Holiday { get; }
        public int DaysAhead { get; }
        public string Key => "persistentcity_holiday_" + Holiday.Id + "_" + (DaysAhead == 0 ? "today" : DaysAhead == 1 ? "tomorrow" : "week");
    }

    public static class HolidayNews
    {
        private static readonly (int DaysAhead, int Minute)[] Times = { (7, 540), (1, 1080), (0, 420) };

        public static HolidayNotice? Between(HolidayCalendar calendar, double after, double until)
        {
            if (!(until > after) || calendar.Next((int)Math.Floor(until / 1440)) is not { } next) return null;
            HolidayNotice? latest = null;
            foreach (var (daysAhead, minute) in Times)
            {
                double at = (next.Day - daysAhead) * 1440.0 + minute;
                if (at > after && at <= until) latest = new HolidayNotice(next.Holiday, daysAhead);
            }
            return latest;
        }

        public static string Upcoming(Holiday holiday, int days)
            => "Next holiday: " + holiday.Name + (days <= 0 ? ", today." : days == 1 ? ", tomorrow." : ", in " + days.ToString(CultureInfo.InvariantCulture) + " days.");

        public static string English(HolidayNotice notice)
        {
            string name = notice.Holiday.Name;
            string trade = notice.Holiday.Id == HolidayRules.Valentines.Id ? "flowers, jewelry, gifts, shows and dinners out"
                : notice.Holiday.Id == HolidayRules.Independence.Id ? "groceries, drinks, hot dogs, burgers and ice cream" : "electronics, clothing, jewelry, gifts and books, above all at good prices";
            return notice.DaysAhead == 0 ? name + ": offices are closed and visitors fill the city. In demand: " + trade + "."
                : notice.DaysAhead == 1 ? name + " is tomorrow. Offices close. Stock up on " + trade + "."
                : name + " is in " + notice.DaysAhead.ToString(CultureInfo.InvariantCulture) + " days. Many visitors will want " + trade + ". Offices will have hardly any clients that day.";
        }
    }

    public sealed partial class CitySimulator
    {
        public HolidayCalendar? Holidays { get; private set; }

        public void AttachHolidays(HolidayCalendar? calendar)
        {
            Holidays = calendar;
            foreach (var place in State.Places) { place.Holidays = calendar; place.OpeningCache = null; }
            if (crowd != null) crowd.Holidays = calendar;
            planning = null;
        }

        private void KeepOwnersHours(IPurchaseMarket? market)
        {
            if (Holidays == null) return;
            foreach (var place in State.Places)
            {
                if (place.Kind != PlaceKind.Leisure) continue;
                bool owned = market != null && market.Serves(place.Id);
                if (place.OwnersHours == owned) continue;
                place.OwnersHours = owned; place.OpeningCache = null;
            }
        }

        internal bool HolidayPay(CitizenState person, int day)
            => Holidays != null && EmploymentWages.Eligible(person) && places.TryGetValue(person.DayPlaceId, out var work) && Holidays.Closed(work, day)
                && !DayPlanner.UsuallyOff(person, day, places);
    }
}
