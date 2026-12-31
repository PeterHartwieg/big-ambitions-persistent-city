using System;

namespace PersistentCity.Core
{
    public sealed class CitySpending
    {
        public const int HigherIncomeFromCents = 15000, TypicalIncomeCents = 21000;

        public CitySpending(int higherIncomePercent = 100, int commuterCityPercent = 33, int touristDailyBudgetCents = 15000)
        {
            if (higherIncomePercent < 0 || higherIncomePercent > 400) throw new ArgumentOutOfRangeException(nameof(higherIncomePercent));
            if (commuterCityPercent < 0 || commuterCityPercent > 100) throw new ArgumentOutOfRangeException(nameof(commuterCityPercent));
            if (touristDailyBudgetCents < 100 || touristDailyBudgetCents > 100000) throw new ArgumentOutOfRangeException(nameof(touristDailyBudgetCents));
            HigherIncomePercent = higherIncomePercent; CommuterCityPercent = commuterCityPercent; TouristDailyBudgetCents = touristDailyBudgetCents;
        }

        public int HigherIncomePercent { get; }
        public int CommuterCityPercent { get; }
        public int TouristDailyBudgetCents { get; }

        public int Income(int baseCents)
            => (int)Math.Min(1000000, baseCents + Math.Max(0L, baseCents - HigherIncomeFromCents) * HigherIncomePercent / 100);

        internal static bool Tourist(CitizenState person) => person.Visitor?.Stay.Pattern == VisitorPattern.DayVisit;

        internal Money SpentAtHome(int dailyIncomeCents, ResidentBudget budget)
        {
            long left = Math.Max(0L, (long)dailyIncomeCents - budget.DailyHousingCents - budget.DailyEssentialsCents - budget.DailyHomeFoodCents);
            return Money.FromCents(left * (100 - CommuterCityPercent) / 100);
        }

        internal Money HolidayBudget(ResidentBudget budget, double times = 1)
            => Money.FromCents((long)(times * TouristDailyBudgetCents * Math.Max(.5, Math.Min(3, budget.BaseIncomeCents / (double)TypicalIncomeCents))));
    }

    public sealed partial class CitySimulator
    {
        internal CitySpending? Spending { get; private set; }

        public void AttachSpending(CitySpending? spending)
        {
            Spending = spending;
            food?.RestoreVisitorWalletModes();
        }

        internal bool Endows(CitizenState person)
            => person.IsVisitor && (Spending == null ? VisitorEndowments : CitySpending.Tourist(person));
    }
}
