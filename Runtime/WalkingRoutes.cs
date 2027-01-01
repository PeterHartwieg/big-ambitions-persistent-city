using System;
using Stopwatch = System.Diagnostics.Stopwatch;
using Extensions;
using PersistentCity.Core;
using UnityEngine;
using UnityEngine.AI;

namespace PersistentCity.Runtime
{
    internal sealed class WalkingRoutes : IRoutePlanner, IWalkingQuoteOperation
    {
        public NativeRouteMetrics Metrics { get; } = new NativeRouteMetrics();
        private static readonly double MillisecondsPerTick = 1000.0 / Stopwatch.Frequency;
        private const int MaxLegs = 512;
        private const float EndpointTolerance = 0.05f;
        private readonly double metresPerGameMinute;
        private readonly Func<Position, Position, bool>? publicSegment;
        private WalkPathCache<CachedPath> cache = new WalkPathCache<CachedPath>();
        private readonly NavMeshPath navigation = new NavMeshPath();
        private Vector3[] corners = new Vector3[64], partCorners = new Vector3[64];
        private bool quoteOperation;
        private CachedPath? observed;
        private WalkPathKey observedKey;
        private NavMeshQueryFilter observedFilter;

        public WalkingRoutes(double metresPerGameMinute = 84, Func<Position, Position, bool>? publicSegment = null)
        {
            if (!Position.Finite(metresPerGameMinute) || metresPerGameMinute <= 0) throw new ArgumentOutOfRangeException(nameof(metresPerGameMinute));
            this.metresPerGameMinute = metresPerGameMinute;
            this.publicSegment = publicSegment;
        }

        public void Clear() { DropGeometry(); observed = null; }
        internal object RetainedPaths => cache.Retained;
        internal const int RetainedPathLimit = WalkPathCache<object>.DefaultLimit;
        private void DropGeometry() { cache.Clear(); Metrics.WalkingCacheClears++; Generation++; }
        private void DistrustGeometry() { cache.Distrust(); Metrics.WalkingCacheDistrusts++; Generation++; }
        internal void BeginPathEpoch() { cache.BeginEpoch(); observed = null; Generation++; }
        internal void AdoptPaths(WalkingRoutes previous)
        {
            cache = previous.cache; previous.cache = new WalkPathCache<CachedPath>();
            Generation++;
        }

        internal bool WarmPath(Position from, Position to, double toleranceMetres)
        {
            if (!from.IsFinite || !to.IsFinite || !FitsVector(from) || !FitsVector(to) || Position.Distance(from, to) > toleranceMetres) return false;
            var key = new WalkPathKey(from, to);
            if (!cache.NeedsWork(key)) return false;
            var path = Calculate(from, to, DryFilter);
            cache.Put(key, path, path.Route != null);
            Metrics.WalkingPathsWarmed++;
            return true;
        }

        internal double KnownMinutes(Position from, Position to, double toleranceMetres)
            => cache.TryGet(new WalkPathKey(from, to), out CachedPath? path) && path!.Route != null && path.Metres <= toleranceMetres
                ? path.Metres / metresPerGameMinute : double.PositiveInfinity;

        private CachedPath AtPace(WalkPathKey key, CachedPath path)
        {
            if (path.Route == null || path.MetresPerGameMinute == metresPerGameMinute) return path;
            var route = new Route(new RouteLegs(path.Route.Legs.Count));
            foreach (var leg in path.Route.Legs)
            {
                double length = Position.Distance(leg.From, leg.To);
                route.Legs.Add(new RouteLeg { From = leg.From, To = leg.To, Mode = TravelMode.Walk,
                    Minutes = length < 0.000001 ? leg.Minutes : length / metresPerGameMinute });
            }
            var paced = new CachedPath(TransportComposition.Shared(route), path.Metres, metresPerGameMinute);
            cache.Replace(key, paced);
            return paced;
        }

        public long Generation { get; private set; }
        internal bool TrustKnownPaths { get; set; }

