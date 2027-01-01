using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AI.Citizens;
using BigAmbitions.Items;
using AI.Customers.CustomerEntries;
using Buildings.Retail.Simulation;
using HarmonyLib;
using Helpers;
using Entities;
using Helpers.BusinessSimulation;
using PersistentCity.Core;
using PersistentCity.Persistence;
using UnityEngine;

namespace PersistentCity.Runtime
{
    public sealed partial class NativeFoodMarket : IFoodMarket, IFoodTicketMarket, IFoodTicketEvidence, IFoodSaleEvidence, IFoodBusinessAuthority, ILocalFoodMarket, IFoodCandidateMarket, IFoodFailureMarket, IFoodStartupValidation, IFoodFloor, IDisposable
    {
        public const string Product = "ba:itemname_croissant";
        private const string PatchId = "persistentcity.food-routines";
        private static NativeFoodMarket? active;
        private readonly object save;
        private RivalFoodSettings rivalSettings = new RivalFoodSettings();
        private readonly Action<string>? rivalWarning;
        private readonly FoodCommerceState state;
        private readonly int menuLimit;
        private readonly Dictionary<string, BuildingRegistration> registrations = new Dictionary<string, BuildingRegistration>(StringComparer.Ordinal);
        private readonly Dictionary<string, CityBuildingController> shopControllers = new Dictionary<string, CityBuildingController>(StringComparer.Ordinal);
        private long lastOwnershipRefresh = -1;
        private readonly Dictionary<string, string> supplyExclusions = new Dictionary<string, string>(StringComparer.Ordinal);
        private AuthoredBagPolicyCache? bagPolicyCache;
        private AuthoredBagPolicyCache authoredBagPolicies => bagPolicyCache ??= new AuthoredBagPolicyCache(AuthoredTags);
        private readonly Dictionary<Type, FieldInfo?> authoredTagFields = new Dictionary<Type, FieldInfo?>();
        private sealed class ContractRefusal { internal ContractRefusal(long hour) { Hour = hour; } internal readonly long Hour; }
        private ConditionalWeakTable<BuildingRegistration, ContractRefusal> refusedContracts = new ConditionalWeakTable<BuildingRegistration, ContractRefusal>();
        private long lastContractRecoveryHour = -1;
        private void RefuseContract(BuildingRegistration registration)
        {
            long hour = SaveGameManager.Current.Day * 24L + SaveGameManager.Current.Hour;
            if (!refusedContracts.TryGetValue(registration, out _)) refusedContracts.Add(registration, new ContractRefusal(hour));
            if (contractMode == ContractMode.Fallback) return;
            string place = PlaceId(registration);
            contracts.Refuse(place, hour, NativeFoodOwnership.Row(place)?.FromHour >= 0);
        }
        private readonly Harmony patches = new Harmony(PatchId);
        private MethodInfo? process;
        private FoodCheckoutMode checkout;
        private bool checkoutSettled;
        internal string? CheckoutRefusal => checkout.Refusal;
        internal bool CheckoutSettled => checkoutSettled;
        internal Action? CheckoutSettledOnce { get; set; }
        private bool buying;
        private int receiptDay = -1;
        private float approvedPrice;
        private string approvedProduct = "";
        private BuildingRegistration? buyerShop;
        public long SuppressedBatches => NativeFoodOwnership.SuppressedBatches;
        public long SuppressedDraws => NativeFoodOwnership.SuppressedDraws;
        public long NativePurchases { get; private set; }
        public long CheckoutSupplyReuses { get; private set; }
        public long DecisionSupplyHits { get; private set; }
        public long DecisionSupplyMisses { get; private set; }

        private sealed class DecisionSupply
        {
            public DecisionSupply(BuildingRegistration registration, string businessId, string[] products,
                IReadOnlyDictionary<string, FoodSupplySnapshot> supply)
            {
                Registration = registration; BusinessId = businessId; Products = products; Image = new DecisionSupplyImage<IReadOnlyDictionary<string, FoodSupplySnapshot>>(supply);
                RentedByPlayer = registration.RentedByPlayer; TemporarilyClosed = registration.temporarilyClosed;
                Established = registration.HasEstablishedBusiness; BusinessType = registration.businessTypeName;
            }
            public BuildingRegistration Registration { get; }
            public string BusinessId { get; }
            public string[] Products { get; }
            public DecisionSupplyImage<IReadOnlyDictionary<string, FoodSupplySnapshot>> Image { get; }
            public IReadOnlyDictionary<string, FoodSupplySnapshot> Supply => Image.Value;
            public bool RentedByPlayer { get; }
            public bool TemporarilyClosed { get; }
            public bool Established { get; }
            public string BusinessType { get; }
            public bool Matches(BuildingRegistration registration, string businessId, string[] products)
                => ReferenceEquals(Registration, registration) && BusinessId == businessId
                    && Products.SequenceEqual(products, StringComparer.Ordinal)
                    && RentedByPlayer == registration.RentedByPlayer && TemporarilyClosed == registration.temporarilyClosed
                    && Established == registration.HasEstablishedBusiness
                    && string.Equals(BusinessType, registration.businessTypeName, StringComparison.Ordinal);
        }
        private readonly Dictionary<string, DecisionSupply> decisionSupply = new Dictionary<string, DecisionSupply>(StringComparer.Ordinal);
        private long decisionSupplyMinute = long.MinValue;
        private string? decisionSupplyAuthority;

