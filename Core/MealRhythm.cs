using System;
using System.Globalization;

namespace PersistentCity.Core
{
    public enum MealKind { Legacy, Breakfast, Lunch, Dinner, Coffee, Break }

    public static class MealRhythm
    {
        public const int PolicyVersion = 1;
        public const int ReturnAllowanceMinutes = 150;
        public const int ShortestWalkLimitMinutes = 40, WalkLimitStepMinutes = 15;
        private static readonly string[] KindNames = { nameof(MealKind.Legacy), nameof(MealKind.Breakfast), nameof(MealKind.Lunch), nameof(MealKind.Dinner), nameof(MealKind.Coffee), nameof(MealKind.Break) };
        public const int KindsPerDay = 5;
        public static int Order(MealKind kind) => kind == MealKind.Legacy ? 0 : kind == MealKind.Breakfast ? 1 : kind == MealKind.Coffee ? 2
            : kind == MealKind.Lunch ? 3 : kind == MealKind.Break ? 4 : 5;
        public static MealKind Next(MealKind kind) => kind == MealKind.Breakfast ? MealKind.Coffee : kind == MealKind.Coffee ? MealKind.Lunch
            : kind == MealKind.Lunch ? MealKind.Break : kind == MealKind.Break ? MealKind.Dinner : MealKind.Breakfast;
        public static MealKind Period(MealKind kind) => kind == MealKind.Coffee ? MealKind.Breakfast : kind == MealKind.Break ? MealKind.Lunch : kind;
        private static string KindName(MealKind kind) => (uint)kind < (uint)KindNames.Length ? KindNames[(int)kind] : kind.ToString();
        private static int Draw(CitizenState p, int seed, MealKind kind, string suffix, int radius)
            => Draw(StableRandom.Finish(StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed), p.Identity.Id), ":meal:"), KindName(kind)), suffix)), radius);
        private static int Draw(CitizenState p, int seed, MealKind kind, int day, int radius)
            => Draw(StableRandom.Finish(StableRandom.AppendDecimal(StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Begin(seed), p.Identity.Id), ":meal:"), KindName(kind)), ":day:"), day)), radius);
        private static int Draw(uint hash, int radius) => (int)(hash % (uint)(radius * 2 + 1)) - radius;
        public static string IntentId(string id, int day, MealKind kind) => kind == MealKind.Legacy
            ? FoodDemand.IntentId(id, day)
            : "food:" + Uri.EscapeDataString(id) + ":" + kind.ToString().ToLowerInvariant() + ":" + day.ToString(CultureInfo.InvariantCulture);
        public static double DesiredAt(CitizenState person, int seed, int day, MealKind kind)
        {
            if (kind == MealKind.Legacy) return FoodRoutinePlanning.DesiredMealMinute(person, seed, day);
            var planned = Planned(person, day, kind);
            return planned != null ? planned.EarliestStart : DrawDesiredAt(person, seed, day, kind);
        }

        private static PlanItem? Planned(CitizenState person, int day, MealKind kind)
        {
            var plan = person.Plan;
            if (plan == null || plan.Day != day) return null;
            var items = plan.Items;
            for (int i = 0; i < items.Count; i++) { var item = items[i]; if (item.Kind == PlanItemKind.Meal && item.Meal == kind) return item; }
            return null;
        }

        internal static double DrawDesiredAt(CitizenState person, int seed, int day, MealKind kind)
        {
            if (kind == MealKind.Coffee) return DesiredAt(person, seed, day, MealKind.Breakfast);
            double wake = DailyRhythm.OnDay(person, seed, day - 1).EndsAt;
            int offset = kind == MealKind.Breakfast ? 30 : kind == MealKind.Lunch ? 300 : kind == MealKind.Break ? 480 : 690;
            int radius = kind == MealKind.Breakfast ? 15 : kind == MealKind.Lunch ? 30 : 45;
            double desired = wake + offset + Draw(person, seed, kind, ":habit", radius)
                + Draw(person, seed, kind, day, kind == MealKind.Breakfast ? 10 : 15);
            return Math.Min(desired, Math.Min((day + 1) * 1440.0, DailyRhythm.OnDay(person, seed, day).StartsAt) - 90);
        }
        public static double ExpiresAt(CitizenState person, int seed, int day, MealKind kind)
        {
            var planned = kind == MealKind.Legacy ? null : Planned(person, day, kind);
            return planned != null ? planned.EndsAt : DrawExpiresAt(person, seed, day, kind, DesiredAt(person, seed, day, kind));
        }

        internal static double DrawExpiresAt(CitizenState person, int seed, int day, MealKind kind, double desired)
        {
            int window = kind == MealKind.Legacy ? 240 : kind == MealKind.Breakfast ? 90 : kind == MealKind.Lunch ? FoodClockReach.LunchWindowMinutes : kind == MealKind.Break ? 90 : 150;
            double end = Math.Min((day + 1) * 1440.0, desired + window);
            return kind == MealKind.Legacy ? end : Math.Min(end, DailyRhythm.OnDay(person, seed, day).StartsAt);
        }
        public static int EatingMinutes(MealKind kind) => kind == MealKind.Legacy ? 15
            : CoffeeRuns.Is(kind) ? 5 : kind == MealKind.Breakfast ? 10 : kind == MealKind.Lunch ? 20 : 30;
        public static int BreakMinutes(CitizenState person, int seed, MealKind kind)
        {
            int available = FoodRoutinePlanning.BreakMinutes(person.Identity.Id, seed, person.Activity);
            if (kind == MealKind.Legacy || kind == MealKind.Lunch) return available;
            if (CoffeeRuns.Is(kind)) return 20;
            if (kind == MealKind.Breakfast) return Math.Min(45, available);
            return person.Activity == Activity.Work || person.Activity == Activity.Study ? available : 90;
        }
        public static int QueueMinutes(MealKind kind, Activity activity) => kind == MealKind.Breakfast || CoffeeRuns.Is(kind) ? 5
            : activity == Activity.Work || activity == Activity.Study ? 10 : kind == MealKind.Dinner ? 20 : 15;
        public static void Apply(FoodConsumer consumer, MealKind kind)
        {
            if (kind == MealKind.Legacy) return;
            consumer.ValueOfTimeCentsPerMinute = (int)Math.Round(consumer.ValueOfTimeCentsPerMinute
                * (kind == MealKind.Breakfast || CoffeeRuns.Is(kind) ? 1.3 : kind == MealKind.Dinner ? .8 : 1));
            consumer.ServiceQualityValueCents = (int)Math.Round(consumer.ServiceQualityValueCents
                * (kind == MealKind.Breakfast || CoffeeRuns.Is(kind) ? .6 : kind == MealKind.Dinner ? 1.6 : 1));
        }
        public static double ConvenienceWeight(CitizenState person, MealKind kind) => kind == MealKind.Breakfast ? .55
            : kind == MealKind.Dinner ? (person.Identity.Persona == Persona.Parent ? 1 : 1.25) : 1;
        public static int ProductPenalty(MealKind kind, string product) => FoodProducts.Penalty(kind, product);
    }
}
