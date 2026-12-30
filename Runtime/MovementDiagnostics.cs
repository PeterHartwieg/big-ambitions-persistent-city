using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        private readonly List<WalkerCorrection> movementCorrections = new List<WalkerCorrection>();
        private readonly List<PlayerHoldRecord> movementHolds = new List<PlayerHoldRecord>();
        private PlayerHoldReplay? holdReplay;
        private CitySimulator? holdReplayCity;
        private const int MaxHoldReplayCharacters = 8 * 1024 * 1024;
        private GcPauseSampler? gcSampler;
        private static readonly double GcMillisecondsPerTimestamp = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        private static readonly Unity.Profiling.ProfilerMarker GcStampMarker = new Unity.Profiling.ProfilerMarker("PersistentCity.GcFrameStamp");

        private long gcFrameCpu = -1, gcModCpu = -1;

        private long GcFrameBegin()
        {
            var sampler = gcSampler;
            if (sampler == null || !sampler.Running) { gcFrameCpu = gcModCpu = -1; return 0; }
            GcStampMarker.Begin();
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            GcStampMarker.End();
            long cpu = ThreadCpuClock.Nanoseconds();
            if (cpu >= 0 && gcFrameCpu >= 0 && cpu >= gcFrameCpu) sampler.FrameCpu((cpu - gcFrameCpu) / 1e6);
            gcFrameCpu = gcModCpu = cpu;
            sampler.CounterFrame(GcAllocationCounter.Read(), GcAllocationCounter.Collections);
            sampler.NoteBodies(BodyMerge.Owned, physical?.BoundBodies ?? 0, physical?.GrowSample ?? PhysicalPedestrians.Grows.Sample(false));
            physical?.Pedestrians.ObserveGrow();
            sampler.NoteUnityWork(ModUnityWork.Instantiated, ModUnityWork.Destroyed, ModUnityWork.Activated, ModUnityWork.AsyncStarted, ModUnityWork.AsyncCompleted, ModUnityWork.MeshRequests);
            sampler.Observe(now * GcMillisecondsPerTimestamp, GcCount(0), GcCount(1), GcCount(2), GC.GetTotalMemory(false), Time.frameCount, DiagnosticFrames.Current);
            return now;
        }

        private void GcFrameEnd(long started)
        {
            if (started == 0) return;
            gcSampler?.ModWork((System.Diagnostics.Stopwatch.GetTimestamp() - started) * GcMillisecondsPerTimestamp);
            long cpu = gcModCpu >= 0 ? ThreadCpuClock.Nanoseconds() : -1;
            if (cpu >= gcModCpu && gcModCpu >= 0) gcSampler?.ModWorkCpu((cpu - gcModCpu) / 1e6);
        }

        private readonly struct GcHeapMark
        {
            public GcHeapMark(long heap, int collections) { Heap = heap; Collections = collections; }
            public long Heap { get; }
            public int Collections { get; }
        }

        private GcHeapMark GcAllocationBegin()
        {
            var sampler = gcSampler;
            if (sampler == null || !sampler.Running) return new GcHeapMark(-1, 0);
            return new GcHeapMark(GcAllocationCounter.Read(), GcAllocationCounter.Collections);
        }

        private void GcAllocationEnd(GcAllocationSegment segment, GcHeapMark mark)
        {
            if (mark.Heap < 0) return;
            gcSampler?.Allocated(segment, mark.Heap, GcAllocationCounter.Read(), GcAllocationCounter.Collections != mark.Collections);
        }

        private static int GcCount(int generation) => generation > GC.MaxGeneration ? 0 : GC.CollectionCount(generation);

        private void GcCommand(string action, string detail)
        {
            if (action == "start" && detail.Length == 0)
            {
                gcSampler ??= new GcPauseSampler();
                string counter = GcAllocationCounter.Probe();
                gcSampler.Start(GC.GetTotalMemory(false), counter);
                collectionHeadroom.ResetCounters();
                gcSampler.FrameRecorder.Arm(System.Diagnostics.Stopwatch.Frequency);
                Debug.Log("[Persistent City] gc measurement started (diagnostic only, " + GcPauseSampler.PolicyId + ", " + gcSampler.Capacity + " stored frames, allocation counter " + counter + "). Use pc gc report or pc gc stop.");
                return;
            }
            if (action == "frames")
            {
                gcSampler ??= new GcPauseSampler();
                var frames = gcSampler.FrameRecorder;
                if ((detail == "start" || detail == "stop") && gcSampler.Running)
                {
                    Debug.LogWarning("[Persistent City] pc gc frames " + detail + " refused: a gc measurement is running and its mod_* segments come from the frame recorder. Use pc gc frames for a readout or pc gc stop first.");
                    return;
                }
                if (detail == "start")
                {
                    string counter = GcAllocationCounter.Probe();
                    frames.Arm(System.Diagnostics.Stopwatch.Frequency);
                    Debug.Log("[Persistent City] mod frame phases started (diagnostic only, mod-frames-v1, top " + ModFrameRecorder.TopFrames + " frames and up to "
                        + ModFrameRecorder.SpikeCapacity + " frames >= 30 ms, allocation counter " + counter + "). Use pc gc frames or pc gc frames stop.");
                    return;
                }
                if (detail.Length == 0 || detail == "report" || detail == "stop")
                {
                    if (detail == "stop") frames.Disarm();
                    Debug.Log("[Persistent City] mod frames " + frames.ReportJson());
                    Debug.Log(frames.ReportHuman());
                    return;
                }
            }
            if ((action == "stop" || action == "report") && detail.Length == 0)
            {
                if (gcSampler == null) { Debug.LogWarning("[Persistent City] gc measurement not started. Use pc gc start."); return; }
                if (action == "stop") { gcSampler.Stop(GC.GetTotalMemory(false)); gcSampler.FrameRecorder.Disarm(); }
                var context = GcContext();
                Debug.Log(GcPauseSampler.ReportPrefix + gcSampler.ReportJson(context));
                Debug.Log(gcSampler.ReportHuman(context));
                Debug.Log(gcSampler.FrameRecorder.ReportHuman());
                Debug.Log("[Persistent City] collection headroom " + CollectionHeadroomJson());
                gcSampler.Rebaseline();
                return;
            }
            if (action == "population") { GcPopulationCommand(detail); return; }
            if (action == "retained" && detail.Length == 0) { GcRetainedCommand(); return; }
            Debug.LogWarning("[Persistent City] Unknown command. Use: pc gc start | pc gc report | pc gc stop | pc gc frames [start|stop] | pc gc population [<persons>|off] | pc gc retained (FT cities only)");
        }

        public object GcDiagnostics
        {
            get
            {
                DiagnosticFrames.Mark("gc diagnostics");
                var context = GcContext();
                int meshes = BodyMerge.LiveMeshes(out long vertices);
                int orphans = BodyMerge.OrphanMeshes(out long orphanVertices);
                var owners = new int[PhysicalPedestrians.OwnerKinds];
                var ownerVertices = new long[PhysicalPedestrians.OwnerKinds];
                var live = physical?.Pedestrians;
                BodyMerge.CountMergedByOwner(combiner => PhysicalPedestrians.OwnerOf(live, combiner), PhysicalPedestrians.OrphanOwner, owners, ownerVertices);
                return new { monoHeapBytes = context.MonoHeapBytes, monoUsedBytes = context.MonoUsedBytes, totalMemoryBytes = GC.GetTotalMemory(false),
                    gen0 = GcCount(0), gen1 = GcCount(1), gen2 = GcCount(2), incremental = context.Incremental, measuring = gcSampler?.Running == true,
                    ownedBodyCombiners = BodyMerge.Owned, unmergedBodyCombiners = BodyMerge.Unmerged, reservedBodies = PhysicalPedestrians.ReserveCount, liveMergedMeshes = meshes, liveMergedVertices = vertices,
                    releasedMergedMeshes = BodyMerge.ReleasedMeshes, releasedMergedVertices = BodyMerge.ReleasedVertices, orphanMergedMeshes = orphans, orphanMergedVertices = orphanVertices,
                    deferredOrphanMeshes = BodyMerge.DeferredOrphans,
                    leasedMergedMeshes = owners[PhysicalPedestrians.LeasedOwner], pooledMergedMeshes = owners[PhysicalPedestrians.PooledOwner],
                    reservedMergedMeshes = owners[PhysicalPedestrians.ReservedOwner], unmatchedMergedMeshes = owners[PhysicalPedestrians.UnmatchedOwner],
                    unmatchedMergedVertices = ownerVertices[PhysicalPedestrians.UnmatchedOwner], bakeScratchBytes = BlendshapeBake.ScratchBytes,
                    asyncIntegrationTimeMs = AsyncIntegrationMilliseconds(), backgroundLoadingPriority = Application.backgroundLoadingPriority.ToString(),
                    bodyGrowIntegrating = physical?.GrowSample.Pending ?? false };
            }
        }

        private static double AsyncIntegrationMilliseconds()
        {
            try { return AsyncInstantiateOperation.GetIntegrationTimeMS(); } catch (Exception) { return -1; }
        }

        private GcReportContext GcContext()
        {
            bool incremental = false;
            try { incremental = UnityEngine.Scripting.GarbageCollector.isIncremental; } catch (Exception) { }
            long heap = -1, used = -1;
            try { heap = UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong(); used = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong(); } catch (Exception) { }
            var state = simulation?.State;
            return new GcReportContext(state?.Citizens.Count ?? 0, state?.Visitors.Count ?? 0, simulation?.MeasurementPersonTarget, GC.MaxGeneration, incremental, heap, used);
        }

        public const string RetainedPrefix = "[Persistent City] gc retained ";

        private void GcRetainedCommand()
        {
            var save = SaveGameManager.Current;
            if (!VendorDiagnosticCity(save?.SaveGameName)) { Debug.LogWarning("[Persistent City] gc retained refused: the census needs a disposable FT city."); return; }
            if (gcSampler?.Running == true || gcSampler?.FrameRecorder.Armed == true)
            { Debug.LogWarning("[Persistent City] gc retained refused: a gc measurement or frame recording is running. Use pc gc stop first."); return; }
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var census = RetainedCensusOf(this, save!.modData);
            double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * GcMillisecondsPerTimestamp;
            Debug.Log(RetainedPrefix + census.ReportJson(48, elapsed, RetainedCountedTypes, RetainedCensus.InstrumentRoot, RetainedTrackedTypes,
                RetainedCensus.JourneyLegs(simulation?.State), RetainedCensus.TrafficVehicles(simulation?.LiveTrafficKernel)));
        }

        internal static readonly Type[] RetainedCountedTypes = { typeof(CitySimulator), typeof(MultimodalRoutes), typeof(RoadRoutes), typeof(WalkingRoutes), typeof(TrafficRoadNetwork), typeof(TrafficKernel) };

        internal static readonly Type[] RetainedTrackedTypes = { typeof(RouteLeg), typeof(RouteLeg[]), typeof(List<RouteLeg>), typeof(RouteLegs), typeof(Route),
            typeof(Position[]), typeof(double[]), typeof(long[]), typeof(int[]), typeof(string), typeof(CitizenState), typeof(TrafficVehicleState), typeof(TrafficRouteLeg),
            typeof(TrafficRouteLeg[]), typeof(List<TrafficRouteLeg>), typeof(TrafficKernelState), typeof(CitySimulator), typeof(MultimodalRoutes), typeof(RoadRoutes) };

        internal static readonly Type[] RetainedPerRootTypes = { typeof(RouteLeg), typeof(RouteLeg[]), typeof(List<RouteLeg>), typeof(RouteLegs), typeof(Route),
            typeof(TrafficRouteLeg), typeof(TrafficVehicleState), typeof(List<TrafficRouteLeg>), typeof(TrafficRouteLeg[]), typeof(string),
            typeof(double[]), typeof(int[]), typeof(long[]), typeof(ushort[]) };

        internal static RetainedCensus RetainedCensusOf(object runtime, IDictionary<string, string>? modData)
        {
            var census = new RetainedCensus(RetainedWalkable);
            census.TrackPerRoot(RetainedPerRootTypes);
            (runtime as PopulationRuntime)?.routes?.RetainedCaches((name, cache, bound) => census.DeferCache("cache.routes." + name, cache, bound));
            (runtime as PopulationRuntime)?.simulation?.LiveTrafficKernel?.RetainedCaches((name, cache, bound) => census.DeferCache("cache.traffic." + name, cache, bound));
            census.AddOwnedEntries(modData, "persistentcity:", "save.modData.");
            census.AddFields("runtime.", runtime, typeof(MonoBehaviour));
            var assemblies = new List<System.Reflection.Assembly>();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if ((assembly.GetName().Name ?? "").StartsWith("PersistentCity", StringComparison.Ordinal)) assemblies.Add(assembly);
            assemblies.Sort((a, b) => StringComparer.Ordinal.Compare(a.GetName().Name, b.GetName().Name));
            census.AddStatics(assemblies, "static.");
            census.AddDeferredCaches();
            return census;
        }

        internal static bool RetainedWalkable(Type type)
        {
            string name = type.Assembly.GetName().Name ?? "";
            return name.StartsWith("PersistentCity", StringComparison.Ordinal) || name == "mscorlib" || name == "netstandard"
                || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Newtonsoft", StringComparison.Ordinal);
        }

        private void GcPopulationCommand(string detail)
        {
            var save = SaveGameManager.Current;
            if (!VendorDiagnosticCity(save?.SaveGameName)) { Debug.LogWarning("[Persistent City] gc population refused: measurement mode needs a disposable FT city."); return; }
            if (failed || simulation == null || save == null || !ReferenceEquals(saveIdentity, save))
            { Debug.LogWarning("[Persistent City] gc population refused: no active city."); return; }
            var city = simulation;
            if (detail == "off") city.SetMeasurementPersonTarget(null);
            else if (detail.Length > 0)
            {
                if (!int.TryParse(detail, NumberStyles.None, CultureInfo.InvariantCulture, out int persons) || persons < 1 || persons > PersonTable.MaximumPersons)
                { Debug.LogWarning("[Persistent City] gc population refused: give 1 to " + PersonTable.MaximumPersons + " persons or off."); return; }
                city.SetMeasurementPersonTarget(persons);
            }
            var state = city.State;
            var targets = city.PopulationFillTargets;
            Debug.Log("[Persistent City] MEASUREMENT MODE gc population (diagnostic only; not saved, cleared on reload; existing persons are never removed) "
                + "target=" + (city.MeasurementPersonTarget?.ToString(CultureInfo.InvariantCulture) ?? "off")
                + " reached=" + PersonTable.PersonCount(state).ToString(CultureInfo.InvariantCulture)
                + " residents=" + state.Citizens.Count.ToString(CultureInfo.InvariantCulture) + " visitors=" + state.Visitors.Count.ToString(CultureInfo.InvariantCulture)
                + " portals=" + state.Portals.Count.ToString(CultureInfo.InvariantCulture)
                + " fill=" + (city.PopulationFillAttached ? "attached" : "detached") + " refusals=" + city.PopulationFillRefusals.ToString(CultureInfo.InvariantCulture)
                + " visitor_capacity=" + (targets?.VisitorCapacity.ToString(CultureInfo.InvariantCulture) ?? "unplanned")
                + ". Visitors are added at the next midnight boundary; the fill stops at its own limits and reports the reached count.");
        }

        private void MovementCommand(string action, string detail, string value)
        {
            var telemetry = PhysicalPopulation.Telemetry;
            if (action == "status" && detail.Length == 0)
            {
                Debug.Log("[Persistent City] movement status (read-only)\n" + telemetry.Status(physical?.Followers ?? 0, physical?.CarFollowers ?? 0));
                return;
            }
            if (action == "trace" && (detail == "on" || detail == "off" || detail.Length == 0))
            {
                if (detail.Length != 0) PhysicalPopulation.Trace.Detail(detail == "on");
                Debug.Log("[Persistent City] walker trace " + (PhysicalPopulation.Trace.Detailed ? "on" : "off") + ". " + PhysicalPopulation.Trace.Report(Time.unscaledTime));
                return;
            }
            if (action == "corrections" && detail == "since"
                && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sequence) && sequence >= 0)
            {
                movementCorrections.Clear();
                telemetry.Since(sequence, movementCorrections, out bool gap);
                var text = new StringBuilder("[Persistent City] movement corrections since ")
                    .Append(sequence.ToString(CultureInfo.InvariantCulture))
                    .Append(" (read-only)\ngap=").Append(gap ? "true" : "false")
                    .Append("\noldest_sequence=").Append(telemetry.OldestSequence.ToString(CultureInfo.InvariantCulture))
                    .Append("\nlast_sequence=").Append(telemetry.LastSequence.ToString(CultureInfo.InvariantCulture))
                    .Append("\ncount=").Append(movementCorrections.Count.ToString(CultureInfo.InvariantCulture));
                foreach (var correction in movementCorrections) text.Append('\n').Append(WalkerMovementTelemetry.Format(correction));
                movementCorrections.Clear();
                Debug.Log(text.ToString());
                return;
            }
            if (action == "holds" && detail == "since"
                && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long holdSequence) && holdSequence >= 0)
            {
                movementHolds.Clear();
                bool gap = false;
                if (simulation != null) PlayerContact.Since(simulation.State, holdSequence, movementHolds, out gap);
                var text = new StringBuilder("[Persistent City] movement holds since ")
                    .Append(holdSequence.ToString(CultureInfo.InvariantCulture))
                    .Append(" (read-only)\ngap=").Append(gap ? "true" : "false")
                    .Append("\noldest_sequence=").Append(PlayerContact.Ring.OldestSequence.ToString(CultureInfo.InvariantCulture))
                    .Append("\nlast_sequence=").Append(PlayerContact.Ring.LastSequence.ToString(CultureInfo.InvariantCulture))
                    .Append("\ncity_sequence=").Append(simulation == null ? "none" : simulation.State.PlayerHoldSequence.ToString(CultureInfo.InvariantCulture))
                    .Append("\ncontacts=").Append(PlayerContact.Contacts.ToString(CultureInfo.InvariantCulture))
                    .Append(" reports=").Append(PlayerContact.Reports.ToString(CultureInfo.InvariantCulture))
                    .Append(" applied=").Append(PlayerContact.Applied.ToString(CultureInfo.InvariantCulture))
                    .Append(" refused=").Append(PlayerContact.Refused.ToString(CultureInfo.InvariantCulture))
                    .Append("\ncount=").Append(movementHolds.Count.ToString(CultureInfo.InvariantCulture));
                foreach (var hold in movementHolds) text.Append('\n').Append(PlayerHolds.Format(hold, PlayerHolds.ReadbackLinePrefix));
                movementHolds.Clear();
                Debug.Log(text.ToString());
                return;
            }
            if (action == "replay-holds" && detail.Length > 0 && value.Length == 0) { StartHoldReplay(detail); return; }
            if (action == "replay-holds") { Debug.LogWarning("[Persistent City] hold replay refused: give one file path without spaces, e.g. /tmp/pc-holds.txt"); return; }
            Debug.LogWarning("[Persistent City] Unknown command. Use: pc movement status | pc movement trace [on|off] | pc movement corrections since <seq> | pc movement holds since <seq> | pc movement replay-holds <file>");
        }

        private void StartHoldReplay(string path)
        {
            if (failed || simulation == null) { Debug.LogWarning("[Persistent City] hold replay refused: no active city."); return; }
            if (settings.PhysicalEnabled || physical != null) { Debug.LogWarning("[Persistent City] hold replay refused: set PhysicalEnabled = false and load the starting checkpoint."); return; }
            if (holdReplay != null && ReferenceEquals(holdReplayCity, simulation)) { Debug.LogWarning("[Persistent City] hold replay refused: a replay is already running."); return; }
            List<PlayerHoldRecord> records;
            long start, end;
            string error;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > MaxHoldReplayCharacters) { Debug.LogWarning("[Persistent City] hold replay refused: missing or oversized file " + path); return; }
                if (!PlayerHolds.ReadSegment(File.ReadAllLines(path), out records, out start, out end, out error))
                { Debug.LogWarning("[Persistent City] hold replay refused: " + error); return; }
            }
            catch (Exception failure) when (failure is IOException || failure is UnauthorizedAccessException || failure is ArgumentException || failure is NotSupportedException)
            { Debug.LogWarning("[Persistent City] hold replay refused: " + failure.Message); return; }
            long city = simulation.State.PlayerHoldSequence;
            if (start != city)
            { Debug.LogWarning("[Persistent City] hold replay refused: the segment starts at " + start + " but the loaded city is at " + city + "; load the starting checkpoint."); return; }
            if (records.Count != 0 && records[0].Minute < simulation.State.Minute)
            { Debug.LogWarning("[Persistent City] hold replay refused: the first hold is stamped before the loaded city's clock."); return; }
            try { holdReplay = new PlayerHoldReplay(records, start, end); }
            catch (ArgumentException failure) { Debug.LogWarning("[Persistent City] hold replay refused: " + failure.Message); return; }
            holdReplayCity = simulation;
            Debug.Log("[Persistent City] hold replay started count=" + records.Count + " start=" + start + " end=" + end);
        }

        private void ForgetStaleHoldReplay()
        {
            if (holdReplayCity != null && !ReferenceEquals(holdReplayCity, simulation)) { holdReplay = null; holdReplayCity = null; }
        }

        private double HoldReplayLimit(double target)
        {
            if (holdReplay == null || simulation == null) return target;
            if (!ReferenceEquals(holdReplayCity, simulation)) { holdReplay = null; holdReplayCity = null; return target; }
            return Math.Max(simulation.State.Minute, holdReplay.Limit(target));
        }

        private void ApplyHoldReplay()
        {
            var replay = holdReplay;
            if (replay == null || simulation == null || !ReferenceEquals(holdReplayCity, simulation)) return;
            int before = replay.Applied;
            bool ok = replay.ApplyDue(simulation);
            for (int i = before; i < replay.Applied; i++) PlayerContact.Publish(replay[i], simulation.State, replay: true);
            if (!ok) { Debug.LogWarning("[Persistent City] hold replay refused: " + replay.Failure); holdReplay = null; holdReplayCity = null; return; }
            if (replay.Done)
            {
                Debug.Log("[Persistent City] hold replay complete applied=" + replay.Applied + " city_sequence=" + simulation.State.PlayerHoldSequence);
                holdReplay = null; holdReplayCity = null;
            }
        }
    }
}
