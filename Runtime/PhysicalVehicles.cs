using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GleyTrafficSystem;
using HarmonyLib;
using UI;
using Helpers;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal readonly struct PhysicalRoadSample
    {
        public PhysicalRoadSample(Position position, Position directionTarget, int spawnNode, IReadOnlyList<int> remainingRoadNodes, string topologyId, IReadOnlyList<RoadBoundary> admissionBoundaries, double routeProgress)
        { AdmissionBoundaries = admissionBoundaries; RouteProgress = routeProgress; Position = position; DirectionTarget = directionTarget; SpawnNode = spawnNode; RemainingRoadNodes = remainingRoadNodes; TopologyId = topologyId; }
        public IReadOnlyList<RoadBoundary> AdmissionBoundaries { get; }
        public double RouteProgress { get; }
        public Position Position { get; }
        public Position DirectionTarget { get; }
        public int SpawnNode { get; }
        public IReadOnlyList<int> RemainingRoadNodes { get; }
        public string TopologyId { get; }
    }

    internal sealed class OwnCarModel
    {
        internal OwnCarModel(string name, GameObject prefab, Vector3 markerOffset, float length, float width, float height)
        { Name = name; Prefab = prefab; MarkerOffset = markerOffset; Length = length; Width = width; Height = height; }
        internal readonly string Name;
        internal readonly GameObject Prefab;
        internal readonly Vector3 MarkerOffset;
        internal readonly float Length, Width, Height;
        internal bool Refused;
    }

    internal sealed class OwnCarInstance
    {
        internal OwnCarInstance(OwnCarModel model, GameObject root)
        {
            Model = model; Root = root;
            root.GetComponentsInChildren(true, Renderers);
            Features = root.GetComponentsInChildren<CarFeatures>(true);
            Colliders = root.GetComponentsInChildren<Collider>(true);
        }
        internal readonly Collider[] Colliders;
        internal void SetLayer(int layer)
        {
            foreach (var collider in Colliders) if (collider != null) collider.gameObject.layer = layer;
        }
        internal readonly OwnCarModel Model;
        internal readonly GameObject Root;
        internal readonly List<Renderer> Renderers = new List<Renderer>();
        internal readonly CarFeatures[] Features;
        internal bool Live => Root != null;

        internal bool CanFade => canFade ??= ProbeFade();
        private bool? canFade;
        private bool ProbeFade()
        {
            bool any = false;
            foreach (var renderer in Renderers)
            {
                if (renderer == null) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null || material.shader == null) return false;
                    var facts = new MaterialFadeFacts(material.shader.name, material.renderQueue,
                        material.HasProperty(BaseColorId), material.HasProperty(ColorId),
                        material.HasProperty(SrcBlendId) ? material.GetFloat(SrcBlendId) : (float?)null,
                        material.HasProperty(DstBlendId) ? material.GetFloat(DstBlendId) : (float?)null,
                        material.HasProperty(SurfaceId) ? material.GetFloat(SurfaceId) : (float?)null,
                        material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"), material.IsKeywordEnabled("_ALPHABLEND_ON"),
                        material.IsKeywordEnabled("_ALPHATEST_ON"));
                    if (!WalkerFollow.MaterialCanFade(facts)) return false;
                    any = true;
                }
            }
            return any;
        }

        internal bool OnScreen
        {
            get
            {
                int frame = Time.frameCount;
                if (onScreenFrame == frame) return onScreen;
                onScreenFrame = frame;
                bool any = false, seen = false;
                foreach (var renderer in Renderers)
                {
                    if (renderer == null) continue;
                    any = true;
                    if (ScreenVisibility.Contains(renderer)) { seen = true; break; }
                }
                return onScreen = seen || !any && ScreenVisibility.Contains(null);
            }
        }
        private int onScreenFrame = -1;
        private bool onScreen;

        internal void SetFade(float alpha)
        {
            alpha = Mathf.Clamp01(alpha);
            if (alpha >= 1)
            {
                for (int i = 0; i < faded.Count; i++)
                {
                    var renderer = faded[i];
                    if (renderer == null) continue;
                    renderer.GetPropertyBlock(block);
                    block!.SetColor(originals[i].Id, originals[i].Colour);
                    renderer.SetPropertyBlock(block);
                }
                faded.Clear(); originals.Clear(); return;
            }
            if (!Live) return;
            block ??= new MaterialPropertyBlock();
            if (faded.Count == 0)
            {
                faded.AddRange(Renderers);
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
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor"), ColorId = Shader.PropertyToID("_Color"),
            SrcBlendId = Shader.PropertyToID("_SrcBlend"), DstBlendId = Shader.PropertyToID("_DstBlend"), SurfaceId = Shader.PropertyToID("_Surface");
        private readonly List<Renderer> faded = new List<Renderer>();
        private readonly List<(int Id, Color Colour)> originals = new List<(int, Color)>();
        private MaterialPropertyBlock? block;

        internal void Place(Position front, Quaternion rotation)
        {
            var forward = rotation * Vector3.forward;
            var root = PhysicalVehicleReference.Root(front, PhysicalVehicles.Point(Model.MarkerOffset), PhysicalVehicles.Point(forward));
            Root.transform.SetPositionAndRotation(PhysicalVehicles.Vector(root), rotation);
        }
    }

    internal sealed class PhysicalVehicleBody
    {
        internal PhysicalVehicleBody(string id, string citizenId, long generation, OwnCarInstance instance, string topology, List<int> path,
            Position from, Position to, double along, Quaternion rotation)
        {
            Id = id; CitizenId = citizenId; Generation = generation; Instance = instance; Topology = topology; Path = path;
            From = from; To = to; Length = Math.Max(0, Position.Distance(from, to)); Along = along; Rotation = rotation; Yaw = rotation.eulerAngles.y;
        }
        internal readonly OwnCarInstance Instance;
        internal readonly string Topology;
        internal readonly List<int> Path;
        internal Position From, To;
        internal double Length, Along, SpeedValue;
        internal Quaternion Rotation;
        internal double Yaw;
        internal bool Released;
        private readonly Queue<Position> reachedCorners = new Queue<Position>();
        private int lastReachedNode = -1;
        internal void RecordReached(int node, Position corner)
        {
            if (node == lastReachedNode) return;
            if (reachedCorners.Count < 512) reachedCorners.Enqueue(corner);
            lastReachedNode = node;
        }
        public bool TryPeekReached(Position currentTo, out Position measuredMarker)
        {
            measuredMarker = default;
            if (!Valid || reachedCorners.Count == 0 || Position.Distance(reachedCorners.Peek(), currentTo) > .01) return false;
            measuredMarker = reachedCorners.Peek(); return measuredMarker.IsFinite;
        }
        public bool ConsumeReached(Position currentTo)
        {
            if (!TryPeekReached(currentTo, out _)) return false;
            reachedCorners.Dequeue(); return true;
        }
        public string Id { get; }
        public string CitizenId { get; }
        public long Generation { get; }
        public bool Valid => !Released && Instance.Live && Instance.Root.activeInHierarchy;
        public Position Position => Length <= 1e-9 ? To : Position.Lerp(From, To, Math.Min(1, Along / Length));
        public bool RouteFinished { get; internal set; }
        public double Speed => Valid ? SpeedValue : 0;
        public bool OnScreen => Valid && Instance.OnScreen;
        public bool CanFade => Valid && Instance.CanFade;
        public void SetFade(float alpha) { if (Instance.Live) Instance.SetFade(alpha); }
    }

    internal sealed class ParkedCarBody
    {
        internal ParkedCarBody(string carId, OwnCarInstance instance, Position at, int spot) { CarId = carId; Instance = instance; At = at; Spot = spot; }
        internal readonly string CarId;
        internal readonly OwnCarInstance Instance;
        internal readonly Position At;
        internal readonly int Spot;
        internal double FadeIn, FadeOut = double.NaN;
        internal bool Evicted;
    }

    internal sealed class PhysicalVehicles : IDisposable
    {
        private readonly Func<string, int, Waypoint?> resolve;
        private readonly Dictionary<string, PhysicalVehicleBody> bodies = new Dictionary<string, PhysicalVehicleBody>(StringComparer.Ordinal);
        private readonly Dictionary<string, ParkedCarBody> parked = new Dictionary<string, ParkedCarBody>(StringComparer.Ordinal);
        private readonly List<PhysicalVehicleBody> bodyScratch = new List<PhysicalVehicleBody>();
        private readonly List<ParkedCarBody> parkedScratch = new List<ParkedCarBody>();
        private readonly OwnCarPool<OwnCarInstance> pool;
        private readonly int maximum;
        private GameObject? holder;
        private Dictionary<string, OwnCarModel>? models;
        private string[] modelNames = Array.Empty<string>();
        private long generation;
        private string recoveryError = "";
        private bool active, disposed;
        private int retireCursor;
        private int[]? nativeShares, appliedShares;
        private int? nativeDensity;
        private readonly HashSet<VehicleGroupType> heldGroups = new HashSet<VehicleGroupType>();
        private long retired, shareReapplied, loadsRetired;
        private static readonly FieldInfo? TrafficVehiclesField = AccessTools.Field(typeof(TrafficManager), "trafficVehicles");
        private static readonly FieldInfo? SharesField = AccessTools.Field(typeof(TrafficVehicles), "currentVehicleGroupTypePercentages");
        private static readonly FieldInfo? DensityManagerField = AccessTools.Field(typeof(TrafficManager), "densityManager");
        private static readonly FieldInfo? DensityField = AccessTools.Field(typeof(DensityManager), "maxNrOfVehicles");
        internal Func<PhysicalVehicleBody, PhysicalTrafficCommandLimit>? CommandLimit { get; set; }
        internal Func<PhysicalVehicleBody, int, bool>? NativeTargetPermission { get; set; }

        public PhysicalVehicles(Func<string, int, Waypoint?> resolveNode, int max = 24)
        {
            resolve = resolveNode; maximum = Math.Max(1, Math.Min(64, max));
            pool = new OwnCarPool<OwnCarInstance>(maximum * 2, i => i.Live, i => ModUnityWork.Destroy(i.Root));
        }
        internal static Transform? OwnHolder { get; private set; }
        internal static bool IsOwnCar(Collider? collider) => collider != null && OwnHolder != null && collider.transform.IsChildOf(OwnHolder);

        public bool Ready => !disposed && TrafficVehiclesField != null && SharesField != null && SharesField.FieldType == typeof(int[])
            && DensityManagerField != null && DensityField != null && DensityField.FieldType == typeof(int);
        public bool Active => active && !disposed;
        public string LastAdmissionStage { get; private set; } = "";
        public string LastAdmissionResident { get; private set; } = "";
        public string LastAdmissionError { get; private set; } = "";
        public string LastError => recoveryError.Length != 0 ? recoveryError : Ready ? "" : "Native traffic share members are missing.";
        public string OwnershipDiagnostics => "ownCars=" + bodies.Count + ", parkedCars=" + parked.Count + ", instances=" + pool.Count
            + ", heldGroups=" + string.Join("|", heldGroups.Select(g => g.ToString()).OrderBy(g => g, StringComparer.Ordinal))
            + ", retired=" + retired + ", loadsRetired=" + loadsRetired + ", shareReapplied=" + shareReapplied;

        public bool Activate()
        {
            if (!Ready || disposed || !TrafficManager.IsInitialized || !TrafficManager.HasInstance) return false;
            if (active) return true;
            var pool = Manager.GetVehicleList();
            var catalogue = new Dictionary<string, OwnCarModel>(StringComparer.Ordinal);
            foreach (var vehicle in pool)
            {
                if (!Ordinary(vehicle) || catalogue.ContainsKey(vehicle.prefab.name)) continue;
                var front = vehicle.GetFrontAxle();
                if (front == null || !front.IsChildOf(vehicle.transform)) continue;
                var offset = Quaternion.Inverse(vehicle.transform.rotation) * (front.position - vehicle.transform.position);
                if (!Point(offset).IsFinite || offset.sqrMagnitude > 400f || !Size(vehicle.length) || !Size(vehicle.colliderWidth) || !Size(vehicle.coliderHeight)) continue;
                catalogue.Add(vehicle.prefab.name, new OwnCarModel(vehicle.prefab.name, vehicle.prefab, offset, vehicle.length, vehicle.colliderWidth, vehicle.coliderHeight));
            }
            if (catalogue.Count == 0) return false;
            models = catalogue;
            modelNames = catalogue.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            holder = new GameObject("PersistentCity own cars");
            UnityEngine.Object.DontDestroyOnLoad(holder);
            OwnHolder = holder.transform;
            HoldNativeAmbient(pool);
            ParkingSpots.Guard(this);
            PrimeLoads(pool);
            if (onAdded == null) { onAdded = OnNativeVehicleAdded; DensityEvents.onVehicleAdded += onAdded; }
            RloOverrules.TrafficHeld = heldGroups.Count != 0 || nativeDensity.HasValue;
            active = true; return true;
        }
        private static bool Size(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && value > 0;

        private void HoldNativeAmbient(List<VehicleComponent> pool)
        {
            var manager = TrafficManager.Instance;
            var traffic = TrafficVehiclesField!.GetValue(manager) as TrafficVehicles;
            var shares = traffic == null ? null : SharesField!.GetValue(traffic) as int[];
            if (shares == null) return;
            var groups = new Dictionary<VehicleGroupType, bool>();
            foreach (var vehicle in pool)
            {
                if (vehicle == null) continue;
                ClassifyVehicle(vehicle, out bool isOrdinary, out bool isTaxi);
                bool ordinary = isOrdinary && !isTaxi;
                groups[vehicle.vehicleGroupType] = groups.TryGetValue(vehicle.vehicleGroupType, out bool all) ? all && ordinary : ordinary;
            }
            heldGroups.Clear();
            var applied = (int[])shares.Clone();
            for (int i = 0; i < applied.Length; i++)
                if (groups.TryGetValue((VehicleGroupType)i, out bool ordinaryOnly) && ordinaryOnly && applied[i] > 0)
                { applied[i] = 0; heldGroups.Add((VehicleGroupType)i); }
            nativeShares = (int[])shares.Clone();
            if (applied.Sum() > 0)
            {
                if (heldGroups.Count != 0) manager.UpdateVehicleGroupTypePercentages(applied);
                appliedShares = applied;
            }
            else
            {
                appliedShares = null;
                if (DensityManagerField!.GetValue(manager) is DensityManager density)
                { nativeDensity = (int)DensityField!.GetValue(density)!; Manager.SetTrafficDensity(0); }
            }
        }

        private void KeepNativeAmbientHeld()
        {
            if (appliedShares == null || Time.frameCount % 60 != 0) return;
            var traffic = TrafficVehiclesField!.GetValue(TrafficManager.Instance) as TrafficVehicles;
            if (traffic == null || !(SharesField!.GetValue(traffic) is int[] current) || current.SequenceEqual(appliedShares)) return;
            nativeShares = (int[])current.Clone();
            var applied = (int[])current.Clone();
            foreach (var group in heldGroups) if ((int)group < applied.Length) applied[(int)group] = 0;
            if (applied.Sum() <= 0) return;
            TrafficManager.Instance.UpdateVehicleGroupTypePercentages(applied);
            appliedShares = applied; shareReapplied++;
        }

        private void ReleaseNativeAmbient()
        {
            DropAddedEvent(); loads.Reset();
            if (!TrafficManager.IsInitialized || !TrafficManager.HasInstance) { nativeShares = appliedShares = null; nativeDensity = null; RloOverrules.TrafficHeld = false; return; }
            try
            {
                if (appliedShares != null && nativeShares != null && heldGroups.Count != 0) TrafficManager.Instance.UpdateVehicleGroupTypePercentages(nativeShares);
                if (nativeDensity.HasValue) Manager.SetTrafficDensity(nativeDensity.Value);
            }
            finally { nativeShares = appliedShares = null; nativeDensity = null; heldGroups.Clear(); RloOverrules.TrafficHeld = false; }
        }

        internal static bool IsTaxi(VehicleComponent vehicle) => vehicle != null && vehicle.GetComponentInChildren<TaxiController>(true) != null;
        internal static bool Ordinary(VehicleComponent vehicle)
        {
            ClassifyVehicle(vehicle, out bool ordinary, out _);
            return ordinary;
        }
        internal static bool RandomAmbient(VehicleComponent vehicle)
        {
            if (vehicle == null || vehicle.prefab == null) return false;
            ClassifyScripts(vehicle, out bool randomAmbient, out _);
            return randomAmbient;
        }
        [ThreadStatic] private static List<MonoBehaviour>? classifyScripts;
        private static void ClassifyVehicle(VehicleComponent? vehicle, out bool ordinary, out bool isTaxi)
        {
            if (vehicle == null) { ordinary = false; isTaxi = false; return; }
            if (vehicle.vehicleType != VehicleTypes.Car || vehicle.prefab == null)
            {
                ordinary = false;
                isTaxi = vehicle.GetComponentInChildren<TaxiController>(true) != null;
                return;
            }
            ClassifyScripts(vehicle, out ordinary, out isTaxi);
        }
        private static void ClassifyScripts(VehicleComponent vehicle, out bool randomAmbient, out bool isTaxi)
        {
            var scripts = classifyScripts ?? new List<MonoBehaviour>(32);
            classifyScripts = null;
            bool blocked = false;
            isTaxi = false;
            try
            {
                vehicle.GetComponentsInChildren(true, scripts);
                for (int i = 0; i < scripts.Count; i++)
                {
                    var script = scripts[i];
                    if (script == null) continue;
                    if (script is TaxiController) { isTaxi = true; blocked = true; }
                    else if (script is PrivateDriverVehicle || script is VehicleController || !VehicleScriptOwnership.NativeType(script.GetType()))
                        blocked = true;
                }
                randomAmbient = !blocked;
            }
            finally
            {
                scripts.Clear();
                if (scripts.Capacity <= 2048 && classifyScripts == null) classifyScripts = scripts;
            }
        }

        public void Disable()
        {
            active = false;
            ParkingSpots.Unguard();
            Exception? failure = null;
            foreach (var body in bodies.Values.ToArray())
                try { Release(body); } catch (Exception error) { failure = failure ?? error; }
            foreach (var car in parked.Values.ToArray())
                try { ReleaseParked(car); } catch (Exception error) { failure = failure ?? error; }
            try { ReleaseNativeAmbient(); } catch (Exception error) { failure = failure ?? error; }
            if (failure != null) throw new InvalidOperationException("One or more own cars could not be released.", failure);
        }

        internal static Position Point(Vector3 p) => new Position(p.x, p.y, p.z);
        internal static Vector3 Vector(Position p) => new Vector3((float)p.X, (float)p.Y, (float)p.Z);
        private static bool SceneReady => (!BuildingManager.IsInsideBuilding || NativeInteriorCityView.Active) && !NativeTravelPace.Paused;

        public bool TryAcquire(CitizenState citizen, PhysicalRoadSample sample, out PhysicalVehicleBody body)
        {
            body = null!;
            LastAdmissionResident = citizen.Identity.Id; LastAdmissionError = "";
            LastAdmissionStage = "availability";
            if (!Active || !SceneReady || models == null || citizen.Car == null || bodies.Count >= maximum || !sample.Position.IsFinite
                || !sample.DirectionTarget.IsFinite || sample.RemainingRoadNodes == null || sample.RemainingRoadNodes.Count == 0 || sample.RemainingRoadNodes.Count > 512) return false;
            if (bodies.ContainsKey(citizen.Car.Id)) return false;
            LastAdmissionStage = "committed road validation";
            var path = new List<int>(sample.RemainingRoadNodes);
            Waypoint? first = null;
            for (int i = 0; i < path.Count; i++)
            {
                var node = resolve(sample.TopologyId, path[i]);
                if (node == null || node.temporaryDisabled) return false;
                if (i == 0) first = node;
                else { var previous = resolve(sample.TopologyId, path[i - 1]); if (previous?.neighbors == null || !previous.neighbors.Contains(path[i])) return false; }
            }
            var spawn = resolve(sample.TopologyId, sample.SpawnNode);
            if (spawn == null || spawn.neighbors == null || !spawn.neighbors.Contains(path[0])) return false;
            var segment = first!.position - spawn.position;
            var offset = Vector(sample.Position) - spawn.position;
            if (segment.sqrMagnitude < 0.001f) return false;
            float fraction = Vector3.Dot(offset, segment) / segment.sqrMagnitude;
            if (fraction < -0.001f || fraction > 1.001f || (offset - segment * fraction).sqrMagnitude > 0.25f) return false;
            LastAdmissionStage = "model catalogue";
            if (!CarAppearance.TryModel(citizen.Car, modelNameList ??= () => modelNames, out string modelId) || !models.TryGetValue(modelId, out var model) || model.Refused) return false;
            LastAdmissionStage = "junction rear clearance";
            if (!PhysicalRoadAdmission.Allows(sample.AdmissionBoundaries, sample.RouteProgress, model.Length)) return false;
            LastAdmissionStage = "body geometry";
            var direction = first.position - spawn.position; direction.y = 0;
            if (direction.sqrMagnitude < 0.001f) return false;
            var rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
            var markerOffset = model.MarkerOffset;
            var rootPosition = Vector(PhysicalVehicleReference.Root(sample.Position, Point(markerOffset), Point(direction)));
            var clearance = new Vector3(Math.Max(0.5f, model.Width + Math.Abs(markerOffset.x)),
                Math.Max(0.3f, model.Height / 2f - 0.15f), Math.Max(1f, model.Length + Math.Abs(markerOffset.z)));
            if (spawnMask < 0) spawnMask = LayerMask.GetMask("Vehicles", "AiVehicles", "PlayerVehicles", "Obstacles", "Default");
            int mask = spawnMask;
            LastAdmissionStage = "spawn obstruction";
            parked.TryGetValue(citizen.Car.Id, out var standing);
            bool blocked;
            if (standing != null) standing.Instance.Root.SetActive(false);
            try
            {
                blocked = mask == 0 || Physics.CheckBox(rootPosition + Vector3.up * (model.Height / 2f + 0.2f),
                    clearance, rotation, mask, QueryTriggerInteraction.Ignore);
            }
            finally { if (standing != null && standing.Instance.Live) ModUnityWork.Activate(standing.Instance.Root); }
            if (blocked) return false;
            LastAdmissionStage = "own car instance";
            OwnCarInstance? instance = null;
            try
            {
                instance = Take(model, CarAppearance.Paint(citizen.Car));
                if (instance == null) return false;
                double along = Math.Max(0, Math.Min(1, fraction)) * Math.Sqrt(segment.sqrMagnitude);
                body = new PhysicalVehicleBody(citizen.Car.Id, citizen.Identity.Id, ++generation, instance, sample.TopologyId, path,
                    Point(spawn.position), Point(first.position), along, rotation);
                instance.SetLayer(drivingLayer);
                instance.Place(body.Position, rotation);
                ModUnityWork.Activate(instance.Root);
                bodies.Add(body.Id, body);
                if (standing != null) LeaveParked(standing);
                LastAdmissionStage = "admitted";
                return true;
            }
            catch (Exception error)
            {
                LastAdmissionError = error.GetType().Name + ": " + error.Message;
                if (body != null) Release(body);
                else if (instance != null) Return(instance);
                body = null!; return false;
            }
        }

        internal bool? NativeRed(PhysicalVehicleBody body)
        {
            if (!Active || body == null || !body.Valid || body.Path.Count == 0) return null;
            var target = resolve(body.Topology, body.Path[0]);
            return target == null ? (bool?)null : target.stop;
        }

        public void Release(PhysicalVehicleBody body)
        {
            if (body == null || body.Released) return;
            body.Released = true;
            if (bodies.TryGetValue(body.Id, out var registered) && ReferenceEquals(registered, body)) bodies.Remove(body.Id);
            Return(body.Instance);
        }

        internal bool ReleaseSome(long deadlineTimestamp)
        {
            active = false;
            while (bodies.Count != 0 || parked.Count != 0)
            {
                if (bodies.Count != 0)
                {
                    PhysicalVehicleBody? body = null;
                    foreach (var pair in bodies) { body = pair.Value; bodies.Remove(pair.Key); break; }
                    if (body != null && !body.Released) { body.Released = true; Return(body.Instance); }
                }
                else
                {
                    ParkedCarBody? car = null;
                    foreach (var pair in parked) { car = pair.Value; parked.Remove(pair.Key); break; }
                    if (car != null) Return(car.Instance);
                }
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadlineTimestamp) return bodies.Count == 0 && parked.Count == 0;
            }
            return true;
        }

        private void ReleaseParked(ParkedCarBody car)
        {
            if (parked.TryGetValue(car.CarId, out var registered) && ReferenceEquals(registered, car)) parked.Remove(car.CarId);
            Return(car.Instance);
        }

        private Func<OwnCarModel, OwnCarInstance?>? create;
        private OwnCarInstance? Take(OwnCarModel model, int paintSeed)
        {
            if (holder == null) return null;
            var instance = pool.Take(model.Name, Time.frameCount, create ??= Create, model);
            if (instance != null) Paint(instance, paintSeed);
            return instance;
        }

        private void Return(OwnCarInstance instance)
        {
            if (instance == null || !instance.Live) return;
            instance.SetFade(1);
            if (TrafficManager.IsInitialized && TrafficManager.HasInstance)
                foreach (var collider in instance.Colliders) if (collider != null) Manager.TriggerColliderRemovedEvent(collider);
            instance.Root.SetActive(false);
            pool.Return(instance.Model.Name, instance);
        }

        private static object? paletteSource;
        private static int paletteCount = -1;
        private static Data.VehicleColors.VehicleColor[] palette = Array.Empty<Data.VehicleColors.VehicleColor>();
        private static void Paint(OwnCarInstance instance, int paintSeed)
        {
            var colors = InstanceBehavior<GlobalReferences>.Instance.vehicleColors;
            if (!ReferenceEquals(colors, paletteSource) || colors.Length != paletteCount)
            {
                palette = colors.Where(c => c != null).OrderBy(c => c.name, StringComparer.Ordinal).ToArray();
                paletteSource = colors; paletteCount = colors.Length;
            }
            if (palette.Length == 0) return;
            foreach (var features in instance.Features) if (features != null) features.SetColor(palette[(uint)paintSeed % (uint)palette.Length]);
        }

        private OwnCarInstance? Create(OwnCarModel model)
        {
            var staging = new GameObject("PersistentCity car staging");
            staging.SetActive(false); staging.transform.SetParent(holder!.transform, false);
            GameObject? root = null;
            try
            {
                root = ModUnityWork.Instantiate(model.Prefab, staging.transform);
                if (!Strip(root)) { model.Refused = true; ModUnityWork.Destroy(root); return null; }
                root.name = "PersistentCity car " + model.Name;
                root.SetActive(false);
                root.transform.SetParent(holder.transform, false);
                return new OwnCarInstance(model, root);
            }
            catch
            {
                if (root != null) ModUnityWork.Destroy(root);
                model.Refused = true; return null;
            }
            finally { ModUnityWork.Destroy(staging); }
        }

        private static bool Strip(GameObject root)
        {
            for (int pass = 0; pass < 4; pass++)
            {
                var scripts = root.GetComponentsInChildren<MonoBehaviour>(true);
                bool left = false;
                for (int i = scripts.Length - 1; i >= 0; i--)
                {
                    if (scripts[i] == null || scripts[i] is CarFeatures) continue;
                    ModUnityWork.DestroyImmediate(scripts[i]);
                    left = true;
                }
                if (!left) break;
            }
            foreach (var script in root.GetComponentsInChildren<MonoBehaviour>(true)) if (script != null && !(script is CarFeatures)) return false;
            foreach (var body in root.GetComponentsInChildren<Rigidbody>(true)) { body.isKinematic = true; body.useGravity = false; body.detectCollisions = true; }
            foreach (var collider in root.GetComponentsInChildren<Collider>(true)) if (collider.isTrigger) collider.enabled = false;
            foreach (var obstacle in root.GetComponentsInChildren<UnityEngine.AI.NavMeshObstacle>(true)) obstacle.enabled = false;
            foreach (var behaviour in root.GetComponentsInChildren<Behaviour>(true))
                if (behaviour != null && behaviour.GetType().Name == "AudioSource") behaviour.enabled = false;
            return true;
        }

        internal void AssertHealthy()
        {
            if (recoveryError.Length != 0) throw new InvalidOperationException("Own car adapter failed: " + LastError);
        }

        public void Update()
        {
            if (!Active) return;
            AssertHealthy();
            if (!NativeTravelPace.Paused)
            {
                float seconds = Time.deltaTime;
                bodyScratch.Clear();
                foreach (var value in bodies.Values) bodyScratch.Add(value);
                foreach (var body in bodyScratch)
                {
                    if (!body.Valid) { Release(body); continue; }
                    try { Drive(body, seconds); }
                    catch (Exception error)
                    {
                        if (recoveryError.Length == 0) recoveryError = "Own car drive failed: " + error.Message;
                        throw;
                    }
                }
                bodyScratch.Clear();
                FadeParked(seconds);
            }
            if (!TrafficManager.IsInitialized || !TrafficManager.HasInstance) return;
            KeepNativeAmbientHeld();
            if (heldGroups.Count == 0 && !nativeDensity.HasValue) return;
            var pool = Manager.GetVehicleList(); if (pool.Count == 0) return;
            if (Time.frameCount % 30 == 0) { for (int i = 0; i < pool.Count; i++) TryRetire(i, pool[i]); }
            else { int i = retireCursor++ % pool.Count; TryRetire(i, pool[i]); }
        }

        private readonly NativeLoadWatch loads = new NativeLoadWatch();

        public void CatchNewLoads()
        {
            if (!Active || heldGroups.Count == 0 && !nativeDensity.HasValue || !TrafficManager.IsInitialized || !TrafficManager.HasInstance) { loads.Reset(); return; }
            var pool = Manager.GetVehicleList();
            if (!loads.Primed) { PrimeLoads(pool); return; }
            float seconds = Time.deltaTime;
            for (int i = 0; i < pool.Count; i++)
            {
                var vehicle = pool[i];
                bool held = ActiveHeld(vehicle);
                var at = held ? vehicle!.transform.position : default;
                if (!loads.IsLoad(i, held, at.x, at.z, seconds) || vehicle == null) continue;
                bool ignored = TrafficManager.Instance.IsVehicleIgnored(vehicle.GetIndex());
                bool ordinary = false, isTaxi = false;
                if (vehicle.presetPath == null && !ignored) ClassifyVehicle(vehicle, out ordinary, out isTaxi);
                if (RloOverrule.RetiresNewNativeLoad(true, vehicle.presetPath != null, ignored, ordinary, isTaxi))
                { Manager.RemoveVehicle(vehicle.GetIndex()); retired++; loadsRetired++; loads.Forget(i); }
                else loads.Accept(i, at.x, at.z);
            }
        }

        private DensityEvents.VehicleAdded? onAdded;

        private void OnNativeVehicleAdded(int vehicleIndex)
        {
            if (!loads.Primed || !TrafficManager.IsInitialized || !TrafficManager.HasInstance) return;
            var pool = Manager.GetVehicleList();
            if (vehicleIndex >= 0 && vehicleIndex < pool.Count && pool[vehicleIndex] != null && pool[vehicleIndex].GetIndex() == vehicleIndex)
            { loads.Added(vehicleIndex); return; }
            for (int i = 0; i < pool.Count; i++) if (pool[i] != null && pool[i].GetIndex() == vehicleIndex) { loads.Added(i); return; }
        }

        private void DropAddedEvent()
        {
            if (onAdded == null) return;
            DensityEvents.onVehicleAdded -= onAdded;
            onAdded = null;
        }

        private void PrimeLoads(List<VehicleComponent> pool) => loads.Prime(pool.Count, i => ActiveHeld(pool[i]),
            i => { var p = pool[i].transform.position; return (p.x, p.z); });

        private bool ActiveHeld(VehicleComponent? vehicle) => vehicle != null && vehicle.gameObject.activeInHierarchy
            && (nativeDensity.HasValue || heldGroups.Contains(vehicle.vehicleGroupType));

        private void TryRetire(int slot, VehicleComponent? vehicle)
        {
            if (vehicle == null || !vehicle.gameObject.activeInHierarchy || vehicle.presetPath != null
                || !(nativeDensity.HasValue || heldGroups.Contains(vehicle.vehicleGroupType))) return;
            if (TrafficManager.Instance.IsVehicleIgnored(vehicle.GetIndex())) return;
            ClassifyVehicle(vehicle, out bool ordinary, out bool isTaxi);
            if (!ordinary || isTaxi) return;
            if (RloOverrule.RetiresNativeCar(true, true, false, false, true, false, AnyVisible(vehicle)))
            { Manager.RemoveVehicle(vehicle.GetIndex()); retired++; loads.Forget(slot); }
        }

        private readonly List<Renderer> retireRenderers = new List<Renderer>();
        private bool AnyVisible(VehicleComponent vehicle)
        {
            retireRenderers.Clear();
            vehicle.GetComponentsInChildren(false, retireRenderers);
            bool visible = false;
            for (int i = 0; i < retireRenderers.Count && !visible; i++) visible = retireRenderers[i].isVisible;
            retireRenderers.Clear();
            return visible;
        }

        private void Drive(PhysicalVehicleBody body, float seconds)
        {
            if (CommandLimit == null || body.RouteFinished) return;
            var command = CommandLimit(body);
            var corner = body.Path.Count > 0 ? resolve(body.Topology, body.Path[0]) : null;
            bool red = corner != null && corner.stop;
            var limit = OwnCarMotion.Safe(command, command.HoldPosition ? null : ObstacleAhead(body), red, body.Length - body.Along);
            var step = OwnCarMotion.Step(body.Along, body.Length, body.SpeedValue, limit, seconds);
            if (step.Moved > 1e-9)
            {
                double yaw = body.Yaw;
                var heading = Vector(body.To) - Vector(body.From); heading.y = 0;
                if (heading.sqrMagnitude > 0.0001f)
                    yaw = OwnCarMotion.Yaw(body.Yaw, Quaternion.LookRotation(heading.normalized, Vector3.up).eulerAngles.y, seconds, hold: false);
                var model = body.Instance.Model;
                var front = body.Length <= 1e-9 ? body.To : Position.Lerp(body.From, body.To, Math.Min(1, step.Along / body.Length));
                var rotation = Quaternion.Euler(0, (float)yaw, 0);
                OwnCarFootprint.Sweep(body.Position, body.Yaw, front, yaw, Point(model.MarkerOffset), model.Length, model.Width, sweep);
                foreach (var box in sweep)
                    if (Occupied(box, model.Height, body.Instance.Root.transform))
                    { body.SpeedValue = 0; return; }
                body.Yaw = yaw; body.Rotation = rotation;
            }
            body.Along = step.Along; body.SpeedValue = step.Speed;
            if (step.AtCorner && !red && body.Path.Count > 0)
            {
                int node = body.Path[0];
                if (NativeTargetPermission != null && NativeTargetPermission(body, node))
                {
                    body.RecordReached(node, body.To);
                    body.Path.RemoveAt(0);
                    if (body.Path.Count == 0) body.RouteFinished = true;
                    else
                    {
                        var next = resolve(body.Topology, body.Path[0]);
                        if (next == null) { body.RouteFinished = true; }
                        else
                        {
                            body.From = body.To; body.To = Point(next.position);
                            body.Length = Position.Distance(body.From, body.To); body.Along = 0;
                        }
                    }
                }
            }
            if (step.Moved > 1e-9) body.Instance.Place(body.Position, body.Rotation);
        }

        private readonly Collider[] overlaps = new Collider[16];
        private readonly List<CarRectangle> sweep = new List<CarRectangle>(OwnCarFootprint.MaximumSubsteps + 1);
        private static int occupancyMask = -1, movingLayers = -1;
        private bool Occupied(CarRectangle box, float height, Transform? ignore)
        {
            if (occupancyMask < 0)
            {
                movingLayers = LayerMask.GetMask("Vehicles", "AiVehicles", "PlayerVehicles", "Player", "Pedestrians", "Pedestrian", "Characters");
                occupancyMask = movingLayers | LayerMask.GetMask("Obstacles");
            }
            if (occupancyMask == 0) return false;
            var centre = Vector(box.Centre) + Vector3.up * (height / 2f + 0.2f);
            var half = new Vector3((float)box.HalfWidth, Math.Max(0.3f, height / 2f - 0.15f), (float)box.HalfLength);
            int count = Physics.OverlapBoxNonAlloc(centre, half, overlaps, Quaternion.Euler(0, (float)box.YawDegrees, 0), occupancyMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var collider = overlaps[i];
                if (collider == null || ignore != null && collider.transform.IsChildOf(ignore)) continue;
                if (IsOwnCar(collider) || (movingLayers & (1 << collider.gameObject.layer)) != 0) return true;
            }
            return false;
        }

        private readonly RaycastHit[] hits = new RaycastHit[16];
        private static int obstacleMask = -1, spawnMask = -1;
        private double? ObstacleAhead(PhysicalVehicleBody body)
        {
            if (obstacleMask < 0) obstacleMask = LayerMask.GetMask("Vehicles", "AiVehicles", "PlayerVehicles", "Player", "Obstacles", "Pedestrians", "Pedestrian", "Characters");
            if (obstacleMask == 0) return null;
            var model = body.Instance.Model;
            var forward = Vector(body.To) - Vector(body.From); forward.y = 0;
            forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : body.Rotation * Vector3.forward;
            var half = new Vector3(Math.Max(0.4f, model.Width / 2f), Math.Max(0.3f, model.Height / 2f - 0.15f), 0.25f);
            var centre = Vector(body.Position) + Vector3.up * (model.Height / 2f + 0.2f);
            float reach = (float)OwnCarMotion.LookAheadMetres(body.SpeedValue);
            int count = Physics.BoxCastNonAlloc(centre, half, forward, hits, Quaternion.LookRotation(forward, Vector3.up), reach, obstacleMask, QueryTriggerInteraction.Ignore);
            double? nearest = null;
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                if (hit.collider == null || hit.collider.transform.IsChildOf(body.Instance.Root.transform)) continue;
                if (!nearest.HasValue || hit.distance < nearest.Value) nearest = hit.distance;
            }
            return nearest;
        }

        internal const int ParkedPlacementsPerRefresh = 2, ParkedAttemptsPerRefresh = 4, ParkedCreatesPerRefresh = 1;
        internal const double ParkedRefreshMilliseconds = 2;
        private enum ParkedPlacement { Placed, Failed, Later }
        private readonly List<ParkedCar> parkedPending = new List<ParkedCar>();
        private int parkedCursor, parkedCreates;
        internal bool ShowParked(IReadOnlyList<ParkedCar> wanted, Func<string, CarState?> car)
        {
            parkedPending.Clear(); parkedCursor = 0;
            if (!Active || models == null) return true;
            var keep = parkedKeep;
            keep.Clear();
            int count = 0;
            for (int index = 0; index < wanted.Count; index++)
            {
                var entry = wanted[index];
                if (count >= maximum) break;
                if (bodies.ContainsKey(entry.CarId)) continue;
                keep.Add(entry.CarId); count++;
                if (parked.TryGetValue(entry.CarId, out var shown) && Position.Distance(shown.At, entry.At) <= .01) { if (!shown.Evicted) shown.FadeOut = double.NaN; continue; }
                parkedPending.Add(entry);
            }
            parkedScratch.Clear();
            foreach (var shown in parked.Values) parkedScratch.Add(shown);
            if (parkedScratch.Count > 0) RecheckParked(parkedScratch[parkedRecheck++ % parkedScratch.Count]);
            foreach (var shown in parkedScratch)
                if (!keep.Contains(shown.CarId) && double.IsNaN(shown.FadeOut))
                {
                    if (shown.Instance.CanFade && shown.Instance.OnScreen) shown.FadeOut = 0;
                    else ReleaseParked(shown);
                }
            parkedScratch.Clear(); keep.Clear();
            return ContinueParked(car);
        }
        internal bool ContinueParked(Func<string, CarState?> car)
        {
            if (!Active || models == null) { parkedPending.Clear(); parkedCursor = 0; return true; }
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            long budget = (long)(ParkedRefreshMilliseconds * System.Diagnostics.Stopwatch.Frequency / 1000);
            int placed = 0, attempts = 0;
            parkedCreates = 0;
            while (parkedCursor < parkedPending.Count && attempts < ParkedAttemptsPerRefresh && placed < ParkedPlacementsPerRefresh
                && (attempts == 0 || System.Diagnostics.Stopwatch.GetTimestamp() - started < budget))
            {
                var entry = parkedPending[parkedCursor];
                if (bodies.ContainsKey(entry.CarId) || parked.TryGetValue(entry.CarId, out var shown) && Position.Distance(shown.At, entry.At) <= .01)
                { parkedCursor++; continue; }
                var outcome = TryPlaceParked(entry, car);
                if (outcome == ParkedPlacement.Later) break;
                parkedCursor++; attempts++;
                if (outcome == ParkedPlacement.Placed) placed++;
            }
            if (parkedCursor < parkedPending.Count) return false;
            parkedPending.Clear(); parkedCursor = 0;
            return true;
        }
        private readonly HashSet<string> parkedKeep = new HashSet<string>(StringComparer.Ordinal);
        private ParkedPlacement TryPlaceParked(ParkedCar entry, Func<string, CarState?> car)
        {
            if (!SceneReady) return ParkedPlacement.Later;
            if (parked.TryGetValue(entry.CarId, out var shown)) ReleaseParked(shown);
            var state = car(entry.CarId);
            if (state == null || !CarAppearance.TryModel(state, modelNameList ??= () => modelNames, out string modelId)
                || !models!.TryGetValue(modelId, out var model) || model.Refused) return ParkedPlacement.Failed;
            int spot = FreeSpot(model, entry.At);
            if (spot < 0) return ParkedPlacement.Failed;
            var place = ParkingSpots.Map![spot];
            OwnCarInstance? instance;
            if (parkedCreates >= ParkedCreatesPerRefresh)
            {
                instance = holder == null ? null : pool.TakeIdle(model.Name);
                if (instance == null) return ParkedPlacement.Later;
                Paint(instance, CarAppearance.Paint(state));
            }
            else
            {
                long creations = pool.Creations;
                instance = Take(model, CarAppearance.Paint(state));
                if (pool.Creations != creations) parkedCreates++;
            }
            if (instance == null) return ParkedPlacement.Failed;
            instance.SetLayer(LayerHelper.ParkedVehiclesLayerIndex);
            instance.Root.transform.SetPositionAndRotation(Vector(place.At), Quaternion.Euler(0, (float)place.YawDegrees, 0));
            var body = new ParkedCarBody(entry.CarId, instance, entry.At, spot);
            if (instance.CanFade) instance.SetFade(0); else body.FadeIn = BodyFade.FadeInSeconds;
            ModUnityWork.Activate(instance.Root);
            parked.Add(entry.CarId, body);
            return ParkedPlacement.Placed;
        }
        private Func<IReadOnlyList<string>>? modelNameList;

        internal const double ParkingSearchMetres = 25;
        private const int ParkingChecksPerCar = 12;
        private static readonly int drivingLayer = LayerHelper.AiVehiclesLayerIndex;
        private readonly List<int> spotScratch = new List<int>();
        private int parkedRecheck;

        private int FreeSpot(OwnCarModel model, Position near)
        {
            var map = ParkingSpots.Map;
            if (map == null) return -1;
            map.Within(near, ParkingSearchMetres, spotScratch);
            int checks = 0;
            foreach (int spot in spotScratch)
            {
                if (SpotTaken(spot) || !ParkingSpots.Usable(spot)) continue;
                if (SpotClear(model, spot, null)) return spot;
                if (++checks >= ParkingChecksPerCar) break;
            }
            return -1;
        }

        private bool SpotTaken(int spot)
        {
            foreach (var car in parked.Values) if (car.Spot == spot) return true;
            return false;
        }

        private bool SpotClear(OwnCarModel model, int spot, Transform? ignore)
        {
            var place = ParkingSpots.Map![spot];
            var centre = Vector(place.At) + Vector3.up * (model.Height / 2f + 0.2f);
            var half = new Vector3(model.Width / 2f, Math.Max(0.3f, model.Height / 2f - 0.15f), model.Length / 2f);
            int count = Physics.OverlapBoxNonAlloc(centre, half, overlaps, Quaternion.Euler(0, (float)place.YawDegrees, 0),
                spotMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (overlaps[i] != null && (ignore == null || !overlaps[i].transform.IsChildOf(ignore))) return false;
            return true;
        }
        private static readonly int spotMask = LayerMask.GetMask("ParkedVehicles", "Vehicles", "AiVehicles", "PlayerVehicles", "Player", "Human", "Obstacles");

        private void RecheckParked(ParkedCarBody car)
        {
            if (!car.Instance.Live || !double.IsNaN(car.FadeOut)) return;
            if (ParkingSpots.Map == null || !ParkingSpots.Usable(car.Spot) || !SpotClear(car.Instance.Model, car.Spot, car.Instance.Root.transform)) { car.Evicted = true; LeaveParked(car); }
        }

        internal bool RemoveParked(Transform part)
        {
            foreach (var car in parked.Values)
                if (car.Instance.Live && part.IsChildOf(car.Instance.Root.transform)) { ReleaseParked(car); return true; }
            return false;
        }

        private void LeaveParked(ParkedCarBody car)
        {
            if (car.Instance.Live && car.Instance.CanFade && car.Instance.OnScreen) { if (double.IsNaN(car.FadeOut)) car.FadeOut = 0; }
            else ReleaseParked(car);
        }

        private void FadeParked(float seconds)
        {
            parkedScratch.Clear();
            foreach (var value in parked.Values) parkedScratch.Add(value);
            foreach (var car in parkedScratch)
            {
                if (!car.Instance.Live) { parked.Remove(car.CarId); continue; }
                if (!double.IsNaN(car.FadeOut))
                {
                    car.FadeOut += seconds;
                    float alpha = BodyFade.Out(car.FadeOut);
                    if (alpha <= 0) { ReleaseParked(car); continue; }
                    car.Instance.SetFade(alpha);
                }
                else if (car.FadeIn < BodyFade.FadeInSeconds)
                {
                    car.FadeIn += seconds;
                    car.Instance.SetFade(BodyFade.In(car.FadeIn));
                }
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            try { Disable(); }
            finally
            {
                disposed = true;
                pool.Clear();
                if (holder != null && ReferenceEquals(OwnHolder, holder.transform)) OwnHolder = null;
                if (holder != null) ModUnityWork.Destroy(holder);
                holder = null;
            }
        }
    }
}