        public void BeginWalkingQuote()
        {
            if (quoteOperation) throw new InvalidOperationException("Walking quote operation cannot be nested.");
            quoteOperation = true; observed = null;
        }
        public void EndWalkingQuote() { quoteOperation = false; observed = null; }

        internal static NavMeshQueryFilter DryFilter
        {
            get
            {
                var filter = NavMeshHelper.NpcNavMeshFilter;
                filter.areaMask &= ~NavMeshHelper.SwimmingAreaMask;
                return filter;
            }
        }

        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
            => PlanShared(from, to, departureMinute, preferences) is Route shared ? TransportComposition.Copy(shared) : null;

        internal Route? PlanShared(Place from, Place to, double departureMinute, TravelPreferences preferences)
        {
            Metrics.WalkingRequests++;
            if (from == null || to == null || preferences == null || !from.Position.IsFinite || !to.Position.IsFinite
                || !Position.Finite(departureMinute) || departureMinute < 0 || !Position.Finite(preferences.WalkingToleranceMetres) || preferences.WalkingToleranceMetres < 0
                || !FitsVector(from.Position) || !FitsVector(to.Position)) { Metrics.WalkingInvalidInputs++; return null; }
            if (Position.Distance(from.Position, to.Position) > preferences.WalkingToleranceMetres) { Metrics.WalkingDistanceRejects++; return null; }
            var key = new WalkPathKey(from.Position, to.Position);
            if (!cache.TryGet(key, out CachedPath? path))
            {
                Metrics.WalkingCacheMisses++; Metrics.WalkingCalculations++;
                long started = Stopwatch.GetTimestamp();
                try { path = Observe(from.Position, to.Position); }
                finally
                {
                    double elapsed = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTick;
                    Metrics.WalkingCalculationMilliseconds += elapsed;
                    Metrics.MaximumWalkingCalculationMilliseconds = Math.Max(Metrics.MaximumWalkingCalculationMilliseconds, elapsed);
                }
                if (path.Route == null) Metrics.WalkingFailedCalculations++;
                long evictions = cache.Evictions;
                cache.Put(key, path, path.Route != null);
                Metrics.WalkingCacheEvictions += cache.Evictions - evictions;
            }
            else
            {
                Metrics.WalkingCacheHits++;
                path = AtPace(key, path!);
                if (path.Route == null) Metrics.WalkingNegativeCacheHits++;
            }
            if (path.Route == null || path.Metres > preferences.WalkingToleranceMetres) return null;
            if (publicSegment != null) foreach (var leg in path.Route.Legs) if (!publicSegment(leg.From, leg.To)) return null;
            return path.Route;
        }

        internal Route? Estimated(Place from, Place to, double departureMinute, TravelPreferences preferences)
            => cache.Contains(new WalkPathKey(from.Position, to.Position)) ? PlanShared(from, to, departureMinute, preferences)
                : EstimatedRoutes.Walk(from.Position, to.Position, metresPerGameMinute, preferences.WalkingToleranceMetres);

        private CachedPath Observe(Position from, Position to)
        {
            var filter = DryFilter;
            if (!quoteOperation) return Calculate(from, to, filter);
            var key = new WalkPathKey(from, to);
            if (observed != null && observedKey.Equals(key)
                && observedFilter.agentTypeID == filter.agentTypeID && observedFilter.areaMask == filter.areaMask)
            { Metrics.NavMeshPathReuses++; return observed; }
            observed = null;
            var path = Calculate(from, to, filter);
            observed = path; observedKey = key; observedFilter = filter;
            return path;
        }

        private const int MaximumPathParts = 12;
        private const double MinimumPartMetres = 5;

        private bool Query(Vector3 from, Vector3 to, NavMeshQueryFilter filter)
        {
            Metrics.NavMeshPathQueries++;
            long pathCpu = ThreadCpuClock.Available ? ThreadCpuClock.Nanoseconds() : -1;
            long pathStarted = Stopwatch.GetTimestamp();
            try { return NavMesh.CalculatePath(from, to, filter, navigation); }
            finally
            {
                double elapsed = (Stopwatch.GetTimestamp() - pathStarted) * MillisecondsPerTick;
                long pathCpuEnd = pathCpu >= 0 ? ThreadCpuClock.Nanoseconds() : -1;
                Metrics.NavMeshPathCpuMilliseconds += pathCpu >= 0 && pathCpuEnd >= pathCpu ? Math.Min(elapsed, (pathCpuEnd - pathCpu) / 1e6) : elapsed;
                Metrics.NavMeshPathMilliseconds += elapsed;
                Metrics.MaximumNavMeshPathMilliseconds = Math.Max(Metrics.MaximumNavMeshPathMilliseconds, elapsed);
            }
        }

