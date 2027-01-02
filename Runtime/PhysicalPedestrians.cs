using System;
using System.Collections.Generic;
using BigAmbitions.Characters;
using BigAmbitions.Characters.Appearance;
using Extensions;
using Helpers;
using Character;
using UI;
using UI.Load;
using PersistentCity.Core;
using UnityEngine;
using UnityEngine.AI;

namespace PersistentCity.Runtime
{
    internal sealed class PhysicalPedestrians : IDisposable
    {
        private readonly Transform parent;
        private readonly int maximum, ceiling;
        private readonly BodyLeases<ThirdPersonCharacter, PhysicalPedestrianBody> leases =
            new BodyLeases<ThirdPersonCharacter, PhysicalPedestrianBody>(character => new PhysicalPedestrianBody(character));
        private readonly List<ThirdPersonCharacter> all = new List<ThirdPersonCharacter>();
        private readonly DressedBodyPool<ThirdPersonCharacter> idle = new DressedBodyPool<ThirdPersonCharacter>(DressedBodyPool<ThirdPersonCharacter>.StreetSpare);
        private readonly DressBuildBudget budget = new DressBuildBudget(gate: new DressFrameGate(UpdateCityClock.Elapsed));
        public const double TrimSeconds = DressedBodyPool<ThirdPersonCharacter>.TrimEverySeconds, TrimIdleSeconds = DressedBodyPool<ThirdPersonCharacter>.TrimIdleSeconds;
        private double nextTrim;
        public long Trimmed { get; private set; }
        private readonly HashSet<AppearanceSetter> baked = new HashSet<AppearanceSetter>();
        public long AppearanceBuilds { get; private set; }
        public long AppearanceReuses { get; private set; }
        private long deferredBeforeAcquire;
        public long AppearanceDeferred => budget.Deferred + deferredBeforeAcquire;
        public void NoteDeferred() => deferredBeforeAcquire++;
        public bool LastDeferred { get; private set; }
        public string LookDiagnostics => AppearanceBuilds + " built/" + AppearanceReuses + " reused/" + AppearanceDeferred + " deferred/"
            + idle.Count + " idle/" + all.Count + " owned/" + Adopted + " adopted/" + BlendshapeBake.Bakes + " baked/" + BlendshapeBake.ScratchSizes + " bake sizes/"
            + BlendshapeBake.ScratchBytes / 1024 + " KB bake scratch/" + BlendshapeBake.ScratchEvictions + " bake scratch evictions/" + Instantiated + " grown/" + Trimmed + " trimmed/"
            + budget.Gate!.Fitted + " fitted/" + budget.Gate.Waited + " waited/"
            + budget.Gate.EstimateMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms build/"
            + BodyMerge.Fast + " fast merges/" + BodyMerge.Native + " native merges/" + BodyMerge.Failed + " failed merges" + (BodyMerge.Disabled ? "/fast merge off" : "")
            + (BodyMerge.LastError.Length == 0 ? "" : " (" + BodyMerge.LastError + ")")
            + "/fallbacks: " + BodyMerge.Fallbacks + (BodyMerge.LastCollectError.Length == 0 ? "" : " (collect: " + BodyMerge.LastCollectError + ")")
            + "/" + GrowStartMaximum.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms grow start max/"
            + GrowFinishMaximum.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms grow finish max/" + growLog.Report();
        private static readonly GrowTimingLog growLog = new GrowTimingLog();
        private readonly GrowTimer growTimer = new GrowTimer(System.Diagnostics.Stopwatch.Frequency);
        private void BeginGrow(GrowKind kind) => growTimer.Begin(Time.frameCount, kind, System.Diagnostics.Stopwatch.GetTimestamp());
        private void GrowStep(int step) => growTimer.Done(step, System.Diagnostics.Stopwatch.GetTimestamp());
        private void EndGrow()
        {
            var timing = growTimer.End(System.Diagnostics.Stopwatch.GetTimestamp());
            growLog.Record(timing);
            ModFrames.NoteGrow(timing);
        }
        private readonly Dictionary<string, PhysicalPedestrianBody> active = new Dictionary<string, PhysicalPedestrianBody>(StringComparer.Ordinal);
        private bool disposed;

        public PhysicalPedestrians(Transform parent, int maximum)
        {
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            if (maximum < 1 || maximum > 256) throw new ArgumentOutOfRangeException(nameof(maximum));
            this.parent = parent; this.maximum = maximum; ceiling = DressedBodyPool<ThirdPersonCharacter>.Ceiling(maximum);
            BodyMerge.Install();
            AdoptReserve();
            NavigationHook.Attach(this);
        }

        public double Minute { get => idle.Minute; set => idle.Minute = value; }
        public long Adopted { get; private set; }

        private readonly struct Reserved
        {
            public Reserved(ThirdPersonCharacter character, PersonDressing dressing, double wanted, bool baked)
            { Character = character; Dressing = dressing; Wanted = wanted; Baked = baked; }
            public ThirdPersonCharacter Character { get; }
            public PersonDressing Dressing { get; }
            public double Wanted { get; }
            public bool Baked { get; }
        }

        private static readonly List<Reserved> reserve = new List<Reserved>();
        private static Transform? reserveParent;
        internal static int ReserveCount => reserve.Count;

        internal const int LeasedOwner = 0, PooledOwner = 1, ReservedOwner = 2, UnmatchedOwner = 3, OrphanOwner = 4, OwnerKinds = 5;

        private static bool Holds(ThirdPersonCharacter? character, object combiner)
            => !ReferenceEquals(character, null) && !ReferenceEquals(character.appearanceSetter, null) && ReferenceEquals(character.appearanceSetter.meshCombiner, combiner);

        internal static int OwnerOf(PhysicalPedestrians? live, object combiner)
        {
            if (live != null && !live.disposed)
            {
                foreach (var body in live.active.Values) if (Holds(body.Character, combiner)) return LeasedOwner;
                foreach (var character in live.all) if (Holds(character, combiner)) return PooledOwner;
            }
            foreach (var kept in reserve) if (Holds(kept.Character, combiner)) return ReservedOwner;
            return UnmatchedOwner;
        }

