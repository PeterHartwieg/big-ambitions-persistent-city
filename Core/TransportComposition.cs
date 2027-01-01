using System;
using System.Collections.Generic;
using System.Threading;

namespace PersistentCity.Core
{
    public static class TransportComposition
    {
        public const int MaximumLegs = 512;
        public const double CarPreparationMinutes = 2;
        public const double CarParkingMinutes = 2;
        public const double SubwayWaitMinutes = 3;
        public static Route? Join(params Route[] parts) => Join(new Parts(parts));

        public static Route? Join(Route? first, Route? second, Route? third) => Join(new Parts(3, first, second, third, null, null));

        public static Route? Join(Route? first, Route? second, Route? third, Route? fourth, Route? fifth)
            => Join(new Parts(5, first, second, third, fourth, fifth));

        public static Route Copy(Route source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            return new Route(new RouteLegs(source.Legs));
        }

        public static Route Single(RouteLeg leg)
        {
            var route = new Route(new RouteLegs(1));
            route.Legs.Add(leg ?? throw new ArgumentNullException(nameof(leg)));
            return route;
        }

        private readonly struct Parts
        {
            private readonly Route?[]? array;
            private readonly Route? first, second, third, fourth, fifth;
            internal readonly int Count;
            internal Parts(Route?[] parts) { array = parts; first = second = third = fourth = fifth = null; Count = parts.Length; }
            internal Parts(int count, Route? first, Route? second, Route? third, Route? fourth, Route? fifth)
            { array = null; this.first = first; this.second = second; this.third = third; this.fourth = fourth; this.fifth = fifth; Count = count; }
            internal Route? this[int index] => array != null ? array[index]
                : index switch { 0 => first, 1 => second, 2 => third, 3 => fourth, _ => fifth };
        }

        private static Route? Join(in Parts parts)
        {
            int count = 0;
            for (int i = 0; i < parts.Count; i++) { var part = parts[i]; if (part != null) count += part.Legs.Count; }
            var result = new Route(new RouteLegs(Math.Min(count, MaximumLegs)));
            double extraMinutes = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if (part == null) return null;
                foreach (var leg in part.Legs)
                {
                    if (leg == null || !leg.From.IsFinite || !leg.To.IsFinite || !Position.Finite(leg.Minutes) || leg.Minutes <= 0
                        || (uint)leg.Mode > (uint)TravelMode.Car || result.Legs.Count >= MaximumLegs) return null;
                    if (result.Legs.Count != 0 && Position.Distance(result.Legs[result.Legs.Count - 1].To, leg.From) > 0.001) return null;
                    result.Legs.Add(leg.Frozen ? leg : new RouteLeg { From = leg.From, To = leg.To, Minutes = leg.Minutes, Mode = leg.Mode, ServiceId = leg.ServiceId });
                }
                if (!Position.Finite(part.EstimatedMinutes) || part.EstimatedMinutes < part.Minutes) return null;
                extraMinutes += part.EstimatedMinutes - part.Minutes;
                if (!Position.Finite(extraMinutes)) return null;
            }
            if (result.Legs.Count == 0 || !Position.Finite(result.Minutes + extraMinutes)) return null;
            return result.WithEstimate(result.Minutes + extraMinutes);
        }

        public static Route Shared(Route route) => Freeze(route, true);

        public static Route Frozen(Route route) => Freeze(route, false);

        private static Route Freeze(Route route, bool shared)
        {
            if (route == null) throw new ArgumentNullException(nameof(route));
            foreach (var leg in route.Legs)
            {
                if (leg == null) throw new InvalidOperationException("A shared route has a null leg.");
                if (shared) leg.Share(); else leg.Freeze();
            }
            if (shared) route.MarkShared();
            return route;
        }

        public static bool Valid(Route route, Position from, Position to, TravelPreferences preferences, Position? parked = null)
        {
            if (route == null || route.Legs.Count == 0 || route.Legs.Count > MaximumLegs || !ValidEnds(from, to, preferences)) return false;
            var rules = new LegRules(from, preferences, parked);
            foreach (var leg in route.Legs) if (!rules.Accept(leg)) return false;
            return rules.Finish(route.EstimatedMinutes, to);
        }

