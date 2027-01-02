using System;
using System.Collections.Generic;
using System.Globalization;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal readonly struct EmployerRatingSummary
    {
        public EmployerRatingSummary(double rating, double firingPenalty, double bonusBoost, double bonusWageDiscount,
            double insuranceBoost, double bronzeShare, double silverShare, double goldShare, int boundEmployeeCount)
        {
            Rating = rating;
            FiringPenalty = firingPenalty;
            BonusBoost = bonusBoost;
            BonusWageDiscount = bonusWageDiscount;
            InsuranceBoost = insuranceBoost;
            BronzeShare = bronzeShare;
            SilverShare = silverShare;
            GoldShare = goldShare;
            BoundEmployeeCount = boundEmployeeCount;
        }

        public double Rating { get; }
        public double FiringPenalty { get; }
        public double BonusBoost { get; }
        public double BonusWageDiscount { get; }
        public double InsuranceBoost { get; }
        public double BronzeShare { get; }
        public double SilverShare { get; }
        public double GoldShare { get; }
        public int BoundEmployeeCount { get; }
    }

    internal readonly struct CandidateSelectionResult
    {
        public CandidateSelectionResult(bool boundToResident, string residentId, string name, int ageInDays, bool female,
            double effectiveSkill, double hourlyWage, bool rememberedFromPlayer)
        {
            BoundToResident = boundToResident;
            ResidentId = residentId;
            Name = name;
            AgeInDays = ageInDays;
            Female = female;
            EffectiveSkill = effectiveSkill;
            HourlyWage = hourlyWage;
            RememberedFromPlayer = rememberedFromPlayer;
        }

        public bool BoundToResident { get; }
        public string ResidentId { get; }
        public string Name { get; }
        public int AgeInDays { get; }
        public bool Female { get; }
        public double EffectiveSkill { get; }
        public double HourlyWage { get; }
        public bool RememberedFromPlayer { get; }
    }

    internal readonly struct DailyEmployeeSnapshot
    {
        public DailyEmployeeSnapshot(string employeeId, string primarySkillName, double nativeSkillValue, float satisfaction,
            int workedHoursToday, bool isTrainingDay, bool isAbsent, bool alreadyPoached, bool hasNightShift,
            string businessPlaceId, HealthInsuranceTier insuranceTier, string name, int ageInDays, bool female,
            bool isCandidate = false)
        {
            EmployeeId = employeeId;
            PrimarySkillName = primarySkillName;
            NativeSkillValue = nativeSkillValue;
            Satisfaction = satisfaction;
            WorkedHoursToday = workedHoursToday;
            IsTrainingDay = isTrainingDay;
            IsAbsent = isAbsent;
            AlreadyPoached = alreadyPoached;
            HasNightShift = hasNightShift;
            BusinessPlaceId = businessPlaceId;
            InsuranceTier = insuranceTier;
            Name = name;
            AgeInDays = ageInDays;
            Female = female;
            IsCandidate = isCandidate;
        }

        public string EmployeeId { get; }
        public string PrimarySkillName { get; }
        public double NativeSkillValue { get; }
        public float Satisfaction { get; }
        public int WorkedHoursToday { get; }
        public bool IsTrainingDay { get; }
        public bool IsAbsent { get; }
        public bool AlreadyPoached { get; }
        public bool HasNightShift { get; }
        public string BusinessPlaceId { get; }
        public HealthInsuranceTier InsuranceTier { get; }
        public string Name { get; }
        public int AgeInDays { get; }
        public bool Female { get; }
        public bool IsCandidate { get; }
    }

    internal readonly struct DailyEmployeeAction
    {
        public DailyEmployeeAction(string employeeId, string residentId, string primarySkillName,
            double updatedEffectiveSkill, bool shouldUpdateSkill, float satisfactionDelta,
            bool triggerNightShiftQuit, bool triggerRivalPoach, int poachPercentageRaise, int poachDeadlineDays)
        {
            EmployeeId = employeeId;
            ResidentId = residentId;
            PrimarySkillName = primarySkillName;
            UpdatedEffectiveSkill = updatedEffectiveSkill;
            ShouldUpdateSkill = shouldUpdateSkill;
            SatisfactionDelta = satisfactionDelta;
            TriggerNightShiftQuit = triggerNightShiftQuit;
            TriggerRivalPoach = triggerRivalPoach;
            PoachPercentageRaise = poachPercentageRaise;
            PoachDeadlineDays = poachDeadlineDays;
        }

        public string EmployeeId { get; }
        public string ResidentId { get; }
        public string PrimarySkillName { get; }
        public double UpdatedEffectiveSkill { get; }
        public bool ShouldUpdateSkill { get; }
        public float SatisfactionDelta { get; }
        public bool TriggerNightShiftQuit { get; }
        public bool TriggerRivalPoach { get; }
        public int PoachPercentageRaise { get; }
        public int PoachDeadlineDays { get; }
    }

    internal sealed class LabourBridgeLogic
    {
        public const double FiringHouseholdSentimentDelta = -0.8;
        public const double BonusHouseholdSentimentDelta = 0.25;
        public const double HireHappyHouseholdSentimentDelta = 0.15;
        public const double DailyHappyHouseholdSentimentDelta = 0.08;
        public const double DailyUnhappyHouseholdSentimentDelta = -0.08;
        public const float HappySatisfactionThreshold = 75f;
        public const float UnhappySatisfactionThreshold = 30f;
        public const float NightShiftSatisfactionPenalty = -4f;
        public const double DefaultBaseHourlyWage = 15.0;

        private readonly CityState state;
        private readonly Dictionary<string, string> employeeToResident = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> residentToEmployee = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> pendingEmployeeToResident = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> pendingResidentToEmployee = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> employeeBusinessPlace = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, CitizenState> citizensById = new Dictionary<string, CitizenState>(StringComparer.Ordinal);
        private readonly Dictionary<string, Place> placesById = new Dictionary<string, Place>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> addressToPlaceId = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> addressToAllPlaceIds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly List<Position> subwayStations = new List<Position>();

        public LabourBridgeLogic(CityState state)
        {
            this.state = state ?? throw new ArgumentNullException(nameof(state));
            IndexPlaces();
            IndexCitizens();
        }

        public CityState State => state;
        public int BoundEmployeeCount => employeeToResident.Count;
        public int PendingBindingCount => pendingEmployeeToResident.Count;
        public IReadOnlyList<Position> SubwayStations => subwayStations;

        public int EnsureUnemployedBaseline(IReadOnlyCollection<string>? playerBusinessPlaceIds = null)
            => HiringPool.EnsureUnemployedBaseline(state, HiringPool.DefaultUnemployedRate, playerBusinessPlaceIds);

        public bool TryGetResidentId(string employeeId, out string residentId)
        {
            if (string.IsNullOrEmpty(employeeId))
            {
                residentId = "";
                return false;
            }
            if (employeeToResident.TryGetValue(employeeId, out var activeId))
            {
                residentId = activeId;
                return true;
            }
            if (pendingEmployeeToResident.TryGetValue(employeeId, out var pendingId))
            {
                residentId = pendingId;
                return true;
            }
            residentId = "";
            return false;
        }

        public bool TryGetEmployeeId(string residentId, out string employeeId)
        {
            if (string.IsNullOrEmpty(residentId))
            {
                employeeId = "";
                return false;
            }
            if (residentToEmployee.TryGetValue(residentId, out var activeEmp))
            {
                employeeId = activeEmp;
                return true;
            }
            if (pendingResidentToEmployee.TryGetValue(residentId, out var pendingEmp))
            {
                employeeId = pendingEmp;
                return true;
            }
            employeeId = "";
            return false;
        }

        public void BindEmployee(string employeeId, string residentId, string businessPlaceId = "")
        {
            if (string.IsNullOrWhiteSpace(employeeId) || string.IsNullOrWhiteSpace(residentId)) return;
            RemoveBindingForEmployee(employeeId);
            RemoveBindingForResident(residentId);
            employeeToResident[employeeId] = residentId;
            residentToEmployee[residentId] = employeeId;
            if (!string.IsNullOrEmpty(businessPlaceId)) employeeBusinessPlace[employeeId] = businessPlaceId;
        }

        public string ResolvePlaceId(string? streetName, int streetNumber)
        {
            if (string.IsNullOrWhiteSpace(streetName)) return "";
            string key = "address:" + Uri.EscapeDataString(streetName) + ":" + streetNumber.ToString(CultureInfo.InvariantCulture);
            if (addressToPlaceId.TryGetValue(key, out var placeId)) return placeId;
            return key + ":shop";
        }

        public void AddPlacesForAddress(string? streetName, int streetNumber, HashSet<string> destination)
        {
            if (destination == null || string.IsNullOrWhiteSpace(streetName)) return;
            string prefix = "address:" + Uri.EscapeDataString(streetName) + ":" + streetNumber.ToString(CultureInfo.InvariantCulture);
            if (addressToAllPlaceIds.TryGetValue(prefix, out var list))
            {
                for (int i = 0; i < list.Count; i++) destination.Add(list[i]);
            }
            else
            {
                destination.Add(prefix + ":shop");
            }
        }

        public int ReconcileHiredEmployees(IReadOnlyList<DailyEmployeeSnapshot> hiredEmployees, int day = 0)
            => ReconcileEmployees(hiredEmployees, day);

        public int ReconcileEmployees(IReadOnlyList<DailyEmployeeSnapshot> employees, int day = 0)
        {
            if (employees == null || employees.Count == 0) return 0;
            int safeDay = Math.Max(0, day);
            RefreshCitizenIndexIfNeeded();
            int reconciled = 0;

            for (int i = 0; i < employees.Count; i++)
            {
                var emp = employees[i];
                if (!emp.IsCandidate || string.IsNullOrEmpty(emp.EmployeeId)
                    || pendingEmployeeToResident.ContainsKey(emp.EmployeeId)
                    || employeeToResident.ContainsKey(emp.EmployeeId))
                    continue;

                string? matched = FindBestMatchingPendingResident(emp, safeDay);
                if (matched != null)
                {
                    pendingEmployeeToResident[emp.EmployeeId] = matched;
                    pendingResidentToEmployee[matched] = emp.EmployeeId;
                    if (!string.IsNullOrEmpty(emp.BusinessPlaceId))
                        employeeBusinessPlace[emp.EmployeeId] = emp.BusinessPlaceId;
                    reconciled++;
                }
            }

            for (int i = 0; i < employees.Count; i++)
            {
                var emp = employees[i];
                if (emp.IsCandidate || string.IsNullOrEmpty(emp.EmployeeId) || employeeToResident.ContainsKey(emp.EmployeeId))
                    continue;

                if (pendingEmployeeToResident.TryGetValue(emp.EmployeeId, out var pendingResident))
                {
                    BindEmployee(emp.EmployeeId, pendingResident, emp.BusinessPlaceId);
                    RecordReconciledPlayerHire(pendingResident, emp, safeDay);
                    reconciled++;
                    continue;
                }

                string? matched = FindBestMatchingHiredResident(emp, safeDay, requirePlayerEmployed: true, requireMatchingPlace: true)
                    ?? FindBestMatchingHiredResident(emp, safeDay, requirePlayerEmployed: true, requireMatchingPlace: false)
                    ?? FindBestMatchingHiredResident(emp, safeDay, requirePlayerEmployed: false, requireMatchingPlace: false);

                if (matched != null)
                {
                    BindEmployee(emp.EmployeeId, matched, emp.BusinessPlaceId);
                    RecordReconciledPlayerHire(matched, emp, safeDay);
                    reconciled++;
                }
            }
            return reconciled;
        }

        public CandidateSelectionResult OnCandidateGenerated(
            string employeeId,
            string targetPlaceId,
            string skillName,
            double requestedSkill,
            double baseHourlyWage,
            IReadOnlyList<string>? demands,
            bool isNightShift,
            IReadOnlyCollection<string>? playerBusinessPlaceIds,
            int day)
        {
            int safeDay = Math.Max(0, day);
            double safeBaseWage = Position.Finite(baseHourlyWage) && baseHourlyWage > 0.0 ? baseHourlyWage : DefaultBaseHourlyWage;
            string safeSkill = string.IsNullOrWhiteSpace(skillName) ? "general" : skillName;

            ReleasePreviousOwnerForReplacement(employeeId);

            bool partTime = false;
            bool eveningShift = false;
            bool weekendShift = false;
            bool demandNightShift = isNightShift;
            ParseDemandFlags(demands, ref partTime, ref eveningShift, ref weekendShift, ref demandNightShift);

            string resolvedTarget = ResolveSelectableTargetPlace(targetPlaceId, playerBusinessPlaceIds);
            HiringCandidate? candidate = null;
            if (!string.IsNullOrEmpty(resolvedTarget))
            {
                var request = new HiringRequest
                {
                    TargetPlaceId = resolvedTarget,
                    SkillName = safeSkill,
                    RequestedSkill = requestedSkill,
                    BaseHourlyWage = safeBaseWage,
                    PartTime = partTime,
                    EveningShift = eveningShift,
                    WeekendShift = weekendShift,
                    IsNightShift = demandNightShift,
                    SubwayStations = subwayStations.Count > 0 ? subwayStations : null,
                    PlayerBusinessPlaceIds = playerBusinessPlaceIds,
                    SeedSalt = ComputeDeterministicSalt(employeeId, safeDay)
                };
                candidate = HiringPool.SelectCandidate(state, request, safeDay);
            }

            if (candidate != null)
            {
                if (!string.IsNullOrEmpty(employeeId))
                {
                    RemoveBindingForResident(candidate.ResidentId);
                    pendingEmployeeToResident[employeeId] = candidate.ResidentId;
                    pendingResidentToEmployee[candidate.ResidentId] = employeeId;
                    if (!string.IsNullOrEmpty(resolvedTarget)) employeeBusinessPlace[employeeId] = resolvedTarget;
                }
                return new CandidateSelectionResult(
                    boundToResident: true,
                    residentId: candidate.ResidentId,
                    name: candidate.Name,
                    ageInDays: Math.Max(18, candidate.Age) * 365,
                    female: candidate.Female,
                    effectiveSkill: candidate.EffectiveSkill,
                    hourlyWage: candidate.DemandedHourlyWage,
                    rememberedFromPlayer: candidate.RememberedFromPlayer);
            }

            double clampedSkill = LabourSkills.CapInitialSkill(requestedSkill, null, safeDay);
            double bonusDiscount = state.Labour.Employer.CurrentBonusWageDiscount(safeDay);
            double fallbackWage = LabourWages.CalculateHourlyWage(new WageRequest(
                safeBaseWage,
                clampedSkill,
                isStudent: false,
                isPartTimeOrEveningOrWeekend: partTime || eveningShift || weekendShift,
                commuteFit: 0.5,
                isNightShift: demandNightShift,
                isNightOwl: false,
                bonusDiscountFraction: bonusDiscount));

            return new CandidateSelectionResult(
                boundToResident: false,
                residentId: "",
                name: "",
                ageInDays: 0,
                female: false,
                effectiveSkill: clampedSkill,
                hourlyWage: fallbackWage,
                rememberedFromPlayer: false);
        }

        public bool OnCandidateHired(string employeeId, string skillName, double effectiveSkill, string businessPlaceId, float satisfaction, int day)
        {
            if (string.IsNullOrEmpty(employeeId)) return false;
            int safeDay = Math.Max(0, day);
            if (!TryGetResidentId(employeeId, out var residentId)) return false;

            string placeId = !string.IsNullOrEmpty(businessPlaceId)
                ? businessPlaceId
                : employeeBusinessPlace.TryGetValue(employeeId, out var storedPlace) ? storedPlace : "";

            BindEmployee(employeeId, residentId, placeId);
            string safeSkill = string.IsNullOrWhiteSpace(skillName) ? "general" : skillName;
            state.Labour.RecordPlayerHire(residentId, safeSkill, effectiveSkill, safeDay, placeId);

            if (satisfaction >= HappySatisfactionThreshold)
            {
                var citizen = FindCitizen(residentId);
                if (citizen != null && !string.IsNullOrEmpty(citizen.HomeId))
                    state.Labour.RecordHouseholdSentiment(citizen.HomeId, HireHappyHouseholdSentimentDelta, safeDay);
            }
            return true;
        }

        public bool OnCandidateDiscarded(string employeeId)
        {
            if (string.IsNullOrEmpty(employeeId)) return false;
            if (!pendingEmployeeToResident.TryGetValue(employeeId, out var residentId)) return false;
            pendingEmployeeToResident.Remove(employeeId);
            pendingResidentToEmployee.Remove(residentId);
            employeeBusinessPlace.Remove(employeeId);
            state.Labour.DiscardPendingCandidate(residentId);
            return true;
        }

        public bool OnEmployeeRemoved(string employeeId, bool isPlayerFiring, int day)
        {
            int safeDay = Math.Max(0, day);
            bool hasBinding = TryGetResidentId(employeeId, out var residentId);
            if (!string.IsNullOrEmpty(employeeId))
            {
                RemoveBindingForEmployee(employeeId);
                if (state.Labour.IsStandbyEmployee(employeeId))
                    state.Labour.SetStandbyEmployee(employeeId, false);
            }

            if (isPlayerFiring)
            {
                state.Labour.Employer.RecordFiring(safeDay);
                if (hasBinding)
                {
                    var citizen = FindCitizen(residentId);
                    if (citizen != null && !string.IsNullOrEmpty(citizen.HomeId))
                        state.Labour.RecordHouseholdSentiment(citizen.HomeId, FiringHouseholdSentimentDelta, safeDay);
                    state.Labour.RecordPlayerRelease(residentId);
                    state.Labour.DiscardPendingCandidate(residentId);
                }
                return true;
            }

            if (hasBinding)
            {
                state.Labour.RecordPlayerRelease(residentId);
                state.Labour.DiscardPendingCandidate(residentId);
                return true;
            }
            return false;
        }

        public bool OnEmployeeResigned(string employeeId, string primarySkillName, bool poachedByRival)
        {
            if (string.IsNullOrEmpty(employeeId)) return false;
            bool hasBinding = TryGetResidentId(employeeId, out var residentId);
            RemoveBindingForEmployee(employeeId);
            if (state.Labour.IsStandbyEmployee(employeeId))
                state.Labour.SetStandbyEmployee(employeeId, false);
            if (!hasBinding) return false;

            if (poachedByRival && !string.IsNullOrWhiteSpace(primarySkillName))
                state.Labour.MarkPoachedByRival(residentId, primarySkillName);
            else
                state.Labour.RecordPlayerRelease(residentId);
            state.Labour.DiscardPendingCandidate(residentId);
            return true;
        }

        public double AdjustHourlyWageForSkill(double vanillaWage, double skillValue, int day)
        {
            if (!Position.Finite(vanillaWage) || vanillaWage <= 0.0) return vanillaWage;
            int safeDay = Math.Max(0, day);
            double clampedSkill = LabourSkills.Clamp(skillValue, 0.0, 100.0);
            double vanillaBaseline = VanillaSkillWageMultiplier(clampedSkill);
            double nonLinear = LabourWages.SkillMultiplier(clampedSkill);
            double discount = LabourWages.BonusDiscountMultiplier(state.Labour.Employer.CurrentBonusWageDiscount(safeDay));
            double adjusted = vanillaWage * (nonLinear / vanillaBaseline) * discount;
            return Math.Max(LabourWages.MinimumHourlyWage, Math.Round(adjusted, 2, MidpointRounding.AwayFromZero));
        }

        public static double VanillaSkillWageMultiplier(double skillValue)
        {
            double clamped = LabourSkills.Clamp(skillValue, 0.0, 100.0);
            return 1.0 + Math.Pow(clamped, 1.05) / 100.0;
        }

        public double RecoverBaseWageFromAdjusted(double adjustedWage, double skillValue, int day)
        {
            if (!Position.Finite(adjustedWage) || adjustedWage <= 0.0) return DefaultBaseHourlyWage;
            int safeDay = Math.Max(0, day);
            double clampedSkill = LabourSkills.Clamp(skillValue, 0.0, 100.0);
            double nonLinear = LabourWages.SkillMultiplier(clampedSkill);
            double discount = LabourWages.BonusDiscountMultiplier(state.Labour.Employer.CurrentBonusWageDiscount(safeDay));
            double factor = nonLinear * discount;
            if (factor <= 1e-9) return adjustedWage;
            return Math.Max(LabourWages.MinimumHourlyWage, adjustedWage / factor);
        }

        public void OnBonusGiven(string employeeId, int day)
        {
            int safeDay = Math.Max(0, day);
            state.Labour.Employer.RecordBonus(safeDay);
            if (TryGetResidentId(employeeId, out var residentId))
            {
                var citizen = FindCitizen(residentId);
                if (citizen != null && !string.IsNullOrEmpty(citizen.HomeId))
                    state.Labour.RecordHouseholdSentiment(citizen.HomeId, BonusHouseholdSentimentDelta, safeDay);
            }
        }

        public double OnTrainingFinished(string employeeId, string skillName, double preTrainingSkill, int day)
        {
            int safeDay = Math.Max(0, day);
            if (string.IsNullOrWhiteSpace(skillName))
                return LabourSkills.Clamp(preTrainingSkill, 0.0, LabourSkills.MaxEffectiveSkill);

            if (TryGetResidentId(employeeId, out var residentId))
            {
                var record = state.Labour.GetOrCreateSkill(residentId, skillName, preTrainingSkill, safeDay, everPlayerHired: true);
                LabourSkills.ApplyTraining(record, safeDay);
                return LabourSkills.EffectiveSkill(record, safeDay);
            }

            double permanent = LabourSkills.Clamp(preTrainingSkill, 0.0, LabourSkills.MaxPermanentMastery);
            double headroomFraction = Math.Max(0.0, 1.0 - permanent / LabourSkills.MaxEffectiveSkill);
            double permanentGain = LabourSkills.BaseTrainingPermanentGain * headroomFraction * headroomFraction;
            return Math.Min(LabourSkills.MaxPermanentMastery, permanent + permanentGain);
        }

        public List<DailyEmployeeAction> RunDaily(IReadOnlyList<DailyEmployeeSnapshot> employees, int day)
        {
            int safeDay = Math.Max(0, day);
            state.Labour.AdvanceToDay(safeDay);
            var actions = new List<DailyEmployeeAction>();

            if (employees == null || employees.Count == 0)
            {
                state.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 0.0);
                return actions;
            }

            ReconcileEmployees(employees, safeDay);

            int hiredTotal = 0;
            int bronze = 0;
            int silver = 0;
            int gold = 0;
            for (int i = 0; i < employees.Count; i++)
            {
                if (employees[i].IsCandidate) continue;
                hiredTotal++;
                switch (employees[i].InsuranceTier)
                {
                    case HealthInsuranceTier.Bronze: bronze++; break;
                    case HealthInsuranceTier.Silver: silver++; break;
                    case HealthInsuranceTier.Gold: gold++; break;
                }
            }

            if (hiredTotal > 0)
                state.Labour.Employer.SetHealthInsuranceCoverage(bronze / (double)hiredTotal, silver / (double)hiredTotal, gold / (double)hiredTotal);
            else
                state.Labour.Employer.SetHealthInsuranceCoverage(0.0, 0.0, 0.0);

            double rating = state.Labour.Employer.CurrentRating(safeDay);

            for (int i = 0; i < employees.Count; i++)
            {
                var emp = employees[i];
                if (emp.IsCandidate) continue;
                if (!TryGetResidentId(emp.EmployeeId, out var residentId)) continue;

                var citizen = FindCitizen(residentId);
                bool shouldUpdateSkill = false;
                double updatedSkill = emp.NativeSkillValue;
                if (!string.IsNullOrWhiteSpace(emp.PrimarySkillName))
                {
                    var record = state.Labour.GetOrCreateSkill(residentId, emp.PrimarySkillName, emp.NativeSkillValue, safeDay, everPlayerHired: true);
                    if (emp.WorkedHoursToday > 0 && !emp.IsAbsent && !emp.IsTrainingDay)
                        LabourSkills.ApplyTenureDay(record, safeDay);
                    updatedSkill = LabourSkills.EffectiveSkill(record, safeDay);
                    shouldUpdateSkill = true;
                }

                if (citizen != null && !string.IsNullOrEmpty(citizen.HomeId))
                {
                    if (emp.Satisfaction >= HappySatisfactionThreshold)
                        state.Labour.RecordHouseholdSentiment(citizen.HomeId, DailyHappyHouseholdSentimentDelta, safeDay);
                    else if (emp.Satisfaction <= UnhappySatisfactionThreshold)
                        state.Labour.RecordHouseholdSentiment(citizen.HomeId, DailyUnhappyHouseholdSentimentDelta, safeDay);
                }

                float satDelta = 0f;
                bool nightQuit = false;
                bool isNightOwl = citizen != null && citizen.Identity.Persona == Persona.NightOwl;
                if (emp.HasNightShift && !isNightOwl)
                {
                    satDelta = NightShiftSatisfactionPenalty;
                    double quitRisk = LabourWages.NightShiftDailyQuitRisk(true, false);
                    uint nh = StableRandom.Hash(residentId, ":night-quit:" + safeDay.ToString(CultureInfo.InvariantCulture), state.Seed);
                    double ndraw = nh / (double)uint.MaxValue;
                    if (ndraw < quitRisk) nightQuit = true;
                }

                bool poach = false;
                int poachRaise = 0;
                int poachDeadline = 0;
                if (!emp.AlreadyPoached && !nightQuit)
                {
                    double poachRisk = EmployerRating.DailyPoachRisk(rating, updatedSkill);
                    if (poachRisk > 0.0)
                    {
                        uint ph = StableRandom.Hash(residentId, ":rival-poach:" + safeDay.ToString(CultureInfo.InvariantCulture), state.Seed);
                        double pdraw = ph / (double)uint.MaxValue;
                        if (pdraw < poachRisk)
                        {
                            poach = true;
                            poachRaise = 15 + (int)(ph % 21);
                            poachDeadline = 3;
                        }
                    }
                }

                if (shouldUpdateSkill || satDelta != 0f || nightQuit || poach)
                {
                    actions.Add(new DailyEmployeeAction(
                        emp.EmployeeId,
                        residentId,
                        emp.PrimarySkillName,
                        updatedSkill,
                        shouldUpdateSkill,
                        satDelta,
                        nightQuit,
                        poach,
                        poachRaise,
                        poachDeadline));
                }
            }

            return actions;
        }

        public EmployerRatingSummary GetEmployerRatingSummary(int day)
        {
            int safeDay = Math.Max(0, day);
            var employer = state.Labour.Employer;
            double firing = EmployerRating.DecayByRate(employer.FiringPenalty, employer.LastUpdatedDay, safeDay, EmployerRating.FiringRecoveryPerDay);
            double bonus = EmployerRating.DecayByRate(employer.BonusBoost, employer.LastUpdatedDay, safeDay, EmployerRating.BonusDecayPerDay);
            return new EmployerRatingSummary(
                rating: employer.CurrentRating(safeDay),
                firingPenalty: firing,
                bonusBoost: bonus,
                bonusWageDiscount: employer.CurrentBonusWageDiscount(safeDay),
                insuranceBoost: employer.InsuranceBoost(),
                bronzeShare: employer.BronzeCoverageShare,
                silverShare: employer.SilverCoverageShare,
                goldShare: employer.GoldCoverageShare,
                boundEmployeeCount: employeeToResident.Count);
        }

        public int ComputeDeterministicSalt(string? employeeId, int day)
        {
            string key = (employeeId ?? "")
                + "|" + state.Labour.Records.ToString(CultureInfo.InvariantCulture)
                + "|" + Math.Max(0, day).ToString(CultureInfo.InvariantCulture);
            return unchecked((int)StableRandom.Hash(key, ":candidate-salt", state.Seed));
        }

        private void RecordReconciledPlayerHire(string residentId, DailyEmployeeSnapshot emp, int day)
        {
            if (state.Labour.IsPlayerEmployed(residentId) || string.IsNullOrWhiteSpace(emp.PrimarySkillName)) return;
            int hireDay = Math.Max(day, state.Labour.Employer.LastUpdatedDay);
            var existing = state.Labour.GetSkill(residentId, emp.PrimarySkillName);
            if (existing == null)
            {
                state.Labour.GetOrCreateSkill(residentId, emp.PrimarySkillName, emp.NativeSkillValue, hireDay, everPlayerHired: true);
            }
            else if (!existing.EverPlayerHired && emp.NativeSkillValue > 0.0)
            {
                existing.PermanentMastery = LabourSkills.Clamp(emp.NativeSkillValue, 0.0, LabourSkills.MaxPermanentMastery);
                existing.EverPlayerHired = true;
            }
            state.Labour.RecordPlayerHire(residentId, emp.PrimarySkillName, emp.NativeSkillValue, hireDay, emp.BusinessPlaceId);
        }

        private void ReleasePreviousOwnerForReplacement(string employeeId)
        {
            if (string.IsNullOrEmpty(employeeId)) return;
            if (pendingEmployeeToResident.TryGetValue(employeeId, out var pendingResident))
            {
                pendingEmployeeToResident.Remove(employeeId);
                pendingResidentToEmployee.Remove(pendingResident);
                state.Labour.DiscardPendingCandidate(pendingResident);
            }
            if (employeeToResident.TryGetValue(employeeId, out var activeResident))
            {
                employeeToResident.Remove(employeeId);
                residentToEmployee.Remove(activeResident);
                state.Labour.RecordPlayerRelease(activeResident);
            }
            employeeBusinessPlace.Remove(employeeId);
        }

        private void RemoveBindingForEmployee(string employeeId)
        {
            if (employeeToResident.TryGetValue(employeeId, out var activeRes))
            {
                employeeToResident.Remove(employeeId);
                if (residentToEmployee.TryGetValue(activeRes, out var mapped) && mapped == employeeId)
                    residentToEmployee.Remove(activeRes);
            }
            if (pendingEmployeeToResident.TryGetValue(employeeId, out var pendingRes))
            {
                pendingEmployeeToResident.Remove(employeeId);
                if (pendingResidentToEmployee.TryGetValue(pendingRes, out var mapped) && mapped == employeeId)
                    pendingResidentToEmployee.Remove(pendingRes);
            }
            employeeBusinessPlace.Remove(employeeId);
        }

        private void RemoveBindingForResident(string residentId)
        {
            if (residentToEmployee.TryGetValue(residentId, out var activeEmp))
            {
                residentToEmployee.Remove(residentId);
                if (employeeToResident.TryGetValue(activeEmp, out var mapped) && mapped == residentId)
                    employeeToResident.Remove(activeEmp);
                employeeBusinessPlace.Remove(activeEmp);
            }
            if (pendingResidentToEmployee.TryGetValue(residentId, out var pendingEmp))
            {
                pendingResidentToEmployee.Remove(residentId);
                if (pendingEmployeeToResident.TryGetValue(pendingEmp, out var mapped) && mapped == residentId)
                    pendingEmployeeToResident.Remove(pendingEmp);
                employeeBusinessPlace.Remove(pendingEmp);
            }
        }

        private string? FindBestMatchingPendingResident(DailyEmployeeSnapshot emp, int day)
        {
            if (string.IsNullOrWhiteSpace(emp.Name) || state.Labour.PendingCandidateCount == 0) return null;
            int empAgeYears = emp.AgeInDays > 0 ? emp.AgeInDays / 365 : -1;
            string? bestId = null;
            int bestAgeDiff = int.MaxValue;

            for (int i = 0; i < state.Citizens.Count; i++)
            {
                var citizen = state.Citizens[i];
                string id = citizen.Identity.Id;
                if (residentToEmployee.ContainsKey(id) || pendingResidentToEmployee.ContainsKey(id)) continue;
                if (!state.Labour.IsPendingCandidate(id, day)) continue;
                if (citizen.Identity.Female != emp.Female) continue;
                if (!string.Equals(citizen.Identity.Name, emp.Name, StringComparison.OrdinalIgnoreCase)) continue;

                int ageDiff = empAgeYears >= 0 ? Math.Abs(citizen.Identity.Age - empAgeYears) : 0;
                if (bestId == null || ageDiff < bestAgeDiff
                    || ageDiff == bestAgeDiff && string.CompareOrdinal(id, bestId) < 0)
                {
                    bestId = id;
                    bestAgeDiff = ageDiff;
                }
            }
            return bestId;
        }

        private string? FindBestMatchingHiredResident(DailyEmployeeSnapshot emp, int day, bool requirePlayerEmployed, bool requireMatchingPlace)
        {
            if (string.IsNullOrWhiteSpace(emp.Name)) return null;
            int empAgeYears = emp.AgeInDays > 0 ? emp.AgeInDays / 365 : -1;
            string? bestId = null;
            int bestAgeDiff = int.MaxValue;

            for (int i = 0; i < state.Citizens.Count; i++)
            {
                var citizen = state.Citizens[i];
                string id = citizen.Identity.Id;
                if (residentToEmployee.ContainsKey(id) || pendingResidentToEmployee.ContainsKey(id)) continue;
                if (state.Labour.IsPendingCandidate(id, day)) continue;
                if (requirePlayerEmployed && !state.Labour.IsPlayerEmployed(id)) continue;
                if (requireMatchingPlace && !string.IsNullOrEmpty(emp.BusinessPlaceId))
                {
                    string? employer = state.Labour.GetPlayerEmployer(id);
                    if (!string.Equals(employer, emp.BusinessPlaceId, StringComparison.Ordinal)) continue;
                }
                if (citizen.Identity.Female != emp.Female) continue;
                if (!string.Equals(citizen.Identity.Name, emp.Name, StringComparison.OrdinalIgnoreCase)) continue;

                int ageDiff = empAgeYears >= 0 ? Math.Abs(citizen.Identity.Age - empAgeYears) : 0;
                if (!requirePlayerEmployed && empAgeYears >= 0 && ageDiff > 2) continue;

                if (bestId == null || ageDiff < bestAgeDiff
                    || ageDiff == bestAgeDiff && string.CompareOrdinal(id, bestId) < 0)
                {
                    bestId = id;
                    bestAgeDiff = ageDiff;
                }
            }
            return bestId;
        }

        private string ResolveSelectableTargetPlace(string targetPlaceId, IReadOnlyCollection<string>? playerBusinessPlaceIds)
        {
            if (!string.IsNullOrEmpty(targetPlaceId) && placesById.ContainsKey(targetPlaceId)) return targetPlaceId;
            if (playerBusinessPlaceIds != null)
            {
                foreach (var id in playerBusinessPlaceIds)
                    if (!string.IsNullOrEmpty(id) && placesById.ContainsKey(id)) return id;
            }
            for (int i = 0; i < state.Places.Count; i++)
            {
                var place = state.Places[i];
                if (place.Kind == PlaceKind.Shop || place.Kind == PlaceKind.Work || place.Kind == PlaceKind.Leisure)
                    return place.Id;
            }
            return state.Places.Count > 0 ? state.Places[0].Id : "";
        }

        private static void ParseDemandFlags(IReadOnlyList<string>? demands, ref bool partTime, ref bool eveningShift, ref bool weekendShift, ref bool nightShift)
        {
            if (demands == null) return;
            for (int i = 0; i < demands.Count; i++)
            {
                string? demand = demands[i];
                if (string.IsNullOrWhiteSpace(demand)) continue;
                if (demand.IndexOf("parttime", StringComparison.OrdinalIgnoreCase) >= 0
                    || demand.IndexOf("part_time", StringComparison.OrdinalIgnoreCase) >= 0
                    || demand.IndexOf("part-time", StringComparison.OrdinalIgnoreCase) >= 0)
                    partTime = true;
                if (demand.IndexOf("evening", StringComparison.OrdinalIgnoreCase) >= 0)
                    eveningShift = true;
                if (demand.IndexOf("weekend", StringComparison.OrdinalIgnoreCase) >= 0)
                    weekendShift = true;
                if (demand.IndexOf("night", StringComparison.OrdinalIgnoreCase) >= 0)
                    nightShift = true;
            }
        }

        private CitizenState? FindCitizen(string residentId)
        {
            if (citizensById.TryGetValue(residentId, out var citizen)) return citizen;
            RefreshCitizenIndexIfNeeded();
            return citizensById.TryGetValue(residentId, out citizen) ? citizen : null;
        }

        private void RefreshCitizenIndexIfNeeded()
        {
            if (citizensById.Count == state.Citizens.Count) return;
            IndexCitizens();
        }

        private void IndexCitizens()
        {
            citizensById.Clear();
            for (int i = 0; i < state.Citizens.Count; i++)
            {
                var citizen = state.Citizens[i];
                citizensById[citizen.Identity.Id] = citizen;
            }
        }

        private void IndexPlaces()
        {
            placesById.Clear();
            addressToPlaceId.Clear();
            addressToAllPlaceIds.Clear();
            subwayStations.Clear();

            for (int i = 0; i < state.Places.Count; i++)
            {
                var place = state.Places[i];
                placesById[place.Id] = place;
                if (place.Id.StartsWith("address:", StringComparison.Ordinal))
                {
                    int lastColon = place.Id.LastIndexOf(':');
                    if (lastColon > 8)
                    {
                        string prefix = place.Id.Substring(0, lastColon);
                        if (!addressToAllPlaceIds.TryGetValue(prefix, out var list))
                        {
                            list = new List<string>();
                            addressToAllPlaceIds[prefix] = list;
                        }
                        list.Add(place.Id);
                        if (!addressToPlaceId.TryGetValue(prefix, out var existing)
                            || PlacePriority(place.Kind) < PlacePriority(placesById[existing].Kind))
                            addressToPlaceId[prefix] = place.Id;
                    }
                }
            }

            for (int i = 0; i < state.Portals.Count; i++)
            {
                if (placesById.TryGetValue(state.Portals[i], out var portal))
                    subwayStations.Add(portal.Position);
            }
        }

        private static int PlacePriority(PlaceKind kind)
        {
            switch (kind)
            {
                case PlaceKind.Shop: return 0;
                case PlaceKind.Work: return 1;
                case PlaceKind.Leisure: return 2;
                case PlaceKind.Study: return 3;
                default: return 4;
            }
        }
    }
}
