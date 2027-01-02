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
        public bool PartTime { get; set; }
        public bool EveningShift { get; set; }
        public bool WeekendShift { get; set; }
        public bool IsPartTimeOrEveningOrWeekend { get; set; }
        public bool IsNightShift { get; set; }
        public bool DirectSubwayLine { get; set; }
        public IReadOnlyList<Position>? SubwayStations { get; set; }
        public Func<Position, Position, bool>? HasDirectSubway { get; set; }
        public IReadOnlyCollection<string>? PlayerBusinessPlaceIds { get; set; }
        public IReadOnlyCollection<string>? ExcludedResidentIds { get; set; }
        public int SeedSalt { get; set; }

        internal bool AllowsStudents => PartTime || EveningShift || WeekendShift || IsPartTimeOrEveningOrWeekend;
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
        internal readonly struct IndexedCitizen
        {
            public IndexedCitizen(CitizenState citizen, bool hasHome, Position homePosition)
            {
                Citizen = citizen;
                HasHome = hasHome;
                HomePosition = homePosition;
            }
            public CitizenState Citizen { get; }
            public bool HasHome { get; }
            public Position HomePosition { get; }
        }

        private readonly Dictionary<string, Place> placesById;
        private readonly HashSet<string> playerBusinesses;
        private readonly HashSet<string> backgroundWorkplaces;
        internal readonly List<IndexedCitizen> Unemployed;
        internal readonly List<IndexedCitizen> Students;
        internal readonly List<IndexedCitizen> BackgroundSwitchers;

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

            Unemployed = new List<IndexedCitizen>();
            Students = new List<IndexedCitizen>();
            BackgroundSwitchers = new List<IndexedCitizen>();
            for (int i = 0; i < city.Citizens.Count; i++)
            {
                var citizen = city.Citizens[i];
                var persona = citizen.Identity.Persona;
                if (persona == Persona.Retiree) continue;
                if (citizen.DayPlaceId.Length > 0 && playerBusinesses.Contains(citizen.DayPlaceId)) continue;
                bool hasHome = placesById.TryGetValue(citizen.HomeId, out var homePlace);
                var entry = new IndexedCitizen(citizen, hasHome, hasHome ? homePlace!.Position : default);
                if (persona == Persona.Student)
                    Students.Add(entry);
                else if (citizen.DayPlaceId.Length == 0)
                    Unemployed.Add(entry);
                else if (backgroundWorkplaces.Contains(citizen.DayPlaceId))
                    BackgroundSwitchers.Add(entry);
            }
        }

        public bool TryGetPlace(string placeId, out Place place) => placesById.TryGetValue(placeId, out place!);
        public bool IsPlayerBusiness(string placeId) => playerBusinesses.Count > 0 && playerBusinesses.Contains(placeId);
        public bool IsBackgroundWorkplace(string placeId) => backgroundWorkplaces.Contains(placeId);
        internal bool HasPlayerBusinesses => playerBusinesses.Count > 0;
    }

    public static class HiringPool
    {
        public const double DefaultUnemployedRate = 0.05;
        public const double SubwayWalkRadiusMetres = 450.0;
        public const double CloseCommuteMetres = 200.0;
        public const double FarCommuteMetres = 3000.0;
        public const double SkilledDeclineThreshold = 45.0;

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
                bool playerEmployed = city.Labour.IsPlayerEmployed(citizen.Identity.Id);
                if (citizen.DayPlaceId.Length == 0 && !playerEmployed)
                {
                    currentUnemployed++;
                }
                else if (citizen.DayPlaceId.Length > 0
                    && !playerEmployed
                    && (playerSet == null || !playerSet.Contains(citizen.DayPlaceId)))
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
                person.Accrual = default;
                person.EmploymentStartDay = 0;
                person.JobChanges = checked(person.JobChanges + 1);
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
            bool subway;
            if (hasDirectSubway != null)
                subway = hasDirectSubway(home, workplace);
            else if (directSubwayLine)
                subway = true;
            else
                subway = HasDistinctNearbySubwayStations(home, workplace, subwayStations);
            if (!subway) return baseScore;
            return Math.Min(1.0, Math.Max(baseScore + 0.15, 0.80));
        }

        private static bool HasDistinctNearbySubwayStations(Position home, Position workplace, IReadOnlyList<Position>? stations)
        {
            if (stations == null || stations.Count < 2) return false;
            bool hasFirstHome = false;
            bool hasSecondDistinctHome = false;
            Position firstHomePos = default;
            bool hasFirstWork = false;
            bool hasSecondDistinctWork = false;
            Position firstWorkPos = default;
            for (int i = 0; i < stations.Count; i++)
            {
                var station = stations[i];
                if (Position.Distance(home, station) <= SubwayWalkRadiusMetres)
                {
                    if (!hasFirstHome) { firstHomePos = station; hasFirstHome = true; }
                    else if (!station.Equals(firstHomePos)) hasSecondDistinctHome = true;
                }
                if (Position.Distance(workplace, station) <= SubwayWalkRadiusMetres)
                {
                    if (!hasFirstWork) { firstWorkPos = station; hasFirstWork = true; }
                    else if (!station.Equals(firstWorkPos)) hasSecondDistinctWork = true;
                }
                if (hasFirstHome && hasFirstWork && (!firstHomePos.Equals(firstWorkPos) || hasSecondDistinctHome || hasSecondDistinctWork))
                    return true;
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

        private struct SelectionBest
        {
            public CitizenState? Citizen;
            public HiringPoolTier Tier;
            public double Skill;
            public double CommuteFit;
            public double ShiftFit;
            public double Sentiment;
            public bool Remembered;
            public bool Poached;
            public double Score;
        }

        public static HiringCandidate? SelectCandidate(CityState city, HiringPoolIndex index, HiringRequest request, int day)
        {
            if (city == null) throw new ArgumentNullException(nameof(city));
            if (index == null) throw new ArgumentNullException(nameof(index));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.TargetPlaceId)) throw new ArgumentException("Target place ID is required.", nameof(request));
            if (string.IsNullOrWhiteSpace(request.SkillName)) throw new ArgumentException("Skill name is required.", nameof(request));
            if (!index.TryGetPlace(request.TargetPlaceId, out var targetPlace)) return null;

            var labour = city.Labour;
            labour.PruneExpiredPendingCandidates(day);
            if (labour.PendingCandidateCount >= LabourMarketState.MaxPendingCandidates) return null;

            HashSet<string>? excluded = null;
            if (request.ExcludedResidentIds != null && request.ExcludedResidentIds.Count > 0)
            {
                excluded = request.ExcludedResidentIds as HashSet<string>
                    ?? new HashSet<string>(request.ExcludedResidentIds, StringComparer.Ordinal);
            }
            HashSet<string>? requestPlayerPlaces = null;
            if (request.PlayerBusinessPlaceIds != null && request.PlayerBusinessPlaceIds.Count > 0)
            {
                requestPlayerPlaces = request.PlayerBusinessPlaceIds as HashSet<string>
                    ?? new HashSet<string>(request.PlayerBusinessPlaceIds, StringComparer.Ordinal);
            }

            double rating = labour.Employer.CurrentRating(day);
            double switcherWillingness = EmployerRating.BackgroundSwitcherWillingness(rating);
            bool allowsStudents = request.AllowsStudents;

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

            var best = new SelectionBest { Score = double.PositiveInfinity };

            EvaluateBucket(index.Unemployed, HiringPoolTier.Unemployed, 1.0,
                index, labour, request, targetPlace.Position, excluded, requestPlayerPlaces, rating, day, requestKey, ref best);

            if (allowsStudents)
            {
                EvaluateBucket(index.Students, HiringPoolTier.Student, 1.15,
                    index, labour, request, targetPlace.Position, excluded, requestPlayerPlaces, rating, day, requestKey, ref best);
            }

            if (switcherWillingness > 0.0)
            {
                double switcherTierWeight = switcherWillingness * (request.RequestedSkill >= 55.0 ? 0.90 : 0.50);
                EvaluateBucket(index.BackgroundSwitchers, HiringPoolTier.BackgroundSwitcher, switcherTierWeight,
                    index, labour, request, targetPlace.Position, excluded, requestPlayerPlaces, rating, day, requestKey, ref best);
            }

            if (best.Citizen == null) return null;

            double bonusDiscount = labour.Employer.CurrentBonusWageDiscount(day);
            bool isNightOwl = best.Citizen.Identity.Persona == Persona.NightOwl;
            double wage = LabourWages.CalculateHourlyWage(new WageRequest(
                request.BaseHourlyWage,
                best.Skill,
                best.Citizen.Identity.Persona == Persona.Student,
                allowsStudents,
                best.CommuteFit,
                request.IsNightShift,
                isNightOwl,
                bonusDiscount));

            int expiryDay = day + LabourMarketState.DefaultPendingCandidateDays;
            if (!labour.TryMarkPendingCandidate(best.Citizen.Identity.Id, expiryDay)) return null;

            return new HiringCandidate
            {
                ResidentId = best.Citizen.Identity.Id,
                Name = best.Citizen.Identity.Name,
                Age = best.Citizen.Identity.Age,
                Female = best.Citizen.Identity.Female,
                Persona = best.Citizen.Identity.Persona,
                AppearanceSeed = best.Citizen.Identity.AppearanceSeed,
                HomeId = best.Citizen.HomeId,
                SkillName = request.SkillName,
                EffectiveSkill = best.Skill,
                RememberedFromPlayer = best.Remembered,
                PreviouslyPoached = best.Poached,
                DemandedHourlyWage = wage,
                CommuteFit = best.CommuteFit,
                ShiftFit = best.ShiftFit,
                DailyNightQuitRisk = LabourWages.NightShiftDailyQuitRisk(request.IsNightShift, isNightOwl),
                HouseholdSentiment = best.Sentiment,
                Tier = best.Tier
            };
        }

        private static void EvaluateBucket(
            List<HiringPoolIndex.IndexedCitizen> bucket,
            HiringPoolTier tier,
            double tierWeight,
            HiringPoolIndex index,
            LabourMarketState labour,
            HiringRequest request,
            Position targetPosition,
            HashSet<string>? excluded,
            HashSet<string>? requestPlayerPlaces,
            double rating,
            int day,
            uint requestKey,
            ref SelectionBest best)
        {
            double cappedRequest = LabourSkills.CapInitialSkill(request.RequestedSkill, null, day);
            bool hasPending = labour.PendingCandidateCount > 0;
            bool hasEmployed = labour.PlayerEmployerCount > 0;
            bool hasSkills = labour.SkillCount > 0;
            bool hasSentiments = labour.HouseholdSentimentCount > 0;
            bool hasPlayerBusinesses = index.HasPlayerBusinesses;
            bool isNightShift = request.IsNightShift;
            bool directSubwayLine = request.DirectSubwayLine;
            var subwayStations = request.SubwayStations;
            var hasDirectSubway = request.HasDirectSubway;
            string skillName = request.SkillName;

            for (int i = 0; i < bucket.Count; i++)
            {
                var entry = bucket[i];
                var citizen = entry.Citizen;
                string residentId = citizen.Identity.Id;
                if (hasPending && labour.IsPendingCandidate(residentId, day)) continue;
                if (hasEmployed && labour.IsPlayerEmployed(residentId)) continue;
                if (excluded != null && excluded.Contains(residentId)) continue;
                if (citizen.DayPlaceId.Length > 0 && ((hasPlayerBusinesses && index.IsPlayerBusiness(citizen.DayPlaceId)) || (requestPlayerPlaces != null && requestPlayerPlaces.Contains(citizen.DayPlaceId)))) continue;
                if (tier == HiringPoolTier.Unemployed && citizen.DayPlaceId.Length > 0) continue;

                uint resKey = StableRandom.Append(requestKey, residentId);
                var existing = hasSkills ? labour.GetSkill(residentId, skillName) : null;
                bool remembered = existing != null && existing.EverPlayerHired;
                double candidateSkill;
                if (remembered)
                {
                    candidateSkill = LabourSkills.EffectiveSkill(existing!, day);
                }
                else
                {
                    uint skillHash = StableRandom.Finish(StableRandom.Append(resKey, ":sk"));
                    double jitter = (skillHash / (double)uint.MaxValue - 0.5) * 10.0;
                    candidateSkill = LabourSkills.Clamp(cappedRequest + jitter, 0.0, LabourSkills.MaxNonPlayerInitialSkill);
                    if (tier == HiringPoolTier.Student) candidateSkill = Math.Min(candidateSkill, 55.0);
                }

                double willingness = EmployerRating.HighSkillApplicantWillingness(rating, candidateSkill);
                if (candidateSkill >= SkilledDeclineThreshold && willingness < 1.0)
                {
                    uint acceptHash = StableRandom.Finish(StableRandom.Append(resKey, ":acc"));
                    double acceptDraw = acceptHash / (double)uint.MaxValue;
                    if (acceptDraw >= willingness) continue;
                }

                double commuteFit = entry.HasHome
                    ? ComputeCommuteFit(entry.HomePosition, targetPosition, subwayStations, directSubwayLine, hasDirectSubway)
                    : 0.5;
                double shiftFit = ComputeShiftFit(citizen.Identity.Persona, isNightShift);
                double sentiment = hasSentiments ? labour.GetHouseholdSentiment(citizen.HomeId, day) : 0.0;
                double sentimentFactor = Math.Max(0.15, 1.0 + 0.55 * sentiment);

                double weight = tierWeight * willingness * (0.50 + 0.70 * commuteFit) * shiftFit * sentimentFactor;
                if (weight <= 0.0) continue;

                uint drawHash = StableRandom.Finish(resKey);
                double u = (drawHash + 1.0) / (uint.MaxValue + 2.0);
                double score = -Math.Log(u) / weight;

                if (best.Citizen != null && (score > best.Score || score == best.Score && string.CompareOrdinal(residentId, best.Citizen.Identity.Id) >= 0))
                    continue;

                best.Citizen = citizen;
                best.Tier = tier;
                best.Skill = candidateSkill;
                best.CommuteFit = commuteFit;
                best.ShiftFit = shiftFit;
                best.Sentiment = sentiment;
                best.Remembered = remembered;
                best.Poached = existing != null && existing.PoachedByRival;
                best.Score = score;
            }
        }
    }
}