        public static bool TryJoinedScore(Route? first, Route? second, Route? third, Position from, Position to,
            TravelPreferences preferences, Position? parked, out double estimatedMinutes)
        {
            estimatedMinutes = 0;
            if (first == null || second == null || third == null || !ValidEnds(from, to, preferences)) return false;
            var rules = new LegRules(from, preferences, parked);
            var joined = new JoinedScan();
            if (!joined.Part(first, ref rules) || !joined.Part(second, ref rules) || !joined.Part(third, ref rules)) return false;
            if (joined.Count == 0) return false;
            double total = joined.Nominal + joined.Extra;
            if (!Position.Finite(total) || !rules.Finish(total, to)) return false;
            estimatedMinutes = total;
            return true;
        }

        public static bool TryJoinedScore(Route? first, Route? second, Route? third, Route? fourth, Route? fifth, Position from, Position to,
            TravelPreferences preferences, Position? parked, out double estimatedMinutes)
        {
            estimatedMinutes = 0;
            if (first == null || second == null || third == null || fourth == null || fifth == null || !ValidEnds(from, to, preferences)) return false;
            var rules = new LegRules(from, preferences, parked);
            var joined = new JoinedScan();
            if (!joined.Part(first, ref rules) || !joined.Part(second, ref rules) || !joined.Part(third, ref rules)
                || !joined.Part(fourth, ref rules) || !joined.Part(fifth, ref rules)) return false;
            if (joined.Count == 0) return false;
            double total = joined.Nominal + joined.Extra;
            if (!Position.Finite(total) || !rules.Finish(total, to)) return false;
            estimatedMinutes = total;
            return true;
        }

        private static bool ValidEnds(Position from, Position to, TravelPreferences preferences)
            => from.IsFinite && to.IsFinite && preferences != null
                && Position.Finite(preferences.WalkingToleranceMetres) && preferences.WalkingToleranceMetres >= 0;

        private struct JoinedScan
        {
            internal int Count;
            internal double Nominal, Extra;
            private Position last;

            internal bool Part(Route part, ref LegRules rules)
            {
                foreach (var leg in part.Legs)
                {
                    if (leg == null || !leg.From.IsFinite || !leg.To.IsFinite || !Position.Finite(leg.Minutes) || leg.Minutes <= 0
                        || (uint)leg.Mode > (uint)TravelMode.Car || Count >= MaximumLegs) return false;
                    if (Count != 0 && Position.Distance(last, leg.From) > 0.001) return false;
                    if (!rules.Accept(leg)) return false;
                    Nominal += leg.Minutes; last = leg.To; Count++;
                }
                if (!Position.Finite(part.EstimatedMinutes) || part.EstimatedMinutes < part.Minutes) return false;
                Extra += part.EstimatedMinutes - part.Minutes;
                return Position.Finite(Extra);
            }
        }

        private struct LegRules
        {
            private readonly TravelPreferences preferences;
            private readonly Position? parked;
            private Position previous;
            private double walking, minutes;
            private int carState;
            private bool transit;

            internal LegRules(Position from, TravelPreferences preferences, Position? parked)
            {
                this.preferences = preferences; this.parked = parked; previous = from;
                walking = minutes = 0; carState = 0; transit = false;
            }

            internal bool Accept(RouteLeg leg)
            {
                if (leg == null || !leg.From.IsFinite || !leg.To.IsFinite || !Position.Finite(leg.Minutes) || leg.Minutes <= 0
                    || Position.Distance(previous, leg.From) > 0.001 || leg.Mode == TravelMode.Bus || (uint)leg.Mode > (uint)TravelMode.Car) return false;
                if (leg.Mode == TravelMode.Car)
                {
                    if (!preferences.OwnsCar || parked == null || carState == 2 || transit) return false;
                    if (carState == 0 && Position.Distance(parked.Value, leg.From) > 0.001) return false;
                    carState = 1;
                }
                else if (carState == 1) carState = 2;
                if (leg.Mode == TravelMode.Subway)
                {
                    if (!preferences.AllowTransit || string.IsNullOrWhiteSpace(leg.ServiceId) || carState != 0) return false;
                    transit = true;
                }
                if (leg.Mode == TravelMode.Walk) walking += Position.Distance(leg.From, leg.To);
                minutes += leg.Minutes; previous = leg.To;
                return true;
            }

            internal bool Finish(double estimatedMinutes, Position to)
                => Position.Finite(minutes) && Position.Finite(estimatedMinutes) && estimatedMinutes >= minutes
                    && Position.Finite(walking) && walking <= preferences.WalkingToleranceMetres
                    && Position.Distance(previous, to) <= 0.001;
        }

        public static double Score(Route route, double fare, TravelPreferences preferences, string citizenId, double nonCarRetrievalPenalty = 0)
        {
            return route.EstimatedMinutes;
        }

