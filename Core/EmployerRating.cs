using System;

namespace PersistentCity.Core
{
    public enum HealthInsuranceTier { None = 0, Bronze = 1, Silver = 2, Gold = 3 }

    public sealed class EmployerRatingState
    {
        public int LastUpdatedDay { get; set; }
        public double FiringPenalty { get; set; }
        public double BonusBoost { get; set; }
        public double BonusWageDiscount { get; set; }
        public double BronzeCoverageShare { get; set; }
        public double SilverCoverageShare { get; set; }
        public double GoldCoverageShare { get; set; }

        public bool HasNonDefaultState =>
            LastUpdatedDay != 0
            || FiringPenalty > 0.0
            || BonusBoost > 0.0
            || BonusWageDiscount > 0.0
            || BronzeCoverageShare > 0.0
            || SilverCoverageShare > 0.0
            || GoldCoverageShare > 0.0;

        public double CurrentRating(int day)
        {
            double firing = EmployerRating.DecayByRate(FiringPenalty, LastUpdatedDay, day, EmployerRating.FiringRecoveryPerDay);
            double bonus = EmployerRating.DecayByRate(BonusBoost, LastUpdatedDay, day, EmployerRating.BonusDecayPerDay);
            double insurance = InsuranceBoost();
            return LabourSkills.Clamp(EmployerRating.NeutralRating - firing + bonus + insurance, 0.0, 100.0);
        }

        public double CurrentBonusWageDiscount(int day)
            => EmployerRating.DecayByRate(BonusWageDiscount, LastUpdatedDay, day, EmployerRating.BonusWageDiscountDecayPerDay);

        public double InsuranceBoost()
            => BronzeCoverageShare * EmployerRating.BronzeInsuranceBoost
             + SilverCoverageShare * EmployerRating.SilverInsuranceBoost
             + GoldCoverageShare * EmployerRating.GoldInsuranceBoost;

        public void AdvanceToDay(int day)
        {
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (day <= LastUpdatedDay) return;
            FiringPenalty = EmployerRating.DecayByRate(FiringPenalty, LastUpdatedDay, day, EmployerRating.FiringRecoveryPerDay);
            BonusBoost = EmployerRating.DecayByRate(BonusBoost, LastUpdatedDay, day, EmployerRating.BonusDecayPerDay);
            BonusWageDiscount = EmployerRating.DecayByRate(BonusWageDiscount, LastUpdatedDay, day, EmployerRating.BonusWageDiscountDecayPerDay);
            LastUpdatedDay = day;
        }

        public void RecordFiring(int day)
        {
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            AdvanceToDay(day);
            FiringPenalty = Math.Min(EmployerRating.MaxFiringPenalty, FiringPenalty + EmployerRating.FiringPenaltyPerEvent);
            LastUpdatedDay = Math.Max(LastUpdatedDay, day);
        }

        public void RecordBonus(int day, double magnitude = 1.0)
        {
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (!Position.Finite(magnitude) || magnitude <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(magnitude), "Bonus magnitude must be finite and positive.");
            AdvanceToDay(day);
            double clamped = Math.Min(3.0, magnitude);
            double remaining = Math.Max(0.0, EmployerRating.MaxBonusBoost - BonusBoost);
            double added = EmployerRating.BaseBonusRatingGain * clamped * (remaining / EmployerRating.MaxBonusBoost);
            BonusBoost = Math.Min(EmployerRating.MaxBonusBoost, BonusBoost + added);
            double discountGain = EmployerRating.BaseBonusWageDiscount * clamped;
            BonusWageDiscount = Math.Min(LabourWages.MaxBonusWageDiscount, Math.Max(BonusWageDiscount, discountGain));
            LastUpdatedDay = Math.Max(LastUpdatedDay, day);
        }