        private void AdoptReserve()
        {
            if (!ReferenceEquals(reserveParent, parent) || parent == null) { DestroyReserve(); return; }
            double now = Time.unscaledTimeAsDouble;
            foreach (var kept in reserve)
            {
                var character = kept.Character;
                if (character == null) continue;
                if (all.Count >= ceiling || character.transform.parent != parent) { DestroyCharacter(character); continue; }
                all.Add(character);
                if (kept.Baked && character.appearanceSetter != null) baked.Add(character.appearanceSetter);
                idle.Return(character, kept.Dressing, now, kept.Wanted);
                Adopted++;
            }
            reserve.Clear(); reserveParent = null;
        }

        internal static void DestroyReserve()
        {
            foreach (var kept in reserve) if (kept.Character != null) DestroyCharacter(kept.Character);
            BodyMerge.PruneReleased();
            if (reserve.Count > 0) BlendshapeBake.Clear();
            reserve.Clear(); reserveParent = null;
        }

        private static void DestroyCharacter(ThirdPersonCharacter character)
        {
            BodyMerge.Release(character.appearanceSetter?.meshCombiner);
            NotifyRemoved(character);
            ModUnityWork.Destroy(character.gameObject);
        }

        public Action? BeforeNavigation { get; set; }
        private int navigationFrame = -1;
        private bool gaitFailed;

        internal void BeforeAnimation()
        {
            if (gaitFailed || NativeTravelPace.Paused) return;
            if (navigationFrame != Time.frameCount) { navigationFrame = Time.frameCount; return; }
            try { foreach (var body in active.Values) body.Animate(Time.deltaTime); }
            catch (Exception error)
            {
                gaitFailed = true;
                Debug.LogWarning("[Persistent City] walker gait disabled: " + error.Message);
            }
        }

        private static int DaysPerYear()
        {
            int days = SaveGameManager.Current?.gameVariables.daysPerYear ?? 60;
            return days < 8 ? 60 : days;
        }

        public bool WouldDefer(CitizenIdentity identity) =>
            !disposed && identity != null && identity.AppearanceSeed != 0
            && idle.WouldDefer(new PersonDressing(identity, DaysPerYear()), all.Count, ceiling, budget, Time.frameCount, Time.unscaledTimeAsDouble);

        public bool TryAcquire(CitizenIdentity identity, Position position, out PhysicalPedestrianBody? body, bool immediate = false, IdentityDonor donor = default)
        {
            body = null; LastDeferred = false;
            if (disposed || identity == null || string.IsNullOrEmpty(identity.Id) || identity.AppearanceSeed == 0
                || active.Count >= maximum || active.ContainsKey(identity.Id) || !PhysicalPedestrianBody.Fits(position)) return false;
            var filter = WalkingRoutes.DryFilter;
            if (!NavMesh.SamplePosition(PhysicalPedestrianBody.Vector(position), out NavMeshHit hit, 0.05f, filter)
                || Position.Distance(position, PhysicalPedestrianBody.Point(hit.position)) > 0.05) return false;
            ThirdPersonCharacter? character = null;
            UnityEngine.Random.State dice = UnityEngine.Random.state;
            try
            {
                int daysPerYear = DaysPerYear();
                var dressing = new PersonDressing(identity, daysPerYear);
                var choice = idle.Choose(dressing, all.Count, ceiling, immediate ? null : budget, Time.frameCount, Time.unscaledTimeAsDouble, immediate, out var pooled);
                if (choice == BodyChoice.Full) return false;
                if (choice == BodyChoice.Deferred) { LastDeferred = true; return false; }
                bool dressed = choice == BodyChoice.Hit;
                long buildStarted = dressed ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
                if (choice != BodyChoice.Grow) character = pooled;
                else if (!immediate)
                {
                    PhysicalAllocation.Mark();
                    ThirdPersonCharacter? grown;
                    bool failed;
                    try { grown = Grow(out failed); }
                    finally { PhysicalAllocation.Detail(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnGrow); }
                    if (failed) return false;
                    if (grown != null)
                    {
                        idle.Return(grown, default, Time.unscaledTime);
                        UpdateCityClock.AddBuild((System.Diagnostics.Stopwatch.GetTimestamp() - buildStarted) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                        Instantiated++;
                    }
                    LastDeferred = true; return false;
                }
                else
                {
                    PhysicalAllocation.Mark();
                    try { character = Instantiate(); }
                    finally { PhysicalAllocation.Detail(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnGrow); }
                    if (character == null) return false;
                }
                character.isPlayer = false; character.updatePlayerPos = false;
                character.navmeshAgent.enabled = false;
                character.transform.position = hit.position;
                character.navmeshAgent.agentTypeID = filter.agentTypeID;
                character.navmeshAgent.areaMask = filter.areaMask;
                character.navmeshAgent.autoRepath = false;
                character.navmeshAgent.autoTraverseOffMeshLink = false;
                character.navmeshAgent.updatePosition = true;
                character.navmeshAgent.updateRotation = true;
                character.navmeshAgent.stoppingDistance = 0.02f;
                character.navmeshAgent.avoidancePriority = WalkerCrowdYield.AvoidancePriority(identity.Id);
                character.capsuleCollider.enabled = true;
                if (character.characterRigidbody != null) character.characterRigidbody.isKinematic = true;
                if (!dressed) character.gameObject.name = "PersistentCity " + identity.Id;
                ModUnityWork.Activate(character.gameObject);
                character.navmeshAgent.enabled = true;
                if (!character.navmeshAgent.Warp(hit.position) || !character.navmeshAgent.isOnNavMesh) throw new InvalidOperationException("NPC warp failed");
                character.navmeshAgent.ResetPath(); character.navmeshAgent.isStopped = true;
                character.ResetAnimator();
                var appearance = character.appearanceSetter;
                if (dressed)
                {
                    if (appearance.data?.elements == null || appearance.data.elements.Count == 0) throw new InvalidOperationException("Empty appearance");
                    AppearanceReuses++;
                }
                else
                {
                    Dress(appearance, identity, daysPerYear);
                    double buildMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - buildStarted) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    UpdateCityClock.AddBuild(buildMilliseconds);
                    if (!immediate) budget.Gate!.Observe(buildMilliseconds);
                }
                character.ToggleVisibility(true, includePhysics: false);
                character.OnVisibleChanged(true);
                character.animator.enabled = true;
                if (appearance.lastMergedMeshRenderer != null) appearance.lastMergedMeshRenderer.enabled = true;
                if (character.shadowCaster != null) character.shadowCaster.enabled = true;
                body = leases.Lease(character, identity.Id, dressing, dressed);
                var relay = character.capsuleCollider.gameObject.GetComponent<PhysicalPedestrianCrosswalk>();
                if (relay == null) relay = character.capsuleCollider.gameObject.AddComponent<PhysicalPedestrianCrosswalk>();
                relay.Body = body;
                relay.Show(identity.Id, donor);
                active.Add(identity.Id, body);
                return true;
            }
            catch
            {
                if (character != null) DestroyOwned(character);
                body = null; return false;
            }
            finally { UnityEngine.Random.state = dice; }
        }

