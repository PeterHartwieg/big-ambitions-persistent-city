using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Entities;
using Buildings;
using BigAmbitions.DayNightCycle;
using PersistentCity.Core;
using PlayerActivity;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace PersistentCity.Runtime
{
    internal sealed class OptionalStopEnvironment : IOptionalStopEnvironment
    {
        private readonly DwellSpots doors;
        private readonly AudienceGeometryCache audiences = new AudienceGeometryCache();
        private readonly Dictionary<string, CityBuildingController?> buildings = new Dictionary<string, CityBuildingController?>(StringComparer.Ordinal);
        private readonly Dictionary<string, OptionalStopSpot> validatedSpots = new Dictionary<string, OptionalStopSpot>(StringComparer.Ordinal);
        private const float NavMeshCacheSeconds = 1f;
        private readonly Dictionary<string, (Position At, float ExpiresAt)> navMeshCache = new Dictionary<string, (Position, float)>(StringComparer.Ordinal);
        private readonly Dictionary<string, OptionalStopSpot[]> cached = new Dictionary<string, OptionalStopSpot[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, Transform> targets = new Dictionary<string, Transform>(StringComparer.Ordinal);
        private readonly Dictionary<string, Place> places;
        private readonly StaticSceneMemory frontageActivity = new StaticSceneMemory();
        private readonly StaticSceneMemory parkActivity = new StaticSceneMemory();
        private readonly PerformerSites performers = new PerformerSites();
        public int ValidatedSceneObjects => frontageActivity.Count + parkActivity.Count;
        public int PerformerSiteCount => performers.Count;
        public int PerformerSitePlaces => performers.CachedPlaces;
        public OptionalStopEnvironment(IEnumerable<Place> places, DwellSpots doors)
        {
            this.places = places.ToDictionary(p => p.Id, StringComparer.Ordinal); this.doors = doors;
            PublishFrontages(this.places.Values);
        }
        public bool Raining => RainHelper.isRaining;
        private bool rebindDue;
        private readonly List<Place> unresolved = new List<Place>();
        private readonly SceneScanSchedule scans = new SceneScanSchedule();
        public long MaintainScans { get; private set; }
        public void Maintain()
        {
            try
            {
                ObserveScenes();
                long scanStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                if (rebindDue || unresolved.Count > 0)
                {
                    MaintainScans++;
                    bool full = rebindDue;
                    if (rebindDue) { rebindDue = false; PublishFrontages(places.Values, rebind: true); }
                    else PublishFrontages(unresolved);
                    unresolved.Clear();
                    NoteScan(full ? "frontage-rebind" : "frontage-unresolved", scanStarted);
                    return;
                }
                switch (scans.Next)
                {
                    case SceneScan.Parks:
                        MaintainScans++; ParkTriggerScans++;
                        parkTriggers = UnityEngine.Object.FindObjectsOfType<LocationHappinessTrigger>(true);
                        scans.Completed(SceneScan.Parks); parkWarmup.Reset();
                        NoteScan("parks", scanStarted);
                        return;
                    case SceneScan.Performers:
                        MaintainScans++; ScanPerformers(); scans.Completed(SceneScan.Performers);
                        audienceCandidates = null; audienceWarmup.Reset();
                        NoteScan("performers", scanStarted);
                        return;
                }
                int frame = Time.frameCount;
                WarmDoorIndex(frame);
                parkWarmup.Run(geometryBudget, frame, parkTargets ??= new ParkWarmTargets(this));
                audienceWarmup.Run(geometryBudget, frame, audienceTargets ??= new AudienceWarmTargets(this));
            }
            catch (Exception) { }
        }
        public double MaximumScanMilliseconds { get; private set; }
        public string SlowestScan { get; private set; } = "none";
        private void NoteScan(string kind, long started)
        {
            double elapsed = MillisecondsSince(started);
            if (elapsed <= MaximumScanMilliseconds) return;
            MaximumScanMilliseconds = elapsed; SlowestScan = kind;
        }
        private bool doorIndexWarm;
        private void WarmDoorIndex(int frame)
        {
            if (doorIndexWarm) return;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!geometryBudget.TryDeadline(frame, started, out long deadline)) return;
            try { doorIndexWarm = doors.WarmIndex(deadline); }
            finally { geometryBudget.Spend(MillisecondsSince(started)); }
        }
        private int observedFrame = -1;
        private readonly List<int> observedScenes = new List<int>();
        private void ObserveScenes()
        {
            int frame = Time.frameCount;
            if (frame == observedFrame) return;
            observedFrame = frame;
            if (!SameScenes(observedScenes)) { scans.SceneSetChanged(); navMeshCache.Clear(); }
        }
        private bool ScanDue(DwellKind kind) => kind == DwellKind.Audience || kind == DwellKind.Resting ? scans.Due(kind) : rebindDue;
        public long SeamCalls { get; private set; }
        public double SeamMilliseconds { get; private set; }
        public double MaximumSeamMilliseconds { get; private set; }
        public long ParkTriggerScans { get; private set; }
        public OptionalStopUnitSeams UnitSeams { get; } = new OptionalStopUnitSeams();
        public void ResetSeamDiagnostics()
        {
            SeamCalls = ParkTriggerScans = 0; SeamMilliseconds = MaximumSeamMilliseconds = 0; MaximumScanMilliseconds = 0; SlowestScan = "none";
            DoorSamples = ParkBuilds = AudienceBuilds = 0; MaximumDoorMilliseconds = MaximumParkMilliseconds = MaximumAudienceMilliseconds = 0;
            parkWarmup.ResetDiagnostics(); audienceWarmup.ResetDiagnostics(); doors.ResetDiagnostics();
            deferralsSeen = geometryBudget.Deferrals;
        }
        public long DoorSamples { get; private set; }
        public long ParkBuilds { get; private set; }
        public long AudienceBuilds { get; private set; }
        public double MaximumDoorMilliseconds { get; private set; }
        public DwellSpots Doors => doors;
        public double MaximumParkMilliseconds { get; private set; }
        public double MaximumAudienceMilliseconds { get; private set; }
        public GeometryWarmup ParkWarmup => parkWarmup;
        public GeometryWarmup AudienceWarmup => audienceWarmup;
        private long deferralsSeen;
        public long GeometryDeferrals => geometryBudget.Deferrals - deferralsSeen;
        private readonly GeometryFrameBudget geometryBudget = new GeometryFrameBudget();
        private readonly GeometryWarmup parkWarmup = new GeometryWarmup(), audienceWarmup = new GeometryWarmup();
        private ParkWarmTargets? parkTargets;
        private AudienceWarmTargets? audienceTargets;
        private static double MillisecondsSince(long started) => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        private int seamDepth;
        private long BeginSeam() { seamDepth++; return System.Diagnostics.Stopwatch.GetTimestamp(); }
        private void RecordSeam(long started)
        {
            if (--seamDepth != 0) return;
            double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            SeamCalls++; SeamMilliseconds += elapsed;
            if (elapsed > MaximumSeamMilliseconds) MaximumSeamMilliseconds = elapsed;
            UnitSeams.Seam(elapsed);
        }
        public IReadOnlyList<OptionalStopSpot> Spots(Place place, DwellKind kind)
        {
            long started = BeginSeam();
            try
            {
                ObserveScenes();
                var result = ReadSpots(place, kind);
                foreach (var spot in result) validatedSpots[spot.Id] = spot;
                return result;
            }
            catch (Exception) { return Array.Empty<OptionalStopSpot>(); }
            finally { RecordSeam(started); }
        }
        private IReadOnlyList<OptionalStopSpot> ReadSpots(Place place, DwellKind kind)
        {
            if (kind == DwellKind.Audience) return Audience(place);
            string key = SpotKey(place, kind);
            if (kind == DwellKind.Resting)
                return cached.TryGetValue(key, out var park) ? park : ParkEdge(place, key);
            if (!NativeDoorPresent(place, kind) || !TryDoorQueue(place, out var line) || line == null)
                return Array.Empty<OptionalStopSpot>();
            if (cached.TryGetValue(key, out var known)) return known;
            var result = line.Spots.Select((p, index) => new OptionalStopSpot { Id = key + ":" + index,
                TargetId = place.Id, Position = p, Facing = kind == DwellKind.WindowShopping ? line.Door
                    : new Position(2 * p.X - line.Door.X, p.Y, 2 * p.Z - line.Door.Z) }).ToArray();
            cached[key] = result; return result;
        }
        private bool TryDoorQueue(Place place, out DoorQueue? line)
        {
            bool before = doors.SampledThisFrame;
            long pending = doors.PendingRequests;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool found = doors.TryQueue(place, out line);
            if (!before && doors.SampledThisFrame && doors.PendingRequests == pending)
            {
                DoorSamples++;
                MaximumDoorMilliseconds = Math.Max(MaximumDoorMilliseconds, MillisecondsSince(started));
            }
            return found;
        }
        private readonly Dictionary<(string, DwellKind), string> spotKeys = new Dictionary<(string, DwellKind), string>();
        private string SpotKey(Place place, DwellKind kind)
        {
            if (spotKeys.TryGetValue((place.Id, kind), out var key)) return key;
            key = place.Id + ":" + kind;
            spotKeys.Add((place.Id, kind), key);
            return key;
        }
        private bool NativeDoorPresent(Place place, DwellKind kind)
        {
            if (!CanHostFrontage(place)) return false;
            bool known = buildings.TryGetValue(place.Id, out var found);
            if (rebindDue) return false;
            if (known && !ReferenceEquals(found, null) && found == null) { rebindDue = true; return false; }
            if (!known)
            {
                places[place.Id] = place;
                if (!unresolved.Contains(place)) unresolved.Add(place);
                return false;
            }
            return found != null && GamePlaces.BuildingAccessible(found)
                && found.buildingRegistration != null && found.buildingRegistration.HasEstablishedBusiness
                && !found.buildingRegistration.temporarilyClosed
                && (kind != DwellKind.ChatOutsideVenue || found.buildingRegistration.businessTypeName == "ba:businesstype_nightclub")
                && frontageActivity.Admit(place.Id, found.gameObject.activeInHierarchy, false);
        }
        private void InvalidateFrontage(Place place, DwellKind kind)
        {
            string key = SpotKey(place, kind);
            if (cached.TryGetValue(key, out var old)) foreach (var spot in old) { validatedSpots.Remove(spot.Id); navMeshCache.Remove(spot.Id); }
            cached.Remove(key);
        }
        private readonly struct Frontage
        {
            public Frontage(CityBuildingController controller, string? address, Position entrance, bool hasEntrance)
            { Controller = controller; Address = address; Entrance = entrance; HasEntrance = hasEntrance; }
            public CityBuildingController Controller { get; }
            public string? Address { get; }
            public Position Entrance { get; }
            public bool HasEntrance { get; }
        }
        public long FrontageRebindCount { get; private set; }
        public double FrontageRebindLastMilliseconds { get; private set; }
        public double FrontageRebindTotalMilliseconds { get; private set; }
        public double FrontageRebindMaximumMilliseconds { get; private set; }
        public long FrontageRebindSpikes30 { get; private set; }
        private static bool CanHostFrontage(Place place) => place.Kind == PlaceKind.Work
            || place.Kind == PlaceKind.Shop || place.Kind == PlaceKind.Leisure;
        private sealed class FrontageImage
        {
            public readonly Dictionary<string, Frontage?> Addresses = new Dictionary<string, Frontage?>(StringComparer.Ordinal);
            public readonly Dictionary<(double X, double Y, double Z), List<Frontage>> Entrances
                = new Dictionary<(double, double, double), List<Frontage>>();
            public static (double X, double Y, double Z) Cell(Position at)
                => (Math.Floor(at.X / 0.1), Math.Floor(at.Y / 0.1), Math.Floor(at.Z / 0.1));
            public void Add(Frontage frontage)
            {
                if (frontage.Address != null)
                {
                    if (!Addresses.TryGetValue(frontage.Address, out var prior)) Addresses.Add(frontage.Address, frontage);
                    else if (!prior.HasValue || !ReferenceEquals(prior.Value.Controller, frontage.Controller)) Addresses[frontage.Address] = null;
                }
                if (!frontage.HasEntrance) return;
                var cell = Cell(frontage.Entrance);
                if (!Entrances.TryGetValue(cell, out var entries)) Entrances.Add(cell, entries = new List<Frontage>(1));
                entries.Add(frontage);
            }
        }
        private void PublishFrontages(IEnumerable<Place> venues, bool rebind = false)
        {
            long started = rebind ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var image = ReadFrontages();
            foreach (var place in venues)
            {
                if (!CanHostFrontage(place)) continue;
                var owner = ResolveFrontage(place, image);
                if (buildings.TryGetValue(place.Id, out var previous) && !ReferenceEquals(previous, owner))
                {
                    doors.Invalidate(place);
                    frontageActivity.Forget(place.Id);
                    InvalidateFrontage(place, DwellKind.Break);
                    InvalidateFrontage(place, DwellKind.WindowShopping);
                    InvalidateFrontage(place, DwellKind.ChatOutsideVenue);
                }
                buildings[place.Id] = owner;
            }
            if (rebind)
            {
                doors.ForgetDoors(); doorIndexWarm = false; navMeshCache.Clear();
                double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                FrontageRebindCount++;
                FrontageRebindLastMilliseconds = elapsed;
                FrontageRebindTotalMilliseconds += elapsed;
                FrontageRebindMaximumMilliseconds = Math.Max(FrontageRebindMaximumMilliseconds, elapsed);
                if (elapsed >= 30) FrontageRebindSpikes30++;
            }
        }
        private static FrontageImage ReadFrontages()
        {
            var image = new FrontageImage();
            var manager = CityManager.Instance;
            if (manager == null || manager.cityBuildingControllers == null) return image;
            foreach (var candidate in manager.cityBuildingControllers)
            {
                if (candidate == null) continue;
                try
                {
                    var registration = candidate.buildingRegistration;
                    string? address = registration == null || string.IsNullOrWhiteSpace(registration.StreetName) ? null
                        : "address:" + Uri.EscapeDataString(registration.StreetName) + ":"
                            + registration.StreetNumber.ToString(CultureInfo.InvariantCulture) + ":";
                    bool hasEntrance = GamePlaces.TryEntrance(candidate, out var entrance) && entrance.IsFinite;
                    image.Add(new Frontage(candidate, address, entrance, hasEntrance));
                }
                catch (Exception)
                {
                    return new FrontageImage();
                }
            }
            return image;
        }
        private static CityBuildingController? ResolveFrontage(Place place, FrontageImage image)
        {
            if (!place.Position.IsFinite) return null;
            bool addressPlace = place.Id.StartsWith("address:", StringComparison.Ordinal);
            string? address = addressPlace ? place.Id.Substring(0, place.Id.LastIndexOf(':') + 1) : null;
            CityBuildingController? owner = null;
            if (addressPlace)
            {
                if (address == null || !image.Addresses.TryGetValue(address, out var registered) || !registered.HasValue
                    || !registered.Value.HasEntrance || Position.Distance(registered.Value.Entrance, place.Position) >= 0.1) return null;
                owner = registered.Value.Controller;
            }
            var cell = FrontageImage.Cell(place.Position);
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (!image.Entrances.TryGetValue((cell.X + x, cell.Y + y, cell.Z + z), out var entries)) continue;
                        foreach (var candidate in entries)
                        {
                            if (Position.Distance(candidate.Entrance, place.Position) >= 0.1) continue;
                            if (candidate.Address == null || addressPlace && candidate.Address != address
                                || owner != null && !ReferenceEquals(owner, candidate.Controller)) return null;
                            owner = candidate.Controller;
                        }
                    }
            return owner;
        }
        private sealed class ParkBuild
        {
            public ParkBuild(LocationHappinessTrigger trigger, Place place, string key, (Collider Collider, Vector3 Outside)[] inputs, ResumableSamples<(Collider Collider, Vector3 Outside)> run)
            { Trigger = trigger; Origin = place.Position; PlaceId = place.Id; Key = key; Inputs = inputs; Run = run; }
            public (Collider Collider, Vector3 Outside)[] Inputs { get; }
            public bool Tainted { get; set; }
            public LocationHappinessTrigger Trigger { get; }
            public Position Origin { get; }
            public string PlaceId { get; }
            public string Key { get; }
            public ResumableSamples<(Collider Collider, Vector3 Outside)> Run { get; }
        }
        private readonly Dictionary<string, ParkBuild> parkBuilds = new Dictionary<string, ParkBuild>(StringComparer.Ordinal);
        private static bool ParkPlace(Place place) => place.Id.StartsWith("scene-park:", StringComparison.Ordinal)
            && place.EvidenceSource.StartsWith("native-park-volume;", StringComparison.Ordinal);
        private IReadOnlyList<OptionalStopSpot> ParkEdge(Place place, string key)
        {
            if (!ParkPlace(place)) return Array.Empty<OptionalStopSpot>();
            if (parkTriggers == null || scans.Due(DwellKind.Resting)) return Array.Empty<OptionalStopSpot>();
            {
                bool destroyed = false;
                foreach (var trigger in parkTriggers)
                {
                    if (trigger == null) { destroyed = true; continue; }
                    if (!OutdoorPlaces.StaticSceneKey(trigger.transform, out string scene) || "scene-park:" + scene != place.Id
                        || !parkActivity.Admit(place.Id, trigger.gameObject.activeInHierarchy, false)) continue;
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var fresh = SetUpPark(trigger, place, key);
                    if (!parkBuilds.TryGetValue(key, out var build) || build.Tainted || !ReferenceEquals(build.Trigger, trigger) || !ReferenceEquals(build.PlaceId, place.Id)
                        || !build.Origin.Equals(place.Position) || !build.Run.SameInputs(fresh.Inputs, ParkInputComparer.Instance))
                        build = fresh;
                    parkBuilds.Remove(key);
                    build.Run.Continue(ParkArrivalSpot, build, long.MaxValue);
                    ParkBuilds++;
                    MaximumParkMilliseconds = Math.Max(MaximumParkMilliseconds, MillisecondsSince(started));
                    if (build.Run.Spots.Count == 0) return Array.Empty<OptionalStopSpot>();
                    targets[place.Id] = trigger.transform;
                    var result = build.Run.Take();
                    cached[key] = result; return result;
                }
                if (destroyed) scans.ParkTriggerLost();
            }
            return Array.Empty<OptionalStopSpot>();
        }
        private static ParkBuild SetUpPark(LocationHappinessTrigger trigger, Place place, string key)
        {
            var inputs = new List<(Collider, Vector3)>();
            foreach (var collider in trigger.GetComponentsInChildren<Collider>(false))
            {
                if (collider == null || !collider.enabled || !collider.isTrigger
                    || collider is MeshCollider mesh && !mesh.convex) continue;
                var b = collider.bounds; var center = b.center; center.y = (float)place.Position.Y;
                inputs.Add((collider, new Vector3(b.min.x - 2, center.y, center.z)));
                inputs.Add((collider, new Vector3(b.max.x + 2, center.y, center.z)));
                inputs.Add((collider, new Vector3(center.x, center.y, b.min.z - 2)));
                inputs.Add((collider, new Vector3(center.x, center.y, b.max.z + 2)));
            }
            var array = inputs.ToArray();
            return new ParkBuild(trigger, place, key, array, new ResumableSamples<(Collider, Vector3)>(array));
        }
        private sealed class ParkInputComparer : IEqualityComparer<(Collider Collider, Vector3 Outside)>
        {
            public static readonly ParkInputComparer Instance = new ParkInputComparer();
            public bool Equals((Collider Collider, Vector3 Outside) a, (Collider Collider, Vector3 Outside) b)
                => ReferenceEquals(a.Collider, b.Collider) && a.Outside.x.Equals(b.Outside.x) && a.Outside.y.Equals(b.Outside.y) && a.Outside.z.Equals(b.Outside.z);
            public int GetHashCode((Collider Collider, Vector3 Outside) value) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Collider);
        }
        private static readonly Func<ParkBuild, (Collider Collider, Vector3 Outside), int, OptionalStopSpot?> ParkArrivalSpot
            = (build, input, count) => ParkSpot(build.Origin, build.PlaceId, build.Key, count, input.Collider, input.Outside);
        private static readonly Func<ParkBuild, (Collider Collider, Vector3 Outside), int, OptionalStopSpot?> ParkSampleSpot
            = (build, input, count) =>
            {
                if (build.Tainted) return null;
                if (input.Collider == null || !input.Collider.enabled || !input.Collider.gameObject.activeInHierarchy) { build.Tainted = true; return null; }
                return ParkSpot(build.Origin, build.PlaceId, build.Key, count, input.Collider, input.Outside);
            };
        private static OptionalStopSpot? ParkSpot(Position origin, string placeId, string key, int count, Collider collider, Vector3 outside)
        {
            if (collider == null) return null;
            var edge = collider.ClosestPoint(outside);
            if (!Sample(origin, edge, out var point) || (collider.ClosestPoint(PhysicalPedestrianBody.Vector(point))
                - PhysicalPedestrianBody.Vector(point)).sqrMagnitude > 0.25f) return null;
            return new OptionalStopSpot { Id = key + ":" + count, TargetId = placeId, Position = point, Facing = origin };
        }
        private sealed class ParkWarmTargets : IGeometryWarmTarget
        {
            private readonly OptionalStopEnvironment owner;
            public ParkWarmTargets(OptionalStopEnvironment owner) { this.owner = owner; }
            private LocationHappinessTrigger[]? bound;
            private Place?[] boundPlaces = Array.Empty<Place?>();
            private string[] boundKeys = Array.Empty<string>();
            private bool[] resolved = Array.Empty<bool>();
            public bool Ready => owner.parkTriggers != null && !owner.scans.Due(DwellKind.Resting);
            public int Count
            {
                get
                {
                    var triggers = owner.parkTriggers;
                    if (triggers == null || owner.scans.Due(DwellKind.Resting)) return 0;
                    if (!ReferenceEquals(bound, triggers))
                    {
                        bound = triggers; boundPlaces = new Place?[triggers.Length];
                        boundKeys = new string[triggers.Length]; resolved = new bool[triggers.Length];
                    }
                    return triggers.Length;
                }
            }
            private bool Resolve(int index, out LocationHappinessTrigger trigger, out Place place, out string key)
            {
                trigger = bound![index]; place = null!; key = "";
                if (trigger == null || !trigger.gameObject.activeInHierarchy) return false;
                if (!resolved[index])
                {
                    resolved[index] = true;
                    if (OutdoorPlaces.StaticSceneKey(trigger.transform, out string scene)
                        && owner.places.TryGetValue("scene-park:" + scene, out var found) && ParkPlace(found))
                    { boundPlaces[index] = found; boundKeys[index] = owner.SpotKey(found, DwellKind.Resting); }
                }
                var known = boundPlaces[index];
                if (known == null) return false;
                place = known; key = boundKeys[index];
                return !owner.cached.ContainsKey(key);
            }
            private ParkBuild? Build(int index, out LocationHappinessTrigger trigger, out Place place, out string key)
            {
                if (!Resolve(index, out trigger, out place, out key)) return null;
                return owner.parkBuilds.TryGetValue(key, out var build) && ReferenceEquals(build.Trigger, trigger) ? build : null;
            }
            public bool Warm(int index)
            {
                if (!Resolve(index, out var trigger, out _, out string key)) return true;
                return owner.parkBuilds.TryGetValue(key, out var build) && ReferenceEquals(build.Trigger, trigger) && build.Run.Complete;
            }
            public bool Started(int index) => Build(index, out _, out _, out _) != null;
            public void Start(int index)
            {
                if (Resolve(index, out var trigger, out var place, out string key)) owner.parkBuilds[key] = SetUpPark(trigger, place, key);
            }
            public bool Continue(int index, long deadlineTimestamp)
            {
                var build = Build(index, out _, out _, out string key);
                if (build == null) return true;
                bool done;
                try { done = build.Run.Continue(ParkSampleSpot, build, deadlineTimestamp, sampleFirst: false); }
                catch (Exception) { owner.parkBuilds.Remove(key); throw; }
                if (build.Tainted) { owner.parkBuilds.Remove(key); return true; }
                return done;
            }
        }
        private LocationHappinessTrigger[]? parkTriggers;
        private static bool SameScenes(List<int> recorded)
        {
            int count = SceneManager.sceneCount;
            bool same = recorded.Count == count * 2;
            for (int i = 0; same && i < count; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                same = recorded[2 * i] == scene.handle && recorded[2 * i + 1] == (scene.isLoaded ? 1 : 0);
            }
            if (same) return true;
            recorded.Clear();
            for (int i = 0; i < count; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                recorded.Add(scene.handle); recorded.Add(scene.isLoaded ? 1 : 0);
            }
            return false;
        }
        public long PerformerScans { get; private set; }
        private void ScanPerformers()
        {
            PerformerScans++;
            var readings = new List<PerformerSiteReading>();
            foreach (var zone in UnityEngine.Object.FindObjectsOfType<StationaryAiSpawner>(true))
            {
                try
                {
                    if (zone == null || !OutdoorPlaces.StaticSceneKey(zone.transform, out string key)) continue;
                    var area = zone.streetPerformerBoundsPositionGiver;
                    bool excluded = !zone.canSpawnStreetPerformers || area == null || zone.streetPerformerSpawnChance <= 0
                        || zone.disabled || OutdoorPlaces.DlcHidden(zone.transform);
                    var center = area == null ? zone.transform.position
                        : area.transform.position + area.transform.rotation * new Vector3(area.bounds.center.x, 0, area.bounds.center.z);
                    readings.Add(new PerformerSiteReading(key, excluded,
                        PhysicalPedestrianBody.Point(center), zone, area == null ? (object)zone : area));
                }
                catch (Exception) { }
            }
            performers.Replace(readings);
        }
        private IReadOnlyList<OptionalStopSpot> Audience(Place place)
        {
            if (scans.Due(DwellKind.Audience)) return Array.Empty<OptionalStopSpot>();
            var near = performers.Near(place);
            if (audiences.Cached(place, near, out var known)) return known;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var spots = audiences.Get(place, near, SampleAudienceSpot);
            AudienceBuilds++;
            MaximumAudienceMilliseconds = Math.Max(MaximumAudienceMilliseconds, MillisecondsSince(started));
            return spots;
        }
        private List<Place>? audienceCandidates;
        private sealed class AudienceWarmTargets : IGeometryWarmTarget
        {
            private readonly OptionalStopEnvironment owner;
            public AudienceWarmTargets(OptionalStopEnvironment owner) { this.owner = owner; }
            private List<Place> Candidates => owner.audienceCandidates ??= owner.places.Values
                .Where(p => p.Kind == PlaceKind.Shop || p.Kind == PlaceKind.Leisure).OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
            public bool Ready => !owner.scans.Due(DwellKind.Audience) && owner.performers.Count != 0;
            public int Count => Ready ? Candidates.Count : 0;
            public bool Warm(int index)
            {
                var place = Candidates[index];
                var near = owner.performers.Near(place);
                return near.Count == 0 || owner.audiences.Cached(place, near, out _);
            }
            public bool Started(int index) => true;
            public void Start(int index) { }
            public bool Continue(int index, long deadlineTimestamp)
            {
                var place = Candidates[index];
                return owner.audiences.TryGet(place, owner.performers.Near(place), SampleAudienceSpot, deadlineTimestamp, out _, sampleFirst: false);
            }
        }
        private static readonly Func<Place, AudienceTarget, int, OptionalStopSpot?> SampleAudienceSpot = SampleAudience;
        private static OptionalStopSpot? SampleAudience(Place place, AudienceTarget member, int i)
        {
            var center = PhysicalPedestrianBody.Vector(member.Position);
            double angle = i * Math.PI / 4;
            var wanted = center + new Vector3((float)Math.Cos(angle) * 2, 0, (float)Math.Sin(angle) * 2);
            if (!Sample(place.Position, wanted, out var point)
                || !NavMesh.FindClosestEdge(PhysicalPedestrianBody.Vector(point), out var edge, WalkingRoutes.DryFilter)
                || Vector3.Distance(edge.position, PhysicalPedestrianBody.Vector(point)) > 0.8f) return null;
            return new OptionalStopSpot { Id = member.Id + ":" + i, TargetId = member.Id,
                Position = point, Facing = PhysicalPedestrianBody.Point(center) };
        }
        public OptionalStopAvailability Available(OptionalStopState stop)
        {
            long started = BeginSeam();
            try { ObserveScenes(); return ReadAvailable(stop); }
            catch (Exception) { return OptionalStopAvailability.Unavailable; }
            finally { RecordSeam(started); }
        }
        private OptionalStopAvailability ReadAvailable(OptionalStopState stop)
        {
            if (!places.TryGetValue(stop.PlaceId, out var place)) return OptionalStopAvailability.Unavailable;
            if (ScanDue(stop.Kind) || unresolved.Contains(place)) return OptionalStopAvailability.Deferred;
            if (stop.Kind != DwellKind.Audience && stop.Kind != DwellKind.Resting && !NativeDoorPresent(place, stop.Kind))
                return rebindDue || unresolved.Contains(place) ? OptionalStopAvailability.Deferred : OptionalStopAvailability.Unavailable;
            var geometryStatus = GeometryStatus(place, stop);
            if (geometryStatus != OptionalStopAvailability.Ready)
                return SceneScanSchedule.AfterGeometry(geometryStatus, ScanDue(stop.Kind) || unresolved.Contains(place));
            if (stop.Kind == DwellKind.Audience)
            {
                if (!performers.Available(stop.TargetId, stop.Facing)) return OptionalStopAvailability.Unavailable;
            }
            if (stop.Kind == DwellKind.Resting && !targets.ContainsKey(stop.TargetId)) ParkEdge(place, SpotKey(place, stop.Kind));
            if (ScanDue(stop.Kind)) return OptionalStopAvailability.Deferred;
            if (stop.Kind == DwellKind.Resting && (!targets.TryGetValue(stop.TargetId, out var target) || target == null
                || !parkActivity.Admit(stop.TargetId, target.gameObject.activeInHierarchy, false))) return OptionalStopAvailability.Unavailable;
            float now = Time.unscaledTime;
            if (navMeshCache.TryGetValue(stop.SpotId, out var navCached) && navCached.At.Equals(stop.Position) && now < navCached.ExpiresAt)
                return OptionalStopAvailability.Ready;
            bool onNavMesh = NavMesh.SamplePosition(PhysicalPedestrianBody.Vector(stop.Position), out var hit, 0.15f, WalkingRoutes.DryFilter)
                && Position.Distance(PhysicalPedestrianBody.Point(hit.position), stop.Position) < 0.15;
            if (!onNavMesh) { navMeshCache.Remove(stop.SpotId); return OptionalStopAvailability.Unavailable; }
            if (navMeshCache.Count > 16384) navMeshCache.Clear();
            navMeshCache[stop.SpotId] = (stop.Position, now + NavMeshCacheSeconds);
            return OptionalStopAvailability.Ready;
        }
        private OptionalStopAvailability GeometryStatus(Place place, OptionalStopState stop)
        {
            if (!validatedSpots.TryGetValue(stop.SpotId, out var geometry))
            {
                Spots(place, stop.Kind);
                if (!validatedSpots.TryGetValue(stop.SpotId, out geometry))
                    return stop.Kind != DwellKind.Audience && stop.Kind != DwellKind.Resting
                        && doors.Unsampled(place) && doors.SampledThisFrame
                        ? OptionalStopAvailability.Deferred : OptionalStopAvailability.Unavailable;
            }
            if (Position.Distance(stop.Position, geometry.Position) > 0.01) return OptionalStopAvailability.Unavailable;
            return OptionalStopAvailability.Ready;
        }
        private static NavMeshPath? samplePath;
        private static bool Sample(Position from, Vector3 wanted, out Position point)
        {
            point = default;
            if (!NavMesh.SamplePosition(wanted, out var hit, 0.45f, WalkingRoutes.DryFilter)
                || Vector3.Distance(hit.position, wanted) > 0.45f) return false;
            var path = samplePath ??= new NavMeshPath();
            if (!NavMesh.CalculatePath(PhysicalPedestrianBody.Vector(from), hit.position, WalkingRoutes.DryFilter, path)
                || path.status != NavMeshPathStatus.PathComplete) return false;
            point = PhysicalPedestrianBody.Point(hit.position); return true;
        }
    }
}
