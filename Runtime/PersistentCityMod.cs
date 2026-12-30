using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BAModAPI;
using Newtonsoft.Json;
using PersistentCity.Compatibility;
using PersistentCity.Core;
using PersistentCity.Persistence;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

[assembly: AssemblyVersion("0.10.0.0")]
[assembly: AssemblyInformationalVersion("0.10.0-persistent-city-candidate")]
[assembly: RegisterModClass(typeof(PersistentCity.Runtime.PersistentCityMod))]

namespace PersistentCity.Runtime
{
    [ModEntryOnCityLoad]
    public sealed class PersistentCityMod : IModBigAmbitions
    {
        private GameObject? host;
        public string[] RelativeAssetBundlePaths => Array.Empty<string>();

        public Task OnLoadAsync(ModContext context)
        {
            const string name = "Persistent City Runtime";
            if (GameObject.Find(name) != null)
            {
                context.Logger.Warn("Persistent City is already loaded. This duplicate stays off.");
                return Task.CompletedTask;
            }
            host = new GameObject(name);
            var runtime = host.AddComponent<PopulationRuntime>();
            runtime.Initialize(context);
            runtime.ArmForCityLoad();
            return Task.CompletedTask;
        }

        public Task OnUnloadAsync()
        {
            if (host != null)
            {
                host.GetComponent<PopulationRuntime>()?.Shutdown();
                host.name += " (unloading)";
                UnityEngine.Object.Destroy(host);
                host = null;
            }
            return Task.CompletedTask;
        }
    }

    public sealed partial class PopulationRuntime : MonoBehaviour
    {
        private static readonly double MillisecondsPerTimestamp = 1000.0 / Stopwatch.Frequency;
        private readonly RloIdentityAdapter rlo = new RloIdentityAdapter();
        private IModLogger? log;
        private PrototypeSettings settings = new PrototypeSettings();
        private CitySimulator? simulation;
        private MultimodalRoutes? routes;
        private RouteObjectDiscovery? routeObjects;
        private PhysicalPopulation? physical;
        private DwellSpots dwellSpots = new DwellSpots();
        private bool physicalFailed;
        private readonly PhysicalSetupGate physicalSetupGate = new PhysicalSetupGate();
        private readonly CollectionHeadroom collectionHeadroom = new CollectionHeadroom();
        private int collectionGuard = -1;
        private readonly ResidentInspector inspector = new ResidentInspector();
        private bool inspectorFailed;
        private Action<string>? inspectorWarning;
        private object? saveIdentity;
        private object? initializingSave;
        private sealed class PreparedCity
        {
            public CityState State = null!;
            public SaveSession Saves = null!;
            public double ReadMilliseconds, CreateMilliseconds, ValidateMilliseconds;
            public string? EpochMarker;
            public long EpochSequence;
            public string KeyCheck = "";
        }

        private sealed class PopulationKeyRefusal : Exception
        {
            public PopulationKeyRefusal(string message, string savedKey, string check, CityState? saved = null) : base(message) { SavedKey = savedKey; Check = check; Saved = saved; }
            public string SavedKey { get; }
            public CityState? Saved { get; }
            public string Check { get; }
        }
        private Task<PreparedCity>? initialization;
        private SaveSession? saveSession;
        private NativeFoodMarket? foodMarket;
        private StreetFoodVendorMarket? vendorMarket;
        private string vendorApiAssembly = "";
        private string? initializingPayload;
        private bool initializingHadPayload;
        private Assembly? dependency;
        private float nextStart, nextDependencyCheck, nextStationScan, nextSummary;
        private readonly StartupClockHold startupHold = new StartupClockHold();
        private readonly PopulationKeyRetry keyRetry = new PopulationKeyRetry();
        private int gateChanges, roadSnapshots, seenRoadSnapshots, waitingFrames;
        private readonly Dictionary<string, int> roadRebuildReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        private string lastRoadRebuild = "";
        private int slowRoutingFrames, routingFrameLogs;
        private bool clockRetimingRoutes;
        private double maxRloCheckMilliseconds, maxGateCheckMilliseconds, maxStationSearchMilliseconds, maxPrepareMilliseconds;
        private bool failed, subscribed;
        private bool metadataLifetime;
        private string status = "";
        private long advanceFrames, advanceEvents;
        private double advanceMilliseconds, maxAdvanceMilliseconds;
        private double closureMilliseconds, maxClosureMilliseconds;
        private long closureFrames;
        private int maxAdvanceEvents;
        private long planningSlices, planningEvents, planningPendingFrames, seenPlanningRequests, planningRequests;
        private long eventRestarts, inlineRestarts, seenEventRestarts, seenInlineRestarts;
        private double planningMilliseconds, maxPlanningSliceMilliseconds;
        private string slowestPlanningUnit = "";
        private long slowestPlanningUnitNavMeshQueries;
        private string slowestSliceUnitStage = "";
        private double slowestSliceUnitMilliseconds, slowestSliceUnitNavMeshMilliseconds, slowestSliceJobMilliseconds;
        private int slowestSliceUnitNavMeshQueries;
        private long slowestSliceUnitNavMeshSamples;
        private readonly FoodContinuationMaximum slowestFoodContinuation = new FoodContinuationMaximum();
        private double slowestAdvanceUnitMilliseconds, slowestAdvanceStopMilliseconds, slowestAdvanceCallStopMilliseconds;
        private double slowestAdvanceMaximumUnitStopMilliseconds, slowestAdvanceP95UnitStopMilliseconds;
        private int slowestAdvanceStopUnits, slowestAdvanceUnitsOverStopThreshold;
        private string slowestAdvanceUnitsOverStopText = "";
        private int observedStopCrossingUnits, observedStopCrossingAdvances;
        private double observedStopCrossingMaximumMilliseconds;
        private string observedStopCrossingMaximumKind = "", observedStopCrossingText = "";
        private const int ListedStopCrossingAdvances = 4;
        private string slowestAdvanceUnit = "";
        private int slowestAdvanceCollections;
        private OptionalStopEnvironment? stopEnvironment;