        public long Instantiated { get; private set; }

        private static GameObject? prefab;
        private GameObject? staging;

        private AsyncInstantiateOperation<GameObject>? growing;
        public static readonly GcGrowLedger Grows = new GcGrowLedger();
        public bool GrowIntegrating => growing != null && !growing.isDone;

        public bool ObserveGrow()
        {
            if (growing == null || !growing.isDone) return false;
            if (Grows.NoteDone(true)) ModUnityWork.AsyncDone();
            return true;
        }
        public double GrowStartMaximum { get; private set; }
        public double GrowFinishMaximum { get; private set; }
        private bool hierarchySized;
        private static double Since(long started) => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        private bool Staged()
        {
            if (staging == null)
            {
                staging = new GameObject("PersistentCity character staging");
                staging.SetActive(false); staging.transform.SetParent(parent, false);
            }
            if (prefab == null)
            {
                prefab = PrefabHelper.LoadPrefabAssetByName("Characters/HumanDefinitionLow");
                if (prefab == null || prefab.GetComponent<ThirdPersonCharacter>() == null) { prefab = null; return false; }
            }
            return true;
        }

        private ThirdPersonCharacter? Grow(out bool failed)
        {
            failed = false;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (growing == null)
            {
                BeginGrow(GrowKind.AsyncStart);
                try
                {
                    bool staged = Staged();
                    GrowStep(GrowTimer.Staging);
                    if (!staged) { growTimer.Stopped(); failed = true; return null; }
                    growing = ModUnityWork.InstantiateAsync(prefab!, staging!.transform);
                    GrowStep(GrowTimer.Result);
                    growTimer.Outcome(true);
                    Grows.Start();
                    GrowStartMaximum = Math.Max(GrowStartMaximum, Since(started));
                    return null;
                }
                finally { EndGrow(); }
            }
            if (!ObserveGrow()) return null;
            BeginGrow(GrowKind.AsyncFinish);
            try { var finished = Finish(out failed); growTimer.Outcome(!failed); return finished; }
            finally { GrowFinishMaximum = Math.Max(GrowFinishMaximum, Since(started)); EndGrow(); }
        }

        private ThirdPersonCharacter? Finish(out bool failed)
        {
            failed = false;
            var made = growing!.Result;
            growing = null;
            GrowStep(GrowTimer.Result);
            if (made == null || made.Length != 1 || made[0] == null)
            {
                if (made != null) foreach (var extra in made) if (extra != null) ModUnityWork.Destroy(extra);
                failed = true; return null;
            }
            var adopted = Adopt(made[0]);
            failed = adopted == null;
            return adopted;
        }

        private void CancelGrow()
        {
            if (growing == null) return;
            if (!ObserveGrow()) { growing.Cancel(); growing = null; Grows.CancelPending(); return; }
            var pending = growing;
            growing = null;
            var made = pending.Result;
            if (made != null) foreach (var instance in made) if (instance != null) ModUnityWork.Destroy(instance);
        }

        private ThirdPersonCharacter? Instantiate()
        {
            BeginGrow(GrowKind.SyncInstantiate);
            try
            {
                bool staged = Staged();
                GrowStep(GrowTimer.Staging);
                if (!staged) { growTimer.Stopped(); return null; }
                var made = ModUnityWork.Instantiate(prefab!, staging!.transform);
                GrowStep(GrowTimer.Result);
                var adopted = Adopt(made);
                growTimer.Outcome(adopted != null);
                return adopted;
            }
            finally { EndGrow(); }
        }

        private ThirdPersonCharacter? Adopt(GameObject instance)
        {
            var character = instance.GetComponent<ThirdPersonCharacter>();
            if (character == null || character.navmeshAgent == null || character.capsuleCollider == null
                || character.appearanceSetter == null || character.animator == null || character.animator.runtimeAnimatorController == null
                || instance.GetComponentInChildren<Streets.Pedestrians.Pedestrian>(true) != null)
            {
                ModUnityWork.Destroy(instance); return null;
            }
            GrowStep(GrowTimer.Checks);
            character.gameObject.SetActive(false);
            character.isPlayer = false; character.updatePlayerPos = false;
            SizeHierarchy(character.transform);
            character.transform.SetParent(parent, false);
            GrowStep(GrowTimer.Parent);
            all.Add(character);
            if (BlendshapeBake.Adopt(character.appearanceSetter.meshCombiner)) baked.Add(character.appearanceSetter);
            BodyMerge.Own(character.appearanceSetter.meshCombiner);
            GrowStep(GrowTimer.Own);
            return character;
        }