        private sealed class SupplyObservation
        {
            public SupplyObservation(BuildingRegistration registration, string[] products, IReadOnlyDictionary<string, FoodSupplySnapshot> supply)
            { Registration = registration; Products = products; Supply = supply; }
            public BuildingRegistration Registration { get; }
            public string[] Products { get; }
            public IReadOnlyDictionary<string, FoodSupplySnapshot> Supply { get; }
        }
        public double EarliestMinute => SaveGameManager.Current.Day * 1440.0 + SaveGameManager.Current.Hour * 60.0;
        private readonly FoodChangeJournal? changeJournal;
        private bool journalReady;
        public ShopObservation? JournalFor(string businessId) => changeJournal?.Find(businessId);
        private readonly ShopObservedOffer[] journalOffers = new ShopObservedOffer[FoodMenuPolicy.MaximumOffers];
        public NativeFoodMarket(FoodCommerceState state, IReadOnlyList<Place>? places = null, bool enrolling = false, RivalFoodSettings? rivalSettings = null, Action<string>? rivalWarning = null, int maximumOffers = FoodMenuPolicy.LiveMaximumOffers, EconomicLedger? economy = null)
        {
            if (active != null) throw new InvalidOperationException("A food market already owns the native hooks.");
            save = SaveGameManager.Current; this.state = state;
            checkout = NativeFoodContract.StartCheckout(NativeFoodContract.CheckoutForLoad(UI.Load.LoadScene.isLoading, out checkoutSettled), out process);
            if (economy != null) changeJournal = new FoodChangeJournal(state, economy);
            contractEconomy = economy;
            this.rivalSettings = rivalSettings ?? new RivalFoodSettings(); this.rivalSettings.Clamp();
            this.rivalWarning = rivalWarning;
            menuLimit=Math.Max(1,Math.Min(FoodMenuPolicy.LiveMaximumOffers,maximumOffers));
            NativeFoodOwnership.ValidatePopulation(state);
            controllers = CityManager.Instance.cityBuildingControllers.Where(c => c != null).ToArray();
            foreach (var controller in controllers) if (controller.buildingRegistration != null) CacheBagPolicy(controller.buildingRegistration);
            discoveryRegistrations = new BuildingRegistration?[controllers.Length];
            discoveryStreets = new string?[controllers.Length];
            discoveryNumbers = new int[controllers.Length];
            discoveryPlaces = new string?[controllers.Length];
            if (places != null)
                foreach (var place in places.Where(p => p.Kind == PlaceKind.Shop)) routinePlaces.Add(place.Id, place);
            if (places != null)
                foreach (var place in places.Where(p => p.Kind == PlaceKind.Leisure)) leisurePlaces.Add(place.Id, place);
            DiscoverShops(controllers.Length);
            foreach (var scope in state.Shops)
                if (!scope.Products().All(FoodNameIdentity.IsCanonical)) throw new InvalidOperationException("Saved food scope contains a malformed product identity.");
            RefreshKnownOwnership();
            RefreshRoutineHours(EarliestMinute, true);
            active = this;
            try
            {
                NativeFoodOwnership.Attach(this);
                journalReady = true;
                if (checkoutSettled) InstallCheckoutPrefix();
                StartContractShadow();
            }
            catch { Dispose(); throw; }
        }
        private void InstallCheckoutPrefix() => NativeFoodContract.InstallPricePrefix(checkout, () =>
            patches.Patch(AccessTools.Method(typeof(CitizenData), "IsPriceAcceptable", new[] { typeof(string), typeof(float) }),
                prefix: new HarmonyMethod(typeof(NativeFoodMarket), nameof(ResidentPrice)) { priority = Priority.First }));
        private void SettleCheckout()
        {
            var decided = NativeFoodContract.CheckoutForLoad(UI.Load.LoadScene.isLoading, out bool settled);
            if (!settled) return;
            checkout = NativeFoodContract.StartCheckout(decided, out process);
            checkoutSettled = true;
            if (checkout.Refusal != null) RefreshKnownOwnership();
            else InstallCheckoutPrefix();
            var settledNow = CheckoutSettledOnce; CheckoutSettledOnce = null;
            settledNow?.Invoke();
        }
        public static string PlaceId(BuildingRegistration r) => PlaceId(r.StreetName, r.StreetNumber);
        internal static string PlaceId(string street, int number) => "address:" + Uri.EscapeDataString(street) + ":"
            + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":shop";
        private void CacheBagPolicy(BuildingRegistration registration)
        {
            if (!registration.RentedByPlayer || !registration.HasEstablishedBusiness || registration.AvailableForRent
                || string.IsNullOrWhiteSpace(registration.businessTypeName)) return;
            authoredBagPolicies.FirstSight(BusinessTypeHelper.GetData(registration.businessTypeName));
        }
        private IReadOnlyList<string>? AuthoredTags(object type)
        {
            if (!authoredTagFields.TryGetValue(type.GetType(), out var field))
            {
                for (Type? t = type.GetType(); t != null; t = t.BaseType)
                {
                    field = t.GetField("tags", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (field != null) break;
                }
                authoredTagFields.Add(type.GetType(), field);
            }
            return field?.FieldType == typeof(List<string>) ? field.GetValue(type) as List<string> : null;
        }
        private bool statusReadOnly;
        private FoodProductPolicy? quietPolicy;
        private readonly Dictionary<BuildingRegistration, FoodContractEffect> quietEffects = new Dictionary<BuildingRegistration, FoodContractEffect>();
        private FoodAuthority? Owner(BuildingRegistration r) => statusReadOnly ? NativeFoodOwnership.Peek(r) : NativeFoodOwnership.Find(r);
        private T ReadOnlyStatus<T>(Func<T> read)
        {
            bool outer = statusReadOnly; statusReadOnly = true;
            try { return read(); } finally { statusReadOnly = outer; if (!outer) { quietEffects.Clear(); quietPolicy = null; } }
        }
        internal string QuietScopeStatus(string placeId) => ReadOnlyStatus(() => ScopeStatus(placeId));
        internal IReadOnlyList<string> QuietUnmanagedShopStatuses() => ReadOnlyStatus(UnmanagedShopStatuses);
        private bool SupportedMenu(BuildingRegistration r)
        {
            if (!checkout.Eligible || refusedContracts.TryGetValue(r, out _)) return false;
            if (!SupportedBusiness(r)) { RefuseRemovedProduct(r); return false; }
            return r.cachedAvailableProducts.Count <= menuLimit && ContractAdmits(r);
        }

        internal FoodProductPolicySource? ProductPolicySource { get; set; }
        private bool DynamicAcquisition => contractMode == ContractMode.Active && contractCapabilities.AllPassed;
        private readonly FoodLivePolicy livePolicy = new FoodLivePolicy();
        private FoodProductPolicy CurrentProductPolicy => statusReadOnly
            ? livePolicy.Peek(quietPolicy ??= ProductPolicySource?.Preview ?? FoodProductPolicy.OriginalThree, contractReader != null && contractReader.LoadedNames == null)
            : livePolicy.Resolve(ProductPolicySource?.Current ?? FoodProductPolicy.OriginalThree, contractReader != null && contractReader.LoadedNames == null);
        private FoodProductMetadataResolver AdmissionResolver
            => contractCapabilities.AllPassed ? CurrentProductPolicy.Resolver : FoodProductMetadataResolver.Empty;
        private FoodLiveMenuRefusal LiveMenu(List<string>? menu)
        {
            if (menu == null) return FoodLiveMenuRefusal.Empty;
            bool original = true;
            for (int i = 0; i < menu.Count && original; i++) original = FoodProducts.Known(menu[i]);
            return FoodMenuPolicy.LiveMenu(menu, original || !DynamicAcquisition ? null : CurrentProductPolicy);
        }
        private bool StartupPhase => contractMode == ContractMode.Warming
            || contractMode == ContractMode.Fallback && contractFallback == ShadowNotStarted;
        private FoodLiveMenuRefusal LiveMenu(BuildingRegistration r)
        {
            var menu = LiveMenu(r.cachedAvailableProducts);
            if (!StartupHeld(r, menu)) return menu;
            return FoodMenuPolicy.LiveMenu(r.cachedAvailableProducts, CurrentProductPolicy, loadedNamesPending: true);
        }
        private bool StartupHeld(BuildingRegistration r, FoodLiveMenuRefusal menu)
            => menu == FoodLiveMenuRefusal.OriginalThreeGuard && StartupPhase && Owner(r)?.Managed == true;
        private bool StartupHeld(BuildingRegistration r) => StartupHeld(r, LiveMenu(r.cachedAvailableProducts));
        public bool AwaitingValidation(string businessId)
            => ReferenceEquals(save, SaveGameManager.Current) && scopesByBusiness.TryGetValue(businessId, out var scope)
                && (!checkoutSettled || registrations.TryGetValue(scope.PlaceId, out var reg) && StartupHeld(reg));
        public const string StartupValidationRefusal = "Waiting: saved food contract is validated after load; no sale before";
        private void RefuseRemovedProduct(BuildingRegistration r)
        {
            if (!DynamicAcquisition || !contractKeys.TryGetValue(r, out var key)) return;
            var row = NativeFoodOwnership.Row(key);
            if (row == null || !row.Managed && !row.Desired) return;
            var menu = LiveMenu(r.cachedAvailableProducts);
            if (menu != FoodLiveMenuRefusal.NotLoaded && menu != FoodLiveMenuRefusal.MealClass) return;
            if (statusReadOnly) { quietEffects[r] = FoodContractEffect.Refused; return; }
            contractLastRefusal = "menu: " + menu; RefuseContract(r);
        }
        private bool CurrentAuthoredBagPolicy(BuildingRegistration r)
        {
            var type = BusinessTypeHelper.GetData(r.businessTypeName);
            if (type == null || authoredBagPolicies.Cached(type) != FoodBagPolicy.PaperBags
                || !authoredTagFields.TryGetValue(type.GetType(), out var field)
                || !(field?.GetValue(type) is List<string> tags) || tags.Count > 128) return false;
            bool bags = false;
            for (int i = 0; i < tags.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(tags[i])) return false;
                bags |= tags[i] == "ba:businesstag_customersneedpaperbags";
            }
            return bags;
        }
        internal static bool Supported(BuildingRegistration r) => active != null && active.SupportedMenu(r);
        private bool SupportedBusiness(BuildingRegistration r)
        {
            if (!r.RentedByPlayer || !r.HasEstablishedBusiness || r.AvailableForRent) return false;
            if (LiveMenu(r) != FoodLiveMenuRefusal.None) return false;
            var type = BusinessTypeHelper.GetData(r.businessTypeName);
            if (type == null) return false;
            var facts = new FoodShopFacts
            {
                RentedByPlayer = true, Established = true, TypeKnown = true,
                FullService = type.simulator?.GetType() == typeof(FullServiceBusinessSimulator), EntranceFee = type.hasEntranceFee, Bags = authoredBagPolicies.Cached(type)
            };
            return FoodShopStatus.AdmitsBusiness<object>(facts, type, statusReadOnly ? (cachedBags ??= authoredBagPolicies.Cached) : firstSightBags ??= authoredBagPolicies.FirstSight);
        }
        private Func<object, FoodBagPolicy>? firstSightBags, cachedBags;
        private FoodShopFacts ShopFacts(BuildingRegistration r)
            => statusReadOnly && quietEffects.TryGetValue(r, out var effect) ? FoodShopStatus.After(LiveShopFacts(r), effect) : LiveShopFacts(r);
        private FoodShopFacts LiveShopFacts(BuildingRegistration r)
        {
            var type = string.IsNullOrWhiteSpace(r.businessTypeName) ? null : BusinessTypeHelper.GetData(r.businessTypeName);
            var bags = authoredBagPolicies.Cached(type);
            var facts = new FoodShopFacts
            {
                CheckoutEligible = checkout.Eligible, ContractRefused = refusedContracts.TryGetValue(r, out _),
                RentedByPlayer = r.RentedByPlayer, Established = r.HasEstablishedBusiness, AvailableForRent = r.AvailableForRent,
                TypeKnown = type != null, FullService = type != null && type.simulator != null && type.simulator.GetType() == typeof(FullServiceBusinessSimulator),
                EntranceFee = type != null && type.hasEntranceFee, Bags = bags,
                MenuCount = r.cachedAvailableProducts == null ? 0 : r.cachedAvailableProducts.Count, MenuLimit = menuLimit,
                Contract = FoodContractImageState.NotRequired, ContractFailure = "", RecoveryDetail = "",
                CanServe = Owner(r)?.CanServe == true
            };
            if (contractMode != ContractMode.Active) return facts;
            if (!contractKeys.TryGetValue(r, out var key) || !registrations.TryGetValue(key, out var current) || !ReferenceEquals(current, r))
            { facts.Contract = FoodContractImageState.Pending; return facts; }
            var image = contracts.Image(key);
            if (facts.ContractRefused)
            {
                facts.Recovery = contracts.RecoveryStatus(key, SaveGameManager.Current.Day * 24L + SaveGameManager.Current.Hour);
                facts.RecoveryDetail = contracts.RecoveryDetail(key);
            }
            if (contracts.Serving(key) != null) facts.Contract = FoodContractImageState.Serving;
            else if (image != null && !image.Passed)
            {
                facts.Contract = FoodContractImageState.Failed;
                facts.ContractFailure = image.Eligibility.Refusal != FoodEligibilityRefusal.None ? image.Eligibility.Refusal.ToString()
                    : image.Admission != CompleteFoodMenuRefusal.None ? image.Admission.ToString() : "no stock holder";
            }
            else facts.Contract = FoodContractImageState.Pending;
            return facts;
        }
        private string ExclusionReason(BuildingRegistration r)
        {
            string reason = FoodShopStatus.Explain(ShopFacts(r));
            return reason.Length == 0 || reason == FoodShopStatus.AccountingBoundary ? FoodShopStatus.Unsupported : reason;
        }
        public string ScopeStatus(string placeId)
        {
            if (checkout.ScopeReason is string off) return off;
            if (supplyExclusions.TryGetValue(placeId, out var excluded)) return excluded;
            string menu = MenuStatus(placeId);
            return menu.Length > 0 ? menu : supplyExclusions.TryGetValue(placeId, out var supply) ? supply : "";
        }
        private string MenuStatus(string placeId)
        {
            if (registrations.TryGetValue(placeId, out var menuReg) && menuReg.cachedAvailableProducts != null)
            {
                if (StartupHeld(menuReg)) return StartupValidationRefusal;
                var menu = LiveMenu(menuReg);
                if (menu == FoodLiveMenuRefusal.OriginalThreeGuard)
                    return contractMode == ContractMode.Warming ? "Waiting: food contract warming; non-original products wait for every shop's first image"
                        : DynamicIntegrationRefusal + ": " + DynamicRefusalReason;
                if (menu != FoodLiveMenuRefusal.None) return "Excluded: " + MenuRefusalText(menu);
            }
            if (!registrations.TryGetValue(placeId, out var reg)) return FoodShopStatus.NotObserved;
            if (!SupportedMenu(reg)) return ExclusionReason(reg);
            var authority = Owner(reg);
            if (authority == null || !authority.CanServe)
            {
                if (authority == null || !authority.Desired || authority.Managed) return FoodShopStatus.AccountingBoundary;
                if (NativeFoodOwnership.LiveNativeCustomers(reg)) return FoodShopStatus.NativeCustomersInside;
                return contracts.LastReadiness(placeId, out long at) == FoodContractReadiness.NativeCustomers && at == NativeFoodOwnership.Hour
                    ? FoodShopStatus.CustomersHeldBoundary(at) : FoodShopStatus.AccountingBoundary;
            }
            return "";
        }
        public const string DynamicIntegrationRefusal = "E5b dynamic native acquisition off; original three only";
        private string DynamicRefusalReason => !contractCapabilities.AllPassed ? "capability failed: " + contractCapabilities.FirstFailure
            : contractFallback.Length > 0 ? contractFallback : "coordinator " + contractMode;
        private static string MenuRefusalText(FoodLiveMenuRefusal refusal) => refusal switch
        {
            FoodLiveMenuRefusal.Empty => "empty menu",
            FoodLiveMenuRefusal.Width => "more than " + FoodMenuPolicy.LiveMaximumOffers + " products",
            FoodLiveMenuRefusal.Duplicate => "duplicate menu product",
            FoodLiveMenuRefusal.Name => "malformed product name",
            FoodLiveMenuRefusal.NotLoaded => "menu product not in the loaded catalogue",
            FoodLiveMenuRefusal.MealClass => "menu product is not classed Food",
            _ => refusal.ToString()
        };
        internal static bool IsBuying(BuildingRegistration reg) => active != null && active.buying && ReferenceEquals(active.buyerShop, reg);
        public bool IsConfirmedPaid(ResidentMeal meal)
        {
            var current = SaveGameManager.Current;
            return FoodReceiptEvidence.IsConfirmedPaid(ReferenceEquals(save, current), current?.modData, meal);
        }
        public bool TryConfirmedTicket(ResidentMeal meal, out Money total, out IReadOnlyList<FoodTicketLine> extras)
        {
            var current = SaveGameManager.Current;
            return FoodReceiptEvidence.TryConfirmedTicket(ReferenceEquals(save, current), current?.modData, meal, out total, out extras);
        }
        public bool CanServe(string businessId)
        {
            if (!ReferenceEquals(save, SaveGameManager.Current) || !checkoutSettled || !checkout.Serves) return false;
            if(!scopesByBusiness.TryGetValue(businessId,out var scope) || !registrations.TryGetValue(scope.PlaceId,out var reg)) return false;
            var authority=NativeFoodOwnership.Find(reg);
            if(authority?.BusinessId!=businessId) return false;
            if(!SupportedMenu(reg)) { NativeFoodOwnership.Observe(reg,false);return false; }
            return authority.CanServe;
        }
        private static bool ResidentPrice(string itemName, float price, ref bool __result)
        {
            if (active == null || !active.buying || itemName != active.approvedProduct) return true;
            __result = price == active.approvedPrice; return false;
        }
        public IReadOnlyList<FoodBusiness> Read(double minute) => ReadSelected(minute, state.Shops.Select(s => s.PlaceId).ToArray());
        public FoodBusiness? ReadBusiness(string businessId, double minute)
        {
            scopesByBusiness.TryGetValue(businessId,out var scope);
            return scope == null ? null : ReadSelected(minute, new[] { scope.PlaceId }).SingleOrDefault(b => b.Id == businessId);
        }
        public FoodBusiness? ReadFailureBusiness(string businessId, string placeId, double minute)
            => ReadSelected(minute, new[] { placeId }, capture: true).SingleOrDefault(b => b.Id == businessId && b.PlaceId == placeId);
        public IReadOnlyList<FoodBusiness> ReadLocal(Place origin, double minute, double walkingToleranceMetres, int maximumCandidates)
        {
            if (maximumCandidates < 1 || maximumCandidates > 8 || !Position.Finite(walkingToleranceMetres) || walkingToleranceMetres < 0)
                throw new ArgumentException("Invalid local food observation bound.");
            if (state.Shops.Count <= maximumCandidates) return Read(minute);
            var selected = state.Shops.Where(s => routinePlaces.ContainsKey(s.PlaceId) && registrations.TryGetValue(s.PlaceId, out var reg)
                    && SupportedMenu(reg) && NativeFoodOwnership.Find(reg)?.CanServe == true)
                .Select(s => new { s.PlaceId, s.BusinessId, Distance = Position.Distance(origin.Position, routinePlaces[s.PlaceId].Position) })
                .Where(s => s.Distance <= walkingToleranceMetres).OrderBy(s => s.Distance).ThenBy(s => s.BusinessId, StringComparer.Ordinal)
                .Take(maximumCandidates).Select(s => s.PlaceId).ToArray();
            return ReadSelected(minute, selected);
        }
        private IReadOnlyList<FoodBusiness> ReadSelected(double minute, string[] selectedPlaces,
            Dictionary<string, SupplyObservation>? observed = null, bool capture = false)
        {
            RefreshReadMetadata(minute);
            long observationMinute = (long)(SaveGameManager.Current.Day * 1440.0 + SaveGameManager.Current.Hour * 60.0 + SaveGameManager.Current.Minute);
            if (selectedPlaces.Length == 0) return Array.Empty<FoodBusiness>();
            var catalogue = FoodBusinessCatalogue.ReadCompleteMenus(selectedPlaces,
                selectedPlaces.Where(shopControllers.ContainsKey).Select(p => shopControllers[p]).Distinct(),
                SelectedCompleteMenu,
                r => NativeFoodOwnership.Find(r)?.BusinessId ?? FoodBusinessCatalogue.BusinessIdentity(r),
                (reg, error) =>
                {
                    RefuseContract(reg); NativeFoodOwnership.Observe(reg, false); decisionSupply.Remove(PlaceId(reg));
                    if (observed != null) throw error;
                });
            var result = new List<FoodBusiness>();
            foreach (var b in catalogue.Businesses)
            {
                if (!registrations.TryGetValue(b.PlaceId, out var reg) || MenuStatus(b.PlaceId).Length > 0
                    || !scopesByPlace.TryGetValue(b.PlaceId,out var scope) || scope.BusinessId!=b.Id) continue;
                if (!CurrentAuthoredBagPolicy(reg))
                {
                    supplyExclusions[b.PlaceId] = "Excluded: authored bag policy changed or is unverified";
                    RefuseContract(reg); NativeFoodOwnership.Observe(reg, false); decisionSupply.Remove(b.PlaceId);
                    continue;
                }
                if ((observed != null || capture) && !ContractRecheck(reg, observed != null))
                {
                    supplyExclusions[b.PlaceId] = ContractCatalogueWaiting ? "Waiting: food catalogue rebuilding"
                        : "Excluded: complete food contract changed since its published image";
                    continue;
                }
                b.Offers.RemoveAll(o => !scope.ContainsProduct(o.ProductId));
                var products = scope.Products().ToArray();
                var supply = observed != null || capture ? FoodSupplyReader.ReadMenu(reg, products, ContractImage(reg))
                    : DecisionMenu(observationMinute, b.PlaceId, reg, b.Id, products);
                if ((observed != null || capture) && decisionSupply.TryGetValue(b.PlaceId, out var cachedImage))
                    cachedImage.Image.ObserveLive(supply);
                ObserveJournalSupply(b, scope, supply, checked((int)observationMinute));
                if (supply.Values.Any(s => !s.Units.HasValue))
                {
                    supplyExclusions[b.PlaceId] = "Excluded: menu stock contract is unverified";
                    RefuseContract(reg); NativeFoodOwnership.Observe(reg, false); decisionSupply.Remove(b.PlaceId);
                    continue;
                }
                else supplyExclusions.Remove(b.PlaceId);
                if (observed != null) observed[b.PlaceId] = new SupplyObservation(reg, products, supply);
                b.MealsPerHour = supply[scope.ProductId].MealsPerHour; b.ServiceEvidence = supply[scope.ProductId].Evidence;
                b.ServiceUnavailableReason = supply[scope.ProductId].AvailabilityReason;
                foreach (var offer in b.Offers) offer.Units = supply[offer.ProductId].Units;
                result.Add(b);
            }
            return result;
        }
        private void ObserveJournalSupply(FoodBusiness b, FoodScope scope, IReadOnlyDictionary<string, FoodSupplySnapshot> supply, int observationMinute)
        {
            if (changeJournal != null)
            {
                int index = 0; bool complete = true;
                foreach (var offer in b.Offers)
                {
                    var image = supply[offer.ProductId]; complete &= image.HasSupplyImage;
                    journalOffers[index++] = new ShopObservedOffer { ProductId = offer.ProductId, PriceUnits = offer.Price.Units, Stock = image.ProducerUnits };
                }
                for (int i = 1; i < index; i++)
                {
                    var value = journalOffers[i]; int j = i - 1;
                    while (j >= 0 && StringComparer.Ordinal.Compare(journalOffers[j].ProductId, value.ProductId) > 0)
                    { journalOffers[j + 1] = journalOffers[j]; j--; }
                    journalOffers[j + 1] = value;
                }
                changeJournal.ObserveSupply(b.Id, b.PlaceId, observationMinute, journalOffers, index, supply[scope.ProductId].StaffedCounters, complete);
            }
        }
        private IReadOnlyCollection<string>? SelectedCompleteMenu(BuildingRegistration reg)
        {
            string place = PlaceId(reg);
            if (!registrations.TryGetValue(place, out var registered) || !ReferenceEquals(reg, registered)) return null;
            if (!SupportedMenu(reg)) { NativeFoodOwnership.Observe(reg, false); return null; }
            if (MenuStatus(place).Length > 0 || !scopesByPlace.TryGetValue(place, out var scope)
                || NativeFoodOwnership.Find(reg)?.BusinessId != scope.BusinessId) return null;
            return scope.Products().ToArray();
        }
        private bool BeginContractRecoveryBoundary()
        {
            long hour = SaveGameManager.Current.Day * 24L + SaveGameManager.Current.Hour;
            if (hour <= lastContractRecoveryHour) return false;
            lastContractRecoveryHour = hour; return true;
        }
        private void RevalidateRefusedContract(BuildingRegistration reg, CityBuildingController controller)
        {
            if (!refusedContracts.TryGetValue(reg, out var refusal) || lastContractRecoveryHour <= refusal.Hour) return;
            var authority = NativeFoodOwnership.Find(reg);
            if (authority == null || authority.Managed || authority.OwnsHour(lastContractRecoveryHour)
                || !SupportedBusiness(reg) || reg.cachedAvailableProducts.Count > menuLimit
                || reg.temporarilyClosed
                || !GamePlaces.BuildingAccessible(controller) || !CurrentAuthoredBagPolicy(reg)) return;
            try
            {
                var products = reg.cachedAvailableProducts.ToArray();
                var catalogue = FoodBusinessCatalogue.ReadCompleteMenus(new[] { PlaceId(reg) }, new[] { controller }, r => products);
                if (catalogue.Businesses.Count != 1) return;
                var supply = FoodSupplyReader.ReadMenu(reg, products);
                foreach (var item in supply.Values) if (!item.Units.HasValue) return;
            }
            catch (Exception) { return; }
            refusedContracts.Remove(reg); supplyExclusions.Remove(PlaceId(reg)); decisionSupply.Remove(PlaceId(reg));
        }
        private IReadOnlyDictionary<string, FoodSupplySnapshot> DecisionMenu(long observationMinute, string placeId,
            BuildingRegistration reg, string businessId, string[] products)
        {
            SaveGameManager.Current.modData.TryGetValue(FoodAuthorityStore.Key, out var authority);
            if (decisionSupplyMinute != observationMinute || !ReferenceEquals(decisionSupplyAuthority, authority))
            { decisionSupply.Clear(); decisionSupplyMinute = observationMinute; decisionSupplyAuthority = authority; }
            if (reg.itemInstances != null && reg.itemInstances.Count <= 2000
                && decisionSupply.TryGetValue(placeId, out var cached) && cached.Matches(reg, businessId, products))
            { DecisionSupplyHits++; return cached.Supply; }
            DecisionSupplyMisses++;
            var supply = FoodSupplyReader.ReadMenu(reg, products, ContractImage(reg));
            decisionSupply[placeId] = new DecisionSupply(reg, businessId, products, supply);
            return supply;
        }
        public void Seat(ResidentMeal meal, Func<(ShopGuest Guest, FoodMealTicket? Ticket)> guest)
        {
            if (!checkoutSettled || !registrations.TryGetValue(meal.PlaceId, out var reg) || !CanServe(meal.BusinessId) || !NativeShopFloor.IsOpen(reg)) return;
            var (who, ticket) = guest();
            NativeShopFloor.Seat(reg, meal, who, ticket);
        }
        public FoodFloorStage Stage(ResidentMeal meal) => NativeShopFloor.StageOf(meal);
        public FoodMealTicket? Ticket(ResidentMeal meal) => NativeShopFloor.TicketOf(meal);
        public void Release(ResidentMeal meal) => NativeShopFloor.Release(meal);
        private FoodSale OnFloor(ResidentMeal meal, FoodMealTicket? ticket, IReadOnlyList<PurchaseLine> took)
        {
            var left = took.ToList();
            if (!Remove(left, meal.ProductId, out var main)) return new FoodSale(false, "The counter could not serve the order");
            var data = SaveGameManager.Current.modData;
            var planned = ticket?.Extras ?? Array.Empty<FoodTicketLine>();
            FoodSaleReceipts.Begin(data, meal, ticket?.Extras);
            var sold = new List<FoodTicketLine>();
            foreach (var extra in planned) if (Remove(left, extra.ProductId, out var price)) sold.Add(new FoodTicketLine(extra.ProductId, price));
            FoodSaleReceipts.Confirm(data, meal, main, planned, sold);
            NativePurchases += 1 + sold.Count;
            return new FoodSale(true, "Served at the counter while the player was in the shop", null, sold, mainPaid: main);
        }
        private static bool Remove(List<PurchaseLine> lines, string product, out Money price)
        {
            int at = lines.FindIndex(line => line.ItemId == product);
            price = at < 0 ? Money.Zero : lines[at].Price;
            if (at >= 0) lines.RemoveAt(at);
            return at >= 0;
        }
        public FoodSale Buy(ResidentMeal meal, double minute) => BuyChecked(meal, minute, null);
        public bool SellsExtras(string businessId) => scopesByBusiness.ContainsKey(businessId);
        public FoodSale BuyTicket(ResidentMeal meal, FoodMealTicket ticket, double minute) => BuyChecked(meal, minute, ticket);
        private FoodSale BuyChecked(ResidentMeal meal, double minute, FoodMealTicket? ticket)
        {
            if (meal.TargetKind != FoodAlternativeKind.Player) return new FoodSale(false, "Rivals have no native checkout authority");
            if (ticket != null && (ticket.BusinessId != meal.BusinessId || ticket.Main.ProductId != meal.ProductId || ticket.Total != meal.Price))
                return new FoodSale(false, "Ticket differs from the committed meal");
            try { return BuyLive(meal, minute, ticket); }
            finally { decisionSupply.Remove(meal.PlaceId); }
        }
        private FoodSale BuyLive(ResidentMeal meal, double minute, FoodMealTicket? ticket)
        {
            if (!checkoutSettled) return new FoodSale(false, "Food checkout waits for the city load to finish");
            if (minute < EarliestMinute || minute >= EarliestMinute + 60 || !ReferenceEquals(save, SaveGameManager.Current))
                return new FoodSale(false, "Native clock differs from service time");
            var data = SaveGameManager.Current.modData;
            Money mainPrice = ticket?.Main.Price ?? meal.Price;
            if (ticket == null ? FoodSaleReceipts.AlreadyPaid(data, meal) : FoodSaleReceipts.AlreadyPaid(data, meal, ticket.Extras))
                return new FoodSale(true, "Native saved receipt already confirms this intention", null, ticket?.Extras);
            if (receiptDay != SaveGameManager.Current.Day)
            {
                receiptDay = SaveGameManager.Current.Day;
                FoodSaleReceipts.Prune(data, receiptDay, state.Residents
                    .Where(m => m.Status == MealStatus.Uncertain).Select(m => m.IntentId));
            }
            if (NativeShopFloor.Take(meal) is IReadOnlyList<PurchaseLine> took) return OnFloor(meal, ticket, took);
            if (AwaitingValidation(meal.BusinessId)) return new FoodSale(false, StartupValidationRefusal);
            if (!CanServe(meal.BusinessId)) return new FoodSale(false, "Business is no longer owned by Persistent City");
            var observed = new Dictionary<string, SupplyObservation>(1, StringComparer.Ordinal);
            FoodBusiness? business;
            try { business = ReadSelected(minute, new[] { meal.PlaceId }, observed).SingleOrDefault(b => b.PlaceId == meal.PlaceId && b.Id == meal.BusinessId); }
            catch (FoodBusinessCatalogue.UnsupportedPriceException)
            {
                return new FoodSale(false, "Approved price is outside the supported range");
            }
            catch (FoodBusinessCatalogue.CatalogueRefusalException ex)
            {
                return new FoodSale(false, "Catalogue refused: " + ex.Message);
            }
            var offer = business?.Offers.SingleOrDefault(o => o.ProductId == meal.ProductId);
            string exclusion = ScopeStatus(meal.PlaceId);
            if (exclusion.Length > 0) return new FoodSale(false, exclusion);
            if (offer != null && offer.Price != mainPrice) { CheckoutPriceOnlyRefusals++; return new FoodSale(false, "Approved price changed", priceChanged: true); }
            var reg = registrations[meal.PlaceId];
            if (!BusinessHelper.IsBusinessOpen(reg)) return new FoodSale(false, "Shop closed before service", ShopExperience.Closed);
            if (offer != null && offer.Units == 0 && observed.TryGetValue(meal.PlaceId, out var liveSupply)
                && liveSupply.Supply.TryGetValue(meal.ProductId, out var supply) && supply.Units == 0
                && (supply.ProducerUnits == 0 || supply.StaffedCounters > 0 && supply.BagUnits == 0))
                return new FoodSale(false, "Confirmed stockout before service", ShopExperience.Stockout);
            var quote = PurchaseContract.Quote(PurchaseContract.FoodBasket(meal.ProductId, mainPrice, ticket?.Extras), meal.Allowance);
            if (offer == null || !offer.Units.HasValue || offer.Units <= 0 || !business!.MealsPerHour.HasValue || business.MealsPerHour <= 0
                || offer.Price != mainPrice || meal.Price > meal.Allowance || quote.Refusal != PurchaseRefusal.None
                || meal.ServiceMinutes + 1e-7 < 60.0 / business.MealsPerHour.Value)
                return new FoodSale(false, "Stock or staffing changed");
            var scope = scopesByPlace[meal.PlaceId];
            var products = scope.Products().ToArray();
            double now = SaveGameManager.Current.Day * 1440.0 + SaveGameManager.Current.Hour * 60.0 + SaveGameManager.Current.Minute;
            IReadOnlyDictionary<string, FoodSupplySnapshot> before;
            if (observed.TryGetValue(meal.PlaceId, out var seen) && ReferenceEquals(seen.Registration, reg)
                && seen.Products.SequenceEqual(products, StringComparer.Ordinal) && seen.Supply.Values.All(s => s.AtMinute == now))
            { before = seen.Supply; CheckoutSupplyReuses++; }
            else
            {
                long reconciled = FoodSupplyReader.Reconciliations;
                before = FoodSupplyReader.ReadMenu(reg, products, ContractImage(reg));
                if (FoodSupplyReader.Reconciliations != reconciled) return RefuseCheckoutContract(reg);
            }
            if (before.Values.Any(s => !s.Units.HasValue)) return new FoodSale(false, "Menu supply contract changed");
            var refusal = SellLine(meal, minute, reg, business!, scope, meal.ProductId, mainPrice, before,
                () => FoodSaleReceipts.Begin(data, meal, ticket?.Extras), out before);
            if (refusal.HasValue) return refusal.Value;
            var sold = new List<FoodTicketLine>();
            if (ticket != null)
                foreach (var extra in PurchaseContract.KeptExtras(quote, ticket.Extras))
                {
                    var extraOffer = business!.Offers.SingleOrDefault(o => o.ProductId == extra.ProductId);
                    if (extraOffer == null || extraOffer.Price != extra.Price || !before.TryGetValue(extra.ProductId, out var extraSupply)
                        || !(extraSupply.Units > 0) || ScopeStatus(meal.PlaceId).Length > 0 || !BusinessHelper.IsBusinessOpen(reg)) break;
                    if (SellLine(meal, minute, reg, business!, scope, extra.ProductId, extra.Price, before, null, out before).HasValue) break;
                    sold.Add(extra);
                }
            if (ticket == null) FoodSaleReceipts.Confirm(data, meal);
            else FoodSaleReceipts.Confirm(data, meal, mainPrice, ticket.Extras, sold);
            NativePurchases += 1 + sold.Count;
            return new FoodSale(true, sold.Count == 0 ? "Native product, bag and completed order confirmed; daily settlement remains native"
                : "Native products, bags and completed orders confirmed; daily settlement remains native", null, sold);
        }
        private FoodSale? SellLine(ResidentMeal meal, double minute, BuildingRegistration reg, FoodBusiness business, FoodScope scope,
            string product, Money price, IReadOnlyDictionary<string, FoodSupplySnapshot> before, Action? beginReceipt,
            out IReadOnlyDictionary<string, FoodSupplySnapshot> after)
        {
            after = before;
            int orders = reg.unprocessedCompletedOrders.Count;
            var customer = new CustomerEntry { spawnTime = TimeHelper.Now(), order = new Order {
                entries = new List<OrderEntry> { new OrderEntry { itemName = product } }, customerDemandTypes = ShopExpectations.For(reg) } };
            var simulator = ScriptableObject.CreateInstance<FullServiceBusinessSimulator>();
            try
            {
                simulator.SetUp(reg, SaveGameManager.Current.Hour);
                if (!ReferenceEquals(save, SaveGameManager.Current) || minute < EarliestMinute || minute >= EarliestMinute + 60
                    || !CanServe(meal.BusinessId))
                    return new FoodSale(false, "Native authority or accounting hour changed during checkout");
                approvedProduct = product;
                if (reg.retailPrices == null || reg.retailPrices.Count > 128)
                    return RefuseCheckoutContract(reg);
                int selectedPrices = 0;
                foreach (var row in reg.retailPrices) if (row != null && row.itemName == product)
                { selectedPrices++; approvedPrice = row.price; }
                if (selectedPrices != 1) return RefuseCheckoutContract(reg);
                Money livePrice;
                try { livePrice = Money.FromNative(approvedPrice); }
                catch (ArgumentOutOfRangeException)
                {
                    RefuseContract(reg); NativeFoodOwnership.Observe(reg, false);
                    return new FoodSale(false, "Approved price is outside the supported range");
                }
                if (livePrice != price) { CheckoutPriceOnlyRefusals++; return new FoodSale(false, PriceOnlyRefusal, priceChanged: true); }
                if (ContractCatalogueWaiting) return new FoodSale(false, "Food catalogue rebuilding; this sale waits");
                var completePrices = CompletePrices(reg, business);
                if (completePrices == FoodPriceVerdict.Refused || !SupportedMenu(reg) || !CurrentAuthoredBagPolicy(reg)
                    || BusinessTypeHelper.GetData(reg.businessTypeName)?.HasTag(BigAmbitions.Tags.TagRef.Businesstag.customersneedpaperbags) != true
                    || !ContractRecheck(reg, true))
                {
                    return RefuseCheckoutContract(reg);
                }
                if (completePrices == FoodPriceVerdict.PriceOnly) { CheckoutPriceOnlyRefusals++; return new FoodSale(false, PriceOnlyRefusal, priceChanged: true); }
                if (process == null) return RefuseCheckoutContract(reg);
                beginReceipt?.Invoke();
                buyerShop = reg; buying = true;
                process.Invoke(simulator, new object[] { customer });
            }
            finally { buying = false; buyerShop = null; UnityEngine.Object.Destroy(simulator); }
            var entries = customer.order.entries.Where(e => e.paid && ItemsGetter.GetByName(e.itemName)?.HasTag(BigAmbitions.Tags.TagRef.Itemtag.isbag) != true).ToArray();
            var image = FoodSupplyReader.ReadMenu(reg, scope.Products());
            if (entries.Length != 1 || entries[0].itemName != product || entries[0].price != approvedPrice
                || !customer.order.completed || image[product].ProducerUnits != before[product].ProducerUnits - 1
                || image[product].BagUnits != before[product].BagUnits - 1
                || scope.Products().Any(p => p != product && image[p].ProducerUnits != before[p].ProducerUnits)
                || reg.unprocessedCompletedOrders.Count != orders + 1)
                throw new InvalidOperationException("Native sale outcome is uncertain; do not retry this intention.");
            after = image;
            return null;
        }
        private FoodSale RefuseCheckoutContract(BuildingRegistration reg)
        {
            RefuseContract(reg); NativeFoodOwnership.Observe(reg, false);
            return new FoodSale(false, "Complete food menu changed before native checkout");
        }
        public long CheckoutPriceOnlyRefusals { get; private set; }
        public const string PriceOnlyRefusal = "Approved price changed during native setup; ownership kept";
        [ThreadStatic] private static Dictionary<string, int>? advertisedCountsScratch;
        [ThreadStatic] private static Dictionary<string, (int Count, Money Price, bool Valid)>? livePricesScratch;

