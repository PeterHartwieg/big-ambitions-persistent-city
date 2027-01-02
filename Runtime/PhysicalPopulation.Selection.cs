using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BAModAPI;
using BigAmbitions.DayNightCycle;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal sealed partial class PhysicalPopulation
    {
        internal const int DressScanLimit = 16;
        internal const int DistanceReleasesPerFrame = 4;
        internal const double AcquireStopMilliseconds = 8;
        private long acquireStops;
        private readonly FrameDeferral selectionGate = new FrameDeferral(), parkedGate = new FrameDeferral();
        internal long AcquireStops => acquireStops;

        public void BeforeAdvance()
        {
            vehicles.AssertHealthy();
            if (NativeTravelPace.HiddenTravel) SuspendBeforeNativeFastForward();
        }
        internal long HiddenTravelSuspends { get; private set; }
        internal long HiddenTravelIdleFrames { get; private set; }
        private void SuspendBeforeNativeFastForward(bool saving = false)
        {
            if (!active || disposed) return;
            if (bindings.Count == 0 && leaving.Count == 0)
            {
                HiddenTravelIdleFrames++;
                try { if (saving) ObserveForSave(); }
                finally { if (NativeInteriorCityView.Configured) NativeInteriorCityView.Suspend(); }
                return;
            }
            HiddenTravelSuspends++;
            try { ObserveForSave(); }
            finally
            {
                if (NativeInteriorCityView.Configured) NativeInteriorCityView.Suspend();
                Suspend();
            }
        }
        public void BeforeSave()
        {
            if (NativeInteriorCityView.Configured && BuildingManager.IsInsideBuilding) SuspendBeforeNativeFastForward(saving: true);
            else ObserveForSave();
        }
        public void RestoreInterior() { if (bindings.Count != 0) SuspendBeforeNativeFastForward(); }
        public bool HasBodies => bindings.Count != 0;
        public int BoundBodies => bindings.Count;
        internal PhysicalPedestrians Pedestrians => pedestrians;
        public GcGrowSample GrowSample => PhysicalPedestrians.Grows.Sample(pedestrians.GrowIntegrating);
        public int Followers
        {
            get { int count = 0; foreach (var binding in bindings.Values) if (binding.Person != null && binding.Journey != null) count++; return count; }
        }
        public int CarFollowers
        {
            get { int count = 0; foreach (var binding in bindings.Values) if (binding.Car != null && binding.Journey != null) count++; return count; }
        }
        private readonly List<Binding> retimeRelease = new List<Binding>();
        private int retimeStage;
        public int RetimeReleaseSteps { get; private set; }
        public bool ReleasingForRetime => RetimeReleaseSteps > 0;
        private static readonly string[] RetimeReleaseStages = { "bindings", "leaving", "vehicle release", "ambient", "vehicle pool", "pedestrian pool", "done" };
        public string RetimeReleaseStage => RetimeReleaseStages[Math.Max(0, Math.Min(RetimeReleaseStages.Length - 1, retimeStage))];
        public bool ReleaseForRetime(long deadlineTimestamp)
        {
            if (disposed || retimeStage == 6) { retimeRelease.Clear(); return true; }
            active = false;
            RetimeReleaseSteps++;
            if (retimeStage == 0)
            {
                Exception? failure = null;
                while (bindings.Count != 0)
                {
                    if (retimeRelease.Count == 0) foreach (var binding in bindings.Values) retimeRelease.Add(binding);
                    var next = retimeRelease[retimeRelease.Count - 1];
                    retimeRelease.RemoveAt(retimeRelease.Count - 1);
                    if (!Bound(next)) continue;
                    try { Release(next); } catch (Exception error) { failure = error; }
                    if (failure != null) { retimeRelease.Clear(); throw new InvalidOperationException("One or more physical bodies could not be released.", failure); }
                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadlineTimestamp) return false;
                }
                retimeStage = 1;
            }
            if (retimeStage == 1)
            {
                while (leaving.Count != 0)
                {
                    var body = leaving[leaving.Count - 1];
                    leaving.RemoveAt(leaving.Count - 1);
                    try { if (body.Person != null) pedestrians.Release(body.Person, body.Wanted); else if (body.Car != null) vehicles.Release(body.Car); }
                    catch (Exception error) { throw new InvalidOperationException("A leaving body could not be released.", error); }
                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadlineTimestamp) return false;
                }
                retimeStage = 2;
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadlineTimestamp) return false;
            }
            if (retimeStage == 2)
            {
                if (!vehicles.ReleaseSome(deadlineTimestamp)) return false;
                retimeStage = 3;
                return false;
            }
            if (retimeStage == 3)
            {
                if (ambient.DisposeSome(deadlineTimestamp)) retimeStage = 4;
                return false;
            }
            if (retimeStage == 4) { vehicles.Dispose(); retimeStage = 5; return false; }
            pedestrians.Dispose();
            retimeStage = 6;
            return false;
        }
        public void Suspend()
        {
            Exception? failure = null;
            foreach (var binding in bindings.Values.ToArray())
                try { Release(binding); } catch (Exception error) { failure = failure ?? error; }
            try { FadeLeaving(all: true); } catch (Exception error) { failure = failure ?? error; }
            if (failure != null) throw new InvalidOperationException("One or more physical bodies could not be released.", failure);
        }
        public void Update()
        {
            if (!active || disposed) return;
            long updateStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            bool paused = NativeTravelPace.Paused;
            if (paused)
            {
                if (!wasPaused) { wasPaused = true; pauseStarted = Time.unscaledTime; selectionGate.ResetWait(); parkedGate.ResetWait(); }
            }
            else if (wasPaused)
            {
                wasPaused = false;
                pauseClockOffset += Math.Max(0f, Time.unscaledTime - pauseStarted);
            }
            followDelta = !paused && simulation.View.Minute > followMinute ? Time.unscaledDeltaTime : 0;
            followClock += followDelta;
            followMinute = simulation.View.Minute;
            trailingMinutes = NativeTravelPace.TrailingMinutes;
            pedestrians.Minute = followMinute;
            PhysicalAllocation.Detail(GcAllocationSegment.PhysicalUnattributedEntry);
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalUnattributed);
            RefreshVendorMeals();
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalVendorMeals);
            ambient.Update();
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalAmbient);
            if (!ambient.Active) throw new InvalidOperationException("Pedestrian ownership guard failed: " + ambient.LastError);
            vehicles.Update();
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalVehicles);
            if (!paused) FadeLeaving(all: false);
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalFade);
            if (NativeTravelPace.HiddenTravel) { SuspendBeforeNativeFastForward(); return; }
            Position focus = NativeTravelPace.Focus;
            if (!focus.IsFinite) { Suspend(); return; }
            if (paused) { HoldPaused(); return; }
            float activeTime = ActiveTime;
            double radius = NativeInteriorCityView.AdmissionRadius(this.radius);
            double releaseRadius = NativeInteriorCityView.ReleaseRadius(this.radius);
            int pedestrianLimit = NativeInteriorCityView.Pedestrians(this.pedestrianLimit);
            int vehicleLimit = NativeInteriorCityView.Vehicles(this.vehicleLimit);
            bool interior = NativeInteriorCityView.State.Active;
            var playerPose = default(PlayerPose);
            bool player = !interior && PlayerContact.TryReadPlayer(out playerPose);
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalFocus);
            Trace.Begin(Time.frameCount, Time.unscaledTime);
            Trace.Clock(followDelta > 0, Time.unscaledTime);
            traceSeconds = lastScaledSeconds; lastScaledSeconds = Time.deltaTime;
            var snapshot = bindingSnapshot ?? new List<Binding>(bindings.Count);
            bindingSnapshot = null;
            try
            {
                foreach (var value in bindings.Values) snapshot.Add(value);
                PrepareCrowdWalkers(snapshot);
                int keptPeople = 0, keptCars = 0, distanceReleases = 0;
                foreach (var binding in snapshot)
                {
                    if (ambient.IsReserved(binding.Citizen.Identity.Id)) { ReleaseCharged(binding); continue; }
                    PhysicalAllocation.Charge(GcAllocationSegment.PhysicalBindings);
                    bool observed = Observe(binding);
                    PhysicalAllocation.Charge(GcAllocationSegment.PhysicalObserve);
                    if (!observed) { ReleaseCharged(binding); continue; }
                    Position position = binding.Person?.Position ?? binding.Car!.Position;
                    if (Position.Distance(position, focus) > releaseRadius && distanceReleases < DistanceReleasesPerFrame)
                    { distanceReleases++; ReleaseCharged(binding); continue; }
                    if (interior && (binding.Person != null ? ++keptPeople > pedestrianLimit : ++keptCars > vehicleLimit)) { ReleaseCharged(binding); continue; }
                    if (player) ObservePlayerContact(binding, playerPose);
                    if (player && Position.Distance(position, playerPose.Position) <= WalkerTrace.NearMetres) TraceWalker(binding, position, playerPose);
                    FadeIn(binding);
                }
            }
            finally { crowdWalkers.Clear(); crowdWalkerIndex.Clear(); snapshot.Clear(); bindingSnapshot = snapshot; }
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalBindings);
            if (!interior && activeTime >= nextParked && parkedGate.Allows(UpdateCityClock.OptionalElapsed(), activeTime))
            {
                bool scan = activeTime >= nextParkedScan;
                if (scan) nextParkedScan = activeTime + ParkedRefreshSeconds;
                bool complete = scan ? ShowParked(focus, radius, vehicleLimit) : vehicles.ContinueParked(ParkedState);
                nextParked = complete ? nextParkedScan : activeTime + ParkedRetrySeconds;
                PhysicalAllocation.Charge(GcAllocationSegment.PhysicalParked);
            }
            if (activeTime < nextSelection || !routes.ReadyForPopulation || !selectionGate.Allows(UpdateCityClock.OptionalElapsed(), activeTime))
            {
                if (!UpdateCityClock.Reserved && pedestrians.TrimIdle(Time.unscaledTime)) PhysicalAllocation.Charge(GcAllocationSegment.PhysicalRelease);
                return;
            }
            nextSelection = activeTime + .25f;
            int people = personBindings, cars = bindings.Count - people;
            int attempts = 0, dressScans = 0;
            if (!journeyIndexFallback && activeTime >= nextJourneyIndexCheck)
            {
                nextJourneyIndexCheck = activeTime + JourneyIndexCheckSeconds;
                CheckJourneyIndex();
                PruneFadeRestrictions();
                PhysicalAllocation.Charge(GcAllocationSegment.PhysicalIndex);
                if (selectionGate.Spent(UpdateCityClock.OptionalElapsed())) { nextSelection = activeTime; return; }
            }
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalIndex);
            var roster = journeyIndexFallback ? simulation.View.ResidentList : simulation.ActiveJourneys.Grid.Query(focus, radius, nearby);
            PlanQueues(focus, radius, roster);
            PlanVendorQueues(focus, radius);
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalQueues);
            candidates.Clear();
            if (people < pedestrianLimit || cars < vehicleLimit)
            {
                for (int index = 0; index < roster.Count; index++)
                {
                    var c = roster[index];
                    if (people >= pedestrianLimit && cars >= vehicleLimit) break;
                    if (!(c.NextEventMinute > simulation.View.Minute) || bindings.ContainsKey(c.Id) || ambient.IsReserved(c.Id)) continue;
                    bool tried = attempted.TryGetValue(c.Id, out float lastAttempt);
                    if (tried && !(activeTime - lastAttempt >= 2)) continue;
                    var entity = Entity(c);
                    if (!((c.Phase == CitizenPhase.Travelling && entity.Journey != null) || queuers.ContainsKey(c.Id) || Outdoor(entity))) continue;
                    Position sampled = simulation.PositionOf(entity);
                    double distance = Position.Distance(sampled, focus);
                    if (!(distance <= radius)) continue;
                    candidates.Add(new SelectionCandidate(entity, sampled, tried ? lastAttempt : float.NegativeInfinity, distance, candidates.Count));
                }
                foreach (var waiter in vendorWaiters.Values)
                {
                    if (journeyIndexFallback || simulation.ActiveJourneys.Contains(waiter)
                        || people >= pedestrianLimit || !queuers.TryGetValue(waiter.Id, out var queue)
                        || bindings.ContainsKey(waiter.Id) || ambient.IsReserved(waiter.Id)
                        || !(waiter.NextEventMinute > simulation.View.Minute)) continue;
                    bool tried = attempted.TryGetValue(waiter.Id, out float lastAttempt);
                    if (tried && activeTime - lastAttempt < 2) continue;
                    double distance = Position.Distance(queue.Line.Entrance, focus);
                    if (distance <= radius) candidates.Add(new SelectionCandidate(Entity(waiter), queue.Line.Entrance,
                        tried ? lastAttempt : float.NegativeInfinity, distance, candidates.Count));
                }
                candidates.Sort(SelectionCandidate.ByPriorityOrder);
            }
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalRoster);
            foreach (var candidate in candidates)
            {
                if (people >= pedestrianLimit && cars >= vehicleLimit) break;
                var citizen = candidate.Citizen;
                bool moving = citizen.Phase == CitizenPhase.Travelling && citizen.Journey != null;
                PhysicalJourneySample sample = moving ? simulation.SampleJourney(citizen) : default;
                bool car = moving && sample.Mode == TravelMode.Car && !sample.Stationary;
                QueuePlanEntry? queue = null;
                bool queuer = !moving && queuers.TryGetValue(citizen.Identity.Id, out queue);
                bool person = moving ? sample.Mode == TravelMode.Walk : queuer || Outdoor(citizen);
                if ((!car && !person) || (car ? cars >= vehicleLimit : people >= pedestrianLimit)) continue;
                if (!car && (dressScans >= DressScanLimit || pedestrians.WouldDefer(citizen.Identity)))
                {
                    if (dressScans < DressScanLimit) { dressScans++; pedestrians.NoteDeferred(); }
                    continue;
                }
                if (selectionGate.Spent(UpdateCityClock.OptionalElapsed())
                    || attempts > 0 && (System.Diagnostics.Stopwatch.GetTimestamp() - updateStarted) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= AcquireStopMilliseconds)
                { acquireStops++; break; }
                if (++attempts > 4) break;
                attempted[citizen.Identity.Id] = activeTime;
                PhysicalRoadSample road = default;
                if (FadeRestricted(citizen) && pedestrians.Visible(candidate.Position))
                {
                    attempts--;
                    if (float.IsNegativeInfinity(candidate.LastAttempt)) attempted.Remove(citizen.Identity.Id);
                    else attempted[citizen.Identity.Id] = candidate.LastAttempt;
                    continue;
                }
                fadedUntilHidden.Remove(citizen.Identity.Id);
                if (car && (!simulation.TryGetTrafficPermission(citizen.Identity.Id, out var admission)
                    || !admission.LinkId.HasValue || admission.IsCompleted)) continue;
                if (car && !routes.TryPhysicalRoadSample(citizen, sample, out road))
                    continue;
                if (moving && person && EstimatedRoutes.IsWalk(sample))
                {
                    if (routes.EstimatesUntil == null && simulation.GiveRealWalks(citizen, routes.RealWalk)) attempted.Remove(citizen.Identity.Id);
                    continue;
                }
                var binding = new Binding { Citizen = citizen };
                Position at = candidate.Position;
                bool exitingDoor = false;
                DoorEntrance exitEntrance = default;
                Position exitTarget = candidate.Position;
                if (queuer) { binding.Queue = queue!.Dwell; binding.VendorOpening = queue.VendorOpening; binding.Line = queue.Line; binding.Slot = queue.Slot; at = queue.Line.Entrance; }
                else if (!car && places.TryGetValue(citizen.PlaceId, out var origin)
                    && (moving ? DoorEntry.CanExitFromDoor(origin, sample) : OptionalVisible(citizen) && DoorEntry.IsBuildingPlace(origin))
                    && pedestrians.Visible(candidate.Position))
                {
                    if (spots.TryDoorEntrance(origin, out exitEntrance))
                    {
                        at = exitEntrance.Approach;
                        exitTarget = origin.Position;
                        exitingDoor = true;
                    }
                    else if (spots.Deferred(origin) || spots.SampledThisFrame && spots.UnsampledDoor(origin))
                    {
                        attempts--;
                        if (float.IsNegativeInfinity(candidate.LastAttempt)) attempted.Remove(citizen.Identity.Id);
                        else attempted[citizen.Identity.Id] = candidate.LastAttempt;
                        continue;
                    }
                }
                if (moving) { binding.Journey = citizen.Journey; binding.BodyMinutes = exitingDoor ? 0 : sample.ElapsedMinutes; }
                bool bound = false;
                try
                {
                    if (faultAcquirePercent > 0 && faultDice.Next(100) < faultAcquirePercent)
                    { failedAcquisitions++; Telemetry.FaultedAcquisitions++; continue; }
                    PhysicalAllocation.Charge(GcAllocationSegment.PhysicalSelection);
                    if (car)
                    {
                        bool taken = vehicles.TryAcquire(citizen, road, out var body);
                        PhysicalAllocation.Charge(GcAllocationSegment.PhysicalSpawnVehicle);
                        if (!taken) { failedAcquisitions++; continue; }
                        binding.Car = body;
                    }
                    else
                    {
                        bool taken = pedestrians.TryAcquire(citizen.Identity, at, out var body, donor: donors.Of(citizen));
                        if (!taken && exitingDoor && !pedestrians.LastDeferred)
                        {
                            exitingDoor = false;
                            at = candidate.Position;
                            if (moving) binding.BodyMinutes = sample.ElapsedMinutes;
                            taken = pedestrians.TryAcquire(citizen.Identity, at, out body, donor: donors.Of(citizen));
                        }
                        PhysicalAllocation.Charge(GcAllocationSegment.PhysicalSpawnPedestrian);
                        if (!taken && pedestrians.LastDeferred)
                        {
                            if (float.IsNegativeInfinity(candidate.LastAttempt)) attempted.Remove(citizen.Identity.Id);
                            else attempted[citizen.Identity.Id] = candidate.LastAttempt;
                            continue;
                        }
                        if (!taken) { failedAcquisitions++; continue; }
                        binding.Person = body;
                    }
                    Bind(binding); bound = true; acquired++;
                }
                finally { if (!bound) ReleaseBodies(binding); }
                if (queuer && !binding.Person!.SetPathTarget(binding.Line!.Spots[binding.Slot], NativeTravelPace.WalkingMetresPerSecond))
                { GiveUp(binding); Release(binding); continue; }
                if (exitingDoor && !BeginDoorExit(binding, exitEntrance.Door, exitEntrance.Approach, exitTarget)) { Release(binding); continue; }
                if (!Observe(binding)) { Release(binding); continue; }
                BeginFadeIn(binding);
                if (car) cars++; else people++;
                if (queuer) queued++;
            }
            candidates.Clear();
            var view = simulation.View;
            if (attempted.Count > view.ResidentList.Count + view.VisitorCount + 128)
            {
                liveAttemptIds.Clear();
                var residents = view.ResidentList;
                for (int i = 0; i < residents.Count; i++) liveAttemptIds.Add(residents[i].Id);
                var visitors = view.VisitorRoutineList;
                for (int i = 0; i < visitors.Count; i++) liveAttemptIds.Add(visitors[i].Id);
                staleAttemptIds.Clear();
                foreach (var id in attempted.Keys) if (!liveAttemptIds.Contains(id)) staleAttemptIds.Add(id);
                for (int i = 0; i < staleAttemptIds.Count; i++) attempted.Remove(staleAttemptIds[i]);
                staleAttemptIds.Clear();
                liveAttemptIds.Clear();
            }
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalSelection);
            if (pedestrians.TrimIdle(Time.unscaledTime)) PhysicalAllocation.Charge(GcAllocationSegment.PhysicalRelease);
        }

        private readonly HashSet<string> liveAttemptIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> staleAttemptIds = new List<string>();

        private void HoldPaused()
        {
            foreach (var binding in bindings.Values) binding.Person?.Tick();
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalBindings);
        }

        private void ReleaseCharged(Binding binding)
        {
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalBindings);
            Release(binding);
            PhysicalAllocation.Charge(GcAllocationSegment.PhysicalRelease);
        }

        private void BeginFadeIn(Binding binding)
        {
            bool fades = binding.Person != null ? binding.Person.OnScreen && binding.Person.CanFade
                : binding.Car != null && binding.Car.OnScreen && binding.Car.CanFade;
            if (!fades) return;
            binding.FadeInSince = followClock;
            if (binding.Person != null) binding.Person.SetFade(0); else binding.Car!.SetFade(0);
        }
        private void FadeIn(Binding binding)
        {
            if (float.IsNaN(binding.FadeInSince)) return;
            if (!float.IsNaN(binding.FadeOutSince) || binding.DoorEntry.Phase == DoorEntryPhase.Fading) { binding.FadeInSince = float.NaN; return; }
            float alpha = BodyFade.In(followClock - binding.FadeInSince);
            if (alpha >= 1) binding.FadeInSince = float.NaN;
            if (binding.Person != null) binding.Person.SetFade(alpha); else binding.Car?.SetFade(alpha);
        }

        private const float ParkedRefreshSeconds = 1f, ParkedRetrySeconds = .1f;
        private float nextParked, nextParkedScan;
        internal int ParkedScans { get; private set; }
        private readonly List<ParkedCar> parkedCandidates = new List<ParkedCar>();
        private readonly List<CitizenState> carOwners = new List<CitizenState>();
        private int carOwnerScanned;
        private static bool WithinLoose(Position a, Position b, double radiusSq)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz <= radiusSq;
        }
        private bool ShowParked(Position focus, double radius, int limit)
        {
            ParkedScans++;
            parkedCandidates.Clear(); parkedStates.Clear();
            var residents = simulation.View.ResidentList;
            if (residents.Count < carOwnerScanned) { carOwners.Clear(); carOwnerScanned = 0; }
            for (; carOwnerScanned < residents.Count; carOwnerScanned++)
            {
                var resident = Entity(residents[carOwnerScanned]);
                if (resident.Preferences.OwnsCar) carOwners.Add(resident);
            }
            double loose = radius + 1e-6;
            double looseSq = loose * loose;
            for (int i = 0; i < carOwners.Count; i++)
            {
                var person = carOwners[i];
                var car = person.Car;
                if (car == null) continue;
                bool travelling = person.Phase == CitizenPhase.Travelling && person.Journey != null;
                if (!travelling)
                {
                    if (!WithinLoose(car.ParkedPosition, focus, looseSq)) continue;
                }
                else
                {
                    bool near = WithinLoose(car.ParkedPosition, focus, looseSq);
                    if (!near)
                    {
                        var legs = person.Journey!.Legs;
                        for (int leg = legs.Count - 1; leg >= 0; leg--)
                            if (legs[leg].Mode == TravelMode.Car) { near = WithinLoose(legs[leg].To, focus, looseSq); break; }
                    }
                    if (!near) continue;
                }
                if (bindings.TryGetValue(person.Identity.Id, out var bound) && bound.Car != null) continue;
                double elapsed = travelling ? simulation.SampleJourney(person).ElapsedMinutes : 0;
                if (ParkedCars.TryParked(person, elapsed, out var at) && Position.Distance(at, focus) <= radius)
                {
                    parkedCandidates.Add(new ParkedCar(car.Id, person.Identity.Id, at, 0));
                    parkedStates[car.Id] = car;
                }
            }
            var shown = ParkedCars.Nearest(parkedCandidates, focus, radius, limit, parkedShown);
            bool complete = vehicles.ShowParked(shown, ParkedState);
            parkedCandidates.Clear(); parkedShown.Clear();
            return complete;
        }
        private Func<string, CarState?> ParkedState => parkedState ??= id => parkedStates.TryGetValue(id, out var state) ? state : null;
        private readonly List<ParkedCar> parkedShown = new List<ParkedCar>();
        private readonly Dictionary<string, CarState> parkedStates = new Dictionary<string, CarState>(StringComparer.Ordinal);
        private Func<string, CarState?>? parkedState;

        private bool FadeRestricted(CitizenState citizen)
            => fadedUntilHidden.TryGetValue(citizen.Identity.Id, out var faded) && ReferenceEquals(faded.Citizen, citizen)
            && (faded.ArrivedAt != null
                ? (citizen.Phase == CitizenPhase.AtPlace || citizen.Phase == CitizenPhase.WaitingForOpening) && citizen.PlaceId == faded.ArrivedAt
                : citizen.Phase == CitizenPhase.Travelling && ReferenceEquals(citizen.Journey, faded.Journey)
                    && simulation.ActiveJourneys.Contains(citizen));

        private readonly List<string> staleFades = new List<string>();
        private void PruneFadeRestrictions()
        {
            foreach (var pair in fadedUntilHidden) if (!FadeRestricted(pair.Value.Citizen) || pair.Value.Citizen.Identity.Id != pair.Key) staleFades.Add(pair.Key);
            foreach (var id in staleFades) fadedUntilHidden.Remove(id);
            staleFades.Clear();
        }

        private void CheckJourneyIndex()
        {
            journeyIndexChecks++;
            if (simulation.ActiveJourneyIndexMatchesState() && StatefulCandidatesIndexed()) return;
            journeyIndexMismatches++; journeyIndexFallback = true;
            log.Warn("Active-journey index differs from a full population scan; physical selection uses the full scan for this session.");
        }

        private bool StatefulCandidatesIndexed()
            => StatefulCandidatesIndexed(simulation.View.ResidentList) && StatefulCandidatesIndexed(simulation.View.VisitorRoutineList);

        private bool StatefulCandidatesIndexed(IReadOnlyList<IPersonView> persons)
        {
            var index = simulation.ActiveJourneys;
            for (int i = 0; i < persons.Count; i++)
            {
                var c = persons[i];
                if (!index.Contains(c) && (c.Phase == CitizenPhase.Travelling && Entity(c).Journey != null
                    || c.Phase == CitizenPhase.WaitingForOpening || Outdoor(Entity(c)))) return false;
            }
            return true;
        }

        private readonly struct SelectionCandidate
        {
            public SelectionCandidate(CitizenState citizen, Position position, float lastAttempt, double distance, int rosterIndex)
            { Citizen = citizen; Position = position; LastAttempt = lastAttempt; Distance = distance; RosterIndex = rosterIndex; }
            public CitizenState Citizen { get; }
            public Position Position { get; }
            public float LastAttempt { get; }
            public double Distance { get; }
            public int RosterIndex { get; }
            public static readonly IComparer<SelectionCandidate> ByPriority = new Priority();
            public static readonly Comparison<SelectionCandidate> ByPriorityOrder = ByPriority.Compare;
            private sealed class Priority : IComparer<SelectionCandidate>
            {
                public int Compare(SelectionCandidate a, SelectionCandidate b)
                {
                    int order = a.LastAttempt.CompareTo(b.LastAttempt);
                    if (order == 0) order = a.Distance.CompareTo(b.Distance);
                    if (order == 0) order = StringComparer.Ordinal.Compare(a.Citizen.Identity.Id, b.Citizen.Identity.Id);
                    return order != 0 ? order : a.RosterIndex.CompareTo(b.RosterIndex);
                }
            }
        }
        private readonly List<SelectionCandidate> candidates = new List<SelectionCandidate>();
        private readonly List<IPersonView> nearby = new List<IPersonView>();

        private bool Outdoor(CitizenState c)
            => OptionalVisible(c) && simulation.OptionalStopStatus(c.OptionalStop!) == OptionalStopAvailability.Ready || c.Phase == CitizenPhase.AtPlace && c.Activity == Activity.Leisure && places[c.PlaceId].Id.StartsWith("scene-", StringComparison.Ordinal);

        private void PlanQueues(Position focus, double radius, IReadOnlyList<IPersonView> roster)
        {
            queuers.Clear();
            double now = simulation.View.Minute;
            var planned = plannedQueues;
            foreach (var line in planned.Values) { line.Dwells.Clear(); dwellLists.Push(line.Dwells); }
            planned.Clear();
            for (int index = 0; index < roster.Count; index++)
            {
                var citizen = roster[index];
                if (citizen.Phase != CitizenPhase.WaitingForOpening || !places.TryGetValue(citizen.PlaceId, out var place)
                    || Position.Distance(place.Position, focus) > radius) continue;
                var dwell = QueueDwell(Entity(citizen), place, now);
                if (!dwell.HasValue || !dwell.Value.ActiveAt(now) || GaveUp(dwell.Value)) continue;
                string key = spots.Key(place);
                if (!planned.TryGetValue(key, out var line)) planned.Add(key, line = (place, dwellLists.Count > 0 ? dwellLists.Pop() : new List<Dwell>()));
                line.Dwells.Add(dwell.Value);
            }
            if (planned.Count == 0) return;
            plannedOrder.Clear();
            foreach (var pair in planned) plannedOrder.Add(new PlannedLine(pair.Key, Position.Distance(pair.Value.Place.Position, focus)));
            plannedOrder.Sort(PlannedLine.ByDistanceOrder);
            foreach (var entry in plannedOrder)
            {
                var value = planned[entry.Key];
                if (!TryLine(value.Place, out var found)) continue;
                var inLine = inLineScratch;
                inLine.Clear();
                foreach (var b in bindings.Values)
                    if (b.Line != null && b.Line.Key == found.Key && b.Queue.HasValue && b.Step != QueueStep.Entering && b.Person != null) inLine.Add(b);
                SortBySlot(inLine);
                var occupied = occupiedScratch;
                occupied.Clear();
                AddStanding(found, occupied);
                foreach (var bound in inLine)
                {
                    int? ahead = DwellPlanner.MoveUp(occupied, bound.Slot);
                    if (!ahead.HasValue || !bound.Person!.SetPathTarget(found.Spots[ahead.Value], NativeTravelPace.WalkingMetresPerSecond)) continue;
                    occupied.Remove(bound.Slot); occupied.Add(ahead.Value);
                    bound.Slot = ahead.Value; bound.Step = QueueStep.Approaching; bound.StepWalked = 0;
                }
                var slots = DwellPlanner.AssignQueueSlots(Standing(found), value.Dwells, found.Spots.Count);
                foreach (var dwell in value.Dwells)
                    if (slots.TryGetValue(dwell.CitizenId, out int slot))
                        queuers[dwell.CitizenId] = new QueuePlanEntry { Dwell = dwell, Line = found, Slot = slot };
            }
            inLineScratch.Clear(); plannedOrder.Clear();
        }

        private readonly Stack<List<Dwell>> dwellLists = new Stack<List<Dwell>>();
        private readonly List<PlannedLine> plannedOrder = new List<PlannedLine>();
        private readonly List<Binding> inLineScratch = new List<Binding>();
        private readonly HashSet<int> occupiedScratch = new HashSet<int>(), joinScratch = new HashSet<int>();
        private readonly struct PlannedLine
        {
            public PlannedLine(string key, double distance) { Key = key; Distance = distance; }
            public string Key { get; }
            public double Distance { get; }
            public static readonly IComparer<PlannedLine> ByDistance = new Order();
            public static readonly Comparison<PlannedLine> ByDistanceOrder = ByDistance.Compare;
            private sealed class Order : IComparer<PlannedLine>
            {
                public int Compare(PlannedLine a, PlannedLine b)
                {
                    int order = a.Distance.CompareTo(b.Distance);
                    return order != 0 ? order : StringComparer.Ordinal.Compare(a.Key, b.Key);
                }
            }
        }
        private static void SortBySlot(List<Binding> list)
        {
            for (int i = 1; i < list.Count; i++)
            {
                var item = list[i];
                int j = i - 1;
                while (j >= 0 && list[j].Slot > item.Slot) { list[j + 1] = list[j]; j--; }
                list[j + 1] = item;
            }
        }

        private readonly Dictionary<string, (Place Place, List<Dwell> Dwells)> plannedQueues = new Dictionary<string, (Place Place, List<Dwell> Dwells)>(StringComparer.Ordinal);

        private Dwell? QueueDwell(CitizenState citizen, Place place, double now)
        {
            Dwell? committed = bindings.TryGetValue(citizen.Identity.Id, out var bound)
                && bound.Person != null && bound.Person.Valid && bound.Line != null && bound.Step != QueueStep.Entering
                ? bound.Queue : null;
            return simulation.QueueAtOpening(citizen, place, now, committed);
        }

        private bool GaveUp(Dwell dwell)
        {
            if (!gaveUp.TryGetValue(dwell.CitizenId, out double until)) return false;
            if (until == dwell.EndMinute && simulation.View.Minute < until) return true;
            gaveUp.Remove(dwell.CitizenId);
            return false;
        }

        private void GiveUp(Binding binding)
        {
            if (binding.Queue.HasValue) gaveUp[binding.Citizen.Identity.Id] = binding.Queue.Value.EndMinute;
            if (binding.VendorOpening > 0) vendorGaveUp[binding.Citizen.Identity.Id] = binding.VendorOpening;
            if (gaveUp.Count > 256)
                foreach (var stale in gaveUp.Where(p => p.Value <= simulation.View.Minute).Select(p => p.Key).ToList()) gaveUp.Remove(stale);
        }

        private void AddStanding(DoorQueue line, HashSet<int> into)
        {
            foreach (var b in bindings.Values)
            {
                if ((b.Queue.HasValue || b.VendorOpening > 0) && b.Line != null && b.Line.Key == line.Key && b.Step != QueueStep.Entering)
                    into.Add(b.Slot);
                else if (b.Optional != null && !b.OptionalReturning && (!b.OptionalStandsShort || b.Person != null))
                {
                    Position at = b.OptionalStandsShort ? b.Person!.Position : b.Optional.Position;
                    for (int slot = 0; slot < line.Spots.Count; slot++)
                        if (Position.Distance(line.Spots[slot], at) < 0.65) into.Add(slot);
                }
            }
        }

        private IEnumerable<KeyValuePair<string, int>> Standing(DoorQueue line)
        {
            foreach (var b in bindings.Values)
            {
                if ((b.Queue.HasValue || b.VendorOpening > 0) && b.Line != null && b.Line.Key == line.Key && b.Step != QueueStep.Entering)
                    yield return new KeyValuePair<string, int>(b.Citizen.Identity.Id, b.Slot);
                else if (b.Optional != null && !b.OptionalReturning && (!b.OptionalStandsShort || b.Person != null))
                {
                    Position at = b.OptionalStandsShort ? b.Person!.Position : b.Optional.Position;
                    for (int slot = 0; slot < line.Spots.Count; slot++)
                        if (Position.Distance(line.Spots[slot], at) < 0.65)
                            yield return new KeyValuePair<string, int>(b.Citizen.Identity.Id, slot);
                }
            }
        }

        private bool TryLine(Place place, out DoorQueue line)
        {
            bool found = spots.TryQueue(place, out var queue) && queue != null;
            line = queue!;
            return found;
        }
    }
}
