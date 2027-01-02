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
        public const int MaxPlayerEmployers = 50000;
        public const int MaxStandbyEmployees = 50000;
        public const int MaxAutoTrainingRecords = 50000;
        public const int MaxIdLength = 128;
        public const int DefaultPendingCandidateDays = 7;
        public const double HouseholdSentimentDecayDays = 32.0;
        public const double HouseholdSentimentDecayPerDay = 0.03125;

        private readonly Dictionary<string, Dictionary<string, ResidentSkillRecord>> skillsByResident
            = new Dictionary<string, Dictionary<string, ResidentSkillRecord>>(StringComparer.Ordinal);
        private int skillCount;
        private readonly Dictionary<string, HouseholdSentimentRecord> householdSentiments
            = new Dictionary<string, HouseholdSentimentRecord>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> pendingCandidates
            = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> playerEmployers
            = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> standbyEmployees
            = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> lastAutoTrainingDay
            = new Dictionary<string, int>(StringComparer.Ordinal);

        public EmployerRatingState Employer { get; } = new EmployerRatingState();

        public int SkillCount => skillCount;
        public int HouseholdSentimentCount => householdSentiments.Count;
        public int PendingCandidateCount => pendingCandidates.Count;
        public int PlayerEmployerCount => playerEmployers.Count;
        public int StandbyEmployeeCount => standbyEmployees.Count;
        public int LastAutoTrainingCount => lastAutoTrainingDay.Count;
        public IReadOnlyCollection<string> StandbyEmployees => standbyEmployees;
        public IReadOnlyDictionary<string, int> LastAutoTrainingDay => lastAutoTrainingDay;
        public int Records => skillCount + householdSentiments.Count + pendingCandidates.Count + playerEmployers.Count + standbyEmployees.Count + lastAutoTrainingDay.Count + (Employer.HasNonDefaultState ? 1 : 0);

        public ResidentSkillRecord? GetSkill(string residentId, string skillName)
        {
            if (skillCount == 0 || string.IsNullOrEmpty(residentId) || string.IsNullOrEmpty(skillName)) return null;
            return skillsByResident.TryGetValue(residentId, out var bySkill)
                && bySkill.TryGetValue(skillName, out var record) ? record : null;
        }

        public IReadOnlyList<ResidentSkillRecord> GetSkills(string residentId)
        {
            if (skillCount == 0 || string.IsNullOrEmpty(residentId) || !skillsByResident.TryGetValue(residentId, out var bySkill) || bySkill.Count == 0)
                return Array.Empty<ResidentSkillRecord>();
            var list = new List<ResidentSkillRecord>(bySkill.Count);
            foreach (var record in bySkill.Values) list.Add(record);
            list.Sort((a, b) => string.CompareOrdinal(a.SkillName, b.SkillName));
            return list;
        }

        private static void RequireValidId(string value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdLength)
                throw new ArgumentException("Identifier must be non-empty and within length bounds.", paramName);
        }

        public void AdvanceToDay(int day)
        {
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            Employer.AdvanceToDay(day);
            PruneExpiredPendingCandidates(day);
            PruneDecayedHouseholdSentiments(day);
        }

        public ResidentSkillRecord GetOrCreateSkill(string residentId, string skillName, double initialMastery = 0.0, int day = 0, bool everPlayerHired = false)
        {
            RequireValidId(residentId, nameof(residentId));
            RequireValidId(skillName, nameof(skillName));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (!Position.Finite(initialMastery)) throw new ArgumentOutOfRangeException(nameof(initialMastery));
            if (!skillsByResident.TryGetValue(residentId, out var bySkill))
            {
                if (skillCount >= MaxSkillRecords) throw new InvalidOperationException("Maximum skill record count exceeded.");
                bySkill = new Dictionary<string, ResidentSkillRecord>(StringComparer.Ordinal);
                skillsByResident.Add(residentId, bySkill);
            }
            else if (bySkill.TryGetValue(skillName, out var existing))
            {
                return existing;
            }
            if (skillCount >= MaxSkillRecords) throw new InvalidOperationException("Maximum skill record count exceeded.");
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
            bySkill.Add(skillName, created);
            skillCount++;
            return created;
        }

        public void RecordPlayerHire(string residentId, string skillName, double initialEffectiveSkill, int day, string businessPlaceId = "")
        {
            RequireValidId(residentId, nameof(residentId));
            RequireValidId(skillName, nameof(skillName));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (!Position.Finite(initialEffectiveSkill)) throw new ArgumentOutOfRangeException(nameof(initialEffectiveSkill));
            string employerId = string.IsNullOrWhiteSpace(businessPlaceId) ? "player" : businessPlaceId;
            if (employerId.Length > MaxIdLength) throw new ArgumentException("Business place ID exceeds maximum length.", nameof(businessPlaceId));
            var record = GetOrCreateSkill(residentId, skillName, initialEffectiveSkill, day, false);
            if (!record.EverPlayerHired)
            {
                record.PermanentMastery = Math.Min(LabourSkills.MaxNonPlayerInitialSkill, LabourSkills.Clamp(initialEffectiveSkill, 0.0, LabourSkills.MaxPermanentMastery));
                record.EverPlayerHired = true;
            }
            record.PoachedByRival = false;
            pendingCandidates.Remove(residentId);
            if (!playerEmployers.ContainsKey(residentId) && playerEmployers.Count >= MaxPlayerEmployers)
                throw new InvalidOperationException("Maximum player employer count exceeded.");
            playerEmployers[residentId] = employerId;
        }

        public bool RecordPlayerRelease(string residentId)
        {
            if (string.IsNullOrEmpty(residentId)) return false;
            if (residentId.Length > MaxIdLength) throw new ArgumentException("Resident ID exceeds maximum length.", nameof(residentId));
            return playerEmployers.Remove(residentId);
        }

        public bool IsPlayerEmployed(string residentId)
            => playerEmployers.Count > 0 && !string.IsNullOrEmpty(residentId) && playerEmployers.ContainsKey(residentId);

        public string? GetPlayerEmployer(string residentId)
            => playerEmployers.Count > 0 && !string.IsNullOrEmpty(residentId) && playerEmployers.TryGetValue(residentId, out var placeId) ? placeId : null;

        public bool IsStandbyEmployee(string employeeId)
            => standbyEmployees.Count > 0 && !string.IsNullOrEmpty(employeeId) && standbyEmployees.Contains(employeeId);

        public bool SetStandbyEmployee(string employeeId, bool isStandby)
        {
            RequireValidId(employeeId, nameof(employeeId));
            if (isStandby)
            {
                if (!standbyEmployees.Contains(employeeId) && standbyEmployees.Count >= MaxStandbyEmployees)
                    throw new InvalidOperationException("Maximum standby employee count exceeded.");
                return standbyEmployees.Add(employeeId);
            }
            return standbyEmployees.Remove(employeeId);
        }

        public int GetLastAutoTrainingDay(string employeeId)
            => lastAutoTrainingDay.Count > 0 && !string.IsNullOrEmpty(employeeId) && lastAutoTrainingDay.TryGetValue(employeeId, out int day) ? day : -1;

        public void RecordAutoTrainingDay(string employeeId, int day)
        {
            RequireValidId(employeeId, nameof(employeeId));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (!lastAutoTrainingDay.ContainsKey(employeeId) && lastAutoTrainingDay.Count >= MaxAutoTrainingRecords)
                throw new InvalidOperationException("Maximum auto-training record count exceeded.");
            lastAutoTrainingDay[employeeId] = day;
        }

        public bool ClearAutoTrainingDay(string employeeId)
            => !string.IsNullOrEmpty(employeeId) && lastAutoTrainingDay.Remove(employeeId);

        public void MarkPoachedByRival(string residentId, string skillName)
        {
            RequireValidId(residentId, nameof(residentId));
            RequireValidId(skillName, nameof(skillName));
            var record = GetSkill(residentId, skillName);
            if (record != null) record.PoachedByRival = true;
            playerEmployers.Remove(residentId);
        }

        public bool IsPendingCandidate(string residentId)
            => pendingCandidates.Count > 0 && !string.IsNullOrEmpty(residentId) && pendingCandidates.ContainsKey(residentId);

        public bool IsPendingCandidate(string residentId, int day)
            => pendingCandidates.Count > 0 && !string.IsNullOrEmpty(residentId)
            && pendingCandidates.TryGetValue(residentId, out int expiryDay) && expiryDay > day;

        public bool TryMarkPendingCandidate(string residentId, int expiryDay)
        {
            RequireValidId(residentId, nameof(residentId));
            if (expiryDay < 0) throw new ArgumentOutOfRangeException(nameof(expiryDay));
            if (!pendingCandidates.ContainsKey(residentId) && pendingCandidates.Count >= MaxPendingCandidates)
                return false;
            pendingCandidates[residentId] = expiryDay;
            return true;
        }

        public void MarkPendingCandidate(string residentId, int expiryDay = DefaultPendingCandidateDays)
        {
            if (!TryMarkPendingCandidate(residentId, expiryDay))
                throw new InvalidOperationException("Maximum pending candidate count exceeded.");
        }

        public int PruneExpiredPendingCandidates(int day)
        {
            if (pendingCandidates.Count == 0) return 0;
            List<string>? expired = null;
            foreach (var pair in pendingCandidates)
            {
                if (pair.Value <= day)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(pair.Key);
                }
            }
            if (expired == null) return 0;
            for (int i = 0; i < expired.Count; i++) pendingCandidates.Remove(expired[i]);
            return expired.Count;
        }

        public bool DiscardPendingCandidate(string residentId)
            => !string.IsNullOrEmpty(residentId) && pendingCandidates.Remove(residentId);

        public void ClearPendingCandidates() => pendingCandidates.Clear();

        public double GetHouseholdSentiment(string homeId, int day)
        {
            if (householdSentiments.Count == 0 || string.IsNullOrEmpty(homeId) || !householdSentiments.TryGetValue(homeId, out var record)) return 0.0;
            return DecaySignedByRate(record.Sentiment, record.UpdatedDay, day, HouseholdSentimentDecayPerDay);
        }

        public int PruneDecayedHouseholdSentiments(int day)
        {
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (householdSentiments.Count == 0) return 0;
            List<string>? decayed = null;
            foreach (var pair in householdSentiments)
            {
                if (DecaySignedByRate(pair.Value.Sentiment, pair.Value.UpdatedDay, day, HouseholdSentimentDecayPerDay) == 0.0)
                {
                    if (decayed == null) decayed = new List<string>();
                    decayed.Add(pair.Key);
                }
            }
            if (decayed == null) return 0;
            for (int i = 0; i < decayed.Count; i++) householdSentiments.Remove(decayed[i]);
            return decayed.Count;
        }

        public void RecordHouseholdSentiment(string homeId, double delta, int day)
        {
            RequireValidId(homeId, nameof(homeId));
            if (day < 0) throw new ArgumentOutOfRangeException(nameof(day));
            if (!Position.Finite(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
            double current = GetHouseholdSentiment(homeId, day);
            double updated = LabourSkills.Clamp(current + delta, -1.0, 1.0);
            if (Math.Abs(updated) < 1e-12)
            {
                householdSentiments.Remove(homeId);
                return;
            }
            if (!householdSentiments.TryGetValue(homeId, out var record))
            {
                if (householdSentiments.Count >= MaxHouseholdSentiments)
                {
                    PruneDecayedHouseholdSentiments(day);
                    if (householdSentiments.Count >= MaxHouseholdSentiments) return;
                }
                record = new HouseholdSentimentRecord { HomeId = homeId };
                householdSentiments.Add(homeId, record);
            }
            record.Sentiment = updated;
            record.UpdatedDay = day;
        }

        private static double DecaySignedByRate(double value, int fromDay, int toDay, double ratePerDay)
        {
            if (value == 0.0 || !Position.Finite(value)) return 0.0;
            int elapsed = toDay - fromDay;
            if (elapsed <= 0) return value;
            double remaining = Math.Abs(value) - elapsed * ratePerDay;
            return remaining > 1e-12 ? Math.Sign(value) * remaining : 0.0;
        }

        private static string FormatDouble(double value)
        {
            double normalized = value == 0.0 ? 0.0 : value;
            return normalized.ToString("R", CultureInfo.InvariantCulture);
        }

        private static bool TryParseDouble(string text, double min, double max, out double value)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || !Position.Finite(value) || value < min || value > max)
            {
                value = 0.0;
                return false;
            }
            if (value == 0.0) value = 0.0;
            return true;
        }

        private static readonly Comparison<string> OrdinalComparison = string.CompareOrdinal;

        public string ToWire()
        {
            var text = new StringBuilder("1|")
                .Append(Employer.LastUpdatedDay.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(FormatDouble(Employer.FiringPenalty)).Append('|')
                .Append(FormatDouble(Employer.BonusBoost)).Append('|')
                .Append(FormatDouble(Employer.BonusWageDiscount)).Append('|')
                .Append(FormatDouble(Employer.BronzeCoverageShare)).Append('|')
                .Append(FormatDouble(Employer.SilverCoverageShare)).Append('|')
                .Append(FormatDouble(Employer.GoldCoverageShare));

            text.Append(';');
            if (skillCount > 0)
            {
                var residentIds = new List<string>(skillsByResident.Keys);
                residentIds.Sort(OrdinalComparison);
                string sep = "";
                for (int i = 0; i < residentIds.Count; i++)
                {
                    var bySkill = skillsByResident[residentIds[i]];
                    var skillNames = new List<string>(bySkill.Keys);
                    skillNames.Sort(OrdinalComparison);
                    for (int j = 0; j < skillNames.Count; j++)
                    {
                        var r = bySkill[skillNames[j]];
                        text.Append(sep)
                            .Append(Uri.EscapeDataString(r.ResidentId)).Append(',')
                            .Append(Uri.EscapeDataString(r.SkillName)).Append(',')
                            .Append(FormatDouble(r.PermanentMastery)).Append(',')
                            .Append(FormatDouble(r.TempBoost)).Append(',')
                            .Append(r.TempBoostUpdatedDay.ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(r.TenureDaysWorked.ToString(CultureInfo.InvariantCulture)).Append(',')
                            .Append(r.EverPlayerHired ? '1' : '0').Append(',')
                            .Append(r.PoachedByRival ? '1' : '0');
                        sep = "|";
                    }
                }
            }

            text.Append(';');
            if (householdSentiments.Count > 0)
            {
                var homes = new List<string>(householdSentiments.Keys);
                homes.Sort(OrdinalComparison);
                string sep = "";
                for (int i = 0; i < homes.Count; i++)
                {
                    var h = householdSentiments[homes[i]];
                    text.Append(sep)
                        .Append(Uri.EscapeDataString(h.HomeId)).Append(',')
                        .Append(FormatDouble(h.Sentiment)).Append(',')
                        .Append(h.UpdatedDay.ToString(CultureInfo.InvariantCulture));
                    sep = "|";
                }
            }

            text.Append(';');
            if (pendingCandidates.Count > 0)
            {
                var pending = new List<string>(pendingCandidates.Keys);
                pending.Sort(OrdinalComparison);
                string sep = "";
                for (int i = 0; i < pending.Count; i++)
                {
                    string id = pending[i];
                    text.Append(sep)
                        .Append(Uri.EscapeDataString(id)).Append(',')
                        .Append(pendingCandidates[id].ToString(CultureInfo.InvariantCulture));
                    sep = "|";
                }
            }

            text.Append(';');
            if (playerEmployers.Count > 0)
            {
                var employed = new List<string>(playerEmployers.Keys);
                employed.Sort(OrdinalComparison);
                string sep = "";
                for (int i = 0; i < employed.Count; i++)
                {
                    string id = employed[i];
                    text.Append(sep)
                        .Append(Uri.EscapeDataString(id)).Append(',')
                        .Append(Uri.EscapeDataString(playerEmployers[id]));
                    sep = "|";
                }
            }

            text.Append(';');
            if (standbyEmployees.Count > 0)
            {
                var standby = new List<string>(standbyEmployees);
                standby.Sort(OrdinalComparison);
                string sep = "";
                for (int i = 0; i < standby.Count; i++)
                {
                    text.Append(sep).Append(Uri.EscapeDataString(standby[i]));
                    sep = "|";
                }
            }

            text.Append(';');
            if (lastAutoTrainingDay.Count > 0)
            {
                var trained = new List<string>(lastAutoTrainingDay.Keys);
                trained.Sort(OrdinalComparison);
                string sep = "";
                for (int i = 0; i < trained.Count; i++)
                {
                    string id = trained[i];
                    text.Append(sep)
                        .Append(Uri.EscapeDataString(id)).Append(',')
                        .Append(lastAutoTrainingDay[id].ToString(CultureInfo.InvariantCulture));
                    sep = "|";
                }
            }

            return text.ToString();
        }

        public static LabourMarketState FromWire(string wire)
        {
            if (string.IsNullOrEmpty(wire)) throw Invalid();
            var sections = wire.Split(';');
            if (sections.Length != 7) throw Invalid();

            var header = sections[0].Split('|');
            if (header.Length != 8 || header[0] != "1") throw Invalid();
            if (!int.TryParse(header[1], NumberStyles.None, CultureInfo.InvariantCulture, out int lastDay)
                || !TryParseDouble(header[2], 0.0, EmployerRating.MaxFiringPenalty, out double firing)
                || !TryParseDouble(header[3], 0.0, EmployerRating.MaxBonusBoost, out double bonus)
                || !TryParseDouble(header[4], 0.0, LabourWages.MaxBonusWageDiscount, out double discount)
                || !TryParseDouble(header[5], 0.0, 1.0, out double bronze)
                || !TryParseDouble(header[6], 0.0, 1.0, out double silver)
                || !TryParseDouble(header[7], 0.0, 1.0, out double gold)
                || bronze + silver + gold > 1.0 + 1e-9)
                throw Invalid();

            var result = new LabourMarketState();
            result.Employer.LastUpdatedDay = lastDay;
            result.Employer.FiringPenalty = firing;
            result.Employer.BonusBoost = bonus;
            result.Employer.BonusWageDiscount = discount;
            result.Employer.BronzeCoverageShare = bronze;
            result.Employer.SilverCoverageShare = silver;
            result.Employer.GoldCoverageShare = gold;

            if (sections[1].Length > 0)
            {
                var parts = sections[1].Split('|');
                if (parts.Length > MaxSkillRecords) throw Invalid();
                string previousResident = "";
                string previousSkill = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    var cells = parts[i].Split(',');
                    if (cells.Length != 8) throw Invalid();
                    string residentId = Uri.UnescapeDataString(cells[0]);
                    string skillName = Uri.UnescapeDataString(cells[1]);
                    if (residentId.Length == 0 || residentId.Length > 256 || skillName.Length == 0 || skillName.Length > 128) throw Invalid();
                    int resCmp = string.CompareOrdinal(previousResident, residentId);
                    if (resCmp > 0 || resCmp == 0 && string.CompareOrdinal(previousSkill, skillName) >= 0) throw Invalid();
                    if (!TryParseDouble(cells[2], 0.0, LabourSkills.MaxPermanentMastery, out double perm)
                        || !TryParseDouble(cells[3], 0.0, LabourSkills.MaxTempBoost, out double temp)
                        || !int.TryParse(cells[4], NumberStyles.None, CultureInfo.InvariantCulture, out int tempDay)
                        || !int.TryParse(cells[5], NumberStyles.None, CultureInfo.InvariantCulture, out int tenureDays) || tenureDays > LabourSkills.MaxTenureDaysWorked
                        || cells[6] != "0" && cells[6] != "1"
                        || cells[7] != "0" && cells[7] != "1")
                        throw Invalid();
                    if (!result.skillsByResident.TryGetValue(residentId, out var bySkill))
                    {
                        bySkill = new Dictionary<string, ResidentSkillRecord>(StringComparer.Ordinal);
                        result.skillsByResident.Add(residentId, bySkill);
                    }
                    bySkill.Add(skillName, new ResidentSkillRecord
                    {
                        ResidentId = residentId,
                        SkillName = skillName,
                        PermanentMastery = perm,
                        TempBoost = temp,
                        TempBoostUpdatedDay = tempDay,
                        TenureDaysWorked = tenureDays,
                        EverPlayerHired = cells[6] == "1",
                        PoachedByRival = cells[7] == "1"
                    });
                    result.skillCount++;
                    previousResident = residentId;
                    previousSkill = skillName;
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
                    if (!TryParseDouble(cells[1], -1.0, 1.0, out double sentiment)
                        || !int.TryParse(cells[2], NumberStyles.None, CultureInfo.InvariantCulture, out int updatedDay))
                        throw Invalid();
                    result.householdSentiments.Add(homeId, new HouseholdSentimentRecord
                    {
                        HomeId = homeId,
                        Sentiment = sentiment,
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
                    var cells = parts[i].Split(',');
                    if (cells.Length != 2) throw Invalid();
                    string id = Uri.UnescapeDataString(cells[0]);
                    if (id.Length == 0 || id.Length > 256 || string.CompareOrdinal(previousId, id) >= 0) throw Invalid();
                    if (!int.TryParse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture, out int expiryDay)) throw Invalid();
                    result.pendingCandidates.Add(id, expiryDay);
                    previousId = id;
                }
            }

            if (sections[4].Length > 0)
            {
                var parts = sections[4].Split('|');
                if (parts.Length > MaxPlayerEmployers) throw Invalid();
                string previousId = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    var cells = parts[i].Split(',');
                    if (cells.Length != 2) throw Invalid();
                    string id = Uri.UnescapeDataString(cells[0]);
                    string placeId = Uri.UnescapeDataString(cells[1]);
                    if (id.Length == 0 || id.Length > 256 || placeId.Length == 0 || placeId.Length > 256 || string.CompareOrdinal(previousId, id) >= 0) throw Invalid();
                    result.playerEmployers.Add(id, placeId);
                    previousId = id;
                }
            }

            if (sections[5].Length > 0)
            {
                var parts = sections[5].Split('|');
                if (parts.Length > MaxStandbyEmployees) throw Invalid();
                string previousId = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    string id = Uri.UnescapeDataString(parts[i]);
                    if (string.IsNullOrWhiteSpace(id) || id.Length > MaxIdLength || string.CompareOrdinal(previousId, id) >= 0) throw Invalid();
                    result.standbyEmployees.Add(id);
                    previousId = id;
                }
            }

            if (sections[6].Length > 0)
            {
                var parts = sections[6].Split('|');
                if (parts.Length > MaxAutoTrainingRecords) throw Invalid();
                string previousId = "";
                for (int i = 0; i < parts.Length; i++)
                {
                    var cells = parts[i].Split(',');
                    if (cells.Length != 2) throw Invalid();
                    string id = Uri.UnescapeDataString(cells[0]);
                    if (string.IsNullOrWhiteSpace(id) || id.Length > MaxIdLength || string.CompareOrdinal(previousId, id) >= 0) throw Invalid();
                    if (!int.TryParse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture, out int day)) throw Invalid();
                    result.lastAutoTrainingDay.Add(id, day);
                    previousId = id;
                }
            }

            return result;
        }

        private static FormatException Invalid() => new FormatException("Invalid labour market.");
    }
}