        private void SizeHierarchy(Transform body)
        {
            if (hierarchySized) return;
            hierarchySized = true;
            int wanted = BodyHierarchy.Capacity(parent.hierarchyCount, SubtreeCount(body), Math.Max(0, ceiling - all.Count - 1));
            if (parent.hierarchyCapacity < wanted) parent.hierarchyCapacity = wanted;
        }

        private static int SubtreeCount(Transform body)
        {
            int count = 1;
            for (int i = 0; i < body.childCount; i++) count += SubtreeCount(body.GetChild(i));
            return count;
        }

        internal static void Pick(AppearanceSetter appearance, CitizenIdentity identity, int daysPerYear)
        {
            appearance.data = new CharacterData { name = identity.Name, ageInDays = checked(Mathf.Clamp(identity.Age, 18, 85) * daysPerYear) };
            var look = PersonAppearance.For(identity);
            var gender = identity.Female ? Gender.Female : Gender.Male;
            var skin = SkinColorHelper.GetRandom(identity.AppearanceSeed);
            int empty = (identity.Female ? 4 : 0) + (int)look.Wardrobe;
            if (look.Wardrobe == Wardrobe.Casual || !emptyWardrobe[empty])
            {
                UnityEngine.Random.InitState(look.Seed);
                appearance.RandomizeElements(gender, skin, Tags[(int)look.Wardrobe], look.Seed);
            }
            if (look.Wardrobe != Wardrobe.Casual && (appearance.data.elements == null || appearance.data.elements.Count == 0))
            {
                emptyWardrobe[empty] = true;
                UnityEngine.Random.InitState(look.Seed);
                appearance.RandomizeElements(gender, skin, Tags[(int)Wardrobe.Casual], look.Seed);
            }
            appearance.data.fatness = Mathf.Min(appearance.data.fatness, 0.55f);
        }

        private void Dress(AppearanceSetter appearance, CitizenIdentity identity, int daysPerYear)
        {
            PhysicalAllocation.Charge(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnPedestrian);
            Pick(appearance, identity, daysPerYear);
            if (appearance.data.elements == null || appearance.data.elements.Count == 0) throw new InvalidOperationException("Empty appearance");
            PhysicalAllocation.Detail(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnRandomize);
            PhysicalAllocation.Charge(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnAppearance);
            proof.Capture(appearance.data);
            PhysicalAllocation.Charge(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnCheck);
            appearance.UpdateVisuals();
            var merged = appearance.lastMergedMeshRenderer;
            if (merged == null || appearance.meshCombiner == null || !appearance.meshCombiner.isMeshesCombined()) throw new InvalidOperationException("Appearance meshes unavailable");
            PhysicalAllocation.Mark();
            if (baked.Contains(appearance)) BlendshapeBake.Apply(appearance.meshCombiner, merged);
            PhysicalAllocation.Detail(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnBake);
            PhysicalAllocation.Charge(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnAppearance);
            bool same = proof.Same(appearance.data);
            PhysicalAllocation.Charge(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnCheck);
            if (!same || appearance.GetSelectedMeshRenderers().Count == 0) throw new InvalidOperationException("Appearance meshes unavailable");
            PhysicalAllocation.Charge(PersistentCity.Core.GcAllocationSegment.PhysicalSpawnAppearance);
            AppearanceBuilds++;
        }

        private static readonly AppearanceProof proof = new AppearanceProof();
        private static readonly bool[] emptyWardrobe = new bool[8];
        private static readonly AppearanceTag[][] Tags =
        {
            new[] { AppearanceTag.Casual }, new[] { AppearanceTag.Formal }, new[] { AppearanceTag.Sport }, new[] { AppearanceTag.Party },
        };

        public void Release(PhysicalPedestrianBody body) => Release(body, double.PositiveInfinity);

        public void Release(PhysicalPedestrianBody body, double wantedMinute)
        {
            if (body == null || !active.TryGetValue(body.IdentityId, out var current) || !ReferenceEquals(current, body)) return;
            active.Remove(body.IdentityId);
            ThirdPersonCharacter character = body.Character;
            body.SetFade(1);
            body.Invalidate();
            if (character == null) return;
            var relay = character.capsuleCollider.gameObject.GetComponent<PhysicalPedestrianCrosswalk>();
            if (relay != null) { relay.Body = null; relay.Clear(); }
            character.RemoveHandObject(); character.RemoveHeadObject(); character.RemoveUpperChestObject();
            if (character.navmeshAgent.enabled && character.navmeshAgent.isOnNavMesh)
            { character.navmeshAgent.isStopped = true; character.navmeshAgent.ResetPath(); }
            NotifyRemoved(character);
            character.navmeshAgent.enabled = false; character.capsuleCollider.enabled = false;
            character.gameObject.SetActive(false);
            idle.Return(character, body.Dressing, Time.unscaledTime, wantedMinute);
        }

        public bool TrimIdle(double seconds)
        {
            if (disposed || seconds < nextTrim || UpdateCityClock.BuildMilliseconds > 0 || !idle.TryTrim(seconds, TrimIdleSeconds, out var character)) return false;
            nextTrim = seconds + TrimSeconds;
            DestroyOwned(character);
            Trimmed++;
            return true;
        }

        private static void NotifyRemoved(ThirdPersonCharacter character)
        {
            try { if (character != null && character.capsuleCollider != null) GleyTrafficSystem.Manager.TriggerColliderRemovedEvent(character.capsuleCollider); }
            catch (Exception) { }
        }

        private void DestroyOwned(ThirdPersonCharacter character)
        {
            all.Remove(character); leases.Forget(character);
            if (character != null && character.appearanceSetter != null) { baked.Remove(character.appearanceSetter); BodyMerge.Release(character.appearanceSetter.meshCombiner); }
            if (character != null)
            {
                NotifyRemoved(character);
                ModUnityWork.Destroy(character.gameObject);
            }
        }

        public bool Visible(Position at) => ScreenVisibility.ContainsPoint(at);

