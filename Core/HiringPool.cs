using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public enum HiringPoolTier { Unemployed = 0, Student = 1, BackgroundSwitcher = 2 }

    public sealed class HiringRequest
    {
        public string TargetPlaceId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double RequestedSkill { get; set; }
        public double BaseHourlyWage { get; set; } = 15.0;
        public bool IsPartTimeOrEveningOrWeekend { get; set; }
        public bool IsNightShift { get; set; }
        public bool DirectSubwayLine { get; set; }
        public IReadOnlyList<Position>? SubwayStations { get; set; }
        public Func<Position, Position, bool>? HasDirectSubway { get; set; }
        public IReadOnlyCollection<string>? PlayerBusinessPlaceIds { get; set; }
        public IReadOnlyCollection<string>? ExcludedResidentIds { get; set; }
        public int SeedSalt { get; set; }
    }

    public sealed class HiringCandidate
    {
        public string ResidentId { get; set; } = "";
        public string Name { get; set; } = "";
        public int Age { get; set; }
        public bool Female { get; set; }
        public Persona Persona { get; set; }
        public int AppearanceSeed { get; set; }
        public string HomeId { get; set; } = "";
        public string SkillName { get; set; } = "";
        public double EffectiveSkill { get; set; }
        public bool RememberedFromPlayer { get; set; }
        public bool PreviouslyPoached { get; set; }
        public double DemandedHourlyWage { get; set; }
        public double CommuteFit { get; set; }
        public double ShiftFit { get; set; }
        public double DailyNightQuitRisk { get; set; }
        public double HouseholdSentiment { get; set; }
        public HiringPoolTier Tier { get; set; }
    }

    public sealed class HiringPoolIndex
    {
        private readonly Dictionary<string, Place> placesById;
        private readonly HashSet<string> playerBusinesses;
        private readonly HashSet<string> backgroundWorkplaces;

        internal HiringPoolIndex(CityState city, IReadOnlyCollection<string>? playerBusinessPlaceIds)
        {
            placesById = new Dictionary<string, Place>(city.Places.Count, StringComparer.Ordinal);
            playerBusinesses = new HashSet<string>(StringComparer.Ordinal);
            if (playerBusinessPlaceIds != null)
            {
                foreach (string id in playerBusinessPlaceIds)
                    if (!string.IsNullOrEmpty(id)) playerBusinesses.Add(id);
            }
            backgroundWorkplaces = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < city.Places.Count; i++)
            {
                var place = city.Places[i];
                placesById[place.Id] = place;
                if (place.Kind == PlaceKind.Work
                    && !playerBusinesses.Contains(place.Id)
                    && WorkplaceStaffing.KindOf(place.BusinessType) != WorkforceKind.None)
                {
                    backgroundWorkplaces.Add(place.Id);
                }
            }
        }

        public bool TryGetPlace(string placeId, out Place place) => placesById.TryGetValue(placeId, out place!);
        public bool IsPlayerBusiness(string placeId) => playerBusinesses.Contains(placeId);
        public bool IsBackgroundWorkplace(string placeId) => backgroundWorkplaces.Contains(placeId);
    }

    public static class HiringPool
    {
        public const double DefaultUnemployedRate = 0.05;
        public const double SubwayWalkRadiusMetres = 450.0;
        public const double CloseCommuteMetres = 200.0;
        public const double FarCommuteMetres = 3000.0;

        public static HiringPoolIndex BuildIndex(CityState city, IReadOnlyCollection<string>? playerBusinessPlaceIds = null)
        {
            if (city == null) throw new ArgumentNullException(nameof(city));
            return new HiringPoolIndex(city, playerBusinessPlaceIds);
        }

        public static int EnsureUnemployedBaseline(CityState city, double targetUnemploymentRate = DefaultUnemployedRate,
            IReadOnlyCollection<string>? playerBusinessPlaceIds = null)
        {
            if (city == null) throw new ArgumentNullException(nameof(city));
            double rate = LabourSkills.Clamp(targetUnemploymentRate, 0.0, 0.50);
            if (rate <= 0.0) return 0;

            HashSet<string>? playerSet = null;
            if (playerBusinessPlaceIds != null && playerBusinessPlaceIds.Count > 0)
            {
                playerSet = new HashSet<string>(playerBusinessPlaceIds, StringComparer.Ordinal);
            }

            int totalWorkers = 0;
            int currentUnemployed = 0;
            var employedCandidates = new List<CitizenState>();

            for (int i = 0; i < city.Citizens.Count; i++)
            {
                var citizen = city.Citizens[i];
                if (!ResidentLifecycle.IsWorker(citizen)) continue;
                totalWorkers++;
                if (citizen.DayPlaceId.Length == 0)
                {
                    currentUnemployed++;
                }
                else if (playerSet == null || !playerSet.Contains(citizen.DayPlaceId))
                {
                    employedCandidates.Add(citizen);
                }
            }

            int desired = (int)Math.Round(totalWorkers * rate, MidpointRounding.AwayFromZero);
            int needed = desired - currentUnemployed;
            if (needed <= 0 || employedCandidates.Count == 0) return 0;

            employedCandidates.Sort((a, b) =>
            {
                uint ha = StableRandom.Hash(a.Identity.Id, ":unemployed-baseline", city.Seed);
                uint hb = StableRandom.Hash(b.Identity.Id, ":unemployed-baseline", city.Seed);
                int cmp = ha.CompareTo(hb);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Identity.Id, b.Identity.Id);
            });

            int count = Math.Min(needed, employedCandidates.Count);
            for (int i = 0; i < count; i++)
            {
                var person = employedCandidates[i];
                person.DayPlaceId = "";
                person.EmploymentStartDay = 0;
                person.CommutePreparation = CommutePreparation.Reset(person.CommutePreparation);
            }
            return count;
        }

        public static double ComputeCommuteFit(Position home, Position workplace,
            IReadOnlyList<Position>? subwayStations = null, bool directSubwayLine = false,
            Func<Position, Position, bool>? hasDirectSubway = null)
        {
            double distance = Position.Distance(home, workplace);
            double baseScore = LabourSkills.Clamp(1.0 - (distance - CloseCommuteMetres) / (FarCommuteMetres - CloseCommuteMetres), 0.0, 1.0);
            bool subway = directSubwayLine
                || (hasDirectSubway != null && hasDirectSubway(home, workplace))
                || HasNearbySubwayStations(home, workplace, subwayStations);
            if (!subway) return baseScore;
            return Math.Min(1.0, Math.Max(baseScore + 0.15, 0.80));
        }

        private static bool HasNearbySubwayStations(Position home, Position workplace, IReadOnlyList<Position>? stations)
        {
            if (stations == null || stations.Count == 0) return false;
            bool nearHome = false;
            bool nearWork = false;
            for (int i = 0; i < stations.Count; i++)
            {
                var station = stations[i];
                if (!nearHome && Position.Distance(home, station) <= SubwayWalkRadiusMetres) nearHome = true;
                if (!nearWork && Position.Distance(workplace, station) <= SubwayWalkRadiusMetres) nearWork = true;
                if (nearHome && nearWork) return true;
            }
            return false;
        }

        public static double ComputeShiftFit(Persona persona, bool isNightShift)
            => !isNightShift ? 1.0 : persona == Persona.NightOwl ? 1.35 : 0.45;

        public static HiringCandidate? SelectCandidate(CityState city, HiringRequest request, int day)
        {
            if (city == null) throw new ArgumentNullException(nameof(city));
            if (request == null) throw new ArgumentNullException(nameof(request));
            var index = BuildIndex(city, request.PlayerBusinessPlaceIds);
            return SelectCandidate(city, index, request, day);
        }

        public static HiringCandidate? SelectCandidate(CityState city, HiringPoolIndex index, HiringRequest request, int day)
        {
            if (city == null) throw new ArgumentNullException(nameof(city));
            if (index == null) throw new ArgumentNullException(nameof(index));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.TargetPlaceId)) throw new ArgumentException("Target place ID is required.", nameof(request));
            if (string.IsNullOrWhiteSpace(request.SkillName)) throw new ArgumentException("Skill name is required.", nameof(request));
            if (!index.TryGetPlace(request.TargetPlaceId, out var targetPlace)) return null;

            HashSet<string>? excluded = null;
            if (request.ExcludedResidentIds != null && request.ExcludedResidentIds.Count > 0)
            {
                excluded = request.ExcludedResidentIds as HashSet<string>
                    ?? new HashSet<string>(request.ExcludedResidentIds, StringComparer.Ordinal);
            }

            var labour = city.Labour;
            double rating = labour.Employer.CurrentRating(day);
            double switcherWillingness = EmployerRating.BackgroundSwitcherWillingness(rating);

            uint requestKey = StableRandom.Begin(city.Seed);
            requestKey = StableRandom.Append(requestKey, ":hire:");
            requestKey = StableRandom.AppendDecimal(requestKey, day);
            requestKey = StableRandom.Append(requestKey, ':');
            requestKey = StableRandom.AppendDecimal(requestKey, request.SeedSalt);
            requestKey = StableRandom.Append(requestKey, ':');
            requestKey = StableRandom.Append(requestKey, request.TargetPlaceId);
            requestKey = StableRandom.Append(requestKey, ':');
            requestKey = StableRandom.Append(requestKey, request.SkillName);
            requestKey = StableRandom.Append(requestKey, ':');

            CitizenState? bestCitizen = null;
            HiringPoolTier bestTier = HiringPoolTier.Unemployed;
            double bestSkill = 0.0;
            double bestCommuteFit = 0.5;
            double bestShiftFit = 1.0;
            double bestSentiment = 0.0;
            bool bestRemembered = false;
            bool bestPoached = false;
            double bestScore = double.PositiveInfinity;

            for (int i = 0; i < city.Citizens.Count; i++)
            {
                var citizen = city.Citizens[i];
                var persona = citizen.Identity.Persona;
                if (persona == Persona.Retiree) continue;
                string residentId = citizen.Identity.Id;
                if (labour.IsPendingCandidate(residentId)) continue;
                if (excluded != null && excluded.Contains(residentId)) continue;
                if (citizen.DayPlaceId.Length > 0 && index.IsPlayerBusiness(citizen.DayPlaceId)) continue;

                HiringPoolTier tier;
                double tierWeight;
                if (persona == Persona.Student)
                {
                    tier = HiringPoolTier.Student;
                    tierWeight = request.IsPartTimeOrEveningOrWeekend ? 1.15 : 0.45;
                }
                else if (citizen.DayPlaceId.Length == 0)
                {
                    tier = HiringPoolTier.Unemployed;
                    tierWeight = 1.0;
                }
                else if (switcherWillingness > 0.0 && index.IsBackgroundWorkplace(citizen.DayPlaceId))
                {
                    tier = HiringPoolTier.BackgroundSwitcher;
                    tierWeight = switcherWillingness * (request.RequestedSkill >= 55.0 ? 0.90 : 0.50);
                }
                else
                {
                    continue;
                }

                var existing = labour.GetSkill(residentId, request.SkillName);
                bool remembered = existing != null && existing.EverPlayerHired;
                double candidateSkill;
                if (remembered)
                {
                    candidateSkill = LabourSkills.EffectiveSkill(existing!, day);
                }
                else
                {
                    uint skillHash = StableRandom.Finish(StableRandom.Append(StableRandom.Append(requestKey, residentId), ":sk"));
                    double jitter = (skillHash / (double)uint.MaxValue - 0.5) * 10.0;
                    double cappedRequest = LabourSkills.CapInitialSkill(request.RequestedSkill, null, day);
                    candidateSkill = LabourSkills.Clamp(cappedRequest + jitter, 0.0, LabourSkills.MaxNonPlayerInitialSkill);
                    if (tier == HiringPoolTier.Student) candidateSkill = Math.Min(candidateSkill, 55.0);
                }

                double willingness = EmployerRating.HighSkillApplicantWillingness(rating, candidateSkill);
                double commuteFit = index.TryGetPlace(citizen.HomeId, out var homePlace)
                    ? ComputeCommuteFit(homePlace.Position, targetPlace.Position, request.SubwayStations, request.DirectSubwayLine, request.HasDirectSubway)
                    : 0.5;
                double shiftFit = ComputeShiftFit(persona, request.IsNightShift);
                double sentiment = labour.GetHouseholdSentiment(citizen.HomeId, day);
                double sentimentFactor = Math.Max(0.15, 1.0 + 0.55 * sentiment);

                double weight = tierWeight * willingness * (0.50 + 0.70 * commuteFit) * shiftFit * sentimentFactor;
                if (weight <= 0.0) continue;

                uint drawHash = StableRandom.Finish(StableRandom.Append(requestKey, residentId));
                double u = (drawHash + 1.0) / (uint.MaxValue + 2.0);
                double score = -Math.Log(u) / weight;

                if (bestCitizen != null && (score > bestScore || score == bestScore && string.CompareOrdinal(residentId, bestCitizen.Identity.Id) >= 0))
                    continue;

                bestCitizen = citizen;
                bestTier = tier;
                bestSkill = candidateSkill;
                bestCommuteFit = commuteFit;
                bestShiftFit = shiftFit;
                bestSentiment = sentiment;
                bestRemembered = remembered;
                bestPoached = existing != null && existing.PoachedByRival;
                bestScore = score;
            }

            if (bestCitizen == null) return null;

            double bonusDiscount = labour.Employer.CurrentBonusWageDiscount(day);
            bool isNightOwl = bestCitizen.Identity.Persona == Persona.NightOwl;
            double wage = LabourWages.CalculateHourlyWage(new WageRequest(
                request.BaseHourlyWage,
                bestSkill,
                bestCitizen.Identity.Persona == Persona.Student,
                request.IsPartTimeOrEveningOrWeekend,
                bestCommuteFit,
                request.IsNightShift,
                isNightOwl,
                bonusDiscount));

            labour.MarkPendingCandidate(bestCitizen.Identity.Id);

            return new HiringCandidate
            {
                ResidentId = bestCitizen.Identity.Id,
                Name = bestCitizen.Identity.Name,
                Age = bestCitizen.Identity.Age,
                Female = bestCitizen.Identity.Female,
                Persona = bestCitizen.Identity.Persona,
                AppearanceSeed = bestCitizen.Identity.AppearanceSeed,
                HomeId = bestCitizen.HomeId,
                SkillName = request.SkillName,
                EffectiveSkill = bestSkill,
                RememberedFromPlayer = bestRemembered,
                PreviouslyPoached = bestPoached,
                DemandedHourlyWage = wage,
                CommuteFit = bestCommuteFit,
                ShiftFit = bestShiftFit,
                DailyNightQuitRisk = LabourWages.NightShiftDailyQuitRisk(request.IsNightShift, isNightOwl),
                HouseholdSentiment = bestSentiment,
                Tier = bestTier
            };
        }
    }
}