        private int Append(int count)
        {
            int added = navigation.GetCornersNonAlloc(partCorners);
            while (added == partCorners.Length && partCorners.Length <= MaxLegs + 1)
            {
                partCorners = new Vector3[partCorners.Length * 2];
                added = navigation.GetCornersNonAlloc(partCorners);
            }
            int skip = count > 0 && added > 0 ? 1 : 0, total = count + added - skip;
            if (total > corners.Length) Array.Resize(ref corners, Math.Max(total, corners.Length * 2));
            if (added > skip) Array.Copy(partCorners, skip, corners, count, added - skip);
            return total;
        }

        private CachedPath Calculate(Position from, Position to, NavMeshQueryFilter filter)
        {
            if (!Sample(from, out NavMeshHit start, filter)
                || !Sample(to, out NavMeshHit end, filter)
                || !Point(start.position).IsFinite || !Point(end.position).IsFinite
                || Position.Distance(from, Point(start.position)) > EndpointTolerance || Position.Distance(to, Point(end.position)) > EndpointTolerance)
                return new CachedPath(null, 0);
            if (Position.Distance(from, to) < 0.000001)
            {
                var stationary = new Route(new RouteLegs(1));
                stationary.Legs.Add(new RouteLeg { From = from, To = to, Minutes = 0.01, Mode = TravelMode.Walk });
                return new CachedPath(TransportComposition.Shared(stationary), 0, metresPerGameMinute);
            }
            int count = 0;
            var at = start.position; double left = double.PositiveInfinity;
            for (int part = 0; ; part++)
            {
                if (part >= MaximumPathParts || !Query(at, end.position, filter)) return new CachedPath(null, 0);
                count = Append(count);
                if (navigation.status == NavMeshPathStatus.PathComplete) break;
                if (navigation.status != NavMeshPathStatus.PathPartial || count < 2 || count > MaxLegs + 1) return new CachedPath(null, 0);
                at = corners[count - 1];
                double remaining = Position.Distance(Point(at), Point(end.position));
                if (!(remaining <= left - MinimumPartMetres)) return new CachedPath(null, 0);
                left = remaining;
            }
            if (count < 2 || count > MaxLegs + 1
                || !Point(corners[0]).IsFinite || !Point(corners[count - 1]).IsFinite
                || Position.Distance(from, Point(corners[0])) > EndpointTolerance || Position.Distance(to, Point(corners[count - 1])) > EndpointTolerance)
                return new CachedPath(null, 0);
            var route = new Route(new RouteLegs(count - 1));
            Position previous = from;
            double metres = 0;
            for (int i = 1; i < count; i++)
            {
                Position next = i == count - 1 ? to : Point(corners[i]);
                if (!next.IsFinite) return new CachedPath(null, 0);
                double length = Position.Distance(previous, next);
                if (!Position.Finite(length)) return new CachedPath(null, 0);
                if (length > 0.000001)
                {
                    double minutes = length / metresPerGameMinute;
                    if (!Position.Finite(minutes) || minutes <= 0 || minutes > 1000000) return new CachedPath(null, 0);
                    route.Legs.Add(new RouteLeg { From = previous, To = next, Minutes = minutes, Mode = TravelMode.Walk });
                    metres += length; previous = next;
                }
            }
            if (route.Legs.Count == 0 || route.Legs.Count > MaxLegs || !Position.Finite(metres) || !Position.Finite(route.Minutes)) return new CachedPath(null, 0);
            return new CachedPath(TransportComposition.Shared(route), metres, metresPerGameMinute);
        }