        public static bool IsFaster(double estimatedMinutes, double incumbentMinutes) =>
            Position.Finite(estimatedMinutes) && estimatedMinutes > 0 && estimatedMinutes < incumbentMinutes;

        public static double RemainingSearchMinutes(double incumbentMinutes, double fixedMinutes)
        {
            if (!Position.Finite(incumbentMinutes) || incumbentMinutes < 0
                || !Position.Finite(fixedMinutes) || fixedMinutes < 0) return double.PositiveInfinity;
            return Math.Max(0, incumbentMinutes - fixedMinutes) + Math.Max(1, incumbentMinutes) * 1e-9;
        }

        public static bool TryAllocateHomeCar(CitizenState citizen, Place from, Place home, Position curb, Route access)
        {
            if (citizen.Car != null || !citizen.Preferences.OwnsCar || citizen.Phase != CitizenPhase.AtPlace
                || citizen.PlaceId != citizen.HomeId || from.Id != citizen.HomeId || home.Id != citizen.HomeId
                || !from.Position.IsFinite || !home.Position.IsFinite || Position.Distance(from.Position, home.Position) > 0.001
                || !curb.IsFinite || Position.Distance(home.Position, curb) > 98
                || !Valid(access, home.Position, curb, citizen.Preferences)) return false;
            foreach (var leg in access.Legs) if (leg.Mode != TravelMode.Walk) return false;
            citizen.Car = new CarState { Id = citizen.Identity.Id + ":car", ParkedPosition = curb };
            return true;
        }