        private IFoodMarket ComposeFoodMarkets(NativeFoodMarket shops)
        {
            var current = simulation ?? throw new InvalidOperationException("Vendor market needs an active city.");
            var save = SaveGameManager.Current;
            var api = StreetFoodBridge.Open(AppDomain.CurrentDomain.GetAssemblies(), out string reason, out vendorApiAssembly);
            log?.Info("Street Food vendor API " + (api == null ? "not bound: " + reason : "bound; api assembly: " + vendorApiAssembly));
            var policy = new FoodProductPolicySource(() => shops.LoadedNames, () => settings.FoodProductOverrides.Resolver, FoodProductMetadataApi.PublishSnapshot,
                message => log?.Warn("Food product policy fell back to the original three: " + message), FoodProductMetadataApi.PreviewSnapshot);
            shops.ProductPolicySource = policy;
            vendorMarket = new StreetFoodVendorMarket(current, api, reason, new VendorNavMeshSampler(), save.modData, Now,
                () => ReferenceEquals(save, SaveGameManager.Current), () => shops.LoadedNames == null ? null : policy.Current,
                settings.FoodChoice.FoodMenuMaximumOffersPerShop);
            vendorMarket.WorkSpike = (component, ms) => log?.Warn("Vendor mod-work spike >= 30 ms: " + component + "="
                + ms.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms");
            AttachVendorDecisionDiagnostics(current);
            return new FoodMarkets(current.State.Food!, shops, vendorMarket, id => simulation!.FindPlace(id).Position, policy,
                name => Money.TryFromNative(global::ItemHelper.GetDefaultMarketPrice(name), out var price) ? price : (Money?)null);
        }
        public object? FoodAwareness(string consumerId, int? day=null) => simulation?.InspectFoodAwareness(consumerId,day);
        public object? RivalMenuDiagnostics => simulation?.DumpRivalMenus();
        public object RivalFoodDiagnostics => new { Core=simulation?.DumpRivalFood(), RefreshUnits=foodMarket?.RivalRefreshUnits ?? 0, DetailReads=foodMarket?.RivalDetailReads ?? 0, Unavailable=foodMarket?.RivalUnavailable ?? "" };
        public object FoodDiagnostics => new { active = foodMarket != null, hourlyCustomerBatchesSuppressed = foodMarket?.SuppressedBatches ?? 0,
            nativeDrawsSuppressed = foodMarket?.SuppressedDraws ?? 0, nativePurchasesThisSession = foodMarket?.NativePurchases ?? 0,
            travelClockRate = simulation?.State.TravelClockRate ?? 0, walkingMetresPerGameMinute = routes?.WalkingMetresPerMinute ?? 0,
            lunchReachMetres = routes == null ? 0 : FoodClockReach.LunchReachMetres(routes.WalkingMetresPerMinute),
            mealOutcomes = FoodClockReach.Outcomes(simulation?.State.Food, 8).Select(o => new { outcome = o.Outcome, count = o.Count }).ToArray() };

        public FoodRoutineRecorder ObserveFoodRoutines()
        {
            if (failed || simulation == null || routes == null || !routes.ReadyForPopulation
                || !ReferenceEquals(saveIdentity, SaveGameManager.Current))
                throw new InvalidOperationException("A ready current population is required for food observation.");
            var homeDistricts = simulation.State.Places.Where(p => p.Kind == PlaceKind.Home && !string.IsNullOrWhiteSpace(p.District))
                .Select(p => p.District).Distinct(StringComparer.Ordinal).ToArray();
            return new FoodRoutineRecorder(simulation, FoodHouseholdCatalogue.Read(homeDistricts));
        }

        public FoodRouteBatch QuoteFoodRoutes(FoodRoutineCapture capture, FoodRoutinePlan plan,
            IReadOnlyList<FoodBusiness> businesses, int maximumCandidates = 3)
        {
            if (failed || simulation == null || routes == null || !routes.ReadyForPopulation
                || !ReferenceEquals(saveIdentity, SaveGameManager.Current) || capture.CityKey != simulation.State.PopulationKey)
                throw new InvalidOperationException("The observed city must still be active for route quotes.");
            var observedRoutes = routes;
            var observedSave = saveIdentity;
            var guarded = new FoodObservationRoutes(observedRoutes, () => !failed && ReferenceEquals(saveIdentity, observedSave)
                && ReferenceEquals(observedSave, SaveGameManager.Current) && ReferenceEquals(routes, observedRoutes) && observedRoutes.ReadyForPopulation);
            return new FoodRouteBatch(capture, plan, businesses, simulation.State.Places, guarded,
                "Native complete public walking paths at diagnostic capture time; historical traffic/access is not replayed", maximumCandidates);
        }

        private sealed class FoodObservationRoutes : IRoutePlanner
        {
            private readonly IRoutePlanner source;
            private readonly Func<bool> current;
            public FoodObservationRoutes(IRoutePlanner source, Func<bool> current) { this.source = source; this.current = current; }
            public Route? Plan(Place from, Place to, double at, TravelPreferences preferences)
            {
                if (!current()) throw new InvalidOperationException("City/navigation changed during food observation; discard the unfinished quote batch.");
                return source.Plan(from, to, at, preferences);
            }
        }

        public void Initialize(ModContext context)
        {
            log = context.Logger;
            RegisterVendorDiagnostics();
            RegisterResearchDiagnostics();
            try
            {
                FoodProductMetadataApi.BindMainThread(); metadataLifetime = true;
                NativeFoodOwnership.Install();
                NativeFoodOwnership.EnsureSave();
                if (NativeFoodOwnership.Error.Length > 0) throw new InvalidDataException(NativeFoodOwnership.Error);
                string path = Path.Combine(context.ModRootPath, "persistent-city.json");
                if (File.Exists(path)) settings = JsonConvert.DeserializeObject<PrototypeSettings>(File.ReadAllText(path)) ?? throw new InvalidDataException("Configuration is null.");
                settings.FoodProductOverrides.ReportOnce(message => log.Info(message));
                SaveCostDiagnosticsRequested = settings.SaveCostDiagnostics;
                NativeSaveHandOff.Install();
                if (NativeSaveHandOff.Status.Length > 0) log.Warn("Persistent City saves on the main thread: " + NativeSaveHandOff.Status);
                inspector.ShopName = place => foodMarket?.NameOf(place);
                inspector.CurrentOwnShop = ObservedOwnShop;
                settings.FoodChoice.Clamp(message => log.Info(message));
                log.Info("Food menu policy v1: configured="+settings.FoodMenuMaximumOffersPerShop+", effective native maximum="+Math.Min(FoodMenuPolicy.LiveMaximumOffers,settings.FoodMenuMaximumOffersPerShop)+"; reserved product codes grant no sale permission.");
                settings.MarketResearch.Clamp(message => log.Info(message));
                ResearchBilling.Install(); ResearchAgencyDialog.Install(); ResearchMessages.Check();
                settings.Rivals.Clamp(message => log.Info(message));
                log.Info("Rival choice revision 1: estimated availability; weight="+settings.RivalChoiceWeight+", service="+settings.RivalAssumedServiceMinutes+", refresh="+settings.RivalRefreshGameMinutes+", reads/unit="+settings.RivalReadsPerUnit+", service limits "+RivalServiceCalibration.Label+": "+settings.Rivals.ServiceLimitsText());
                settings.Awareness.Clamp(message => log.Info(message));
                settings.Campaigns.Clamp(message => log.Info(message));

                settings.Weather.Clamp(message => log.Info(message));
                log.Info("E1 weather revision 1; missing/failed source is unknown (neutral).");
                log.Info("Food awareness v1: radius="+settings.Awareness.RadiusMetres.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    +", draws/anchor="+settings.Awareness.DrawsPerAnchor+", discovery="+settings.Awareness.DiscoveryProbability.ToString(System.Globalization.CultureInfo.InvariantCulture));
                settings.FoodMemory.Clamp(message => log.Info(message));
                log.Info("Regulars projection: served visits=" + settings.FoodMemoryRegularServedVisits
                    + ", recent days=" + settings.FoodMemoryRegularRecentDays + "; read-only observed feedback.");
                log.Info("Food memory policy B revision 1; next-boundary activation, captured decision contributions.");
                if (!Position.Finite(settings.GameClockFactor) || settings.GameClockFactor < .1 || settings.GameClockFactor > 1)
                    throw new InvalidDataException("GameClockFactor must be between 0.1 and 1 (one third gives three times as much travel time per day).");
                if (settings.MaximumPedestrians < 1 || settings.MaximumPedestrians > 256 || settings.MaximumVehicles < 1 || settings.MaximumVehicles > 64
                    || !Position.Finite(settings.PhysicalRadiusMetres) || settings.PhysicalRadiusMetres < 30 || settings.PhysicalRadiusMetres > 300)
                    throw new InvalidDataException("Physical limits must be 1–256 pedestrians, 1–64 vehicles and a 30–300 metre radius.");
                settings.ReportInteriorSettings(message => log.Info(message));
                settings.ReportStreetLifeSettings(message => log.Info(message));
                if (!settings.Enabled)
                {
                    Say("Persistent City is disabled by a developer configuration override. Remove the override and reload the city to start it.");
                    enabled = false;
                }
                else log.Info(settings.ConfigInEffectLine());
            }
            catch (Exception error) { Fail(error.Message); }
        }

        private const int MaximumSkipStepsPerFrame = 16;
        private long skipFrameStarted;
        private double SkipMillisecondsLeft => PopulationFrameBudget.SkipMilliseconds
            - (skipFrameStarted == 0 ? 0 : (Stopwatch.GetTimestamp() - skipFrameStarted) * MillisecondsPerTimestamp);

        private void ContinueSkip()
        {
            try
            {
                for (int step = 1; step < MaximumSkipStepsPerFrame && !failed && simulation != null && NativeCityClock.ProcessingEconomySkip
                    && !NativeCityClock.Refused && SkipMillisecondsLeft > 0 && simulation.IsCaughtUpTo(AccountingClock.Target(Now())); step++)
                {
                    NativeCityClock.StepSkip();
                    UpdateCity();
                }
            }
            finally { skipFrameStarted = 0; }
        }

        private void UpdateCity()
        {
            UpdateCityClock.Begin();
            if (skipFrameStarted == 0) skipFrameStarted = Stopwatch.GetTimestamp();
            try
            {
                ObserveCollectionHeadroom();
                if (!PrepareAccountingSaveChange()) return;
                var save = SaveGameManager.Current;
                if (NativeInteriorCityView.Configured && (save == null || UI.Load.LoadScene.isLoading
                    || saveIdentity != null && !ReferenceEquals(saveIdentity, save))) RestoreInterior();
                ArmStartupClock(save);
                if (save == null) return;
                if (saveIdentity != null && !ReferenceEquals(saveIdentity, save))
                    ResetPopulationForSaveChange();
                if (simulation == null)
                {
                    if (initialization != null) { CompleteInitialization(); return; }
                    ArmStartupClock(save);
                    bool released = startupHold.Update(UI.Load.LoadScene.isLoading, Time.unscaledDeltaTime, Time.unscaledTime >= nextStart, () =>
                    {
                        nextStart = Time.unscaledTime + 1;
                        TryStart();
                    });
                    if (released && !failed && simulation == null && initialization == null)
                    {
                        NativeCityClock.Stop();
                        log?.Warn("Persistent City startup is still waiting after " + startupHold.LimitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            + " seconds (RLO " + startupHold.Dependency + "); native time is released. If native time enters another minute before the city attaches, the saved city is refused as before.");
                        if (startupHold.DependencyGaveUp && lastRloRead != null) Say(StartupDependencyStatus.Text(lastRloRead.Reason, lastRloRead.Message, true));
                    }
                    return;
                }
                NativeShopFloor.Update();
                if (!BeginAccountingObservations()) return;
                foodMarket?.RefreshDiscovery();
                routeObjects?.Step(preparingPausedCity: Time.timeScale == 0);
                RloOverrules.Poll(Time.unscaledTime, log);
                ModFrames.Charge(GcAllocationSegment.ModPrelude);
                if (Time.unscaledTime >= nextDependencyCheck)
                {
                    long checkStarted = Stopwatch.GetTimestamp();
                    nextDependencyCheck = Time.unscaledTime + 30;
                    var source = ReadRlo("periodic");
                    var continuity = source.Continuity(simulation.State);
                    rloDiffers = continuity == DonorContinuity.Different;
                    maxRloCheckMilliseconds = Math.Max(maxRloCheckMilliseconds, (Stopwatch.GetTimestamp() - checkStarted) * MillisecondsPerTimestamp);
                    if (!DonorReads.Continues(continuity))
                    {
                        Fail("RLO donor catalogue is no longer available or differs from this snapshot (" + continuity + ", " + source.Reason + "): " + source.Message + " Existing saved state is preserved.");
                        return;
                    }
                    if ((continuity == DonorContinuity.Transient) != rloTransient)
                    {
                        rloTransient = !rloTransient;
                        log?.Info(rloTransient ? "RLO transient (" + source.Reason + "): " + source.Message + " The city continues and saves on its saved donor catalogue; no identity is created, renamed or regenerated."
                            : "RLO ready again and matching the saved donor catalogue; the transient window ended.");
                    }
                    gateRefreshDue = true;
                    nextStationScan = Time.unscaledTime + 15;
                }
                else if (gateRefreshDue)
                {
                    gateRefreshDue = false;
                    long gateStarted = Stopwatch.GetTimestamp();
                    string gateChange = routes?.Refresh() ?? "";
                    maxGateCheckMilliseconds = Math.Max(maxGateCheckMilliseconds, (Stopwatch.GetTimestamp() - gateStarted) * MillisecondsPerTimestamp);
                    if (gateChange.Length > 0) { gateChanges++; log?.Info("Public gates changed (" + gateChange + "); road snapshot discarded; a new one follows station preparation and reuses the live road scene."); }
                }
                else if (Time.unscaledTime >= nextStationScan)
                {
                    nextStationScan = float.PositiveInfinity;
                    routes?.RefreshStations();
                }
                long rloCharged = Stopwatch.GetTimestamp();
                ModFrames.Charge(GcAllocationSegment.ModRlo, rloCharged);
                double target = Now();
                if (target < simulation.State.Minute - 0.001)
                {
                    Fail("Game clock moved behind the population snapshot. Reload the matching save; no state was overwritten.");
                    return;
                }
                if (retimeReport != null) { WriteRetimeReport(); long reported = Stopwatch.GetTimestamp(); WaitForRetime(reported); CloseRetimeReport(rloCharged, reported, "own update"); return; }
                if (routeRebuild != null) { long rebuildStarted = Stopwatch.GetTimestamp(); var rebuildMark = RetimeMark(); ContinueRouteRebuild(rebuildMark, rebuildStarted); WaitForRetime(); return; }
                if (vendorMarket?.Prepare((long)target) == true) { ModFrames.Charge(GcAllocationSegment.ModFood); return; }
                foodMarket?.RefreshRoutineHours(target);
                RefreshBusinessTypes(simulation.State.Places, target, "hour");
                ModFrames.Charge(GcAllocationSegment.ModFood);
                simulation.RefreshOptionalStops();
                ModFrames.Detail(GcAllocationSegment.ModOptionalStopsRefresh);
                RunPhysical(physicalBeforeAdvance ??= () => physical?.BeforeAdvance());
                ModFrames.Detail(GcAllocationSegment.ModOptionalStopsPhysical);
                ModFrames.Charge(GcAllocationSegment.ModOptionalStops);
                double clockRate = NativeTravelPace.ClockRate;
                long retimeStarted = Stopwatch.GetTimestamp();
                if (retimeDriver.Holding && physical == null && (retimedRoutes == null || retimedRoutesRate != clockRate)
                    && ClockRetimeStages.Next(clockRate, simulation.State.TravelClockRate, false) != ClockRetimeStage.None)
                {
                    var routesMark = RetimeMark();
                    retimedRoutes = new MultimodalRoutes(simulation.State.Places, TravelTiming.WalkingMetresPerMinute(NativeTravelPace.WalkingMetresPerSecond, clockRate), clockRate, dependency, routeObjects);
                    retimedRoutesRate = clockRate;
                    retimeAllocation.Add(RetimeAllocationStage.Routes, routesMark, GcAllocationCounter.Mark());
                    retimeFrames.Observe(RetimeFrameStage.Routes, (Stopwatch.GetTimestamp() - retimeStarted) * MillisecondsPerTimestamp, "", Time.frameCount);
                    WaitForRetime(); return;
                }
                if (ClockRetimeStages.FinishesMinuteFirst(clockRate, simulation.State.TravelClockRate, retimeHoldsClock && !retimeSettling || retimeDriver.Holding || physical?.ReleasingForRetime == true,
                    simulation.IsCaughtUpTo(AccountingClock.Target(target))))
                { retimeHoldsClock = retimeSettling = true; goto advance; }
                retimeSettling = false;
                double retimeBudget = frameBudget.Retime(UpdateCityClock.Elapsed());
                GcAllocationCounter.Probe();
                var retimeMark = GcAllocationCounter.Mark();
                var retime = retimeDriver.Update(simulation.State, clockRate, physical != null, NativeTravelPace.WalkingMetresPerSecond, retimeBudget);
                var updated = retime == ClockRetimeOutcome.None ? retimeMark : GcAllocationCounter.Mark();
                retimeAllocation.Observe(retime);
                retimeHoldsClock = retime != ClockRetimeOutcome.None && retime != ClockRetimeOutcome.Committed;
                if (retime != ClockRetimeOutcome.None)
                {
                    OpenRetimeTally();
                    retimeAllocation.Add(retime == ClockRetimeOutcome.Committed ? RetimeAllocationStage.Commit : RetimeAllocationStage.Journeys, retimeMark, updated);
                }
                if (retime == ClockRetimeOutcome.None)
                {
                    retimeReleaseMilliseconds = 0; retimeReleaseUpdates = 0; retimedRoutes = null; retimeFrames.Reset();
                    if (physical?.ReleasingForRetime == true)
                    {
                        if (ReleaseBodiesForRetime(retimeStarted, retimeBudget, tracked: false)) { physical.Dispose(); physical = null; }
                        else { WaitForRetime(); return; }
                    }
                    else releaseOvershoot.Reset();
                }
                else
                {
                    if (retime == ClockRetimeOutcome.ReleaseBodies)
                    {
                        string releaseStage = physical!.RetimeReleaseStage;
                        if (ReleaseBodiesForRetime(retimeStarted, retimeBudget, tracked: true)) { physical!.Dispose(); physical = null; }
                        retimeReleaseUpdates++;
                        double releaseElapsed = (Stopwatch.GetTimestamp() - retimeStarted) * MillisecondsPerTimestamp;
                        retimeReleaseMilliseconds += releaseElapsed;
                        retimeFrames.Observe(RetimeFrameStage.Release, releaseElapsed, releaseStage, Time.frameCount);
                    }
                    else if (retime == ClockRetimeOutcome.Restarted)
                    {
                        retimeFrames.Observe(RetimeFrameStage.Journeys, (Stopwatch.GetTimestamp() - retimeStarted) * MillisecondsPerTimestamp, "restart", Time.frameCount);
                        log?.Info("Clock retime inputs changed between slices; the retime restarts in slices (restart "
                            + retimeDriver.Restarts.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
                    }
                    else if (retime == ClockRetimeOutcome.Committed)
                    {
                        retimeCommitMilliseconds = (Stopwatch.GetTimestamp() - retimeStarted) * MillisecondsPerTimestamp;
                        if (retimeDriver.Degraded > 0)
                            log?.Info("Clock retime degraded " + retimeDriver.Degraded.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                + " journeys: each keeps its old pace on its current road edge or drives outside traffic until its next road section; "
                                + retimeDriver.PoseDegraded.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                + " of them could not keep their exact pose on the retimed route and left traffic or kept their old timing; "
                                + retimeDriver.TimingKept.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                + " kept their old timing outside traffic because another retime check refused them.");
                        var swapped = retimedRoutes != null && retimedRoutesRate == clockRate ? retimedRoutes
                            : new MultimodalRoutes(simulation.State.Places, TravelTiming.WalkingMetresPerMinute(NativeTravelPace.WalkingMetresPerSecond, clockRate), clockRate, dependency, routeObjects);
                        retimedRoutes = null;
                        if (foodMarket != null) log?.Info(FoodClockReach.RetimeLine(clockRate, swapped.WalkingMetresPerMinute));
                        if (routes != null) { swapped.ReuseRoadSceneForRetiming(routes); routes.ReleaseRetainedPaths(); }
                        routes = swapped;
                        seenRoadSnapshots = 0; clockRetimingRoutes = true;
                        var swapMark = GcAllocationCounter.Mark();
                        retimeAllocation.Add(RetimeAllocationStage.Routes, updated, swapMark);
                        routeRebuild = simulation.BeginRebuildRoutes(routes, retimeDriver.TakeRetimedTraffic());
                        retimeAllocation.Add(RetimeAllocationStage.Rebuild, swapMark, GcAllocationCounter.Mark());
                        rebuildOvershoot.Reset();
                        retimeFrames.Observe(RetimeFrameStage.Commit, (Stopwatch.GetTimestamp() - retimeStarted) * MillisecondsPerTimestamp, "", Time.frameCount);
                    }
                    else retimeFrames.Observe(RetimeFrameStage.Journeys, (Stopwatch.GetTimestamp() - retimeStarted) * MillisecondsPerTimestamp, "", Time.frameCount);
                    WaitForRetime(); return;
                }
                advance:
                ModFrames.Detail(GcAllocationSegment.ModRoutesRetime);
                long prepareStarted = Stopwatch.GetTimestamp();
                bool prepared = routes == null || routes.Prepare();
                if (routes != null && routes.LastDiscoveryGateChange.Length > 0)
                { gateChanges++; log?.Info("Discovered public gate change: " + routes.LastDiscoveryGateChange + "."); }
                double prepareElapsed = (Stopwatch.GetTimestamp() - prepareStarted) * MillisecondsPerTimestamp;
                maxPrepareMilliseconds = Math.Max(maxPrepareMilliseconds, prepareElapsed);
                maxStationSearchMilliseconds = Math.Max(maxStationSearchMilliseconds, routes?.TakeStationSearchMilliseconds() ?? 0);
                int snapshots = routes?.RoadSnapshots ?? 0;
                if (snapshots > seenRoadSnapshots)
                {
                    roadSnapshots += snapshots - seenRoadSnapshots;
                    string reason = clockRetimingRoutes ? "clock-rate" : routes!.LastRoadRebuildReason;
                    clockRetimingRoutes = false;
                    roadRebuildReasons.TryGetValue(reason, out int count); roadRebuildReasons[reason] = count + snapshots - seenRoadSnapshots;
                    lastRoadRebuild = reason + " index=" + routes!.LastRoadInvalidationIndex;
                    log?.Info("Road snapshot started: frame=" + Time.frameCount + ", reason=" + lastRoadRebuild
                        + ", scene searches in this planner=" + routes.RoadSceneSearches + ", reused unchanged snapshot=" + routes.LastRoadSnapshotReused + ".");
                }
                seenRoadSnapshots = snapshots;
                ModFrames.Charge(GcAllocationSegment.ModRoutes);
                if (!prepared)
                {
                    RecordRoutingFrame(prepareElapsed, 0, false); waitingFrames++;
                    PhysicalAllocation.Begin(gcSampler);
                    try { RunPhysical(physicalUpdate ??= () => physical?.Update()); }
                    finally { PhysicalAllocation.End(GcAllocationSegment.PhysicalUnattributedWaiting); }
                    SuspendInspector(); return;
                }
                long closureStarted = Stopwatch.GetTimestamp();
                bool networkReady = simulation.TryRefreshTrafficClosures(frameBudget.Slice(UpdateCityClock.Elapsed(), ClockRetimeStages.SliceMilliseconds));
                double closureElapsed = (Stopwatch.GetTimestamp() - closureStarted) * MillisecondsPerTimestamp;
                if (!networkReady)
                {
                    RecordRoutingFrame(prepareElapsed, closureElapsed, false); waitingFrames++;
                    ModFrames.Charge(GcAllocationSegment.ModClosures);
                    PhysicalAllocation.Begin(gcSampler);
                    try { RunPhysical(physicalUpdate ??= () => physical?.Update()); }
                    finally { PhysicalAllocation.End(GcAllocationSegment.PhysicalUnattributedWaiting); }
                    SuspendInspector(); return;
                }
                closureFrames++; closureMilliseconds += closureElapsed;
                maxClosureMilliseconds = Math.Max(maxClosureMilliseconds, closureElapsed);
                RecordRoutingFrame(prepareElapsed, closureElapsed, true);
                if (!NativeCityClock.CheckInputEpoch(target, simulation.State.Minute)) { StopAccounting(); return; }
                ModFrames.Charge(GcAllocationSegment.ModClosures);
                bool publishedNetwork = simulation.NetworkPublished;
                if (publishedNetwork) UpdateCityClock.Reserve();
                bool setupWanted = !publishedNetwork && settings.PhysicalEnabled && !physicalFailed && physical == null && !BuildingManager.IsInsideBuilding && !NativeTravelPace.HiddenTravel;
                if (!publishedNetwork && !physicalSetupGate.Reserve(setupWanted))
                {
                    CheckCollectionHeadroom();
                    var advanceHeap = GcAllocationBegin();
                    AdvanceAllocation.Begin(gcSampler);
                    int collectionsBefore = GC.CollectionCount(0);
                    long sinceBefore = collectionGuard == 1 ? GcAllocationCounter.BytesSinceCollection() : -1;
                    double advanceTarget = HoldReplayLimit(Math.Max(AccountingClock.Target(target), simulation.State.Minute));
                    try { AdvancePopulation(advanceTarget); FinishEstimatedTrips(); WarmUpcomingPaths(advanceTarget); }
                    finally { AdvanceAllocation.End(); }
                    long sinceAfter = sinceBefore >= 0 ? GcAllocationCounter.BytesSinceCollection() : -1;
                    if (sinceBefore >= 0 && GC.CollectionCount(0) == collectionsBefore) collectionHeadroom.NoteAdvance(sinceAfter - sinceBefore);
                    GcAllocationEnd(GcAllocationSegment.Advance, advanceHeap);
                }
                if (simulation.PurchaseFault is string purchaseFault)
                {
                    log?.Warn("Need purchase native restore failed; the uncertain receipt is kept: " + purchaseFault);
                    StopAccounting("Need purchase native restore failed: " + purchaseFault); return;
                }
                ApplyHoldReplay();
                ModFrames.Charge(GcAllocationSegment.ModHoldReplay);
                double beforeSetup = UpdateCityClock.Elapsed();
                if (setupWanted && physicalSetupGate.Admit(beforeSetup))
                {
                    PhysicalAllocation.Begin(gcSampler);
                    try
                    {
                        physical = new PhysicalPopulation(transform, simulation, routes!, dependency!, log!, settings.MaximumPedestrians, settings.MaximumVehicles, settings.PhysicalRadiusMetres, dwellSpots, settings.MovementFaultAcquirePercent);
                        log?.Info("Physical population setup: " + Milliseconds(UpdateCityClock.Elapsed() - beforeSetup) + " ms after "
                            + Milliseconds(beforeSetup) + " ms of this update, waited " + physicalSetupGate.LastWait.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            + " updates for a light frame (" + physicalSetupGate.Deferred.ToString(System.Globalization.CultureInfo.InvariantCulture) + " deferred updates in total, "
                            + physicalSetupGate.Reserved.ToString(System.Globalization.CultureInfo.InvariantCulture) + " updates reserved without advancement).");
                    }
                    catch (Exception error)
                    {
                        physicalFailed = true;
                        PhysicalPedestrians.DestroyReserve();
                        if (NativeInteriorCityView.Configured) NativeInteriorCityView.FailClosed();
                        log?.Warn("Physical population unavailable; ordinary spawning restored, persistent background simulation remains active: " + error);
                    }
                    finally { PhysicalAllocation.End(GcAllocationSegment.PhysicalUnattributedSetup); }
                }
                ModFrames.Charge(GcAllocationSegment.ModPhysicalSetup);
                PhysicalAllocation.Begin(gcSampler);
                double physicalStarted = UpdateCityClock.Elapsed();
                try { RunPhysical(physicalUpdate ??= () => physical?.Update()); }
                finally { PhysicalAllocation.End(); }
                if (physical != null) frameBudget.ObservePhysical(UpdateCityClock.Elapsed() - physicalStarted - UpdateCityClock.BuildMilliseconds);
                UpdateInspector();
                ModFrames.Charge(GcAllocationSegment.ModInspector);
                if (Time.unscaledTime >= nextSummary)
                {
                    nextSummary = Time.unscaledTime + 60;
                    var state = simulation.State;
                    log?.Info("Population: " + state.Citizens.Count + " citizens; " + state.Citizens.Count(c => c.Phase == CitizenPhase.Travelling)
                        + " travelling, " + state.Citizens.Count(c => c.Phase == CitizenPhase.WaitingForRoute) + " awaiting a route, "
                        + state.Citizens.Count(c => c.Phase == CitizenPhase.WaitingForOpening) + " awaiting opening; clock "
                        + state.Minute.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ", lag "
                        + Math.Max(0, target - state.Minute).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                        + " game minutes. Advancement this observation: " + advanceFrames + " frames, " + advanceEvents + " events, "
                        + advanceMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms total, "
                        + maxAdvanceMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms maximum advance, "
                        + maxAdvanceEvents + " maximum events in one frame; these figures cover advancement calls only. Slowest advance: unit "
                        + slowestAdvanceUnitMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms ("
                        + (slowestAdvanceUnit.Length == 0 ? "none" : slowestAdvanceUnit) + "), optional-stop reads "
                        + slowestAdvanceStopMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, "
                        + slowestAdvanceCollections + " garbage collections completed during it. Optional-stop reads per unit in the slowest advance: "
                        + slowestAdvanceStopUnits + " units, call total "
                        + slowestAdvanceCallStopMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, maximum "
                        + slowestAdvanceMaximumUnitStopMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, p95 "
                        + slowestAdvanceP95UnitStopMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, "
                        + slowestAdvanceUnitsOverStopThreshold + " units over 5 ms [" + slowestAdvanceUnitsOverStopText
                        + "]. Optional-stop units over 5 ms this observation: " + observedStopCrossingUnits + " units in "
                        + observedStopCrossingAdvances + " advances, maximum "
                        + observedStopCrossingMaximumMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms ("
                        + (observedStopCrossingMaximumKind.Length == 0 ? "none" : observedStopCrossingMaximumKind) + ") ["
                        + observedStopCrossingText + (observedStopCrossingAdvances > ListedStopCrossingAdvances ? " | +" + (observedStopCrossingAdvances - ListedStopCrossingAdvances) + " more advances" : "")
                        + "]. Optional-stop reads this observation (refresh and advancement): "
                        + (stopEnvironment?.SeamCalls ?? 0) + " calls, "
                        + (stopEnvironment?.SeamMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms total, "
                        + (stopEnvironment?.MaximumSeamMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms maximum, "
                        + (stopEnvironment?.ParkTriggerScans ?? 0) + " park trigger scans; geometry door samples "
                        + (stopEnvironment?.DoorSamples ?? 0) + " (maximum " + (stopEnvironment?.MaximumDoorMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms; door search maximum " + (stopEnvironment?.Doors.MaximumSearchMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms over " + (stopEnvironment?.Doors.DoorSearches ?? 0) + " searches, " + (stopEnvironment?.Doors.IndexedSearches ?? 0) + " indexed, NavMesh queue maximum "
                        + (stopEnvironment?.Doors.MaximumNavigationMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, door index builds "
                        + (stopEnvironment?.Doors.IndexBuilds ?? 0) + " (" + (stopEnvironment?.Doors.IndexedDoors ?? 0) + " doors, " + (stopEnvironment?.Doors.PendingRequests ?? 0) + " requests waited for the index, slice maximum "
                        + (stopEnvironment?.Doors.MaximumIndexSliceMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms)), park builds on demand " + (stopEnvironment?.ParkBuilds ?? 0) + " (maximum " + (stopEnvironment?.MaximumParkMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms with setup), audience builds on demand " + (stopEnvironment?.AudienceBuilds ?? 0) + " (maximum " + (stopEnvironment?.MaximumAudienceMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms), warm-up park/audience slices " + (stopEnvironment?.ParkWarmup.Slices ?? 0) + "/" + (stopEnvironment?.AudienceWarmup.Slices ?? 0)
                        + " (setups " + (stopEnvironment?.ParkWarmup.Setups ?? 0) + ", maximum " + Math.Max(stopEnvironment?.ParkWarmup.MaximumMilliseconds ?? 0, stopEnvironment?.AudienceWarmup.MaximumMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms, failures " + ((stopEnvironment?.ParkWarmup.Failures ?? 0) + (stopEnvironment?.AudienceWarmup.Failures ?? 0)) + "), frame-budget deferrals " + (stopEnvironment?.GeometryDeferrals ?? 0) + ". Slowest scene scan for optional stops: "
                        + (stopEnvironment?.MaximumScanMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms (" + (stopEnvironment?.SlowestScan ?? "none") + "). Routes: "
                        + roadSnapshots + " road snapshots started (" + gateChanges + " for gate changes), "
                        + waitingFrames + " frames waiting for routes; rebuild reasons ["
                        + string.Join(", ", roadRebuildReasons.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value))
                        + "]; slow routing frames " + slowRoutingFrames + " (first " + routingFrameLogs + " logged); last rebuild " + lastRoadRebuild
                        + "; this planner scene searches " + (routes?.RoadSceneSearches ?? 0) + ", maximum "
                        + (routes?.MaximumRoadSceneSearchMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms, station captures " + (routes?.StationSearches ?? 0)
                        + "; discovery sweeps " + (routeObjects?.Sweeps ?? 0) + ", last branch captures " + (routeObjects?.LastSweepBranchCaptures ?? 0)
                        + ", split hints " + (routeObjects?.SplitBranches ?? 0)
                        + ", maximum slice " + (routeObjects?.MaximumSliceMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms, last sweep " + (routeObjects?.LastSweepSeconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " s / " + (routeObjects?.LastSweepMilliseconds ?? 0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms work; slowest RLO check "
                        + maxRloCheckMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms (RLO contract bindings this session "
                        + rlo.Bindings + ", " + rlo.BindingMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms), door search "
                        + maxGateCheckMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, station search "
                        + maxStationSearchMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, preparation frame "
                        + maxPrepareMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms. Closure refresh: "
                        + closureFrames + " calls, " + closureMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms total, " + maxClosureMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms maximum, gate clearance reused "
                        + (routes?.LastRoadGateClearanceReused == true) + ", node validations deferred " + (routes?.ClosureValidationsDeferred ?? 0) + ". Route planning across frames: "
                        + planningRequests + " requests, " + planningSlices + " slices, " + planningEvents + " events completed, "
                        + planningPendingFrames + " frames ended with a plan pending, "
                        + planningMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms total, slowest slice "
                        + maxPlanningSliceMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms ending in "
                        + (slowestPlanningUnit.Length == 0 ? "none" : slowestPlanningUnit) + " with " + slowestPlanningUnitNavMeshQueries
                        + " NavMesh path queries; event restarts " + eventRestarts + " (inline escapes removed in F3; compatibility count "
                        + inlineRestarts + "), road search restarts " + (routes?.RoadSearchRestarts ?? 0)
                        + ", units " + (routes?.JobUnits ?? 0) + ", reused plan jobs " + (routes?.JobsReused ?? 0) + ", query/unit admission deferrals " + (routes?.JobAdmissionDeferrals ?? 0)
                        + ", path reserve ms " + (routes?.JobPathReserveMilliseconds ?? 0) + ". "
                        + PlanningSliceAnatomy.Text(maxPlanningSliceMilliseconds, slowestSliceJobMilliseconds, slowestSliceUnitStage, slowestSliceUnitMilliseconds,
                            slowestSliceUnitNavMeshMilliseconds, slowestSliceUnitNavMeshQueries, slowestSliceUnitNavMeshSamples)
                        + " Slowest food continuation: " + slowestFoodContinuation.Milliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                        + " ms (" + (slowestFoodContinuation.Step.Length == 0 ? "none" : slowestFoodContinuation.Step) + "). Advance forecast: event unit "
                        + advanceAdmission.Events.Milliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, planning unit "
                        + advanceAdmission.Planning.Milliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms, "
                        + advanceAdmission.SkippedSamples + " samples skipped for collections, thread CPU " + ThreadCpuClock.Available + ". "
                        + (physical?.Diagnostics ?? "Physical population inactive."));
                    if (simulation.Traffic != null)
                        log?.Info("Citywide traffic: " + (simulation.Traffic.VehicleCount - simulation.ThroughCarCount) + " persistent cars, "
                            + simulation.ThroughCarCount + " through cars (share " + simulation.ThroughTrafficShare.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                            + ", " + simulation.ThroughCarsGenerated + " generated), "
                            + simulation.Traffic.PendingEventCount + " scheduled road events, " + simulation.Traffic.LinkCount + " road sections.");
                    if (collectionGuard == 1)
                        log?.Info("Collection headroom: " + collectionHeadroom.Cycles + " collection cycles, " + collectionHeadroom.WantedUpdates + " advancement updates predicted to collect in "
                            + collectionHeadroom.WantedCycles + " cycles (" + collectionHeadroom.CappedCycles + " had more than " + CollectionHeadroom.MaximumWantedUpdates + " such updates); deferral is report-only.");
                    ResetAdvanceDiagnostics();
                }
                ModFrames.Charge(GcAllocationSegment.ModSummary);
            }
            catch (Exception error) { Fail(error.ToString()); }
        }

        private void ObserveCollectionHeadroom()
        {
            if (collectionGuard < 0)
                collectionGuard = UnityEngine.Scripting.GarbageCollector.isIncremental || !GcAllocationCounter.SinceCollectionAvailable ? 0 : 1;
            if (collectionGuard != 1) return;
            int before = GC.CollectionCount(0);
            long since = GcAllocationCounter.BytesSinceCollection(), live = GC.GetTotalMemory(false);
            collectionHeadroom.Observe(before, since, live, GC.CollectionCount(0));
        }

        private void CheckCollectionHeadroom()
        {
            if (collectionGuard != 1 || NativeCityClock.ProcessingEconomySkip) return;
            int before = GC.CollectionCount(0);
            long since = GcAllocationCounter.BytesSinceCollection();
            collectionHeadroom.WantsDeferral(before, since, GC.CollectionCount(0));
        }

        internal string CollectionHeadroomJson() => collectionHeadroom.ReportJson(collectionGuard == 1);

        private void AdvancePopulation(double target)
        {
            var active = simulation ?? throw new InvalidOperationException("Population is not active.");
            long started = Stopwatch.GetTimestamp();
            NativeCityClock.ObserveSimulationLag(target, active.State.Minute);
            int events = 0, citizenEvents = 0;
            double elapsed = 0, unitStarted = 0, slowestUnit = 0;
            string slowestKind = "";
            int collectionsBefore = GC.CollectionCount(0);
            var unitSeams = stopEnvironment?.UnitSeams;
            bool unitCpu = unitSeams?.RecordsCpu == true && ThreadCpuClock.Available;
            bool forecastCpu = ThreadCpuClock.Available;
            long callCpu = unitCpu ? ThreadCpuClock.Nanoseconds() : -1;
            stopEnvironment?.Maintain();
            AdvanceAllocation.Detail(GcAllocationSegment.AdvanceStops);
            bool pendingAtEnd = false, completed = false;
            unitSeams?.BeginCall(callCpu);
            unitStarted = elapsed = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp;
            unitSeams?.Maintained(unitStarted, unitCpu ? ThreadCpuClock.Nanoseconds() : -1);
            void Unit(string kind)
            {
                unitSeams?.EndUnitAt(kind, elapsed, unitCpu ? ThreadCpuClock.Nanoseconds() : -1);
                if (elapsed - unitStarted > slowestUnit) { slowestUnit = elapsed - unitStarted; slowestKind = kind; }
                unitStarted = elapsed;
            }
            try
            {
                bool hiddenSkip = NativeCityClock.ProcessingEconomySkip;
                bool fastForward = NativeTravelPace.FastForward;
                bool behind = NativeCityClock.BehindSeconds > (fastForward ? 0 : UpdateCityBudget.HeldAfterSeconds);
                var budget = new PopulationFrameBudget(Time.unscaledDeltaTime, hiddenSkip, behind);
                if (routes != null) routes.EstimatesUntil = hiddenSkip ? NativeCityClock.SkipEndsAt : null;
                if (routes != null) routes.JobPathsPerFrame = hiddenSkip || behind ? MultimodalRoutes.BehindJobPathsPerFrame : MultimodalRoutes.MaximumJobPathsPerFrame;
                int citizenLimit = budget.CitizenEvents;
                double timeBudget = hiddenSkip ? Math.Max(1, SkipMillisecondsLeft) : frameBudget.HeldAdvance(frameBudget.Advance(budget.Milliseconds, UpdateCityClock.Elapsed()),
                    UpdateCityClock.Elapsed(), NativeCityClock.BehindSeconds, Time.unscaledDeltaTime, fastForward);
                try
                {
                    for (int step = 0; step < budget.Units; step++)
                    {
                        if (routes != null && !routes.ReadyForPopulation) { pendingAtEnd = active.PlanningPending; break; }
                        if (active.PlanningPending)
                        {
                            if (!advanceAdmission.AdmitsPlanning(elapsed, timeBudget)) { pendingAtEnd = true; break; }
                            int sliceCollections = GC.CollectionCount(0);
                            long sliceCpu = forecastCpu ? ThreadCpuClock.Nanoseconds() : -1;
                            long sliceStarted = Stopwatch.GetTimestamp();
                            long queriesBefore = routes?.Metrics.NavMeshPathQueries ?? 0;
                            routes?.ResetSliceAnatomy();
                            bool finished = active.ContinuePlanning(Math.Max(0, timeBudget - elapsed));
                            AdvanceAllocation.Sub(finished ? GcAllocationSegment.AdvancePlanningFinish : GcAllocationSegment.AdvancePlanningSlice);
                            AdvanceAllocation.Detail(GcAllocationSegment.AdvancePlanning);
                            double slice = (Stopwatch.GetTimestamp() - sliceStarted) * MillisecondsPerTimestamp;
                            long sliceCpuEnd = forecastCpu ? ThreadCpuClock.Nanoseconds() : -1;
                            advanceAdmission.ObservePlanning(routes != null ? routes.SliceUnitMilliseconds : slice,
                                sliceCpu >= 0 && sliceCpuEnd >= sliceCpu ? (sliceCpuEnd - sliceCpu) / 1e6 : -1, GC.CollectionCount(0) != sliceCollections);
                            planningSlices++; planningMilliseconds += slice;
                            if (slice > maxPlanningSliceMilliseconds)
                            {
                                maxPlanningSliceMilliseconds = slice;
                                slowestPlanningUnit = routes?.LastJobUnit ?? "";
                                slowestPlanningUnitNavMeshQueries = (routes?.Metrics.NavMeshPathQueries ?? 0) - queriesBefore;
                                slowestSliceUnitStage = routes?.SliceUnitStage ?? ""; slowestSliceUnitMilliseconds = routes?.SliceUnitMilliseconds ?? 0;
                                slowestSliceUnitNavMeshMilliseconds = routes?.SliceUnitNavMeshMilliseconds ?? 0;
                                slowestSliceUnitNavMeshQueries = routes?.SliceUnitNavMeshQueries ?? 0;
                                slowestSliceUnitNavMeshSamples = routes?.SliceUnitNavMeshSamples ?? 0;
                                slowestSliceJobMilliseconds = routes?.LastContinueMilliseconds ?? 0;
                            }
                            elapsed = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp;
                            Unit("route-planning");
                            if (!finished) { if (elapsed >= timeBudget || routes?.JobAdmissionExhaustedForFrame == true) { pendingAtEnd = active.PlanningPending; break; } continue; }
                            events++; citizenEvents++; planningEvents++;
                            if (citizenEvents >= citizenLimit || !advanceAdmission.AdmitsEvent(elapsed, timeBudget)) break;
                            continue;
                        }
                        int eventCollections = GC.CollectionCount(0);
                        long eventCpu = forecastCpu ? ThreadCpuClock.Nanoseconds() : -1;
                        double sliceStart = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp;
                        var result = active.AdvanceFrameSlice(target, 1);
                        routes?.ObserveAdvanceWork();
                        slowestFoodContinuation.Observe(result.FoodContinuationEvents > 0, active.LastFoodContinuationMilliseconds, active.FoodContinuationStep);
                        AdvanceAllocation.Sub(GcPauseSampler.AdvanceEventSegment(result.TrafficEvents, result.FoodContinuationEvents, result.CitizenEvents, result.PlanningPending));
                        AdvanceAllocation.Detail(GcAllocationSegment.AdvanceEvents);
                        events += result.Events;
                        citizenEvents += result.CitizenEvents;
                        elapsed = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp;
                        long eventCpuEnd = forecastCpu ? ThreadCpuClock.Nanoseconds() : -1;
                        advanceAdmission.ObserveEvent(elapsed - sliceStart, eventCpu >= 0 && eventCpuEnd >= eventCpu ? (eventCpuEnd - eventCpu) / 1e6 : -1,
                            GC.CollectionCount(0) != eventCollections);
                        Unit(result.PlanningPending ? "citizen-route-begin" : result.TrafficEvents > 0 ? "traffic"
                            : result.FoodContinuationEvents > 0 ? "food-continuation" : result.CitizenEvents > 0 ? "citizen" : "other");
                        if (result.PlanningPending) { pendingAtEnd = elapsed >= timeBudget; if (pendingAtEnd) break; continue; }
                        if (result.CaughtUp || result.ThroughRoutePending || citizenEvents >= citizenLimit || !advanceAdmission.AdmitsEvent(elapsed, timeBudget)) break;
                    }
                }
                finally { advanceAdmission.EndFrame(); active.SynchronizeSnapshot(); NativeCityClock.ObserveSimulationLag(target, active.State.Minute); }
                elapsed = (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp;
                Unit("snapshot");
                completed = true;
            }
            finally { unitSeams?.EndCall(completed); }
            ObserveStopCrossings(unitSeams, elapsed);
            if (elapsed > maxAdvanceMilliseconds)
            {
                slowestAdvanceUnitMilliseconds = slowestUnit; slowestAdvanceUnit = slowestKind;
                slowestAdvanceCollections = GC.CollectionCount(0) - collectionsBefore;
                ObserveSlowestAdvanceStops(unitSeams);
            }
            advanceFrames++;
            advanceEvents += events;
            advanceMilliseconds += elapsed;
            maxAdvanceMilliseconds = Math.Max(maxAdvanceMilliseconds, elapsed);
            maxAdvanceEvents = Math.Max(maxAdvanceEvents, events);
            if (pendingAtEnd || active.PlanningPending) planningPendingFrames++;
            long requests = active.PlanningRequests;
            planningRequests += requests - seenPlanningRequests;
            seenPlanningRequests = requests;
            long restarts = active.EventRestarts, inline = active.InlineAfterRestarts;
            eventRestarts += restarts - seenEventRestarts; inlineRestarts += inline - seenInlineRestarts;
            seenEventRestarts = restarts; seenInlineRestarts = inline;
        }

        private const int UpcomingPeoplePerFrame = 32;
        private const double WarmPathFloorMilliseconds = 1;
        private readonly List<UpcomingTrip> upcomingTrips = new List<UpcomingTrip>();
        private readonly PathReserve warmPathReserve = new PathReserve();
        private int upcomingTrip;
        private CitySimulator? upcomingCity;

        private const double EstimatedTripMilliseconds = 10;
        private readonly EstimatedTripRefit estimatedTrips = new EstimatedTripRefit();

        private void FinishEstimatedTrips()
        {
            if (NativeCityClock.ProcessingEconomySkip) { estimatedTrips.Request(); return; }
            if (simulation == null || routes == null || !routes.ReadyForPopulation) return;
            routes.EstimatesUntil = null;
            estimatedTrips.Continue(simulation, routes, routes.RealWalk, NativeTravelPace.Focus, EstimatedTripMilliseconds);
        }

        private void WarmUpcomingPaths(double target)
        {
            var active = simulation;
            if (active == null || routes == null || NativeCityClock.ProcessingEconomySkip || !routes.ReadyForPopulation
                || active.PlanningPending || active.State.Minute < target || NativeCityClock.WaitingSeconds > 0) return;
            if (!frameBudget.AdmitsWarmPath(UpdateCityClock.Elapsed(), Math.Max(WarmPathFloorMilliseconds, warmPathReserve.Milliseconds(Time.frameCount)))) return;
            if (!ReferenceEquals(upcomingCity, active)) { upcomingCity = active; upcomingTrips.Clear(); upcomingTrip = 0; }
            if (upcomingTrip >= upcomingTrips.Count)
            { upcomingTrips.Clear(); upcomingTrip = 0; active.CollectUpcomingTrips(UpcomingPeoplePerFrame, upcomingTrips); }
            long started = Stopwatch.GetTimestamp();
            while (upcomingTrip < upcomingTrips.Count)
            {
                if (routes.WarmOnePath(upcomingTrips[upcomingTrip]))
                { warmPathReserve.Observe(Time.frameCount, 1, (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp, -1); return; }
                upcomingTrip++;
            }
        }

        private void ObserveStopCrossings(OptionalStopUnitSeams? unitSeams, double advanceMilliseconds)
        {
            if (unitSeams == null || !unitSeams.Completed || unitSeams.MaximumUnitSeamMilliseconds <= OptionalStopUnitSeams.ThresholdMilliseconds) return;
            observedStopCrossingAdvances++;
            observedStopCrossingUnits += unitSeams.UnitsOverThreshold();
            if (unitSeams.MaximumUnitSeamMilliseconds > observedStopCrossingMaximumMilliseconds)
            {
                observedStopCrossingMaximumMilliseconds = unitSeams.MaximumUnitSeamMilliseconds;
                observedStopCrossingMaximumKind = unitSeams.MaximumUnitSeamKind;
            }
            if (observedStopCrossingAdvances > ListedStopCrossingAdvances) return;
            observedStopCrossingText += (observedStopCrossingText.Length == 0 ? "" : " | ") + "advance "
                + advanceMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " ms: " + unitSeams.OverThresholdText();
        }

        private void ObserveSlowestAdvanceStops(OptionalStopUnitSeams? unitSeams)
        {
            slowestAdvanceStopMilliseconds = unitSeams?.SlowestUnitSeamMilliseconds ?? 0;
            slowestAdvanceCallStopMilliseconds = unitSeams?.CallSeamMilliseconds ?? 0;
            slowestAdvanceMaximumUnitStopMilliseconds = unitSeams?.MaximumUnitSeamMilliseconds ?? 0;
            slowestAdvanceP95UnitStopMilliseconds = unitSeams?.P95UnitSeamMilliseconds() ?? 0;
            slowestAdvanceStopUnits = unitSeams?.Units ?? 0;
            slowestAdvanceUnitsOverStopThreshold = unitSeams?.UnitsOverThreshold() ?? 0;
            slowestAdvanceUnitsOverStopText = slowestAdvanceUnitsOverStopThreshold == 0 ? "" : unitSeams!.OverThresholdText();
        }

        private int inspectorFrame = -1;
        private void SuspendInspector() { inspectorFrame = Time.frameCount; inspector.Suspend(); }
        private void KeepInspectorFresh()
        {
            if (inspectorFrame == Time.frameCount || failed || simulation == null || !ReferenceEquals(saveIdentity, SaveGameManager.Current)) return;
            UpdateInspector();
        }
        private void UpdateInspector()
        {
            inspectorFrame = Time.frameCount;
            if (inspectorFailed || simulation == null) return;
            try { inspector.Attach(inspectorWarning ??= message => log?.Warn(message)); inspector.Update(simulation, physical, economyRect); }
            catch (Exception error)
            {
                inspectorFailed = true; inspector.Reset();
                log?.Warn("Resident inspector stopped; the city continues unchanged: " + error);
            }
        }

        private Action? physicalBeforeAdvance, physicalUpdate, physicalCatchLoads;
        private bool gateRefreshDue;
        private readonly UpdateCityBudget frameBudget = new UpdateCityBudget();
        private readonly AdvanceAdmission advanceAdmission = new AdvanceAdmission();

        private void RunPhysical(Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                physicalFailed = true;
                if (NativeInteriorCityView.Configured) NativeInteriorCityView.FailClosed();
                try { physical?.Dispose(); }
                finally { physical = null; PhysicalPedestrians.DestroyReserve(); }
                log?.Warn("Physical population stopped; ordinary spawning restored and background simulation continues: " + error);
            }
        }

        private bool retimeHoldsClock, retimeSettling;
        private double retimeReleaseMilliseconds, retimedRoutesRate;
        private int retimeReleaseUpdates;
        private readonly ClockRetimeDriver retimeDriver = new ClockRetimeDriver();
        private MultimodalRoutes? retimedRoutes;
        private RouteRebuild? routeRebuild, retimeReport;
        private readonly UnitOvershoot releaseOvershoot = new UnitOvershoot(), rebuildOvershoot = new UnitOvershoot();
        private double retimeCommitMilliseconds;
        private static string Milliseconds(double value) => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        private readonly RetimeAllocationTally retimeAllocation = new RetimeAllocationTally();
        private readonly RetimeFrameLedger retimeFrames = new RetimeFrameLedger();

        private void OpenRetimeTally()
        {
            if (retimeAllocation.Open) return;
            long heap = -1, used = -1;
            try { heap = UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong(); used = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong(); } catch (Exception) { }
            retimeAllocation.Begin(heap, used);
        }

        private RetimeAllocationMark RetimeMark() { OpenRetimeTally(); return GcAllocationCounter.Mark(); }

        private bool ReleaseBodiesForRetime(long started, double budgetMilliseconds, bool tracked)
        {
            var mark = tracked ? RetimeMark() : GcAllocationCounter.Mark();
            long deadline = releaseOvershoot.Deadline(started, budgetMilliseconds);
            bool released = physical!.ReleaseForRetime(deadline);
            releaseOvershoot.Observe(deadline, Stopwatch.GetTimestamp());
            retimeAllocation.Add(RetimeAllocationStage.Release, mark, GcAllocationCounter.Mark());
            return released;
        }

        private void ContinueRouteRebuild(RetimeAllocationMark mark, long started)
        {
            var rebuild = routeRebuild!;
            long deadline = rebuildOvershoot.Deadline(Stopwatch.GetTimestamp(), frameBudget.Retime(UpdateCityClock.Elapsed()));
            bool done = rebuild.Step(deadline);
            rebuildOvershoot.Observe(deadline, Stopwatch.GetTimestamp());
            if (done) { FinishRouteRebuild(rebuild, mark, started, "with the last rebuild step", reportNow: false); return; }
            retimeAllocation.Add(RetimeAllocationStage.Rebuild, mark, GcAllocationCounter.Mark());
            retimeFrames.Observe(RetimeFrameStage.Rebuild, (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp, "", Time.frameCount);
        }

        private void FinishRouteRebuild(RouteRebuild rebuild) => FinishRouteRebuild(rebuild, RetimeMark(), Stopwatch.GetTimestamp(), "save", reportNow: true);

        private void FinishRouteRebuild(RouteRebuild rebuild, RetimeAllocationMark mark, long started, string detail, bool reportNow)
        {
            if (rebuild.Result == null && !rebuild.Step(long.MaxValue)) throw new InvalidOperationException("The route rebuild did not finish.");
            routeRebuild = null;
            simulation = rebuild.TakeResult();
            ForgetStaleHoldReplay();
            vendorMarket?.Rebind(simulation);
            RebindVendorDecisionDiagnostics(simulation);
            ForgetResearchSnapshot();
            seenPlanningRequests = seenEventRestarts = seenInlineRestarts = 0;
            retimeAllocation.Add(RetimeAllocationStage.Rebuild, mark, GcAllocationCounter.Mark());
            CloseRetimeTally();
            retimeFrames.Observe(RetimeFrameStage.HandOver, (Stopwatch.GetTimestamp() - started) * MillisecondsPerTimestamp, detail, Time.frameCount);
            retimeReport = rebuild;
            if (reportNow) { long reportStarted = Stopwatch.GetTimestamp(); WriteRetimeReport(); CloseRetimeReport(reportStarted, Stopwatch.GetTimestamp(), "save"); }
        }

        private void CloseRetimeTally()
        {
            if (!retimeAllocation.Open) OpenRetimeTally();
            long heap = -1, used = -1;
            try { heap = UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong(); used = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong(); } catch (Exception) { }
            retimeAllocation.Finish(heap, used);
        }

        private void WriteRetimeReport()
        {
            var rebuild = retimeReport!;
            retimeReport = null;
            log?.Info("Clock retime: body release " + Milliseconds(retimeReleaseMilliseconds) + " ms over "
                + retimeReleaseUpdates.ToString(System.Globalization.CultureInfo.InvariantCulture) + " updates, journey retime "
                + Milliseconds(retimeDriver.SliceMilliseconds) + " ms over " + retimeDriver.Slices.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " updates (snapshot " + retimeDriver.SnapshotSlices.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ", slowest " + Milliseconds(retimeDriver.SlowestSliceMilliseconds) + " ms, restarts "
                + retimeDriver.Restarts.ToString(System.Globalization.CultureInfo.InvariantCulture) + "), final slice and commit " + Milliseconds(retimeCommitMilliseconds)
                + " ms, simulation rebuild " + Milliseconds(rebuild.Milliseconds) + " ms over "
                + rebuild.Updates.ToString(System.Globalization.CultureInfo.InvariantCulture) + " updates (slowest " + Milliseconds(rebuild.SlowestUpdateMilliseconds) + " ms); journeys with a split leg "
                + retimeDriver.Split.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", earlier splits joined "
                + retimeDriver.Joined.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", joins refused for an inexact pose "
                + retimeDriver.JoinsRefused.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", degraded "
                + retimeDriver.Degraded.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (inexact pose "
                + retimeDriver.PoseDegraded.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", other retime refusals "
                + retimeDriver.TimingKept.ToString(System.Globalization.CultureInfo.InvariantCulture) + "), shared leg copies "
                + retimeDriver.SharedLegs.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", earlier shared legs reused "
                + retimeDriver.ReusedLegs.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", traffic retimed from " + retimeDriver.RetimedFrom + ".");
            log?.Info("Clock retime allocation: " + retimeAllocation.Describe(GcAllocationCounter.Name) + ".");
            log?.Info(retimeFrames.Describe());
        }

        private void CloseRetimeReport(long started, long ended, string detail)
        {
            retimeFrames.Observe(RetimeFrameStage.Report, (ended - started) * MillisecondsPerTimestamp, detail, Time.frameCount);
            bool over = retimeFrames.ReportOverBound;
            string breach = over ? retimeFrames.DescribeReport() : "";
            retimeFrames.Reset();
            retimeReleaseMilliseconds = 0; retimeReleaseUpdates = 0;
            if (over) log?.Info(breach);
        }

        private void WaitForRetime() => WaitForRetime(Stopwatch.GetTimestamp());

        private void WaitForRetime(long timestamp)
        {
            ModFrames.Detail(GcAllocationSegment.ModRoutesRetime, timestamp);
            ModFrames.Charge(GcAllocationSegment.ModRoutes);
            waitingFrames++;
            SuspendInspector();
        }

        private void RecordRoutingFrame(double preparation, double closure, bool prepared)
        {
            if (preparation < 16 && closure < 16) return;
            slowRoutingFrames++;
            if (routingFrameLogs >= 4) return;
            routingFrameLogs++;
            log?.Info("Slow routing frame=" + Time.frameCount + ", realtime="
                + Time.unscaledTime.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                + ", prepared=" + prepared + ", preparation_ms=" + preparation.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                + ", closure_ms=" + closure.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                + ", last_rebuild=" + lastRoadRebuild + ".");
        }

        private void ResetAdvanceDiagnostics()
        {
            advanceFrames = advanceEvents = 0;
            advanceMilliseconds = maxAdvanceMilliseconds = 0;
            planningSlices = planningEvents = planningPendingFrames = planningRequests = 0;
            eventRestarts = inlineRestarts = 0;
            planningMilliseconds = maxPlanningSliceMilliseconds = 0;
            slowestPlanningUnit = ""; slowestPlanningUnitNavMeshQueries = 0;
            slowestSliceUnitStage = ""; slowestSliceUnitMilliseconds = slowestSliceUnitNavMeshMilliseconds = slowestSliceJobMilliseconds = 0;
            slowestSliceUnitNavMeshQueries = 0; slowestSliceUnitNavMeshSamples = 0;
            slowestFoodContinuation.Reset();
            closureFrames = 0; closureMilliseconds = maxClosureMilliseconds = 0;
            maxAdvanceEvents = 0;
            slowestAdvanceUnitMilliseconds = slowestAdvanceStopMilliseconds = slowestAdvanceCallStopMilliseconds = 0; slowestAdvanceUnit = ""; slowestAdvanceCollections = 0;
            slowestAdvanceMaximumUnitStopMilliseconds = slowestAdvanceP95UnitStopMilliseconds = 0;
            slowestAdvanceStopUnits = slowestAdvanceUnitsOverStopThreshold = 0; slowestAdvanceUnitsOverStopText = "";
            observedStopCrossingUnits = observedStopCrossingAdvances = 0; observedStopCrossingMaximumMilliseconds = 0;
            observedStopCrossingMaximumKind = observedStopCrossingText = "";
            stopEnvironment?.ResetSeamDiagnostics();
            gateChanges = roadSnapshots = waitingFrames = 0;
            roadRebuildReasons.Clear(); slowRoutingFrames = routingFrameLogs = 0;
            maxRloCheckMilliseconds = maxGateCheckMilliseconds = maxStationSearchMilliseconds = maxPrepareMilliseconds = 0;
        }

        private void TryStart()
        {
            if (!CanStartAccountingSave()) return;
            if (!NativeTravelPace.StartObservation()) { Fail(NativeTravelPace.LastError); return; }
            dependency = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "RealLifeOverhaul");
            var source = ReadRlo("startup");
            startupHold.ObserveDependency(source.Reason);
            if (keyRetry.Active && source.Status != RloReadStatus.Incompatible)
            {
                var next = RloPopulationKeyCheck.Recheck(keyRetry, SaveGameManager.Current, source, Time.unscaledTime, KeyReadiness(deadline: true), out string terminal, out string refusal);
                if (next == PopulationKeyRetryDecision.Refuse) { log?.Info(terminal); Fail(refusal + (keyRetry.Provisional ? " Nothing was saved." : " Original payload retained.")); return; }
                if (next == PopulationKeyRetryDecision.Wait)
                {
                    if (source.Status == RloReadStatus.NotReady && StartupClockHold.DependencyStarting(source.Reason)) Say(StartupDependencyStatus.Waiting);
                    return;
                }
            }
            if (source.Status != RloReadStatus.Ready)
            {
                Say(StartupDependencyStatus.Text(source.Reason, source.Message, startupHold.DependencyGaveUp));
                if (source.Status == RloReadStatus.Incompatible) Fail(source.Message);
                return;
            }
            var save = SaveGameManager.Current;
            if (save == null || save.modData == null) return;
            NativeFoodOwnership.EnsureSave();
            if (NativeFoodOwnership.Error.Length > 0) { Fail(NativeFoodOwnership.Error); return; }
            string? epochRefusal = SaveEpochStore.CheckForStart(save.modData, out var epochMarker);
            if (epochRefusal != null) { Fail("Save-epoch check refused: " + epochRefusal + " Every saved key is retained."); return; }
            save.modData.TryGetValue(SaveEpochStore.Key, out var epochText);
            initializingHadPayload = save.modData.TryGetValue(SaveStore.StateKey, out initializingPayload);
            var saved = new Dictionary<string, string>(StringComparer.Ordinal);
            if (initializingHadPayload) saved.Add(SaveStore.StateKey, initializingPayload!);
            var workplaces = new List<CensusWorkplace>();
            PublicRoadAccess.ForgetTally();
            var places = GamePlaces.Read(workplaces);
            CaptureCensusCatalogue(places, workplaces);
            log?.Info(OutdoorPlaces.LastDiscoverySummary);
            double minute = Now();
            double clockRate = NativeTravelPace.InitialClockRate(settings.GameClockFactor);
            if (!NativeCityClock.Active) StartCityClock(save);
            startupHold.Initializing();
            initializingSave = save;
            bool timed = timeActivation = saveCost != null;
            if (timed) { activationHadPayload = initializingHadPayload; activationPayloadCharacters = initializingPayload?.Length ?? 0; }
            BeginInitializingSaveEpoch(save, save.modData, epochMarker?.Sequence ?? 0);
            string readiness = KeyReadiness();
            initialization = Task.Run(() =>
            {
                long readStarted = timed ? Stopwatch.GetTimestamp() : 0;
                var session = SaveSession.Open(saved, source.PopulationKey);
                var stored = session.InitialReadResult;
                long created = timed ? Stopwatch.GetTimestamp() : 0;
                CityState state;
                string keyCheck;
                if (stored.Status == SaveReadStatus.Missing)
                {
                    state = Population.CreateFromHousing(source.Identities, places, source.PopulationKey, source.SourceVersion, source.CitySeed, minute);
                    keyCheck = RloPopulationKeyCheck.TryDescribe("new", null, source, readiness);
                }
                else if (stored.Status == SaveReadStatus.Loaded && stored.State != null)
                {
                    state = stored.State;
                    if (!source.MatchesPopulation(state))
                        throw new PopulationKeyRefusal("Snapshot donor identities differ from current RLO profiles.", "",
                            RloPopulationKeyCheck.TryDescribe("identities-differ", state, source, readiness));
                    keyCheck = RloPopulationKeyCheck.TryDescribe("match", state, source, readiness);
                }
                else if (stored.OtherPopulation != null)
                    throw new PopulationKeyRefusal("Population save refused: " + stored.Error, stored.OtherPopulation.PopulationKey ?? "",
                        RloPopulationKeyCheck.TryDescribe("refused", stored.OtherPopulation, source, readiness), stored.OtherPopulation);
                else throw new InvalidDataException("Population save refused: " + stored.Error);
                string? epochMismatch = SaveEpochStore.DescribesState(epochMarker, stored.SourceSchema, stored.State);
                if (epochMismatch != null) throw new InvalidDataException("Save-epoch check refused: " + epochMismatch);
                NativeTravelPace.PrepareInitialTiming(state, stored.Status == SaveReadStatus.Missing, clockRate);
                long validating = timed ? Stopwatch.GetTimestamp() : 0;
                SaveCodec.ValidateForActivation(state);
                if (!timed) return new PreparedCity { State = state, Saves = session, EpochMarker = epochText, EpochSequence = epochMarker?.Sequence ?? 0, KeyCheck = keyCheck };
                long validated = Stopwatch.GetTimestamp();
                return new PreparedCity { State = state, Saves = session, EpochMarker = epochText, EpochSequence = epochMarker?.Sequence ?? 0, KeyCheck = keyCheck,
                    ReadMilliseconds = (created - readStarted) * MillisecondsPerTimestamp,
                    CreateMilliseconds = (validating - created) * MillisecondsPerTimestamp, ValidateMilliseconds = (validated - validating) * MillisecondsPerTimestamp };
            });
            Say("Preparing housing-based background population. Existing saved state is retained until initialization succeeds.");
        }

        public void ArmForCityLoad()
        {
            if (!enabled || failed) return;
            try { ArmStartupClock(SaveGameManager.Current); }
            catch (Exception error) { Fail(error.Message); }
        }

        private void ArmStartupClock(object? save)
        {
            if (simulation != null || initialization != null || keyRetry.ForSave(save)) return;
            if (startupHold.ForSave(save) && NativeCityClock.Bound) NativeCityClock.Stop();
            if (startupHold.Begin() || startupHold.Holding && !NativeCityClock.Armed && !NativeCityClock.Bound) NativeCityClock.Arm();
        }

        private void StartCityClock(object save)
        {
            retimeHoldsClock = retimeSettling = false;
            NativeCityClock.Start(save, settings.GameClockFactor,
                () => simulation != null && !retimeHoldsClock && !retimeDriver.Holding && routeRebuild == null && routes?.ReadyForPopulation == true && simulation.IsCaughtUpTo(AccountingClock.Target(Now())),
                () => true, Now, () => simulation?.State.Minute ?? Now(), native => simulation == null || simulation.IsAccountingEpochDrained(native),
                () => simulation != null && !retimeHoldsClock && !retimeDriver.Holding && routeRebuild == null && routes?.ReadyForPopulation == true);
            NativeCityClock.StartupHold = true;
        }

        private void CompleteInitialization()
        {
            var pending = initialization;
            if (pending == null || !pending.IsCompleted) return;
            if (!timeActivation) { CompleteInitialization(pending); return; }
            long started = Stopwatch.GetTimestamp();
            try { CompleteInitialization(pending); }
            finally
            {
                var done = pending.Status == TaskStatus.RanToCompletion ? pending.Result : null;
                RecordActivation(started, done != null && simulation != null && ReferenceEquals(simulation.State, done.State) && subscribed,
                    done?.ReadMilliseconds ?? 0, done?.CreateMilliseconds ?? 0, done?.ValidateMilliseconds ?? 0);
            }
        }

        private void CompleteInitialization(Task<PreparedCity> pending)
        {
            initialization = null;
            var save = SaveGameManager.Current;
            var expectedSave = initializingSave;
            var expectedPayload = initializingPayload;
            initializingSave = null;
            initializingPayload = null;
            if (pending.IsFaulted)
            {
                var failure = pending.Exception?.GetBaseException();
                string error = failure?.Message ?? "Unknown initialization failure.";
                if (failure is PopulationKeyRefusal refusal && ReferenceEquals(expectedSave, save) && save != null)
                {
                    log?.Info(refusal.Check);
                    if (keyRetry.Refused(save, refusal.SavedKey, Time.unscaledTime, error, refusal.Saved)) { SayKeyRecheck(); return; }
                }
                if (ReferenceEquals(expectedSave, save)) Fail(error + " Original payload retained.");
                else { NativeCityClock.Stop(); DropSaveEpoch(); }
                return;
            }
            if (pending.IsCanceled || save == null || !ReferenceEquals(expectedSave, save)) { NativeCityClock.Stop(); DropSaveEpoch(); return; }
            bool hasPayload = save.modData.TryGetValue(SaveStore.StateKey, out var currentPayload);
            if (hasPayload != initializingHadPayload || currentPayload != expectedPayload)
            { Fail("Population payload changed during initialization. Original payload retained."); return; }
            var prepared = pending.Result;
            var state = prepared.State;
            save.modData.TryGetValue(SaveEpochStore.Key, out var currentEpoch);
            if (!ReferenceEquals(currentEpoch, prepared.EpochMarker)) { Fail("Save-epoch marker changed during initialization. Every saved key is retained."); return; }
            var source = ReadRlo("activation");
            rloDiffers = source.Status == RloReadStatus.Ready && !source.MatchesPopulation(state);
            bool refreshing = DonorReads.AttachesWhile(source.Reason);
            if (!refreshing && !source.MatchesPopulation(state))
            {
                string changed = "RLO donor catalogue changed during initialization (" + source.Continuity(state) + ", " + source.Reason + ").";
                log?.Info(RloPopulationKeyCheck.TryDescribe("activation-" + source.Continuity(state), state, source, KeyReadiness()));
                bool provisional = !initializingHadPayload;
                bool unsettled = source.Status == RloReadStatus.NotReady
                    || source.Status == RloReadStatus.Ready && (provisional || !string.Equals(source.PopulationKey, state.PopulationKey, StringComparison.Ordinal));
                bool dependencyStarting = source.Status == RloReadStatus.NotReady && StartupClockHold.DependencyStarting(source.Reason);
                if (unsettled && keyRetry.Refused(save, state.PopulationKey, Time.unscaledTime, changed, state, provisional, dependencyStarting))
                { if (dependencyStarting) SayDependencyWait(provisional); else SayKeyRecheck(provisional); return; }
                Fail(changed + " Original payload retained."); return;
            }
            rloTransient = refreshing;
            if (refreshing) log?.Info("RLO began refreshing its citizens while the city was prepared; the city starts with the citizens read before.");
            keyRetry.Reset();
            log?.Info(prepared.KeyCheck);
            if (state.Minute > Now() + 0.001) { Fail("Population snapshot is ahead of this save's clock; original payload retained."); return; }
            if (!AccountingClock.Compatible(state.Minute, Now()))
            { StopAccounting(); return; }
            if (state.Food == null && state.Portals.Count == 0 && state.Visitors.Count == 0)
            {
                PortalPlaces.Add(state, NativePortalStations.Read());
                log?.Info("Visitor portals: " + state.Portals.Count + " subway stations.");
            }
            businessTypeHour = long.MinValue;
            RefreshBusinessTypes(state.Places, state.Minute, "load");
            routeObjects = new RouteObjectDiscovery();
            routes = new MultimodalRoutes(state.Places, TravelTiming.WalkingMetresPerMinute(NativeTravelPace.WalkingMetresPerSecond, state.TravelClockRate), state.TravelClockRate, dependency, routeObjects);
            simulation = new CitySimulator(state, routes);
            simulation.AttachWorkplaceAvailability(new NativeWorkplaceAvailability(state.Places));
            ordinaryOwnershipIndex = NativeOrdinaryOwnership.Create(state.Places, state.Minute);
            simulation.AttachOrdinaryExchanges(ordinaryOwnershipIndex, new OrdinaryVisitPrices(settings.OrdinaryRetailVisitCents, settings.OrdinaryLeisureVisitCents));
            if (!simulation.IsAccountingEpochDrained(Now()))
            { StopAccounting(); return; }
            var binding = prepared.Saves.BindTo(save.modData);
            if (!binding.Success) { Fail("Population save binding refused: " + binding.Error); return; }
            saveSession = prepared.Saves;
            dwellSpots = new DwellSpots();
            var stopEnvironment=this.stopEnvironment=new OptionalStopEnvironment(state.Places,dwellSpots);
            simulation.AttachOptionalStops(stopEnvironment, settings.OptionalStopChoicePercentage, settings.StopTiming());
            simulation.AttachWeather(new FrameWeatherSource(()=>UnityEngine.Time.frameCount,()=>stopEnvironment.Raining),settings.Weather);
            simulation.AttachThroughTraffic(new ThroughTrafficSettings(settings.ThroughTrafficShare));
            simulation.HouseholdOutingsEnabled = settings.HouseholdOutingsEnabled;
            simulation.AttachFirstRoutineSpread(settings.FirstRoutineSpreadMinutes);
            seenPlanningRequests = seenEventRestarts = seenInlineRestarts = 0;
            if (state.Food == null)
            {
                state.Food = new FoodCommerceState { MealRhythmVersion = MealRhythm.PolicyVersion, HouseholdFinanceVersion = HouseholdFinance.PolicyVersion,
                    RepresentationFactor = settings.VisitorAreasEnabled ? 1 : CityBalance.ConsumerRepresentationFactor,
                    Districts = FoodHouseholdCatalogue.Read(state.Places.Where(p => p.Kind == PlaceKind.Home && !PortalPlaces.Is(p))
                        .Select(p => p.District).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToArray()).ToList() };
                state.Food.StartChoices((int)(state.Minute / 1440));
            }
            if (state.Food.HouseholdFinanceVersion != HouseholdFinance.PolicyVersion || state.Food.MealRhythmVersion != MealRhythm.PolicyVersion)
                throw new InvalidDataException("Unsupported experimental food policy; preserve this city and use a fresh development baseline.");
            foodMarket = new NativeFoodMarket(state.Food, state.Places, rivalSettings: settings.Rivals, rivalWarning: message => log?.Warn(message), maximumOffers: settings.FoodChoice.FoodMenuMaximumOffersPerShop, economy: state.Economy);
            simulation.AttachFoodMarket(ComposeFoodMarkets(foodMarket), settings.FoodChoice, settings.FoodMemory, settings.Awareness, campaign: foodMarket.AttachCampaignAwareness(state.Seed, settings.Campaigns), rivalSettings: settings.Rivals);
            if (settings.ShoppingRulesEnabled)
            {
                int abandoned = PurchaseContract.Recover(save.modData);
                PurchaseContract.Prune(save.modData, (int)(state.Minute / 1440) - 1);
                NativePurchaseMarket? goods = null;
                goods = new NativePurchaseMarket(save.modData, RunSaveEpochUnit, () => ResearchAttached() && ReferenceEquals(simulation!.Purchases, goods));
                simulation.AttachPurchases(goods);
                simulation.AttachShoppingRules();
                log?.Info("Shopping rules attached: owned shops, leisure venues and hairdressers sell to the city's people from the next full hour. Office clients mind the fee. Abandoned pending receipts=" + abandoned + ".");
            }
            simulation.AttachSpending(settings.Spending());
            var areas = settings.Areas();
            if (areas != null) simulation.AttachVisitorAreas(areas, save.modData);
            var fill = new PopulationFillCatalogue(censusPlaces, censusWorkplaces);
            if (fill.Refused) log?.Warn("Population fill detached: census refused the catalogue (" + fill.RefusalReason + "). No person is created or removed.");
            simulation.AttachPopulationFill(fill);
            simulation.NightlyNewcomers = CityBalance.NightlyNewcomers;
            if (areas != null) simulation.FillFreshCity(CityBalance.OpeningCommuters);
            saveIdentity = save;
            if (settings.ShoppingRulesEnabled)
            {
                if (NativeBuildingLimit.Attach(ResearchAttached, out string missing)) NativeBuildingLimit.Refresh();
                else log?.Warn("The game's customer limit per building stays in force: " + missing + " not found.");
                if (!NativeShopFloor.Attach(id => simulation?.FindCitizen(id)?.Identity, message => log?.Warn(message), out string floor))
                    log?.Warn("While you stand in your shop its customers stay out of sight: " + floor + " not found. The city still buys there.");
                if (NativeOfficeClients.Attach(ResearchAttached, area => OfficeClients.Workers(simulation!.State, area))) NativeOfficeClients.Refresh();
                else log?.Warn("Office clients keep following the building's size and ignoring the fee: CustomerEntriesCalculatorOffice.GetCustomersByHour() not found.");
            }
            AttachResearch(state);
            NativeInteriorCityView.Start(settings, log!, RestoreInterior);
            NativeTravelPace.ResetReading();
            log?.Info("City clock factor=" + settings.GameClockFactor.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                + "; Driven Rides coordinated=" + NativeCityClock.CoordinatesDrivenRides + ". Movement speed unchanged.");
            log?.Info(settings.ConfigInEffectLine());
            log?.Info("First routines: " + simulation.FirstRoutinesSpread + " of " + (state.Citizens.Count + state.Visitors.Count)
                + " persons start later than " + CalendarHold.Clock(state.Minute) + ", spread over up to " + settings.FirstRoutineSpreadMinutes + " game minutes.");
            LogActivationLines();
            ResetAdvanceDiagnostics();
            if (saveEpoch == null || !saveEpoch.BoundTo(save) || saveEpoch.Sequence != prepared.EpochSequence)
            { Fail("Save epoch changed during initialization. Every saved key is retained."); return; }
            NativeCityClock.StartupHold = false;
            saveEpoch.CompleteInitialization();
            nextDependencyCheck = Time.unscaledTime + 30;
            nextStationScan = float.PositiveInfinity;
            seenRoadSnapshots = 0; clockRetimingRoutes = false;
            Say("Persistent population active: " + state.Citizens.Count + " residents, " + state.Visitors.Count + " visitors, " + state.Places.Count
                + " places. Native-pace walking, subway and car journeys; physical population preflight follows road initialization. Ctrl+F8 opens food business feedback.");
        }

        private static double Now()
        {
            var save = SaveGameManager.Current;
            return save.Day * 1440.0 + save.Hour * 60.0 + save.Minute;
        }

        private void SayKeyRecheck(bool provisional = false)
            => Say((provisional ? "The RLO population changed while the new city was prepared; rebuilding it from the next ready RLO population for up to "
                    : "The live RLO population does not match the saved city yet; re-checking RLO for up to ")
                + PopulationKeyRetry.WindowSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + (provisional ? " seconds before refusing. Nothing is saved until it attaches." : " seconds before refusing. Original payload retained."));

        private void SayDependencyWait(bool provisional)
            => Say("RLO is still starting or refreshing its population; waiting for it to finish before "
                + (provisional ? "building the new city. Nothing is saved until it attaches." : "checking the saved city. Original payload retained."));

        private string KeyReadiness(bool deadline = false)
            => keyRetry.AttemptField(deadline)
                + " rereading_s=" + (keyRetry.Active ? Time.unscaledTime - keyRetry.FirstRefusedAt : 0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                + " reads=" + rlo.Reads.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " loading=" + UI.Load.LoadScene.isLoading + " day=" + (SaveGameManager.Current?.Day ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        private RloReadResult ReadRlo(string context)
        {
            var result = rlo.Read(dependency);
            lastRloRead = result;
            log?.Info("RLO single-pass read context=" + context + " status=" + result.Status
                + " identities=" + result.Identities.Count + " elapsedMs="
                + rlo.LastReadMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                + " reads=" + rlo.Reads + " totalMs="
                + rlo.TotalReadMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                + " maxMs=" + rlo.MaximumReadMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
            return result;
        }

        private SaveEpochCapture CaptureForSave(SaveEpochTicket ticket)
        {
            if (failed || simulation == null) return SaveEpochCapture.Refused("Population is not active.");
            var cost = saveCost;
            var heap = cost == null ? default : BeginSaveHeap();
            cost?.Begin();
            var capture = SaveEpochCapture.Refused("Population save failed.");
            try { capture = CaptureSteps(ticket, cost); return capture; }
            catch (Exception exception) { capture = SaveEpochCapture.Refused("Population save failed: " + exception.Message); throw; }
            finally
            {
                if (cost != null)
                {
                    cost.End(capture.Error == null, capture.Error ?? "");
                    EndSaveHeap(heap);
                    if (capture.Error == null && capture.Pending == null) CountSavedRecords(cost, payload => SaveCodec.CountRecords(simulation!.State, payload));
                }
            }
        }

        private SaveEpochCapture CaptureSteps(SaveEpochTicket ticket, SaveCostRecorder? cost)
        {
            if (routeRebuild != null) FinishRouteRebuild(routeRebuild);
            if (!BeginAccountingObservations()) return SaveEpochCapture.Refused("Accounting observations could not begin before saving.");
            cost?.Step(SaveCostStep.Accounting);
            var source = ReadRlo("save");
            var saveContinuity = source.Continuity(simulation!.State);
            rloDiffers = saveContinuity == DonorContinuity.Different;
            if (!DonorReads.Continues(saveContinuity))
                return SaveEpochCapture.Refused("RLO changed before saving; original population payload retained.");
            cost?.Step(SaveCostStep.Rlo);
            RunPhysical(() => physical?.BeforeSave());
            cost?.Step(SaveCostStep.Physical);
            foodMarket?.CompleteCampaignsForSave();
            foodMarket?.RefreshKnownOwnership();
            cost?.Step(SaveCostStep.FoodMarket);
            if (!NativeCityClock.CheckInputEpoch(Now(), simulation.State.Minute))
                return SaveEpochCapture.Refused("Accounting input epoch changed before saving.");
            if (saveEpoch?.CanPublish(ticket, SaveGameManager.Current, SaveGameManager.Current.modData) != true)
                return SaveEpochCapture.Refused("Save epoch changed during capture; previous payload retained.");
            cost?.Step(SaveCostStep.EpochCheck);
            vendorMarket?.CompleteForSave();
            cost?.Step(SaveCostStep.Vendors);
            var session = saveSession ?? throw new InvalidOperationException("Save session is missing.");
            bool background = BackgroundSaveAvailable();
            cost?.Step(SaveCostStep.HandOffCheck);
            if (background) return BeginBackgroundWrite(session, cost);
            synchronousSaves++;
            lastSaveBackground = false;
            var result = session.WriteTo(SaveGameManager.Current.modData, simulation.State, cost);
            return result.Success ? SaveEpochCapture.Written(simulation.State.Minute, simulation.State.PopulationKey)
                : SaveEpochCapture.Refused("Population save refused: " + result.Error);
        }

        private void RestoreInterior()
        {
            try
            {
                if (NativeInteriorCityView.State.Active || physical?.HasBodies == true)
                    RunPhysical(() => physical?.RestoreInterior());
            }
            catch (Exception error) { Fail("Interior view restoration failed: " + error.Message); }
            finally { NativeInteriorCityView.Suspend(); }
        }

        private void Say(string message)
        {
            if (message == status) return;
            status = message;
            log?.Info(message);
        }

        private void AttachResearch(CityState state)
        {
            if (!ResearchEligibility.SessionEnabled(ResearchAgencyDialog.Installed, ResearchBilling.Installed, ResearchMessages.ContractPassed))
            {
                log?.Warn("Research off for this session; saved research orders are kept unchanged. "
                    + ResearchAgencyDialog.Status + " " + ResearchBilling.Status + " " + ResearchMessages.Status);
                return;
            }
            simulation!.AttachResearch(state.Research, settings.MarketResearch.MarketResearchConsumersPerUnit);
            ResearchBilling.Attach(state.Research, ResearchAttached, ResearchEligible, RunSaveEpochUnit);
            ResearchAgencyDialog.Attach(new ResearchDesk(ResearchAttached, () => settings.MarketResearch.Available, ResearchEligible,
                () => simulation?.Research, () => settings.MarketResearch.MarketResearchCatchmentMetres, Now, message => log?.Info(message)));
            settings.MarketResearch.DeriveAvailability(ResearchActivation);
        }

        private MarketResearchActivation ResearchActivation() => new MarketResearchActivation(ResearchAttached(),
            ResearchAgencyDialog.Installed && ResearchAgencyDialog.Status.Length == 0,
            ResearchBilling.Installed && ResearchBilling.Status.Length == 0 && ResearchBilling.Attached,
            ResearchMessages.ContractPassed, simulation?.Research != null);

        private bool ResearchAttached() => !failed && !accountingStopped && simulation != null && saveEpoch != null
            && saveIdentity != null && ReferenceEquals(saveIdentity, SaveGameManager.Current);

        private bool ResearchEligible(BuildingRegistration registration)
        {
            if (registration == null || !registration.RentedByPlayer || string.IsNullOrEmpty(registration.BusinessName)) return false;
            var food = simulation?.State.Food;
            var market = foodMarket;
            if (food == null || market == null) return false;
            string place = NativeFoodMarket.PlaceId(registration);
            foreach (var scope in food.Shops)
                if (scope.Channel == FoodScopeChannel.Shop && string.Equals(scope.PlaceId, place, StringComparison.Ordinal))
                {
                    bool observed = market.ObservedOwnShop(scope);
                    return ResearchEligibility.Decide(true, scope.BusinessId, observed, observed ? NativeFoodOwnership.Find(registration) : null);
                }
            return false;
        }

        private void Detach()
        {
            foodDecisions.Detach(); ForgetResearchSnapshot();
            FlushSaveHandOff();
            settings.MarketResearch.ClearAvailability(); ResearchAgencyDialog.Detach(); ResearchBilling.Detach();
            DetachSaveEpoch();
            NativeInteriorCityView.Stop();
            vendorMarket?.Dispose(); vendorMarket = null;
            foodMarket?.Dispose(); foodMarket = null; ordinaryOwnershipIndex = null;
            NativePurchaseMarket.Release();
            try { NativeShopFloor.Detach(); } catch (Exception error) { log?.Warn("Shop floor unpatch failed: " + error.Message); }
            try { NativeBuildingLimit.Detach(); } catch (Exception error) { log?.Warn("Building limit unpatch failed: " + error.Message); }
            try { NativeOfficeClients.Detach(); } catch (Exception error) { log?.Warn("Office clients unpatch failed: " + error.Message); }
            try { NativeSalePath.Unpatch(); } catch (Exception error) { log?.Warn("Sale path unpatch failed: " + error.Message); }
            inspector.Detach();
            try { physical?.Dispose(); }
            finally { physical = null; PhysicalPedestrians.DestroyReserve(); routeObjects?.Dispose(); routeObjects = null; NativeCityClock.Stop(); NativeTravelPace.StopObservation(); }
            if (!subscribed) return;
            GlobalEvents.onSaveGame -= Save;
            GlobalEvents.onGameUnloaded -= Shutdown;
            subscribed = false;
        }

        public void Shutdown()
        {
            ResearchAgencyDialog.Uninstall(); ResearchBilling.Uninstall();
            UnregisterVendorDiagnostics(); UnregisterResearchDiagnostics();
            ResetCensus();
            Detach();
            if (initialization != null)
                _ = initialization.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            initialization = null;
            initializingSave = null;
            initializingPayload = null;
            simulation = null; stopEnvironment = null; retimeDriver.Cancel(); retimeAllocation.Reset(); retimeFrames.Reset(); retimedRoutes = null; routeRebuild = null; retimeReport = null;
            saveSession = null;
            routes = null;
            saveIdentity = null;
            startupHold.Reset(); keyRetry.Reset(); RoadRoutes.ForgetSnapshot(); RloOverrules.ForgetCity();
            enabled = false;
            if (metadataLifetime) { FoodProductMetadataApi.Unload(); metadataLifetime = false; }
        }
        private void OnDestroy() => Shutdown();
    }
}