        public bool IsWalkingQuoteValid(Place from, Place to, Route route, TravelPreferences preferences)
        {
            Metrics.WalkingQuoteChecks++;
            long started = Stopwatch.GetTimestamp(); bool valid = false;
            try { valid = ValidateQuote(from, to, route, preferences); return valid; }
            finally
            {
                if (!valid) Metrics.WalkingQuoteRejected++;
                double elapsed = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTick;
                Metrics.WalkingQuoteCheckMilliseconds += elapsed;
                Metrics.MaximumWalkingQuoteCheckMilliseconds = Math.Max(Metrics.MaximumWalkingQuoteCheckMilliseconds, elapsed);
            }
        }

        private bool ValidateQuote(Place from, Place to, Route route, TravelPreferences preferences)
        {
            if (from == null || to == null || route?.Legs == null || preferences == null
                || !from.Position.IsFinite || !to.Position.IsFinite || !FitsVector(from.Position) || !FitsVector(to.Position)
                || !Position.Finite(preferences.WalkingToleranceMetres) || preferences.WalkingToleranceMetres < 0
                || route.Legs.Count == 0 || route.Legs.Count > MaxLegs) return false;
            Position previous = from.Position; double metres = 0;
            foreach (var leg in route.Legs)
            {
                if (leg == null || leg.Mode != TravelMode.Walk || !leg.From.IsFinite || !leg.To.IsFinite
                    || !FitsVector(leg.From) || !FitsVector(leg.To) || Position.Distance(previous, leg.From) > .001
                    || !Position.Finite(leg.Minutes) || leg.Minutes <= 0) return false;
                double length = Position.Distance(leg.From, leg.To);
                double expected = length < .000001 ? .01 : length / metresPerGameMinute;
                if (!Position.Finite(length) || Math.Abs(leg.Minutes - expected) > .000001) return false;
                metres += length;
                if (metres > preferences.WalkingToleranceMetres) return false;
                if (publicSegment != null && !publicSegment(leg.From, leg.To))
                { DistrustGeometry(); return false; }
                previous = leg.To;
            }
            if (Position.Distance(previous, to.Position) > .001) return false;
            var key = new WalkPathKey(from.Position, to.Position);
            var observedPath = TrustKnownPaths && cache.TryGet(key, out CachedPath? known) ? AtPace(key, known!) : Observe(from.Position, to.Position);
            var current = observedPath.Route;
            if (current == null || current.Legs.Count != route.Legs.Count)
            { DistrustGeometry(); cache.Put(key, observedPath, current != null); return false; }
            for (int i = 0; i < current.Legs.Count; i++)
            {
                var fresh = current.Legs[i]; var quoted = route.Legs[i];
                if (Position.Distance(fresh.From, quoted.From) > .001 || Position.Distance(fresh.To, quoted.To) > .001
                    || (publicSegment != null && !publicSegment(fresh.From, fresh.To)))
                { DistrustGeometry(); cache.Put(key, observedPath, current != null); return false; }
                if (Math.Abs(fresh.Minutes - quoted.Minutes) > .000001) return false;
            }
            return true;
        }

        private bool Sample(Position position, out NavMeshHit hit, NavMeshQueryFilter filter)
        {
            Metrics.NavMeshSampleQueries++;
            return NavMesh.SamplePosition(Vector(position), out hit, EndpointTolerance, filter);
        }

        private static Position Point(Vector3 value) => new Position(value.x, value.y, value.z);
        private static Vector3 Vector(Position value) => new Vector3((float)value.X, (float)value.Y, (float)value.Z);
        private static bool FitsVector(Position value) => Math.Abs(value.X) <= float.MaxValue && Math.Abs(value.Y) <= float.MaxValue && Math.Abs(value.Z) <= float.MaxValue;
        private sealed class CachedPath
        {
            public CachedPath(Route? route, double metres, double metresPerGameMinute = 0)
            { Route = route; Metres = metres; MetresPerGameMinute = metresPerGameMinute; }
            public double MetresPerGameMinute { get; }
            public Route? Route { get; }
            public double Metres { get; }
        }
    }
}