        private static FoodPriceVerdict CompletePrices(BuildingRegistration reg, FoodBusiness approved)
        {
            var advertisedList = reg.cachedAvailableProducts;
            var priceList = reg.retailPrices;
            if (advertisedList == null || priceList == null || priceList.Count > 128
                || advertisedList.Count != approved.Offers.Count) return FoodPriceVerdict.Refused;
            var advertisedCounts = advertisedCountsScratch ??= new Dictionary<string, int>(64, StringComparer.Ordinal);
            var livePrices = livePricesScratch ??= new Dictionary<string, (int, Money, bool)>(64, StringComparer.Ordinal);
            advertisedCounts.Clear();
            livePrices.Clear();
            try
            {
                for (int i = 0; i < advertisedList.Count; i++)
                {
                    string name = advertisedList[i];
                    if (name == null) continue;
                    advertisedCounts.TryGetValue(name, out int c);
                    advertisedCounts[name] = c + 1;
                }
                for (int i = 0; i < priceList.Count; i++)
                {
                    var row = priceList[i];
                    if (row == null || row.itemName == null) continue;
                    bool valid = Money.TryFromNative(row.price, out var live);
                    if (livePrices.TryGetValue(row.itemName, out var existing))
                        livePrices[row.itemName] = (existing.Count + 1, live, existing.Valid && valid);
                    else livePrices[row.itemName] = (1, live, valid);
                }
                var verdict = FoodPriceVerdict.Same;
                var offers = approved.Offers;
                for (int i = 0; i < offers.Count; i++)
                {
                    var offer = offers[i];
                    if (!advertisedCounts.TryGetValue(offer.ProductId, out int advertised) || advertised != 1) return FoodPriceVerdict.Refused;
                    if (!livePrices.TryGetValue(offer.ProductId, out var priceEntry) || priceEntry.Count != 1 || !priceEntry.Valid) return FoodPriceVerdict.Refused;
                    if (priceEntry.Price != offer.Price) verdict = FoodPriceVerdict.PriceOnly;
                }
                return verdict;
            }
            finally
            {
                advertisedCounts.Clear();
                livePrices.Clear();
            }
        }
        public void Dispose()
        {
            StopContractShadow();
            ((object)this as IRivalFoodMarket)?.CloseRivals();
            patches.UnpatchAll(PatchId);
            NativeFoodOwnership.Detach(this);
            authoredBagPolicies.Clear(); authoredTagFields.Clear();
            refusedContracts = new ConditionalWeakTable<BuildingRegistration, ContractRefusal>();
            if (ReferenceEquals(active, this)) active = null;
        }
    }
}