        public void SetHealthInsuranceCoverage(double bronzeShare, double silverShare, double goldShare)
        {
            if (!Position.Finite(bronzeShare)) throw new ArgumentOutOfRangeException(nameof(bronzeShare));
            if (!Position.Finite(silverShare)) throw new ArgumentOutOfRangeException(nameof(silverShare));
            if (!Position.Finite(goldShare)) throw new ArgumentOutOfRangeException(nameof(goldShare));
            double b = LabourSkills.Clamp(bronzeShare, 0.0, 1.0);
            double s = LabourSkills.Clamp(silverShare, 0.0, 1.0);
            double g = LabourSkills.Clamp(goldShare, 0.0, 1.0);
            double total = b + s + g;
            if (total > 1.0)
            {
                b /= total;
                s /= total;
                g /= total;
            }
            BronzeCoverageShare = b;
            SilverCoverageShare = s;
            GoldCoverageShare = g;
        }
    }

    public static class EmployerRating
    {
        public const double NeutralRating = 50.0;
        public const double FiringPenaltyPerEvent = 8.0;
        public const double MaxFiringPenalty = 50.0;
        public const double FiringRecoveryDays = 32.0;
        public const double FiringRecoveryPerDay = 0.25;
        public const double BaseBonusRatingGain = 3.0;
        public const double MaxBonusBoost = 16.0;
        public const double BonusDecayDays = 24.0;
        public const double BonusDecayPerDay = 0.125;
        public const double BaseBonusWageDiscount = 0.09375;
        public const double BonusWageDiscountDays = 24.0;
        public const double BonusWageDiscountDecayPerDay = 0.00390625;
        public const double BronzeInsuranceBoost = 8.0;
        public const double SilverInsuranceBoost = 16.0;
        public const double GoldInsuranceBoost = 25.0;
        public const double BackgroundSwitcherMinRating = 55.0;
        public const double PoachMinSkill = 50.0;
        public const double PoachSafeRating = 55.0;
        public const double MaxDailyPoachRisk = 0.05;

        internal static double DecayByRate(double value, int fromDay, int toDay, double ratePerDay)
        {
            if (value <= 0.0 || !Position.Finite(value)) return 0.0;
            int elapsed = toDay - fromDay;
            if (elapsed <= 0) return value;
            double remaining = value - elapsed * ratePerDay;
            return remaining > 1e-12 ? remaining : 0.0;
        }

        public static double HighSkillApplicantWillingness(double rating, double effectiveSkill)
        {
            double r = LabourSkills.Clamp(rating, 0.0, 100.0);
            double skillSensitivity = LabourSkills.Clamp((effectiveSkill - 25.0) / 55.0, 0.0, 1.0);
            if (skillSensitivity <= 0.0) return 1.0;
            double factor;
            if (r < 45.0)
            {
                double deficit = (45.0 - r) / 45.0;
                factor = 1.0 - 0.95 * Math.Sqrt(deficit);
            }
            else if (r <= 65.0)
            {
                factor = 1.0 + 0.10 * ((r - 45.0) / 20.0);
            }
            else
            {
                factor = 1.10 + 0.40 * ((r - 65.0) / 35.0);
            }
            double blended = 1.0 + (factor - 1.0) * skillSensitivity;
            return Math.Max(0.05, blended);
        }

        public static double BackgroundSwitcherWillingness(double rating)
        {
            double r = LabourSkills.Clamp(rating, 0.0, 100.0);
            if (r < BackgroundSwitcherMinRating) return 0.0;
            return (r - BackgroundSwitcherMinRating) / (100.0 - BackgroundSwitcherMinRating);
        }

        public static double DailyPoachRisk(double rating, double effectiveSkill)
        {
            double r = LabourSkills.Clamp(rating, 0.0, 100.0);
            double s = LabourSkills.Clamp(effectiveSkill, 0.0, 100.0);
            if (r >= PoachSafeRating || s < PoachMinSkill) return 0.0;
            double ratingDeficit = (PoachSafeRating - r) / PoachSafeRating;
            double skillFactor = (s - PoachMinSkill) / (100.0 - PoachMinSkill);
            return MaxDailyPoachRisk * ratingDeficit * (0.30 + 0.70 * skillFactor);
        }

        public static double WealthyCustomerPreference(double rating, double incomeLevel)
        {
            double r = LabourSkills.Clamp(rating, 0.0, 100.0);
            double income = LabourSkills.Clamp(incomeLevel, 0.0, 3.0);
            if (income <= 0.0) return 1.0;
            double sensitivity = (income / 3.0) * 0.25;
            return 1.0 + sensitivity * ((r - NeutralRating) / NeutralRating);
        }
    }
}
