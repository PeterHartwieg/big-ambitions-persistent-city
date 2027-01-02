using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PersistentCity.Core
{
    public sealed class HouseholdSentimentRecord
    {
        public string HomeId { get; set; } = "";
        public double Sentiment { get; set; }
        public int UpdatedDay { get; set; }
    }

    public sealed class LabourMarketState
    {
        public const int MaxSkillRecords = 200000;
        public const int MaxHouseholdSentiments = 20000;
        public const int MaxPendingCandidates = 10000;
        public const double HouseholdSentimentDecayDays = 30.0;

        private readonly SortedDictionary<string, ResidentSkillRecord> skills = new SortedDictionary<string, ResidentSkillRecord>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, HouseholdSentimentRecord> householdSentiments = new SortedDictionary<string, HouseholdSentimentRecord>(StringComparer.Ordinal);
        private readonly SortedSet<string> pendingCandidates = new SortedSet<string>(StringComparer.Ordinal);

        public EmployerRatingState Employer { get; } = new EmployerRatingState();

        public int SkillCount => skills.Count;
        public int HouseholdSentimentCount => householdSentiments.Count;
        public int PendingCandidateCount => pendingCandidates.Count;
        public int Records => skills.Count + householdSentiments.Count + pendingCandidates.Count + (Employer.HasNonDefaultState ? 1 : 0);

        private static string SkillKey(string residentId, string skillName) => residentId + "\n" + skillName;

        public ResidentSkillRecord? GetSkill(string residentId, string skillName)
        {
            if (skills.Count == 0 || string.IsNullOrEmpty(residentId) || string.IsNullOrEmpty(skillName)) return null;
            return skills.TryGetValue(SkillKey(residentId, skillName), out var record) ? record : null;
        }

        public ResidentSkillRecord GetOrCreateSkill(string residentId, string skillName, double initialMastery = 0.0, int day = 0, bool everPlayerHired = false)
        {
            if (string.IsNullOrWhiteSpace(residentId)) throw new ArgumentException("Resident ID is required.", nameof(residentId));
            if (string.IsNullOrWhiteSpace(skillName)) throw new ArgumentException("Skill name is required.", nameof(skillName));
            string key = SkillKey(residentId, skillName);
            if (skills.TryGetValue(key, out var existing)) return existing;
            if (skills.Count >= MaxSkillRecords) throw new InvalidOperationException("Maximum skill record count exceeded.");
            double capped = everPlayerHired
                ? LabourSkills.Clamp(initialMastery, 0.0, LabourSkills.MaxPermanentMastery)
                : LabourSkills.CapInitialSkill(initialMastery, null, day);
            var created = new ResidentSkillRecord
            {
                ResidentId = residentId,
                SkillName = skillName,
                PermanentMastery = capped,
                TempBoostUpdatedDay = day,
                EverPlayerHired = everPlayerHired
            };
            skills.Add(key, created);
            return created;
        }

        public void RecordPlayerHire(string residentId, string skillName, double initialEffectiveSkill, int day)
        {
            var record = GetOrCreateSkill(residentId, skillName, initialEffectiveSkill, day, false);
            if (!record.EverPlayerHired)
            {
                record.PermanentMastery = Math.Min(LabourSkills.MaxNonPlayerInitialSkill, LabourSkills.Clamp(initialEffectiveSkill, 0.0, LabourSkills.MaxPermanentMastery));
                record.EverPlayerHired = true;
            }
            record.PoachedByRival = false;
            pendingCandidates.Remove(residentId);
        }

        public void MarkPoachedByRival(string residentId, string skillName)
        {
            var record = GetSkill(residentId, skillName);
            if (record != null) record.PoachedByRival = true;
        }

        public bool IsPendingCandidate(string residentId) => pendingCandidates.Count > 0 && !string.IsNullOrEmpty(residentId) && pendingCandidates.Contains(residentId);

        public void MarkPendingCandidate(string residentId)
        {
            if (string.IsNullOrWhiteSpace(residentId)) throw new ArgumentException("Resident ID is required.", nameof(residentId));
            if (!pendingCandidates.Contains(residentId) && pendingCandidates.Count >= MaxPendingCandidates)
                throw new InvalidOperationException("Maximum pending candidate count exceeded.");
            pendingCandidates.Add(residentId);
        }

        public bool DiscardPendingCandidate(string residentId) => !string.IsNullOrEmpty(residentId) && pendingCandidates.Remove(residentId);

        public void ClearPendingCandidates() => pendingCandidates.Clear();

        public double GetHouseholdSentiment(string homeId, int day)
        {
            if (householdSentiments.Count == 0 || string.IsNullOrEmpty(homeId) || !householdSentiments.TryGetValue(homeId, out var record)) return 0.0;
            return DecaySigned(record.Sentiment, record.UpdatedDay, day, HouseholdSentimentDecayDays);
        }

        public void RecordHouseholdSentiment(string homeId, double delta, int day)
        {
            if (string.IsNullOrWhiteSpace(homeId)) throw new ArgumentException("Home ID is required.", nameof(homeId));
            if (!Position.Finite(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
            double current = GetHouseholdSentiment(homeId, day);
            double updated = LabourSkills.Clamp(current + delta, -1.0, 1.0);
            if (Math.Abs(updated) < 1e-4)
            {
                householdSentiments.Remove(homeId);
                return;
            }
            if (!householdSentiments.TryGetValue(homeId, out var record))
            {
                if (householdSentiments.Count >= MaxHouseholdSentiments) return;
                record = new HouseholdSentimentRecord { HomeId = homeId };
                householdSentiments.Add(homeId, record);
            }
            record.Sentiment = updated;
            record.UpdatedDay = day;
        }

        private static double DecaySigned(double value, int fromDay, int toDay, double durationDays)
        {
            if (value == 0.0 || !Position.Finite(value)) return 0.0;
            int elapsed = toDay - fromDay;
            if (elapsed <= 0) return value;
            if (elapsed >= durationDays) return 0.0;
            return value * (1.0 - elapsed / durationDays);
        }

        public string ToWire()
        {
            var text = new StringBuilder("1|")
                .Append(Employer.LastUpdatedDay.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(Scale(Employer.FiringPenalty)).Append('|')
                .Append(Scale(Employer.BonusBoost)).Append('|')
                .Append(Scale(Employer.BonusWageDiscount)).Append('|')
                .Append(Scale(Employer.BronzeCoverageShare)).Append('|')
                .Append(Scale(Employer.SilverCoverageShare)).Append('|')
                .Append(Scale(Employer.GoldCoverageShare));

            text.Append(';');
            string sep = "";
            foreach (var pair in skills)
            {
                var r = pair.Value;
                text.Append(sep)
                    .Append(Uri.EscapeDataString(r.ResidentId)).Append(',')
                    .Append(Uri.EscapeDataString(r.SkillName)).Append(',')
                    .Append(Scale(r.PermanentMastery)).Append(',')
                    .Append(Scale(r.TempBoost)).Append(',')
                    .Append(r.TempBoostUpdatedDay.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(r.TenureDaysWorked.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(r.EverPlayerHired ? '1' : '0').Append(',')
                    .Append(r.PoachedByRival ? '1' : '0');
                sep = "|";
            }

            text.Append(';');
            sep = "";
            foreach (var pair in householdSentiments)
            {
                var h = pair.Value;
                text.Append(sep)
                    .Append(Uri.EscapeDataString(h.HomeId)).Append(',')
                    .Append(ScaleSigned(h.Sentiment)).Append(',')
                    .Append(h.UpdatedDay.ToString(CultureInfo.InvariantCulture));
                sep = "|";
            }

            text.Append(';');
            sep = "";
            foreach (string id in pendingCandidates)
            {
                text.Append(sep).Append(Uri.EscapeDataString(id));
                sep = "|";
            }

            return text.ToString();
        }

        private static string Scale(double value) => ((long)Math.Round(Math.Max(0.0, value) * 10000.0)).ToString(CultureInfo.InvariantCulture);
        private static string ScaleSigned(double value) => ((long)Math.Round(value * 10000.0)).ToString(CultureInfo.InvariantCulture);

        public static LabourMarketState FromWire(string wire)
        {
            if (string.IsNullOrEmpty(wire)) throw Invalid();
            var sections = wire.Split(';');
            if (sections.Length != 4) throw Invalid();

            var header = sections[0].Split('|');
            if (header.Length != 8 || header[0] != "1") throw Invalid();
            if (!int.TryParse(header[1], NumberStyles.None, CultureInfo.InvariantCulture, out int lastDay)
                || !long.TryParse(header[2], NumberStyles.None, CultureInfo.InvariantCulture, out long firingScaled) || firingScaled > 500000
                || !long.TryParse(header[3], NumberStyles.None, CultureInfo.InvariantCulture, out long bonusScaled) || bonusScaled > 150000
                || !long.TryParse(header[4], NumberStyles.None, CultureInfo.InvariantCulture, out long discountScaled) || discountScaled > 1200
                || !long.TryParse(header[5], NumberStyles.None, CultureInfo.InvariantCulture, out long bronzeScaled) || bronzeScaled > 10000
                || !long.TryParse(header[6], NumberStyles.None, CultureInfo.InvariantCulture, out long silverScaled) || silverScaled > 10000
                || !long.TryParse(header[7], NumberStyles.None, CultureInfo.InvariantCulture, out long goldScaled) || goldScaled > 10000
                || bronzeScaled + silverScaled + goldScaled > 10001)
                throw Invalid();

            var result = new LabourMarketState();
            result.Employer.LastUpdatedDay = lastDay;
            result.Employer.FiringPenalty = firingScaled / 10000.0;
            result.Employer.BonusBoost = bonusScaled / 10000.0;
            result.Employer.BonusWageDiscount = discountScaled / 10000.0;
            result.Employer.BronzeCoverageShare = bronzeScaled / 10000.0;
            result.Employer.SilverCoverageShare = silverScaled / 10000.0;
            result.Employer.GoldCoverageShare = goldScaled / 10000.0;

            if (sections[1].Length > 0)
            {
                var parts = sections[1].Split('|');
                if (parts.Length > MaxSkillRecords) throw Invalid();
                string previousKey = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    var cells = parts[i].Split(',');
                    if (cells.Length != 8) throw Invalid();
                    string residentId = Uri.UnescapeDataString(cells[0]);
                    string skillName = Uri.UnescapeDataString(cells[1]);
                    if (residentId.Length == 0 || residentId.Length > 256 || skillName.Length == 0 || skillName.Length > 128) throw Invalid();
                    string key = SkillKey(residentId, skillName);
                    if (string.CompareOrdinal(previousKey, key) >= 0) throw Invalid();
                    if (!long.TryParse(cells[2], NumberStyles.None, CultureInfo.InvariantCulture, out long permScaled) || permScaled > 990000
                        || !long.TryParse(cells[3], NumberStyles.None, CultureInfo.InvariantCulture, out long tempScaled) || tempScaled > 350000
                        || !int.TryParse(cells[4], NumberStyles.None, CultureInfo.InvariantCulture, out int tempDay)
                        || !int.TryParse(cells[5], NumberStyles.None, CultureInfo.InvariantCulture, out int tenureDays)
                        || cells[6] != "0" && cells[6] != "1"
                        || cells[7] != "0" && cells[7] != "1")
                        throw Invalid();
                    result.skills.Add(key, new ResidentSkillRecord
                    {
                        ResidentId = residentId,
                        SkillName = skillName,
                        PermanentMastery = permScaled / 10000.0,
                        TempBoost = tempScaled / 10000.0,
                        TempBoostUpdatedDay = tempDay,
                        TenureDaysWorked = tenureDays,
                        EverPlayerHired = cells[6] == "1",
                        PoachedByRival = cells[7] == "1"
                    });
                    previousKey = key;
                }
            }

            if (sections[2].Length > 0)
            {
                var parts = sections[2].Split('|');
                if (parts.Length > MaxHouseholdSentiments) throw Invalid();
                string previousHome = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    var cells = parts[i].Split(',');
                    if (cells.Length != 3) throw Invalid();
                    string homeId = Uri.UnescapeDataString(cells[0]);
                    if (homeId.Length == 0 || homeId.Length > 256 || string.CompareOrdinal(previousHome, homeId) >= 0) throw Invalid();
                    if (!long.TryParse(cells[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long sentScaled) || Math.Abs(sentScaled) > 10000
                        || !int.TryParse(cells[2], NumberStyles.None, CultureInfo.InvariantCulture, out int updatedDay))
                        throw Invalid();
                    result.householdSentiments.Add(homeId, new HouseholdSentimentRecord
                    {
                        HomeId = homeId,
                        Sentiment = sentScaled / 10000.0,
                        UpdatedDay = updatedDay
                    });
                    previousHome = homeId;
                }
            }

            if (sections[3].Length > 0)
            {
                var parts = sections[3].Split('|');
                if (parts.Length > MaxPendingCandidates) throw Invalid();
                string previousId = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    string id = Uri.UnescapeDataString(parts[i]);
                    if (id.Length == 0 || id.Length > 256 || string.CompareOrdinal(previousId, id) >= 0) throw Invalid();
                    result.pendingCandidates.Add(id);
                    previousId = id;
                }
            }

            return result;
        }

        private static FormatException Invalid() => new FormatException("Invalid labour market.");
    }
}
