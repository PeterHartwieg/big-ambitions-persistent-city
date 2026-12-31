using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PersistentCity.Core
{
    public sealed class VisitorArea
    {
        public VisitorArea(string district, int commuters, int tourists)
        {
            if (string.IsNullOrWhiteSpace(district) || district.Length > 256) throw new ArgumentException("An area needs a district.", nameof(district));
            if (commuters < 0 || commuters > PopulationCensusPolicy.MaximumVisitors) throw new ArgumentOutOfRangeException(nameof(commuters));
            if (tourists < 0 || tourists > PopulationCensusPolicy.MaximumVisitors) throw new ArgumentOutOfRangeException(nameof(tourists));
            District = district; Commuters = commuters; Tourists = tourists;
        }
        public string District { get; }
        public int Commuters { get; }
        public int Tourists { get; }
    }

    public sealed class VisitorAreas
    {
        public const int BusiestPresencePercent = 90;
        public const int MaximumAreas = 64;
        private readonly List<VisitorArea> areas = new List<VisitorArea>();

        public static VisitorAreas Manhattan() => new VisitorAreas(new[]
        {
            new VisitorArea("ba:neighborhood_midtown", 1060, 1345),
            new VisitorArea("ba:neighborhood_murrayhill", 690, 170),
            new VisitorArea("ba:neighborhood_lowermanhattan", 625, 585),
            new VisitorArea("ba:neighborhood_garmentdistrict", 625, 255),
            new VisitorArea("ba:neighborhood_industrycity", 625, 170),
            new VisitorArea("ba:neighborhood_uptown", 625, 170),
            new VisitorArea("ba:neighborhood_hellskitchen", 375, 420),
            new VisitorArea("ba:neighborhood_cedarheights", 375, 0),
            new VisitorArea("ba:neighborhood_thehamptons", 0, 245),
        });

        public VisitorAreas(IEnumerable<VisitorArea> areas, int weekendPercent = 125, int maximumPercent = 150, int reactionDays = 14)
        {
            if (areas == null) throw new ArgumentNullException(nameof(areas));
            if (weekendPercent < 50 || weekendPercent > 300) throw new ArgumentOutOfRangeException(nameof(weekendPercent));
            if (maximumPercent < 100 || maximumPercent > 200) throw new ArgumentOutOfRangeException(nameof(maximumPercent));
            if (reactionDays < 1 || reactionDays > 90) throw new ArgumentOutOfRangeException(nameof(reactionDays));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var area in areas)
            {
                if (!seen.Add(area.District)) throw new ArgumentException("Duplicate area " + area.District + ".", nameof(areas));
                this.areas.Add(area); Commuters += area.Commuters; Tourists += area.Tourists;
            }
            if (this.areas.Count > MaximumAreas) throw new ArgumentException("Too many areas.", nameof(areas));
            this.areas.Sort((a, b) => string.CompareOrdinal(a.District, b.District));
            WeekendPercent = weekendPercent; MaximumPercent = maximumPercent; ReactionDays = reactionDays;
            double busiest = Tourists * Math.Max(100, weekendPercent) / 100.0 * maximumPercent / 100.0;
            TouristPool = (long)Math.Ceiling(busiest * 100 / BusiestPresencePercent);
            if (Commuters + TouristPool > PopulationCensusPolicy.MaximumVisitors) throw new ArgumentException("The areas ask for more visitors than the city can hold.", nameof(areas));
        }

        public IReadOnlyList<VisitorArea> Areas => areas;
        public int WeekendPercent { get; }
        public int MaximumPercent { get; }
        public int ReactionDays { get; }
        public long Commuters { get; }
        public long Tourists { get; }
        public long TouristPool { get; }

        public VisitorAreas In(IReadOnlyList<Place> places)
        {
            var present = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var place in places) if (!string.IsNullOrWhiteSpace(place.District)) present.Add(place.District);
            var asked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var area in areas) asked.Add(area.District);
            var resolved = new List<VisitorArea>();
            foreach (var area in areas)
            {
                string name = area.District;
                if (!present.Contains(name))
                    foreach (string district in present)
                        if (AreaName(district) == AreaName(name) && asked.Add(district)) { name = district; break; }
                resolved.Add(new VisitorArea(name, area.Commuters, area.Tourists));
            }
            return new VisitorAreas(resolved, WeekendPercent, MaximumPercent, ReactionDays);
        }

        private static string AreaName(string district)
        {
            int at = district.LastIndexOf("neighborhood_", StringComparison.Ordinal);
            return at < 0 ? district : district.Substring(at + "neighborhood_".Length);
        }

        internal int AreaFor(string id, int seed, VisitorPattern pattern)
        {
            bool tourist = pattern == VisitorPattern.DayVisit;
            long total = tourist ? Tourists : Commuters;
            if (total == 0) return -1;
            long draw = StableRandom.Hash((id ?? "") + (tourist ? ":tourist-area" : ":commuter-area"), seed) % total, sum = 0;
            for (int i = 0; i < areas.Count; i++)
            {
                sum += tourist ? areas[i].Tourists : areas[i].Commuters;
                if (draw < sum) return i;
            }
            return areas.Count - 1;
        }

        internal string DistrictFor(string id, int seed, VisitorPattern pattern)
        {
            int area = AreaFor(id, seed, pattern);
            return area < 0 ? "" : areas[area].District;
        }

        internal int BasisPoints(int weekday, double appeal, Holiday? holiday = null)
        {
            if (TouristPool == 0) return 0;
            double share = (double)Tourists / TouristPool * Math.Max(holiday != null || DayPlanner.IsWeekend(weekday) ? WeekendPercent / 100.0 : 1, (holiday?.TouristPercent ?? 100) / 100.0);
            return (int)Math.Round(10000 * Math.Min(1, share * appeal));
        }
    }

    public static class TourismPolicy
    {
        public const double ShareFromOtherAreas = .25, VenuesForHalfTheGain = 4;

        public static double Draw(string businessType) => businessType == ShoppingRules.Theater ? 2
            : businessType == ShoppingRules.Cinema ? 1.5 : businessType == ShoppingRules.Nightclub ? 1 : 0;

        public static double PriceFactor(double ratio) => Math.Max(.1, Math.Min(1.5, 1 / Math.Max(.01, ratio)));

        public static double Appeal(double addedVenues, int maximumPercent)
        {
            double most = maximumPercent / 100.0 - 1, gain = most * (1 - Math.Pow(2, -Math.Abs(addedVenues) / VenuesForHalfTheGain));
            return addedVenues >= 0 ? 1 + gain : 1 - gain;
        }
    }

    public sealed class VisitorCrowd
    {
        public const string MemoryKey = "persistentcity:tourism-v1";
        private readonly double[] today, tomorrow;
        private readonly IDictionary<string, string>? memory;
        private double[]? baseline;

        internal VisitorCrowd(VisitorAreas areas, int day, IDictionary<string, string>? memory)
        {
            Areas = areas; Day = day; this.memory = memory;
            today = new double[areas.Areas.Count]; tomorrow = new double[today.Length];
            for (int i = 0; i < today.Length; i++) today[i] = tomorrow[i] = 1;
            if (memory != null && memory.TryGetValue(MemoryKey, out var saved)) Read(saved);
        }

        public VisitorAreas Areas { get; }
        internal HolidayCalendar? Holidays { get; set; }
        public int Day { get; private set; }
        public double Appeal(string district)
        {
            for (int i = 0; i < today.Length; i++) if (Areas.Areas[i].District == district) return today[i];
            return 1;
        }

        internal void Join(VisitorPerson visitor, int seed)
        {
            visitor.Crowd = this;
            visitor.CrowdArea = Areas.AreaFor(visitor.Id, seed, visitor.Stay.Pattern);
        }

        internal int BasisPoints(int area, int day)
        {
            double appeal = area < 0 ? 1 : (day <= Day ? today : tomorrow)[area];
            return Areas.BasisPoints(DayPlanner.Weekday(day), appeal, Holidays?.On(day));
        }

        internal void Roll(double[]? venues)
        {
            Array.Copy(tomorrow, today, today.Length);
            Day++;
            if (venues == null) return;
            baseline ??= (double[])venues.Clone();
            double all = 0;
            for (int i = 0; i < venues.Length; i++) all += venues[i] - baseline[i];
            for (int i = 0; i < venues.Length; i++)
            {
                double own = venues[i] - baseline[i];
                double target = TourismPolicy.Appeal(own + TourismPolicy.ShareFromOtherAreas * (all - own), Areas.MaximumPercent);
                tomorrow[i] += (target - tomorrow[i]) / Areas.ReactionDays;
            }
            if (memory != null) memory[MemoryKey] = Write();
        }

        private string Write()
        {
            var text = new StringBuilder("1|").Append(Day.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < today.Length; i++)
                text.Append('|').Append(Uri.EscapeDataString(Areas.Areas[i].District)).Append(',').Append(Number(baseline![i])).Append(',').Append(Number(today[i])).Append(',').Append(Number(tomorrow[i]));
            return text.ToString();
        }
        private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        private void Read(string text)
        {
            var parts = text.Split('|');
            if (parts.Length < 2 || parts[0] != "1" || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int day) || day > Day) return;
            if (parts.Length != today.Length + 2) return;
            var first = new double[today.Length]; var now = new double[today.Length]; var next = new double[today.Length];
            for (int i = 0; i < today.Length; i++)
            {
                var cells = parts[i + 2].Split(',');
                if (cells.Length != 4 || Uri.UnescapeDataString(cells[0]) != Areas.Areas[i].District
                    || !Try(cells[1], 0, 1e6, out first[i]) || !Try(cells[2], 0, 2, out now[i]) || !Try(cells[3], 0, 2, out next[i])) return;
            }
            Array.Copy(now, today, now.Length); Array.Copy(next, tomorrow, next.Length);
            baseline = first; Day = day;
        }
        private static bool Try(string text, double low, double high, out double value)
            => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= low && value <= high;
    }

    public sealed partial class CitySimulator
    {
        private VisitorCrowd? crowd;
        public VisitorCrowd? Crowd => crowd;

        public void AttachVisitorAreas(VisitorAreas areas, IDictionary<string, string>? memory = null)
        {
            if (areas == null) throw new ArgumentNullException(nameof(areas));
            crowd = new VisitorCrowd(areas.In(State.Places), (int)(State.Minute / 1440), memory) { Holidays = Holidays };
            foreach (var visitor in State.Visitors) crowd.Join(visitor, State.Seed);
            fillPlan = null;
        }

        private void RollCrowd()
        {
            if (crowd == null) return;
            int day = (int)(State.Minute / 1440);
            while (crowd.Day < day) crowd.Roll(LeisureOnOffer(crowd.Areas));
        }

        private double[]? LeisureOnOffer(VisitorAreas areas)
        {
            if (purchases != null && !(purchases is IShopOffers)) return null;
            var offers = purchases as IShopOffers;
            var venues = new double[areas.Areas.Count];
            var leisure = LeisureVenues.Ids(State.Places);
            foreach (var place in State.Places)
            {
                double draw = TourismPolicy.Draw(place.BusinessType);
                if (draw == 0 || !LeisureVenues.Hosts(place, leisure)) continue;
                for (int i = 0; i < venues.Length; i++)
                {
                    if (areas.Areas[i].District != place.District) continue;
                    var menu = offers != null && purchases!.Serves(place.Id) ? offers.Offers(place.Id) : null;
                    if (menu != null && menu.Count == 0) break;
                    double ratio = menu == null ? 1 : ShoppingMarket.PriceRatio(menu);
                    var profile = ShoppingRules.For(place.BusinessType);
                    double stars = menu == null || profile == null || !profile.Show ? 0
                        : ShoppingRules.Stars(profile, offers!.ServicePercent(place.Id), 1, offers.Seats(place.Id));
                    venues[i] += draw * TourismPolicy.PriceFactor(ratio) * (1 + .5 * stars);
                    break;
                }
            }
            return venues;
        }
    }
}
