using System;

namespace PersistentCity.Core
{
    public sealed class ResidentSkillRecord
    {
        public string ResidentId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double PermanentMastery { get; set; }
        public double TempBoost { get; set; }
        public int TempBoostUpdatedDay { get; set; }
        public int TenureDaysWorked { get; set; }
        public bool EverPlayerHired { get; set; }
        public bool PoachedByRival { get; set; }
    }

    public static class LabourSkills
    {
        public const double MaxNonPlayerInitialSkill = 75.0;
        public const double MaxPermanentMastery = 99.0;
        public const double MaxEffectiveSkill = 99.5;
        public const double TenureSoftCap = 82.0;
        public const double TempBoostDurationDays = 30.0;
        public const double MaxTempBoost = 35.0;
        public const double BoostHalfHeadroom = 20.0;
        public const double BaseTrainingPermanentGain = 5.0;
        public const double BaseTrainingTempBoost = 15.0;
        public const double TempBoostDecayPerDay = 0.5;
        public const double TenureDailyProgressFactor = 0.12;
        public const int MaxTenureDaysWorked = 1000000;

        public static double DecayedTempBoost(ResidentSkillRecord record, int day)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (record.TempBoost <= 0.0 || !Position.Finite(record.TempBoost)) return 0.0;
            double clamped = Math.Min(MaxTempBoost, record.TempBoost);
            int elapsed = day - record.TempBoostUpdatedDay;
            if (elapsed <= 0) return clamped;
            double remaining = clamped - elapsed * TempBoostDecayPerDay;
            return remaining > 1e-12 ? remaining : 0.0;
        }

        public static double EffectiveSkill(double permanentMastery, double decayedTempBoost)
        {
            double permanent = Clamp(permanentMastery, 0.0, MaxPermanentMastery);
            double boost = decayedTempBoost > 0.0 && Position.Finite(decayedTempBoost) ? decayedTempBoost : 0.0;
            double headroom = MaxEffectiveSkill - permanent;
            if (boost <= 0.0 || headroom <= 0.0) return permanent;
            double gain = headroom * (boost / (boost + BoostHalfHeadroom));
            return Math.Min(MaxEffectiveSkill, permanent + gain);
        }

        public static double EffectiveSkill(ResidentSkillRecord record, int day)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            return EffectiveSkill(record.PermanentMastery, DecayedTempBoost(record, day));
        }

        public static double CapInitialSkill(double requestedSkill, ResidentSkillRecord? existing, int day)
        {
            if (existing != null && existing.EverPlayerHired)
                return EffectiveSkill(existing, day);
            if (!Position.Finite(requestedSkill) || requestedSkill <= 0.0) return 0.0;
            return Math.Min(MaxNonPlayerInitialSkill, requestedSkill);
        }

        public static void ApplyTraining(ResidentSkillRecord record, int day, double intensity = 1.0)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day), "Day must be non-negative.");
            if (!Position.Finite(intensity) || intensity <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(intensity), "Training intensity must be finite and positive.");
            double clampedIntensity = Math.Min(3.0, intensity);
            double decayed = DecayedTempBoost(record, day);
            double permanent = Clamp(record.PermanentMastery, 0.0, MaxPermanentMastery);
            double headroomFraction = Math.Max(0.0, 1.0 - permanent / MaxEffectiveSkill);
            double permanentGain = BaseTrainingPermanentGain * clampedIntensity * headroomFraction * headroomFraction;
            record.PermanentMastery = Math.Min(MaxPermanentMastery, permanent + permanentGain);
            record.TempBoost = Math.Min(MaxTempBoost, decayed + BaseTrainingTempBoost * clampedIntensity);
            record.TempBoostUpdatedDay = day;
            record.EverPlayerHired = true;
        }

        public static void ApplyTenureDay(ResidentSkillRecord record, int day)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day), "Day must be non-negative.");
            if (record.TenureDaysWorked < MaxTenureDaysWorked)
                record.TenureDaysWorked++;
            double permanent = Clamp(record.PermanentMastery, 0.0, MaxPermanentMastery);
            if (permanent < TenureSoftCap)
            {
                double gap = TenureSoftCap - permanent;
                double gain = Math.Min(gap, TenureDailyProgressFactor * (gap / TenureSoftCap));
                record.PermanentMastery = Math.Min(TenureSoftCap, permanent + gain);
            }
            if (record.TempBoost > 0.0 && day > record.TempBoostUpdatedDay)
            {
                record.TempBoost = DecayedTempBoost(record, day);
                record.TempBoostUpdatedDay = day;
            }
        }

        internal static double Clamp(double value, double min, double max)
            => !Position.Finite(value) ? min : value < min ? min : value > max ? max : value;
    }
}