        public void Dispose()
        {
            if (disposed) return;
            BeforeNavigation = null; NavigationHook.Detach(this);
            var releasing = new List<PhysicalPedestrianBody>(active.Values);
            foreach (var body in releasing)
            {
                try { Release(body); }
                catch (Exception) { body.Invalidate(); active.Remove(body.IdentityId); }
            }
            disposed = true;
            DestroyReserve();
            for (int i = 0; i < idle.Count; i++)
            {
                var character = idle[i];
                if (character == null || parent == null) continue;
                reserve.Add(new Reserved(character, idle.DressingAt(i), idle.WantedAt(i), character.appearanceSetter != null && baked.Contains(character.appearanceSetter)));
            }
            if (reserve.Count > 0) reserveParent = parent;
            foreach (var character in all)
            {
                if (character == null) continue;
                bool kept = false;
                foreach (var entry in reserve) if (ReferenceEquals(entry.Character, character)) { kept = true; break; }
                if (!kept) DestroyCharacter(character);
            }
            active.Clear(); idle.Clear(); baked.Clear(); leases.Clear(); all.Clear();
            if (reserve.Count == 0) BlendshapeBake.Clear();
            CancelGrow();
            if (staging != null) { ModUnityWork.Destroy(staging); staging = null; }
        }
    }