        public static double ModeLowerBound(TravelMode mode, Position from, Position to, TravelPreferences preferences,
            string citizenId, double walkingSpeed, Position? parked = null, double nonCarRetrievalPenalty = 0, double gameMinutesPerScaledSecond = 1)
        {
            if (!Position.Finite(gameMinutesPerScaledSecond) || gameMinutesPerScaledSecond <= 0)
                throw new ArgumentOutOfRangeException(nameof(gameMinutesPerScaledSecond));
            if (mode == TravelMode.Subway)
                return SubwayWaitMinutes + Position.Distance(from, to) / Math.Max(10 / gameMinutesPerScaledSecond, walkingSpeed);
            if (mode == TravelMode.Car)
            {
                double maxSpeed = Math.Max(40.0 / 3.6 / gameMinutesPerScaledSecond, walkingSpeed);
                double travel = parked.HasValue ? Position.Distance(from, parked.Value) / walkingSpeed
                    + Position.Distance(parked.Value, to) / maxSpeed : Position.Distance(from, to) / maxSpeed;
                return CarPreparationMinutes + CarParkingMinutes + travel;
            }
            return Position.Distance(from, to) / walkingSpeed;
        }
        public const double SubwayFare = 3;
    }

    public static class TransportAccessGeometry
    {
        public static bool IntersectsBounds(Position a, Position b, Position min, Position max)
        {
            if (Math.Max(a.X, b.X) < min.X || Math.Min(a.X, b.X) > max.X
                || Math.Max(a.Z, b.Z) < min.Z || Math.Min(a.Z, b.Z) > max.Z
                || Math.Max(a.Y, b.Y) < min.Y || Math.Min(a.Y, b.Y) > max.Y) return false;
            double enter = 0, exit = 1;
            return Slab(a.X, b.X - a.X, min.X, max.X, ref enter, ref exit)
                && Slab(a.Y, b.Y - a.Y, min.Y, max.Y, ref enter, ref exit)
                && Slab(a.Z, b.Z - a.Z, min.Z, max.Z, ref enter, ref exit);
        }
        private static bool Slab(double start, double delta, double minimum, double maximum, ref double enter, ref double exit)
        {
            if (Math.Abs(delta) < 0.000000001) return start >= minimum && start <= maximum;
            double a = (minimum - start) / delta, b = (maximum - start) / delta;
            enter = Math.Max(enter, Math.Min(a, b)); exit = Math.Min(exit, Math.Max(a, b));
            return enter <= exit;
        }
    }

    public sealed class TransportRoadNode
    {
        public Position Position { get; set; }
        public int[] Successors { get; set; } = Array.Empty<int>();
        public double KilometresPerHour { get; set; }
        public bool AllowsCar { get; set; }
    }

    public sealed class TransportRoadGraph
    {
        private readonly IReadOnlyList<TransportRoadNode> nodes;
        private readonly double clockRate;
        private sealed class WorkspaceSlot
        {
            internal readonly RoadSearchWorkspace Workspace = new RoadSearchWorkspace();
            internal int InUse;
        }
        private readonly WorkspaceSlot slot;
        public TransportRoadGraph(IReadOnlyList<TransportRoadNode> nodes, double gameMinutesPerScaledSecond = 1) : this(nodes, gameMinutesPerScaledSecond, null) { }
        public TransportRoadGraph(IReadOnlyList<TransportRoadNode> nodes, double gameMinutesPerScaledSecond, TransportRoadGraph? previous)
        {
            this.nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            if (!Position.Finite(gameMinutesPerScaledSecond) || gameMinutesPerScaledSecond <= 0)
                throw new ArgumentOutOfRangeException(nameof(gameMinutesPerScaledSecond));
            clockRate = gameMinutesPerScaledSecond;
            slot = previous != null && ReferenceEquals(previous.nodes, nodes) ? previous.slot : new WorkspaceSlot();
            if (previous != null && ReferenceEquals(slot, previous.slot) && previous.clockRate != clockRate) slot.Workspace.RoadLegs?.Clear();
        }
        public void ReserveRoadLegCache() =>
            slot.Workspace.RoadLegs ??= new Dictionary<long, RouteLeg>(RoadSearchWorkspace.MaximumRoadLegs);
        internal bool SharesWorkspaceWith(TransportRoadGraph other) => ReferenceEquals(slot, other.slot);
        public Route? Plan(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
            int expansionLimit, Action<int[]>? pathFound) =>
            Plan(start, goal, disabled, clear, expansionLimit, pathFound, null, null);

        public Route? Plan(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
            int expansionLimit, Action<int[]>? pathFound, Func<int, int, double>? extraMinutes, Action<double>? estimateFound) =>
            Plan(start, goal, disabled, clear, expansionLimit, pathFound, extraMinutes, estimateFound, double.PositiveInfinity);

        public Route? Plan(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear, int expansionLimit = 30000,
            Action<int[]>? pathFound = null, Func<int, int, double>? extraMinutes = null, Action<double>? estimateFound = null,
            double maximumEstimatedMinutes = double.PositiveInfinity)
            => PlanInternal(start, goal, disabled, clear, null, expansionLimit, pathFound, extraMinutes, estimateFound, maximumEstimatedMinutes);

        public Route? PlanWithTraversal(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
            Func<int, int, double, double> traversalMinutes, int expansionLimit,
            Action<int[]>? pathFound, Func<int, int, double>? extraMinutes, Action<double>? estimateFound) =>
            PlanWithTraversal(start, goal, disabled, clear, traversalMinutes, expansionLimit, pathFound, extraMinutes, estimateFound, double.PositiveInfinity);

        public Route? PlanWithTraversal(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
            Func<int, int, double, double> traversalMinutes, int expansionLimit = 30000,
            Action<int[]>? pathFound = null, Func<int, int, double>? extraMinutes = null, Action<double>? estimateFound = null,
            double maximumEstimatedMinutes = double.PositiveInfinity)
        {
            if (traversalMinutes == null) throw new ArgumentNullException(nameof(traversalMinutes));
            return PlanInternal(start, goal, disabled, clear, traversalMinutes, expansionLimit, pathFound, extraMinutes, estimateFound, maximumEstimatedMinutes);
        }
        private Route? PlanInternal(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
            Func<int, int, double, double>? traversalMinutes, int expansionLimit, Action<int[]>? pathFound,
            Func<int, int, double>? extraMinutes, Action<double>? estimateFound, double maximumEstimatedMinutes)
        {
            using var search = BeginSearch(start, goal, disabled, clear, traversalMinutes, expansionLimit, pathFound,
                extraMinutes, estimateFound, maximumEstimatedMinutes);
            search.Advance(int.MaxValue);
            return search.Result;
        }

        public RoadSearch BeginSearch(int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
            Func<int, int, double, double>? traversalMinutes = null, int expansionLimit = 30000, Action<int[]>? pathFound = null,
            Func<int, int, double>? extraMinutes = null, Action<double>? estimateFound = null,
            double maximumEstimatedMinutes = double.PositiveInfinity, Func<int, int, string>? edgeTag = null, RoadLandmarks? landmarks = null,
            RoadStretchPrices? stretches = null, Func<int, double>? linkDelay = null)
        {
            if (double.IsNaN(maximumEstimatedMinutes) || maximumEstimatedMinutes < 0)
                throw new ArgumentOutOfRangeException(nameof(maximumEstimatedMinutes));
            if (disabled == null) throw new ArgumentNullException(nameof(disabled));
            if (clear == null) throw new ArgumentNullException(nameof(clear));
            if (!Usable(start) || !Usable(goal) || start == goal || disabled(start) || disabled(goal)) return new RoadSearch(this);
            if (stretches != null && (!stretches.Stretches.Contains(start) || !stretches.Stretches.Contains(goal))) return new RoadSearch(this);
            bool borrowed = Interlocked.CompareExchange(ref slot.InUse, 1, 0) == 0;
            var workspace = borrowed ? slot.Workspace : new RoadSearchWorkspace();
            if (landmarks != null && !landmarks.Begin(start, goal, workspace.Guide))
            {
                if (borrowed) Volatile.Write(ref slot.InUse, 0);
                return new RoadSearch(this);
            }
            return new RoadSearch(this, start, goal, disabled, clear, traversalMinutes, expansionLimit, pathFound, extraMinutes, estimateFound,
                TransportComposition.RemainingSearchMinutes(maximumEstimatedMinutes, 0), workspace, borrowed, edgeTag, landmarks, stretches, linkDelay);
        }
        public long RoadLegReuses => slot.Workspace.RoadLegReuses;
        public long RoadLegBuilds => slot.Workspace.RoadLegBuilds;
        internal int CachedRoadLegs => slot.Workspace.RoadLegs?.Count ?? 0;
        public object? RoadLegCache => slot.Workspace.RoadLegs;
        public const int RoadLegCacheBound = RoadSearchWorkspace.MaximumRoadLegs;
        private bool Usable(int index) => index >= 0 && index < nodes.Count && nodes[index] != null && nodes[index].AllowsCar
            && nodes[index].Position.IsFinite && Position.Finite(nodes[index].KilometresPerHour) && nodes[index].KilometresPerHour > 0;

        public sealed class RoadSearch : IDisposable
        {
            private readonly TransportRoadGraph graph;
            private readonly int start, goal, expansionLimit;
            private readonly Func<int, bool> disabled;
            private readonly Func<Position, Position, bool> clear;
            private readonly Func<int, int, double, double>? traversalMinutes;
            private readonly Action<int[]>? pathFound;
            private readonly Func<int, int, double>? extraMinutes;
            private readonly Action<double>? estimateFound;
            private readonly double maximumEstimatedMinutes;
            private readonly Func<int, int, string>? edgeTag;
            private readonly RoadSearchWorkspace? search;
            private readonly RoadLandmarks? landmarks;
            private readonly RoadStretchPrices? prices;
            private readonly RoadStretches? stretches;
            private readonly Func<int, double>? linkDelay;
            private int pricedEdges;
            public bool Outdated { get; private set; }
            private readonly bool borrowed;
            private readonly Dictionary<(int From, int To), (double Baseline, double Nominal, double Extra)>? costs;
            private int expanded;
            private bool released;
            public bool Finished { get; private set; }
            public Route? Result { get; private set; }
            public int Expanded => expanded;

            internal RoadSearch(TransportRoadGraph graph)
            {
                this.graph = graph; disabled = _ => true; clear = (_, _) => false; Finished = true; released = true;
            }
            internal RoadSearch(TransportRoadGraph graph, int start, int goal, Func<int, bool> disabled, Func<Position, Position, bool> clear,
                Func<int, int, double, double>? traversalMinutes, int expansionLimit, Action<int[]>? pathFound, Func<int, int, double>? extraMinutes,
                Action<double>? estimateFound, double maximumEstimatedMinutes, RoadSearchWorkspace search, bool borrowed, Func<int, int, string>? edgeTag,
                RoadLandmarks? landmarks, RoadStretchPrices? prices, Func<int, double>? linkDelay)
            {
                this.prices = prices; stretches = prices?.Stretches; this.linkDelay = linkDelay;
                this.landmarks = landmarks;
                this.edgeTag = edgeTag;
                this.graph = graph; this.start = start; this.goal = goal; this.disabled = disabled; this.clear = clear;
                this.traversalMinutes = traversalMinutes; this.expansionLimit = expansionLimit; this.pathFound = pathFound;
                this.extraMinutes = extraMinutes; this.estimateFound = estimateFound; this.maximumEstimatedMinutes = maximumEstimatedMinutes;
                this.search = search; this.borrowed = borrowed;
                search.Begin(graph.nodes.Count);
                costs = stretches != null || extraMinutes == null && traversalMinutes == null ? null : search.Costs;
                costs?.Clear();
                search.SetDistance(start, 0, -1);
                search.Add((Heuristic(start), 0, start));
            }

            private double Heuristic(int node)
            {
                double straight = Position.Distance(graph.nodes[node].Position, graph.nodes[goal].Position) / (40.0 / 3.6 / graph.clockRate);
                return landmarks == null ? straight : Math.Max(straight, landmarks.Remaining(node, search!.Guide) * graph.clockRate);
            }

            public bool Advance(int maximumExpansions)
            {
                if (maximumExpansions < 1) throw new ArgumentOutOfRangeException(nameof(maximumExpansions));
                if (Finished) return true;
                int remaining = maximumExpansions;
                if (finishing != 0) return Finalize(remaining);
                while (search!.Count != 0 && expanded++ < expansionLimit)
                {
                    if (stretches != null)
                    {
                        pricedEdges = 0;
                        if (ExpandStretches()) return true;
                        remaining -= pricedEdges / PricedEdgesPerExpansion;
                    }
                    else if (ExpandOne()) return true;
                    if (--remaining <= 0) return false;
                    if (finishing != 0) return Finalize(remaining);
                }
                return Finish(null);
            }

            public const int FinalNodesPerExpansion = 4;
            private const int PricedEdgesPerExpansion = 4;
            private int finishing, finalCursor, finalIndex;
            private double goalCost;
            private Route? building;
            public bool Finalizing => finishing != 0;
            public int FinalSteps { get; private set; }

            private bool Finalize(int expansions)
            {
                var nodes = graph.nodes; var search = this.search!; var path = search.Path;
                long units = (long)expansions * FinalNodesPerExpansion;
                FinalSteps++;
                while (true)
                {
                    if (finishing == 1)
                    {
                        if (finalCursor == start)
                        {
                            path.Reverse();
                            building = new Route(new RouteLegs(path.Count - 1));
                            finalIndex = 1; finishing = 2;
                            continue;
                        }
                        if (units-- <= 0) return false;
                        if (stretches != null)
                        {
                            if (!UnpackStretch(path)) return Finish(null);
                            units -= FinalNodesPerExpansion;
                            continue;
                        }
                        if (!search.TryGetPredecessor(finalCursor, out finalCursor) || path.Count >= TransportComposition.MaximumLegs) return Finish(null);
                        path.Add(finalCursor);
                        continue;
                    }
                    if (finalIndex >= path.Count)
                    {
                        if (stretches != null && goalCost > maximumEstimatedMinutes) { prices!.Expire(); Outdated = true; return Finish(null); }
                        var route = building!; building = null;
                        if (extraMinutes != null) route.WithEstimate(goalCost);
                        pathFound?.Invoke(path.ToArray());
                        estimateFound?.Invoke(route.EstimatedMinutes);
                        return Finish(route);
                    }
                    if (units-- <= 0) return false;
                    int k = finalIndex++;
                    var a = nodes[path[k - 1]]; var b = nodes[path[k]];
                    if (disabled(path[k - 1]) || disabled(path[k]) || !clear(a.Position, b.Position))
                    {
                        prices?.ExpireEdge(path[k - 1], path[k]); Outdated = prices != null;
                        return Finish(null);
                    }
                    double baseline = Position.Distance(a.Position, b.Position) / (Math.Min(40, a.KilometresPerHour) / 3.6 / graph.clockRate);
                    double nominal = baseline;
                    if (traversalMinutes != null && (!Position.Finite(baseline) || baseline <= 0)) return Finish(null);
                    if (stretches != null)
                    {
                        double price = EdgePrice(path[k - 1], path[k], out nominal);
                        if (!(price < Impassable)) return Finish(null);
                        goalCost = k == 1 ? price : goalCost + price;
                    }
                    else if (costs != null)
                    {
                        if (!costs.TryGetValue((path[k - 1], path[k]), out var captured) || baseline != captured.Baseline) return Finish(null);
                        nominal = traversalMinutes == null ? baseline : traversalMinutes(path[k - 1], path[k], baseline);
                        double currentExtra = extraMinutes == null ? 0 : extraMinutes(path[k - 1], path[k]);
                        if ((traversalMinutes != null && (!Position.Finite(nominal) || nominal < baseline || nominal <= 0))
                            || nominal != captured.Nominal || !Position.Finite(currentExtra) || currentExtra < 0
                            || currentExtra != captured.Extra) return Finish(null);
                    }
                    building!.Legs.Add(Leg(path[k - 1], path[k], a.Position, b.Position, nominal));
                }
            }

            private RouteLeg Leg(int from, int to, Position a, Position b, double minutes)
            {
                if (edgeTag == null) return new RouteLeg { From = a, To = b, Mode = TravelMode.Car, Minutes = minutes };
                string tag = edgeTag(from, to);
                var search = this.search!;
                long key = (long)from << 32 | (uint)to;
                RouteLeg? cached = null;
                var cache = borrowed ? search.RoadLegs : null;
                bool known = cache != null && cache.TryGetValue(key, out cached);
                if (known && cached!.Minutes == minutes && cached.From.Equals(a) && cached.To.Equals(b)
                    && (ReferenceEquals(cached.ServiceId, tag) || string.Equals(cached.ServiceId, tag, StringComparison.Ordinal)))
                { search.RoadLegReuses++; return cached; }
                var leg = new RouteLeg { From = a, To = b, Mode = TravelMode.Car, Minutes = minutes, ServiceId = tag };
                leg.Freeze();
                if (cache != null)
                {
                    search.RoadLegBuilds++;
                    if (known || cache.Count < RoadSearchWorkspace.MaximumRoadLegs) cache[key] = leg;
                }
                return leg;
            }

            private bool Finish(Route? route)
            {
                Finished = true; Result = route; finishing = 0; building = null;
                Release();
                return true;
            }

            private bool ExpandOne()
            {
                var nodes = graph.nodes; var search = this.search!;
                var current = search.Pop();
                if (current.Estimate > maximumEstimatedMinutes) return Finish(null);
                if (current.Node == goal)
                {
                    var path = search.Path;
                    path.Clear(); path.Add(goal);
                    finalCursor = goal; goalCost = current.Cost; finishing = 1;
                    return false;
                }
                if (disabled(current.Node)) return false;
                var node = nodes[current.Node];
                foreach (int next in node.Successors)
                {
                    if (!graph.Usable(next) || disabled(next)) continue;
                    var target = nodes[next];
                    double metres = Position.Distance(node.Position, target.Position);
                    if (!Position.Finite(metres) || metres <= 0.000001 || metres > 60 || !clear(node.Position, target.Position)) continue;
                    double baseline = metres / (Math.Min(40, node.KilometresPerHour) / 3.6 / graph.clockRate);
                    double nominal = baseline, extra = 0;
                    if (traversalMinutes != null && (!Position.Finite(baseline) || baseline <= 0)) return Finish(null);
                    if (costs != null)
                    {
                        if (costs.TryGetValue((current.Node, next), out var captured))
                        {
                            if (captured.Baseline != baseline) return Finish(null);
                            nominal = captured.Nominal; extra = captured.Extra;
                        }
                        else
                        {
                            nominal = traversalMinutes == null ? baseline : traversalMinutes(current.Node, next, baseline);
                            extra = extraMinutes == null ? 0 : extraMinutes(current.Node, next);
                            if ((traversalMinutes != null && (!Position.Finite(nominal) || nominal < baseline || nominal <= 0))
                                || !Position.Finite(extra) || extra < 0) return Finish(null);
                            costs.Add((current.Node, next), (baseline, nominal, extra));
                        }
                    }
                    double cost = current.Cost + nominal + extra;
                    if (costs != null && !Position.Finite(cost)) return Finish(null);
                    double remaining = Heuristic(next);
                    if (landmarks != null && double.IsInfinity(remaining)) continue;
                    if (search.TryGetDistance(next, out double old))
                    {
                        if (old <= cost) continue;
                        search.Remove((old + remaining, old, next));
                    }
                    search.SetDistance(next, cost, current.Node); search.Add((cost + remaining, cost, next));
                }
                return false;
            }

            private const double Impassable = 1e14;

            private double EdgePrice(int from, int to, out double nominal)
            {
                var a = graph.nodes[from]; var b = graph.nodes[to];
                double baseline = Position.Distance(a.Position, b.Position) / (Math.Min(40, a.KilometresPerHour) / 3.6 / graph.clockRate);
                nominal = traversalMinutes == null ? baseline : traversalMinutes(from, to, baseline);
                double extra = extraMinutes == null ? 0 : extraMinutes(from, to);
                return nominal > 0 && nominal >= baseline && Position.Finite(nominal) && Position.Finite(extra) && extra >= 0
                    ? nominal + extra : double.PositiveInfinity;
            }

            private bool Passable(int from, int to) => !disabled(from) && !disabled(to) && clear(graph.nodes[from].Position, graph.nodes[to].Position);

            private double PartPrice(ReadOnlySpan<int> points)
            {
                double total = 0;
                for (int i = 1; i < points.Length; i++)
                {
                    pricedEdges++;
                    if (!Passable(points[i - 1], points[i])) return double.PositiveInfinity;
                    total += EdgePrice(points[i - 1], points[i], out _);
                    if (!(total < Impassable)) return double.PositiveInfinity;
                }
                return total;
            }

            private double StretchPrice(int stretch)
            {
                if (!prices!.TryGet(stretch, out double total))
                {
                    total = 0;
                    var points = stretches!.Points(stretch);
                    for (int i = 1; i < points.Length && total < Impassable; i++)
                    {
                        pricedEdges++;
                        int from = points[i - 1], to = points[i];
                        if (!Passable(from, to)) { total = double.PositiveInfinity; break; }
                        var a = graph.nodes[from];
                        double baseline = Position.Distance(a.Position, graph.nodes[to].Position) / (Math.Min(40, a.KilometresPerHour) / 3.6 / graph.clockRate);
                        double nominal = traversalMinutes == null ? baseline : traversalMinutes(from, to, baseline);
                        total += nominal >= baseline && nominal > 0 ? nominal : double.PositiveInfinity;
                    }
                    prices.Set(stretch, total);
                }
                return total;
            }

            private bool ExpandStretches()
            {
                var search = this.search!; var map = stretches!;
                var current = search.Pop();
                if (current.Estimate > maximumEstimatedMinutes) return Finish(null);
                if (current.Node == goal)
                {
                    var path = search.Path;
                    path.Clear(); path.Add(goal);
                    finalCursor = goal; goalCost = current.Cost; finishing = 1;
                    return false;
                }
                int within = map.StretchOf(current.Node);
                if (within >= 0) Follow(within, map.PlaceOf(current.Node), current.Cost, true);
                else
                    for (int stretch = map.FirstFrom(current.Node); stretch < map.EndFrom(current.Node); stretch++)
                        Follow(stretch, 0, current.Cost, current.Node == start);
                return false;
            }

            private void Follow(int stretch, int place, double cost, bool first)
            {
                var map = stretches!; var points = map.Points(stretch);
                int step = stretch * 2 + (place > 0 ? 1 : 0), stop = points.Length - 1;
                if (map.StretchOf(goal) == stretch && map.PlaceOf(goal) > place) stop = map.PlaceOf(goal);
                int reached = points[stop];
                if (first || stop < points.Length - 1)
                    Reach(reached, cost + PartPrice(points.Slice(place, stop - place + 1)), step);
                else
                {
                    double soonest = cost + StretchPrice(stretch);
                    if (!(soonest < Impassable) || soonest + Heuristic(reached) > maximumEstimatedMinutes
                        || search!.TryGetDistance(reached, out double old) && old <= soonest) return;
                    Reach(reached, linkDelay == null ? soonest : soonest + map.Delay(stretch, linkDelay), step);
                }
            }

            private void Reach(int node, double cost, int step)
            {
                if (!(cost < Impassable)) return;
                double remaining = Heuristic(node);
                if (double.IsInfinity(remaining)) return;
                var search = this.search!;
                if (search.TryGetDistance(node, out double old))
                {
                    if (old <= cost) return;
                    search.Remove((old + remaining, old, node));
                }
                search.SetDistance(node, cost, step); search.Add((cost + remaining, cost, node));
            }

            private bool UnpackStretch(List<int> path)
            {
                if (!search!.TryGetPredecessor(finalCursor, out int step)) return false;
                var map = stretches!; var points = map.Points(step / 2);
                int from = (step & 1) != 0 ? map.PlaceOf(start) : 0;
                int to = map.StretchOf(finalCursor) == step / 2 ? map.PlaceOf(finalCursor) : points.Length - 1;
                if (path.Count + to - from > TransportComposition.MaximumLegs) return false;
                for (int i = to - 1; i >= from; i--) path.Add(points[i]);
                finalCursor = points[from];
                return true;
            }

            private void Release()
            {
                if (released) return;
                released = true;
                if (borrowed) Volatile.Write(ref graph.slot.InUse, 0);
            }

            public void Dispose()
            {
                if (!Finished) { Finished = true; Result = null; }
                Release();
            }
        }
    }
}
