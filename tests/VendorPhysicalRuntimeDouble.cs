using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PersistentCity.Core;
using UnityEngine;

namespace UnityEngine
{
    public partial struct Vector3
    {
        public static Vector3 up => new(0, 1, 0);
        public float sqrMagnitude => x*x + y*y + z*z;
        public void Normalize() { float n = MathF.Sqrt(sqrMagnitude); if (n > 0) { x /= n; y /= n; z /= n; } }
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x+b.x, a.y+b.y, a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x-b.x, a.y-b.y, a.z-b.z);
        public static Vector3 operator -(Vector3 a) => new(-a.x, -a.y, -a.z);
        public static Vector3 operator *(Vector3 a, float b) => new(a.x*b, a.y*b, a.z*b);
        public static float Distance(Vector3 a, Vector3 b) => MathF.Sqrt((a-b).sqrMagnitude);
        public static Vector3 ProjectOnPlane(Vector3 a, Vector3 _) => new(a.x, 0, a.z);
        public static Vector3 Cross(Vector3 a, Vector3 b) => new(a.y*b.z-a.z*b.y, a.z*b.x-a.x*b.z, a.x*b.y-a.y*b.x);
    }
    public struct Vector2
    {
        private readonly float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public float magnitude => MathF.Sqrt(x*x+y*y);
    }
    public static class Mathf { public static float Abs(float value) => MathF.Abs(value); }
    public static class Time
    {
        public static int frameCount;
        public static float unscaledTime, unscaledDeltaTime = 0.1f, deltaTime = 0.1f;
        public static void Next(float seconds = 0.3f) { frameCount++; unscaledTime += seconds; unscaledDeltaTime = deltaTime = seconds; }
    }
    public sealed partial class Transform
    {
        public Vector3 position, forward = new(0, 0, 1), lossyScale = new(1, 1, 1);
        public object? Component;
        public T? GetComponent<T>() where T : class => Component as T;
    }
    public sealed class CapsuleCollider { public float height = 1.8f; }
    public sealed class Camera { public Vector3 WorldToScreenPoint(Vector3 p) => p; }
    public struct Rect { public Rect(float x, float y, float width, float height) { } }
    public static class Screen { public static int height => 1000; }
}
namespace UnityEngine.AI
{
    public struct NavMeshQueryFilter { }
    public enum NavMeshPathStatus { PathComplete, PathInvalid }
    public sealed class NavMeshPath { public NavMeshPathStatus status = NavMeshPathStatus.PathComplete; }
    public sealed class NavMeshAgent
    {
        public bool isStopped = true, hasPath, isPathStale;
        public Vector3 velocity;
        public void ResetPath() { hasPath = false; }
    }
    public static partial class NavMesh
    {
        public static Func<Vector3, Vector3?>? Sample;
        public static Func<Vector3, Vector3, bool>? Blocked;
        public static int Samples;
        public static bool SamplePosition(Vector3 p, out NavMeshHit hit, float radius, NavMeshQueryFilter _)
        {
            Samples++;
            var point = Sample == null ? (Vector3?)p : Sample(p);
            hit = new NavMeshHit { position = point ?? default };
            return point.HasValue;
        }
        public static bool CalculatePath(Vector3 a, Vector3 b, NavMeshQueryFilter _, NavMeshPath path)
        { path.status = NavMeshPathStatus.PathComplete; return true; }
        public static bool Raycast(Vector3 a, Vector3 b, out NavMeshHit hit, NavMeshQueryFilter _)
        { hit = default; return Blocked?.Invoke(a, b) == true; }
        public static void Reset() { Sample = null; Blocked = null; Samples = 0; }
    }
}
namespace Buildings
{
    public sealed class CityManager
    {
        public static CityManager? Instance { get; set; }
        public readonly List<CityBuildingController> cityBuildingControllers = new();
    }
    public sealed partial class CityBuildingController { public readonly List<Door> entranceDoors = new(); }
    public sealed class Door { public readonly Transform doorTransform = new(); }
}
namespace GleyTrafficSystem
{
    public sealed class Waypoint { public int maxSpeed; }
}
namespace BAModAPI
{
    public interface IModLogger { void Info(string value); void Warn(string value); }
}
namespace BigAmbitions.DayNightCycle
{
    public static class RainHelper { public static bool IsRaining => false; }
}
namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        internal StreetFoodVendorMarket? vendorMarket;
    }
    internal static class WalkingRoutes
    {
        internal static UnityEngine.AI.NavMeshQueryFilter DryFilter => default;
    }
    internal static class BuildingManager { internal static bool IsInsideBuilding { get; set; } }
    internal static class RainHelper { internal static bool isRaining => false; }
    internal static class NativeTravelPace
    {
        internal static bool HiddenTravel { get; set; }
        internal static bool Paused { get; set; }
        internal static Position Focus = new(100, 0, 0);
        internal static double WalkingMetresPerSecond => 1.4;
        internal static double TrailingMinutes { get; set; }
    }
    internal static class NativeInteriorCityView
    {
        internal static bool Configured { get; set; }
        internal static readonly InteriorViewState State = new();
        internal static double AdmissionRadius(double r) => r;
        internal static double ReleaseRadius(double r) => r * 1.2;
        internal static int Pedestrians(int n) => n;
        internal static int Vehicles(int n) => n;
        internal static void Suspend() { }
    }
    internal sealed class AmbientPedestrians : IDisposable
    {
        internal static readonly HashSet<string> Reserved = new();
        internal static AmbientPedestrians? Last;
        internal AmbientPedestrians(Assembly? _, object __) { Last = this; }
        internal bool Active { get; private set; }
        internal bool Ready => true;
        internal string LastError => "";
        internal long Resumed => 0;
        internal bool IsReserved(string id) => Reserved.Contains(id);
        internal void Activate() { Active = true; }
        internal void Update() { }
        internal int DisposeSlices, RestoreSlices = 1;
        internal bool DisposeSome(long deadline) { DisposeSlices++; Active = false; return DisposeSlices >= RestoreSlices; }
        public void Dispose() { Active = false; }
    }
    internal sealed class MultimodalRoutes
    {
        internal static bool CarSamples;
        internal bool ReadyForPopulation => true;
        internal double? EstimatesUntil;
        internal Func<Position, Position, Route?> RealWalk = (_, _) => null;
        internal object ResolveWaypoint(int _) => new();
        internal bool TryPhysicalRoadSample(CitizenState c, PhysicalJourneySample s, out PhysicalRoadSample sample)
        { sample = new PhysicalRoadSample { Position = s.Position }; return CarSamples; }
    }
    internal struct PhysicalRoadSample { internal Position Position; }
    internal sealed class PhysicalVehicles : IDisposable
    {
        internal static PhysicalVehicles? Last;
        private readonly int maximum;
        internal readonly Dictionary<string, PhysicalVehicleBody> Active = new();
        internal int Acquisitions;
        internal PhysicalVehicles(Func<int, object> _, int maximum) { this.maximum = maximum; Last = this; }
        internal Func<PhysicalVehicleBody, PhysicalTrafficCommandLimit>? CommandLimit;
        internal Func<PhysicalVehicleBody, int, bool>? NativeTargetPermission;
        internal bool Ready => true;
        internal string LastError => "";
        internal string LastAdmissionResident => "";
        internal string LastAdmissionStage => "";
        internal string LastAdmissionError => "";
        internal string OwnershipDiagnostics => "ownCars=" + Active.Count + ", parkedCars=" + Parked.Count;
        internal readonly Dictionary<string, (ParkedCar Car, CarState? State)> Parked = new();
        internal int ParkedRefreshes;
        internal int ParkedPlacementLimit = int.MaxValue, ParkedAttemptLimit = int.MaxValue, LastParkedAttempts, MaximumParkedAttempts;
        internal readonly HashSet<string> Blocked = new();
        private readonly List<ParkedCar> parkedPending = new();
        private Func<string, CarState?>? parkedCar;
        private int parkedCursor;
        internal int ParkedContinuations;
        internal bool ShowParked(IReadOnlyList<ParkedCar> wanted, Func<string, CarState?> car)
        {
            ParkedRefreshes++;
            var keep = new HashSet<string>();
            parkedPending.Clear(); parkedCursor = 0;
            foreach (var entry in wanted)
            {
                if (Active.Values.Any(b => b.CarId == entry.CarId)) continue;
                keep.Add(entry.CarId);
                if (Parked.TryGetValue(entry.CarId, out var shown) && Position.Distance(shown.Car.At, entry.At) <= .01) continue;
                parkedPending.Add(entry);
            }
            foreach (var id in Parked.Keys.Where(id => !keep.Contains(id)).ToList()) Parked.Remove(id);
            parkedCar = car;
            LastParkedAttempts = 0;
            return Place(car);
        }
        internal bool ContinueParked(Func<string, CarState?> car) { ParkedContinuations++; LastParkedAttempts = 0; return Place(car); }
        private bool Place(Func<string, CarState?> car)
        {
            int placed = 0, attempts = 0;
            while (parkedCursor < parkedPending.Count && attempts < ParkedAttemptLimit && placed < ParkedPlacementLimit)
            {
                var entry = parkedPending[parkedCursor++];
                attempts++;
                Parked.Remove(entry.CarId);
                if (Blocked.Contains(entry.CarId)) continue;
                Parked[entry.CarId] = (entry, car(entry.CarId)); placed++;
            }
            LastParkedAttempts = attempts; MaximumParkedAttempts = Math.Max(MaximumParkedAttempts, attempts);
            if (parkedCursor < parkedPending.Count) return false;
            parkedPending.Clear(); parkedCursor = 0;
            return true;
        }
        internal bool Activate() => true;
        internal void AssertHealthy() { }
        internal void Update() { }
        internal bool TryAcquire(CitizenState c, PhysicalRoadSample s, out PhysicalVehicleBody? body)
        {
            body = null;
            if (Active.ContainsKey(c.Identity.Id) || Active.Count >= maximum) return false;
            body = new PhysicalVehicleBody(c.Identity.Id, s.Position) { CarId = c.Car?.Id ?? "" }; Active.Add(c.Identity.Id, body); Acquisitions++;
            Parked.Remove(body.CarId);
            return true;
        }
        internal void Release(PhysicalVehicleBody body)
        {
            if (!Active.TryGetValue(body.CitizenId, out var current) || !ReferenceEquals(current, body)) return;
            if (body.Valid) body.SetFade(1);
            Active.Remove(body.CitizenId); body.Valid = false;
        }
        internal static float LastStepSeconds = 1 / 60f;
        internal bool? NativeRed(PhysicalVehicleBody body) => body.NativeRed;
        internal void Drive(float seconds, double speed, Func<PhysicalVehicleBody, Position?>? corner = null)
        {
            LastStepSeconds = seconds;
            foreach (var body in new List<PhysicalVehicleBody>(Active.Values))
            {
                if (!body.Valid || CommandLimit == null) continue;
                var limit = CommandLimit(body);
                double step = limit.HoldPosition ? 0 : Math.Min(limit.MaximumAdvance, speed * body.Pace * seconds);
                var d = limit.Direction;
                body.Moved = step;
                body.Position = new Position(body.Position.X + d.X * step, body.Position.Y + d.Y * step, body.Position.Z + d.Z * step);
                var at = corner?.Invoke(body);
                if (at.HasValue && Position.Distance(body.Position, at.Value) <= 1e-6) body.Reach(at.Value);
            }
        }
        internal int ReleaseSlices;
        internal bool ReleaseSome(long deadline)
        {
            ReleaseSlices++;
            foreach (var body in Active.Values) body.Valid = false;
            Active.Clear();
            return true;
        }
        public void Dispose() { foreach (var body in Active.Values) body.Valid = false; Active.Clear(); }
    }
    internal sealed class PhysicalVehicleBody
    {
        internal PhysicalVehicleBody(string citizenId, Position at) { CitizenId = citizenId; Position = at; }
        internal Position Position;
        internal string CitizenId { get; }
        internal string CarId = "";
        internal bool Valid = true;
        internal double Pace = 1, Moved;
        private readonly Queue<Position> reached = new();
        internal void Reach(Position corner) { if (reached.Count == 0 || Position.Distance(reached.Peek(), corner) > .01) reached.Enqueue(corner); }
        internal bool TryPeekReached(Position p, out Position marker)
        {
            marker = default;
            if (!Valid || reached.Count == 0 || Position.Distance(reached.Peek(), p) > .01) return false;
            marker = reached.Peek(); return true;
        }
        internal bool ConsumeReached(Position p) { if (!TryPeekReached(p, out _)) return false; reached.Dequeue(); return true; }
        internal double Speed => Moved / Math.Max(1e-6, PhysicalVehicles.LastStepSeconds);
        internal bool OnScreen;
        internal bool CanFade;
        internal float Alpha = 1;
        internal readonly List<float> Fades = new();
        internal void SetFade(float alpha) { Alpha = alpha; Fades.Add(alpha); }
        internal bool? NativeRed;
    }
    internal sealed class Actor
    {
        internal readonly Transform transform = new();
        internal string ResidentId = "", DonorId = "", SurnameDonorId = "", PersonaDonorId = "", DonorKind = "";
        internal int IdentityPolicyVersion;
        internal void Show(string residentId, in IdentityDonor donor)
        {
            ResidentId = residentId; DonorId = donor.AppearanceId; SurnameDonorId = donor.SurnameId; PersonaDonorId = donor.PersonaId;
            DonorKind = DonorKinds.Name(donor.Kind); IdentityPolicyVersion = donor.PolicyVersion;
        }
        internal void Clear() { ResidentId = ""; DonorId = ""; SurnameDonorId = ""; PersonaDonorId = ""; DonorKind = ""; IdentityPolicyVersion = 0; }
    }
    internal sealed class PhysicalPedestrianBody
    {
        internal PhysicalPedestrianBody(Actor actor, string id, long generation)
        { Character = actor; IdentityId = id; Generation = generation; }
        internal readonly Actor Character;
        internal readonly UnityEngine.AI.NavMeshAgent Agent = new();
        internal CapsuleCollider? Capsule => null;
        internal readonly string IdentityId;
        internal readonly long Generation;
        internal bool Valid = true;
        internal Position Position => Point(Character.transform.position);
        internal Position Velocity => Valid ? Point(Agent.velocity) : default;
        internal Position Target, Facing;
        internal static Func<Position, bool>? Unreachable;
        internal static long PathQueries;
        internal bool SetPathTarget(Position p, double _, double __ = 0.3)
        { PathQueries++; if (Unreachable?.Invoke(p) == true) return false; Target = p; Agent.hasPath = true; Agent.isPathStale = false; Stopped = false; Agent.isStopped = NativeTravelPace.Paused; return true; }
        internal bool SetTarget(Position p, double speed) { SetTargets++; return SetPathTarget(p, speed); }
        internal int SetTargets;
        internal bool TryProjectPose(Position p, out Position projected)
        {
            projected = p;
            if (!UnityEngine.AI.NavMesh.SamplePosition(Vector(p), out var hit, 0.5f, default(UnityEngine.AI.NavMeshQueryFilter))) return false;
            projected = Point(hit.position); return true;
        }
        internal bool Stopped = true;
        internal void Stop(bool value) { Stopped = value; Agent.isStopped = value || NativeTravelPace.Paused; }
        internal bool HeldAtCrossing { get; set; }
        internal bool AllowStartJog { get; set; } = true;
        internal bool Jogging { get; set; }
        internal bool OnCrosswalk { get; set; }
        internal bool HasPath => Valid && Agent.hasPath && !Agent.isPathStale;
        internal double Speed;
        internal int Warps;
        internal bool OnScreen;
        internal void Pace(double v) { Speed = v > 0 ? v : 0; Stopped = !(v > 0); Agent.isStopped = Stopped || NativeTravelPace.Paused; }
        internal float Alpha = 1;
        internal bool CanFade = true;
        internal readonly List<float> Fades = new();
        internal void SetFade(float alpha) { Alpha = alpha; Fades.Add(alpha); }
        internal bool Warp(Position p) { Character.transform.position = Vector(p); Agent.hasPath = false; Stopped = true; Agent.isStopped = true; Warps++; return true; }
        internal void Face(Position p) { Facing = p; }
        internal void FaceToward(Position p, float _) { Facing = p; }
        internal int DoorOpenStarts, DoorOpenEnds, DoorPoseApplies;
        internal DoorOpenPose DoorPose;
        internal void BeginDoorOpen() { DoorOpenStarts++; }
        internal void EndDoorOpen() { DoorOpenEnds++; DoorPose = default; }
        internal void SetDoorPose(DoorOpenPose pose) { DoorPose = pose; }
        internal void ApplyDoorPose() { if (DoorPose.Active) DoorPoseApplies++; }
        internal void Tick() { if (Valid) Agent.isStopped = Stopped || NativeTravelPace.Paused; }
        internal static Vector3 Vector(Position p) => new((float)p.X, (float)p.Y, (float)p.Z);
        internal static Position Point(Vector3 p) => new(p.x, p.y, p.z);
    }
    internal sealed class PhysicalPedestrians : IDisposable
    {
        internal static PhysicalPedestrians? Last;
        private readonly int maximum;
        private readonly Stack<Actor> idle = new();
        internal readonly Dictionary<string, PhysicalPedestrianBody> Active = new();
        internal readonly List<(CitizenIdentity Identity, Actor Actor, long Generation)> Acquisitions = new();
        private int actors;
        private long generation;
        internal PhysicalPedestrians(Transform _, int maximum) { this.maximum = maximum; Last = this; }
        internal static Func<Position, bool>? VisiblePoint;
        internal static bool AppearOnScreen;
        internal Action? BeforeNavigation { get; set; }
        internal bool GrowIntegrating { get; set; }
        internal static readonly GcGrowLedger Grows = new();
        internal long AppearanceBuilds => Acquisitions.Count;
        internal long AppearanceReuses => 0;
        internal string LookDiagnostics => AppearanceBuilds + " built/" + AppearanceReuses + " reused";
        internal bool LastDeferred => false;
        internal static Func<CitizenIdentity, bool>? Defer;
        internal int DeferChecks, AcquireCalls;
        internal long AppearanceDeferred { get; private set; }
        internal void NoteDeferred() => AppearanceDeferred++;
        internal bool WouldDefer(CitizenIdentity identity) { DeferChecks++; return Defer?.Invoke(identity) == true; }
        internal bool Visible(Position at) => VisiblePoint?.Invoke(at) == true;
        internal int TrimCalls;
        internal bool TrimIdle(double seconds) { TrimCalls++; return false; }
        internal bool TryAcquire(CitizenIdentity identity, Position position, out PhysicalPedestrianBody? body, bool immediate = false, IdentityDonor donor = default)
        {
            body = null; AcquireCalls++;
            if (Active.ContainsKey(identity.Id) || Active.Count >= maximum) return false;
            Actor actor;
            if (idle.Count > 0) actor = idle.Pop();
            else { if (actors >= maximum) return false; actors++; actor = new(); }
            actor.transform.position = PhysicalPedestrianBody.Vector(position);
            actor.Show(identity.Id, donor);
            body = new(actor, identity.Id, ++generation) { OnScreen = AppearOnScreen }; Active.Add(identity.Id, body);
            Acquisitions.Add((identity, actor, generation)); return true;
        }
        internal double Minute { get; set; } = double.NaN;
        internal readonly List<(string Id, double Wanted)> Released = new();
        internal void Release(PhysicalPedestrianBody body) => Release(body, double.PositiveInfinity);
        internal void Release(PhysicalPedestrianBody body, double wanted)
        {
            if (!Active.TryGetValue(body.IdentityId, out var current) || !ReferenceEquals(current, body)) return;
            Released.Add((body.IdentityId, wanted));
            Active.Remove(body.IdentityId); body.Valid = false; body.Character.Clear(); idle.Push(body.Character);
        }
        public void Dispose() { foreach (var body in Active.Values) body.Valid = false; Active.Clear(); }
    }
    internal sealed partial class PhysicalPopulation { }
    internal struct ResidentPickAccumulator
    {
        internal bool Found;
        internal string? Id;
        internal long Generation;
        private float bestScore, bestDepth;
        internal static bool Hit(float x, float y, float fx, float fy, float hx, float hy, float width, out float score)
        {
            float cx = (fx + hx) * 0.5f, minY = Math.Min(fy, hy), maxY = Math.Max(fy, hy);
            if (Math.Abs(x - cx) <= width && y >= minY && y <= maxY) { score = Math.Abs(x - cx); return true; }
            score = 0; return false;
        }
        internal void Consider(string id, long generation, float score, float depth)
        {
            if (Found && (score > bestScore || score == bestScore && depth >= bestDepth)) return;
            Found = true; Id = id; Generation = generation; bestScore = score; bestDepth = depth;
        }
    }
}