    internal sealed class PhysicalPedestrianBody : IBodyLease
    {
        private bool valid = true;
        private bool stopped = true;
        private Position placedPosition = new Position(double.NaN, double.NaN, double.NaN);
        private static readonly Collider[] overlapScratch = new Collider[64];
        private static readonly Func<Collider, bool> CrossingAlive = c => c != null && c.enabled && c.gameObject.activeInHierarchy;
        private static readonly Func<CrosswalkToTrafficLightLink, bool> CrossingHasLight = l => l != null && l.redTrafficLight != null;
        private static readonly Func<CrosswalkToTrafficLightLink, bool> CrossingRedForCars = l => l.redTrafficLight.gameObject.activeSelf;
        private readonly CrossingHold<Collider, CrosswalkToTrafficLightLink> crossings = new CrossingHold<Collider, CrosswalkToTrafficLightLink>();
        internal PhysicalPedestrianBody(ThirdPersonCharacter character) { Character = character; valid = false; }
        public void Renew(string identityId, long generation, PersonDressing dressing, bool sameLook)
        {
            IdentityId = identityId; Generation = generation; Dressing = dressing;
            valid = true; stopped = true;
            MarkPlacedCrossings(keepActive: false);
            if (!sameLook) canFade = null;
            gait.Rest(); AllowStartJog = true; ownGait = WalkerClips.Match(Character.animator);
            nativeDoorAnimActive = false; doorPose = default;
            CacheDoorBones();
        }
        public string IdentityId { get; private set; } = "";
        public long Generation { get; private set; }
        internal PersonDressing Dressing { get; set; }
        public ThirdPersonCharacter Character { get; }
        public CapsuleCollider Capsule => Character.capsuleCollider;
        public NavMeshAgent Agent => Character.navmeshAgent;
        public bool Valid => valid && Character != null && Character.gameObject.activeInHierarchy && Agent.enabled && Agent.isOnNavMesh && Position.IsFinite;
        public Position Position => Character == null ? new Position(double.NaN, double.NaN, double.NaN) : Point(Character.transform.position);
        public Position Velocity => Valid ? Point(Agent.velocity) : default;
        public bool SetTarget(Position corner, double metresPerScaledSecond)
        {
            if (!Valid || !Fits(corner) || !PersistentCity.Core.Position.Finite(metresPerScaledSecond) || metresPerScaledSecond <= 0 || metresPerScaledSecond > 12) return false;
            var path = SharedPath;
            if (!Agent.CalculatePath(Vector(corner), path) || path.status != NavMeshPathStatus.PathComplete) return false;
            int count = Corners(path);
            if (count < 1 || PersistentCity.Core.Position.Distance(Point(corners[count - 1]), corner) > 0.05) return false;
            for (int i = 1; i + 1 < count; i++)
                if (DistanceToSegment(corners[i], Character.transform.position, Vector(corner)) > 0.15f) return false;
            Agent.speed = (float)metresPerScaledSecond;
            if (!Agent.SetPath(path)) return false;
            stopped = false; Tick(); return true;
        }
        public bool SetPathTarget(Position target, double metresPerScaledSecond, double endpointTolerance = 0.3)
        {
            if (!Valid || !Fits(target) || !PersistentCity.Core.Position.Finite(metresPerScaledSecond) || metresPerScaledSecond <= 0 || metresPerScaledSecond > 12) return false;
            var path = SharedPath;
            if (!Agent.CalculatePath(Vector(target), path) || path.status != NavMeshPathStatus.PathComplete) return false;
            int count = Corners(path);
            if (count < 1 || PersistentCity.Core.Position.Distance(Point(corners[count - 1]), target) > endpointTolerance) return false;
            Agent.speed = (float)metresPerScaledSecond;
            if (!Agent.SetPath(path)) return false;
            stopped = false; Tick(); return true;
        }
        private static NavMeshPath? sharedPath;
        private static NavMeshPath SharedPath => sharedPath ??= new NavMeshPath();
        private static Vector3[] corners = new Vector3[32];
        private static int Corners(NavMeshPath path)
        {
            int count = path.GetCornersNonAlloc(corners);
            while (count == corners.Length)
            {
                corners = new Vector3[corners.Length * 2];
                count = path.GetCornersNonAlloc(corners);
            }
            return count;
        }
        public void Stop(bool stop) { stopped = stop; Tick(); }
        private readonly WalkerGait gait = new WalkerGait();
        private bool ownGait;
        public bool AllowStartJog { get; set; } = true;
        public bool Jogging => gait.Jogging;
        internal void Animate(float seconds)
        {
            if (!ownGait || !Valid || seconds <= 0) return;
            gait.Advance(Character.CurrentVelocity, seconds, AllowStartJog);
            if (Character.CurrentVelocity <= WalkerGait.MovingMetresPerSecond) return;
            Character.animator.SetFloat(WalkerClips.Forward, (float)gait.Blend);
            Character.animator.SetFloat(WalkerClips.MotionTime, (float)gait.MotionTime);
        }
        public bool HasPath => Valid && Agent.hasPath && !Agent.isPathStale;
        public bool HeldAtCrossing => crossings.Held;
        public bool OnCrosswalk => Valid && crossings.Active;
        public void Pace(double metresPerScaledSecond)
        {
            if (!Valid) return;
            if (!(metresPerScaledSecond > 0) || metresPerScaledSecond > 12) { stopped = true; Agent.velocity = Vector3.zero; Tick(); return; }
            Agent.speed = (float)metresPerScaledSecond;
            Vector3 velocity = Agent.velocity;
            if (velocity.sqrMagnitude > Agent.speed * Agent.speed) Agent.velocity = velocity.normalized * Agent.speed;
            stopped = false; Tick();
        }
        public bool CanFade => canFade ??= ProbeFade();
        private bool? canFade;
        private bool ProbeFade()
        {
            if (Character == null) return false;
            Character.GetComponentsInChildren(true, probe);
            bool any = false;
            foreach (var renderer in probe)
            {
                if (renderer == null) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null || material.shader == null) { probe.Clear(); return false; }
                    var facts = new MaterialFadeFacts(material.shader.name, material.renderQueue,
                        material.HasProperty(BaseColorId), material.HasProperty(ColorId),
                        material.HasProperty(SrcBlendId) ? material.GetFloat(SrcBlendId) : (float?)null,
                        material.HasProperty(DstBlendId) ? material.GetFloat(DstBlendId) : (float?)null,
                        material.HasProperty(SurfaceId) ? material.GetFloat(SurfaceId) : (float?)null,
                        material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"), material.IsKeywordEnabled("_ALPHABLEND_ON"),
                        material.IsKeywordEnabled("_ALPHATEST_ON"));
                    if (!WalkerFollow.MaterialCanFade(facts)) { probe.Clear(); return false; }
                    any = true;
                }
            }
            probe.Clear();
            return any;
        }
        private static readonly int SrcBlendId = Shader.PropertyToID("_SrcBlend"), DstBlendId = Shader.PropertyToID("_DstBlend"),
            SurfaceId = Shader.PropertyToID("_Surface");
        public void SetFade(float alpha)
        {
            if (Character == null) return;
            alpha = Mathf.Clamp01(alpha);
            if (alpha >= 1)
            {
                foreach (var renderer in faded) if (renderer != null) renderer.SetPropertyBlock(null);
                faded.Clear(); originals.Clear(); return;
            }
            block ??= new MaterialPropertyBlock();
            if (faded.Count == 0)
            {
                Character.GetComponentsInChildren(true, faded);
                foreach (var renderer in faded)
                {
                    var material = renderer != null ? renderer.sharedMaterial : null;
                    int id = material != null && material.HasProperty(BaseColorId) ? BaseColorId : ColorId;
                    Color colour = material != null && material.HasProperty(id) ? material.GetColor(id) : Color.white;
                    if (renderer != null)
                    {
                        renderer.GetPropertyBlock(block);
                        if (block.HasColor(id)) colour = block.GetColor(id);
                    }
                    originals.Add((id, colour));
                }
            }
            for (int i = 0; i < faded.Count; i++)
            {
                var renderer = faded[i];
                if (renderer == null) continue;
                var (id, colour) = originals[i];
                colour.a *= alpha;
                renderer.GetPropertyBlock(block);
                block.SetColor(id, colour);
                renderer.SetPropertyBlock(block);
            }
        }
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor"), ColorId = Shader.PropertyToID("_Color");
        private readonly List<Renderer> faded = new List<Renderer>(), probe = new List<Renderer>();
        private readonly List<(int Id, Color Colour)> originals = new List<(int, Color)>();
        private MaterialPropertyBlock? block;
        public bool TryProjectPose(Position pose, out Position projected)
        {
            projected = pose;
            if (!Valid || !Fits(pose) || !NavMesh.SamplePosition(Vector(pose), out NavMeshHit hit, 0.5f, WalkingRoutes.DryFilter)) return false;
            projected = Point(hit.position);
            return projected.IsFinite;
        }
        public bool Warp(Position target)
        {
            if (!Valid || !Fits(target)) return false;
            if (!NavMesh.SamplePosition(Vector(target), out NavMeshHit hit, 0.5f, WalkingRoutes.DryFilter)) return false;
            if (!Agent.Warp(hit.position) || !Agent.isOnNavMesh) return false;
            MarkPlacedCrossings(keepActive: true);
            Agent.ResetPath(); stopped = true; Tick();
            return Valid;
        }
        public bool OnScreen
        {
            get
            {
                if (!Valid) return false;
                Renderer? renderer = Character.appearanceSetter != null ? Character.appearanceSetter.lastMergedMeshRenderer : null;
                if (renderer == null) renderer = Character.GetComponentInChildren<Renderer>();
                return ScreenVisibility.Contains(renderer);
            }
        }
        public void Face(Position target)
        {
            if (!Valid || !Fits(target)) return;
            Vector3 direction = Vector(target) - Character.transform.position; direction.y = 0;
            if (direction.sqrMagnitude > 0.0001f) Character.transform.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
        }
        private static bool Contains(Collider other, Vector3 point)
            => (other is BoxCollider || other is SphereCollider || other is CapsuleCollider || other is MeshCollider mesh && mesh.convex)
                ? (other.ClosestPoint(point) - point).sqrMagnitude <= 1e-6f : other.bounds.Contains(point);

        private void MarkPlacedCrossings(bool keepActive)
        {
            crossings.BeginPlacement(keepActive);
            placedPosition = Position;
            if (Character == null) return;
            Vector3 probe = Character.transform.position + Vector3.up * 0.5f;
            int hits = Physics.OverlapSphereNonAlloc(probe, 0.01f, overlapScratch, ~0, QueryTriggerInteraction.Collide);
            if (hits < overlapScratch.Length)
            {
                for (int i = 0; i < hits; i++)
                {
                    var other = overlapScratch[i];
                    overlapScratch[i] = null!;
                    if (other != null && other.CompareTag("Crosswalk") && Contains(other, probe)) crossings.NotePlaced(other);
                }
            }
            else
            {
                Array.Clear(overlapScratch, 0, overlapScratch.Length);
                foreach (var other in Physics.OverlapSphere(probe, 0.01f, ~0, QueryTriggerInteraction.Collide))
                    if (other != null && other.CompareTag("Crosswalk") && Contains(other, probe)) crossings.NotePlaced(other);
            }
            crossings.EndPlacement();
        }
        public void FaceToward(Position target, float deltaSeconds)
        {
            if (!Valid || !Fits(target) || !PersistentCity.Core.Position.Finite(deltaSeconds) || !(deltaSeconds > 0)) return;
            Vector3 direction = Vector(target) - Character.transform.position; direction.y = 0;
            if (direction.sqrMagnitude <= 0.0001f) return;
            Quaternion wanted = Quaternion.LookRotation(direction.normalized, Vector3.up);
            Character.transform.rotation = Quaternion.RotateTowards(Character.transform.rotation, wanted, 540f * deltaSeconds);
        }
        private Transform? rightUpperArm, rightLowerArm, spine;
        private bool nativeDoorAnimActive;
        private DoorOpenPose doorPose;
        private void CacheDoorBones()
        {
            rightUpperArm = rightLowerArm = spine = null;
            var animator = Character != null ? Character.animator : null;
            if (animator == null || !animator.isHuman) return;
            rightUpperArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            rightLowerArm = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            spine = animator.GetBoneTransform(HumanBodyBones.Spine);
        }
        public void BeginDoorOpen()
        {
            if (!Valid) return;
            if (WalkerClips.TryDoorTrigger(Character.animator, out int hash, out bool isBool))
            {
                if (isBool) Character.animator.SetBool(hash, true);
                else Character.animator.SetTrigger(hash);
                nativeDoorAnimActive = true;
            }
            else nativeDoorAnimActive = false;
        }
        public void EndDoorOpen()
        {
            if (nativeDoorAnimActive && Character != null && Character.animator != null && Character.animator.isActiveAndEnabled
                && WalkerClips.TryDoorTrigger(Character.animator, out int hash, out bool isBool))
            {
                if (isBool) Character.animator.SetBool(hash, false);
                else Character.animator.ResetTrigger(hash);
            }
            nativeDoorAnimActive = false;
            doorPose = default;
        }
        public void SetDoorPose(DoorOpenPose pose) { doorPose = pose; }
        internal void ApplyDoorPose()
        {
            if (nativeDoorAnimActive || !doorPose.Active || !Valid || !(Time.deltaTime > 0)
                || Character.animator == null || !Character.animator.isActiveAndEnabled || !(Character.animator.speed > 0)) return;
            Transform root = Character.transform;
            Vector3 right = root.right, up = root.up;
            if (spine != null && doorPose.SpineLeanDegrees != 0)
                spine.Rotate(right, (float)doorPose.SpineLeanDegrees, Space.World);
            if (rightUpperArm != null)
            {
                if (doorPose.ArmPitchDegrees != 0)
                    rightUpperArm.Rotate(right, -(float)doorPose.ArmPitchDegrees, Space.World);
                if (doorPose.ArmInwardDegrees != 0)
                    rightUpperArm.Rotate(up, -(float)doorPose.ArmInwardDegrees, Space.World);
            }
            if (rightLowerArm != null && doorPose.ForearmBendDegrees != 0)
                rightLowerArm.Rotate(right, -(float)doorPose.ForearmBendDegrees, Space.World);
        }
        public void Tick()
        {
            if (!Valid) return;
            if (crossings.HasPlaced && (!placedPosition.IsFinite || PersistentCity.Core.Position.Distance(Position, placedPosition) > 0.15))
                crossings.ClearPlaced();
            bool redForPedestrian = crossings.Evaluate(CrossingAlive, CrossingHasLight, CrossingRedForCars);
            bool pause = LoadScene.isLoading || (BuildingManager.IsInsideBuilding && !NativeInteriorCityView.Active)
                || NativeTravelPace.Paused;
            Agent.isStopped = stopped || redForPedestrian || pause;
        }
        internal void Enter(Collider other)
        {
            if (!valid || other == null || !other.CompareTag("Crosswalk")) return;
            crossings.Enter(other, other.GetComponent<CrosswalkToTrafficLightLink>());
            Tick();
        }
        internal void Exit(Collider other)
        {
            if (other != null && crossings.Exit(other)) Tick();
        }
        public void Invalidate()
        {
<<<<<<< HEAD
            valid = false; stopped = true; placedPosition = new Position(double.NaN, double.NaN, double.NaN); crossings.Clear();
=======
            valid = false; stopped = true; crossings.Clear(); departedCrossings.Clear();
            nativeDoorAnimActive = false; doorPose = default;
>>>>>>> 97473c0 (Walk residents to building doors and play door-opening animation on entry and exit)
        }
        internal static bool Fits(Position p) => p.IsFinite && Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue && Math.Abs(p.Z) <= float.MaxValue;
        internal static Vector3 Vector(Position p) => new Vector3((float)p.X, (float)p.Y, (float)p.Z);
        internal static Position Point(Vector3 p) => new Position(p.x, p.y, p.z);
        private static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
        { Vector3 d = b-a; float t = d.sqrMagnitude > 0 ? Mathf.Clamp01(Vector3.Dot(p-a,d)/d.sqrMagnitude) : 0; return Vector3.Distance(p,a+d*t); }
    }

    internal static class WalkerClips
    {
        internal static readonly int Forward = Animator.StringToHash("Forward"), MotionTime = Animator.StringToHash("MotionTime");
        private static readonly string[] DoorTriggerNames = { "OpenDoor", "DoorOpen", "UseDoor" };
        private static RuntimeAnimatorController? seen;
        private static bool matches;
        private static int doorTriggerHash;
        private static bool doorTriggerIsBool;

        internal static bool Match(Animator animator)
        {
            var controller = animator.runtimeAnimatorController;
            if (ReferenceEquals(controller, seen)) return matches;
            seen = controller;
            bool motionTime = false, walk = false, jog = false;
            doorTriggerHash = 0; doorTriggerIsBool = false;
            int doorPriority = int.MaxValue;
            foreach (var parameter in animator.parameters)
            {
                motionTime |= parameter.nameHash == MotionTime;
                if (parameter.type == AnimatorControllerParameterType.Trigger || parameter.type == AnimatorControllerParameterType.Bool)
                {
                    for (int i = 0; i < DoorTriggerNames.Length && i < doorPriority; i++)
                        if (string.Equals(parameter.name, DoorTriggerNames[i], StringComparison.OrdinalIgnoreCase))
                        {
                            doorPriority = i;
                            doorTriggerHash = parameter.nameHash;
                            doorTriggerIsBool = parameter.type == AnimatorControllerParameterType.Bool;
                            break;
                        }
                }
            }
            foreach (var clip in controller.animationClips)
            {
                walk |= clip.name == "WalkingFast" && Math.Abs(clip.length - WalkerGait.WalkClipSeconds) < 0.02;
                jog |= clip.name == "Jog" && Math.Abs(clip.length - WalkerGait.JogClipSeconds) < 0.02;
            }
            matches = motionTime && walk && jog;
            Debug.Log("[Persistent City] walker gait: " + (matches ? "own walk and jog timing" : "game timing, unknown clips") + " on " + controller.name + ".");
            return matches;
        }

        internal static bool TryDoorTrigger(Animator animator, out int hash, out bool isBool)
        {
            hash = 0; isBool = false;
            if (animator == null || animator.runtimeAnimatorController == null) return false;
            if (!ReferenceEquals(animator.runtimeAnimatorController, seen)) Match(animator);
            hash = doorTriggerHash;
            isBool = doorTriggerIsBool;
            return hash != 0;
        }
    }

    internal static class ScreenVisibility
    {
        private static readonly Plane[] planes = new Plane[6];
        private static int frame = -1;
        private static Camera? camera;
        internal static bool Contains(Renderer? renderer)
        {
            if (frame != Time.frameCount)
            {
                frame = Time.frameCount;
                camera = Camera.main;
                if (camera != null) GeometryUtility.CalculateFrustumPlanes(camera, planes);
            }
            if (camera == null || renderer == null) return true;
            return renderer.enabled && renderer.isVisible && GeometryUtility.TestPlanesAABB(planes, renderer.bounds);
        }
        internal static bool ContainsPoint(Position at)
        {
            Contains(null);
            if (camera == null || !PhysicalPedestrianBody.Fits(at)) return true;
            var centre = PhysicalPedestrianBody.Vector(at) + Vector3.up * 0.9f;
            return GeometryUtility.TestPlanesAABB(planes, new Bounds(centre, new Vector3(0.8f, 1.8f, 0.8f)));
        }
    }

    internal static class NavigationHook
    {
        private struct PersistentCityWalkerBound { }
        private static PhysicalPedestrians? owner;
        private static bool installed;

        internal static void Attach(PhysicalPedestrians pool)
        {
            owner = pool;
            if (installed) return;
            var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
            int inserted = 0;
            loop = Insert(loop, ref inserted);
            if (inserted == 0) { Debug.LogWarning("[Persistent City] navigation update not found; walkers are bounded in Update only."); return; }
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(loop);
            installed = true;
        }

        internal static void Detach(PhysicalPedestrians pool)
        {
            if (ReferenceEquals(owner, pool)) owner = null;
        }

        private static void Run()
        {
            var pool = owner;
            if (pool == null) return;
            try { pool.BeforeNavigation?.Invoke(); }
            catch (Exception error)
            {
                pool.BeforeNavigation = null;
                Debug.LogWarning("[Persistent City] walker navigation bound disabled: " + error.Message);
            }
            pool.BeforeAnimation();
        }

        private static UnityEngine.LowLevel.PlayerLoopSystem Insert(UnityEngine.LowLevel.PlayerLoopSystem system, ref int inserted)
        {
            if (system.subSystemList == null) return system;
            var list = new List<UnityEngine.LowLevel.PlayerLoopSystem>(system.subSystemList.Length + 1);
            foreach (var child in system.subSystemList)
            {
                if (child.type == typeof(UnityEngine.PlayerLoop.PreUpdate.AIUpdate) || child.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate.AIUpdatePostScript))
                {
                    list.Add(new UnityEngine.LowLevel.PlayerLoopSystem { type = typeof(PersistentCityWalkerBound), updateDelegate = Run });
                    inserted++;
                }
                list.Add(Insert(child, ref inserted));
            }
            system.subSystemList = list.ToArray();
            return system;
        }
    }

    internal sealed class PhysicalPedestrianCrosswalk : MonoBehaviour
    {
        internal PhysicalPedestrianBody? Body;
        public string ResidentId = "";
        public string DonorId = "";
        public string SurnameDonorId = "";
        public string PersonaDonorId = "";
        public string DonorKind = "";
        public int IdentityPolicyVersion;

        internal void Show(string residentId, in IdentityDonor donor)
        {
            ResidentId = residentId; DonorId = donor.AppearanceId; SurnameDonorId = donor.SurnameId; PersonaDonorId = donor.PersonaId;
            DonorKind = DonorKinds.Name(donor.Kind); IdentityPolicyVersion = donor.PolicyVersion;
        }

        internal void Clear()
        {
            ResidentId = ""; DonorId = ""; SurnameDonorId = ""; PersonaDonorId = ""; DonorKind = ""; IdentityPolicyVersion = 0;
        }
        private void OnTriggerEnter(Collider other) { Body?.Enter(other); }
        private void OnTriggerExit(Collider other) { Body?.Exit(other); }
    }
}
