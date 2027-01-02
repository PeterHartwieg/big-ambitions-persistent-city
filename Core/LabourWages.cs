using System;

namespace PersistentCity.Core
{
    public readonly struct WageRequest
    {
        public WageRequest(double baseHourlyWage, double effectiveSkill, bool isStudent,
            bool isPartTimeOrEveningOrWeekend, double commuteFit, bool isNightShift,
            bool isNightOwl, double bonusDiscountFraction)
        {
            BaseHourlyWage = baseHourlyWage;
            EffectiveSkill = effectiveSkill;
            IsStudent = isStudent;
            IsPartTimeOrEveningOrWeekend = isPartTimeOrEveningOrWeekend;
            CommuteFit = commuteFit;
            IsNightShift = isNightShift;
            IsNightOwl = isNightOwl;
            BonusDiscountFraction = bonusDiscountFraction;
        }

        public double BaseHourlyWage { get; }
        public double EffectiveSkill { get; }
        public bool IsStudent { get; }
        public bool IsPartTimeOrEveningOrWeekend { get; }
        public double CommuteFit { get; }
        public bool IsNightShift { get; }
        public bool IsNightOwl { get; }
        public double BonusDiscountFraction { get; }
    }

    public static class LabourWages
    {
        public const double StudentPartTimeMultiplier = 0.85;
        public const double NightShiftNonNightOwlMultiplier = 1.20;
        public const double NightShiftNightOwlMultiplier = 0.97;
        public const double NightShiftNonNightOwlDailyQuitRisk = 0.015;
        public const double MaxCommuteDiscount = 0.10;
        public const double MaxCommutePenalty = 0.08;
        public const double MaxBonusWageDiscount = 0.125;
        public const double MinimumHourlyWage = 1.0;

        public static double SkillMultiplier(double effectiveSkill)
        {
            double s = LabourSkills.Clamp(effectiveSkill, 0.0, 100.0) / 100.0;
            return 1.0 + 0.30 * s + 1.80 * s * s * s;
        }

        public static double CommuteMultiplier(double commuteFit)
        {
            double fit = LabourSkills.Clamp(commuteFit, 0.0, 1.0);
            if (fit >= 0.5) return 1.0 - (fit - 0.5) * 2.0 * MaxCommuteDiscount;
            return 1.0 + (0.5 - fit) * 2.0 * MaxCommutePenalty;
        }

        public static double ShiftMultiplier(bool isNightShift, bool isNightOwl)
            => !isNightShift ? 1.0 : isNightOwl ? NightShiftNightOwlMultiplier : NightShiftNonNightOwlMultiplier;

        public static double StudentMultiplier(bool isStudent, bool isPartTimeOrEveningOrWeekend)
            => isStudent && isPartTimeOrEveningOrWeekend ? StudentPartTimeMultiplier : 1.0;

        public static double BonusDiscountMultiplier(double bonusDiscountFraction)
            => 1.0 - LabourSkills.Clamp(bonusDiscountFraction, 0.0, MaxBonusWageDiscount);

        public static double NightShiftDailyQuitRisk(bool isNightShift, bool isNightOwl)
            => isNightShift && !isNightOwl ? NightShiftNonNightOwlDailyQuitRisk : 0.0;

        public static double CalculateHourlyWage(WageRequest request)
        {
            if (!Position.Finite(request.BaseHourlyWage) || request.BaseHourlyWage <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(request), "Base hourly wage must be finite and positive.");
            double wage = request.BaseHourlyWage
                * SkillMultiplier(request.EffectiveSkill)
                * StudentMultiplier(request.IsStudent, request.IsPartTimeOrEveningOrWeekend)
                * CommuteMultiplier(request.CommuteFit)
                * ShiftMultiplier(request.IsNightShift, request.IsNightOwl)
                * BonusDiscountMultiplier(request.BonusDiscountFraction);
            return Math.Max(MinimumHourlyWage, Math.Round(wage, 2, MidpointRounding.AwayFromZero));
        }
    }
}
