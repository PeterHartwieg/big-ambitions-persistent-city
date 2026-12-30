using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    public sealed class FoodMarkets : IFoodMarket, IFoodTicketMarket, IFoodTicketEvidence, ILocalFoodMarket, IFoodCandidateMarket, IFoodBusinessAuthority,
        IFoodSaleEvidence, IFoodFailureMarket, IFoodClosedStandMarket, IRivalFoodMarket, IFoodAwarenessRevision, IFoodProductPolicyMarket, IFoodNormalPrices, IFoodStartupValidation, IFoodFloor, IDisposable
    {
        private readonly FoodCommerceState state;
        private readonly IFoodMarket shops, vehicles;
        private readonly Func<string, Position> position;
        private readonly FoodProductPolicySource? policy;
        private readonly Func<string, Money?>? readNormalPrice;
        private bool disposed;
        public FoodMarkets(FoodCommerceState state, IFoodMarket shops, IFoodMarket vehicles, Func<string, Position> position,
            FoodProductPolicySource? policy = null, Func<string, Money?>? normalPrice = null)
        { this.state = state; this.shops = shops; this.vehicles = vehicles; this.position = position; this.policy = policy; readNormalPrice = normalPrice; }
        public IFoodProductPolicy ProductPolicy => policy?.Current ?? FoodProductPolicy.OriginalThree;
        private readonly Dictionary<string, Money?> normalPrices = new Dictionary<string, Money?>(StringComparer.Ordinal);
        public Money? NormalPrice(string productId)
        {
            if (normalPrices.TryGetValue(productId, out var known)) return known;
            var normal = readNormalPrice?.Invoke(productId);
            if (normal.HasValue) normalPrices[productId] = normal;
            return normal;
        }
        private IFoodMarket Market(string id)
        {
            var scopes = state.Shops;
            for (int i = 0; i < scopes.Count; i++)
                if (scopes[i].BusinessId == id && scopes[i].Channel == FoodScopeChannel.Vehicle) return vehicles;
            return shops;
        }
        public double EarliestMinute => Math.Max(shops.EarliestMinute, vehicles.EarliestMinute);
        public long AwarenessRevision => ((shops as IFoodAwarenessRevision)?.AwarenessRevision ?? 0) + ((vehicles as IFoodAwarenessRevision)?.AwarenessRevision ?? 0);
        public IReadOnlyList<FoodBusiness> Read(double minute) => shops.Read(minute).Concat(vehicles.Read(minute)).ToArray();
        public FoodSale Buy(ResidentMeal meal, double minute) => Market(meal.BusinessId).Buy(meal, minute);
        public bool SellsExtras(string id) => Market(id) is IFoodTicketMarket tickets && tickets.SellsExtras(id);
        public FoodSale BuyTicket(ResidentMeal meal, FoodMealTicket ticket, double minute) => ((IFoodTicketMarket)Market(meal.BusinessId)).BuyTicket(meal, ticket, minute);
        public FoodBusiness? ReadBusiness(string id, double minute) => ((ILocalFoodMarket)Market(id)).ReadBusiness(id, minute);
        public FoodBusiness? ReadFailureBusiness(string id, string place, double minute) => ((IFoodFailureMarket)Market(id)).ReadFailureBusiness(id, place, minute);
        public FoodBusiness? ReadClosedStand(string id, string place, double minute) => (Market(id) as IFoodClosedStandMarket)?.ReadClosedStand(id, place, minute);
        public bool CanServe(string id) => ((IFoodBusinessAuthority)Market(id)).CanServe(id);
        public bool AwaitingValidation(string id) => Market(id) is IFoodStartupValidation startup && startup.AwaitingValidation(id);
        public void Seat(ResidentMeal meal, Func<(ShopGuest Guest, FoodMealTicket? Ticket)> guest) => (Market(meal.BusinessId) as IFoodFloor)?.Seat(meal, guest);
        public FoodFloorStage Stage(ResidentMeal meal) => (Market(meal.BusinessId) as IFoodFloor)?.Stage(meal) ?? FoodFloorStage.None;
        public FoodMealTicket? Ticket(ResidentMeal meal) => (Market(meal.BusinessId) as IFoodFloor)?.Ticket(meal);
        public void Release(ResidentMeal meal) => (Market(meal.BusinessId) as IFoodFloor)?.Release(meal);
        public bool IsConfirmedPaid(ResidentMeal meal) => ((IFoodSaleEvidence)Market(meal.BusinessId)).IsConfirmedPaid(meal);
        public bool TryConfirmedTicket(ResidentMeal meal, out Money total, out IReadOnlyList<FoodTicketLine> extras)
        {
            if (Market(meal.BusinessId) is IFoodTicketEvidence tickets) return tickets.TryConfirmedTicket(meal, out total, out extras);
            total = meal.Price; extras = Array.Empty<FoodTicketLine>();
            return IsConfirmedPaid(meal);
        }
        public bool IsCandidate(FoodScope scope) => ((IFoodCandidateMarket)(scope.Channel == FoodScopeChannel.Vehicle ? vehicles : shops)).IsCandidate(scope);
        public FoodBusiness? CaptureBusiness(string id, double minute) => ((IFoodCandidateMarket)Market(id)).CaptureBusiness(id, minute);
        public IReadOnlyList<FoodBusiness> ReadLocal(Place origin, double minute, double tolerance, int maximumCandidates)
        {
            if (maximumCandidates < 1 || maximumCandidates > 8 || !Position.Finite(tolerance) || tolerance < 0)
                throw new ArgumentException("Invalid local food observation bound.");
            if (!state.Shops.Any(s => s.Channel == FoodScopeChannel.Vehicle))
                return ((ILocalFoodMarket)shops).ReadLocal(origin, minute, tolerance, maximumCandidates);
            if (state.Shops.Count <= maximumCandidates) return Read(minute);
            using (BeginCapture(minute))
                return state.Shops.Where(IsCandidate).Select(s => new { Scope = s, Distance = Position.Distance(origin.Position, position(s.PlaceId)) })
                    .Where(s => s.Distance <= tolerance).OrderBy(s => s.Distance).ThenBy(s => s.Scope.BusinessId, StringComparer.Ordinal)
                    .Take(maximumCandidates).Select(s => CaptureBusiness(s.Scope.BusinessId, minute)).Where(b => b != null).Cast<FoodBusiness>().ToArray();
        }
        public IDisposable BeginCapture(double minute)
        {
            var first = ((IFoodCandidateMarket)shops).BeginCapture(minute);
            try { return new Capture(first, ((IFoodCandidateMarket)vehicles).BeginCapture(minute)); }
            catch { first.Dispose(); throw; }
        }
        private sealed class Capture : IDisposable
        {
            private IDisposable? first, second;
            public Capture(IDisposable first, IDisposable second) { this.first = first; this.second = second; }
            public void Dispose()
            {
                var a = first; var b = second; first = second = null;
                try { a?.Dispose(); } finally { b?.Dispose(); }
            }
        }
        private IRivalFoodMarket Rivals => (IRivalFoodMarket)shops;
        public long RivalRevision => Rivals.RivalRevision;
        public void CloseRivals() => Rivals.CloseRivals();
        public bool NeedsRivalRefresh(double minute) => Rivals.NeedsRivalRefresh(minute);
        public void ContinueRivalRefresh(double minute) => Rivals.ContinueRivalRefresh(minute);
        public IEnumerable<FoodScope> RivalScopes => Rivals.RivalScopes;
        public bool IsRivalCandidate(FoodScope scope) => Rivals.IsRivalCandidate(scope);
        public bool RivalAtPlace(string place) => Rivals.RivalAtPlace(place);
        public FoodAlternativeObservation? ReadRival(string id) => Rivals.ReadRival(id);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { (shops as IDisposable)?.Dispose(); } finally { (vehicles as IDisposable)?.Dispose(); }
        }

        internal static void ValidateShops(FoodCommerceState state, IEnumerable<FoodAuthority> manifest,
            Func<FoodAuthority, FoodScope, bool> matches, Action<string> refuse)
        {
            var rows = manifest.ToDictionary(r => r.PlaceId, StringComparer.Ordinal);
            foreach (var scope in state.Shops.Where(s => s.Channel == FoodScopeChannel.Shop))
                if (!rows.TryGetValue(scope.PlaceId, out var row) || !matches(row, scope))
                    refuse("Saved food scope differs from its authority manifest");
            foreach (var row in rows.Values.Where(r => r.FromHour >= 0))
                if (!state.Shops.Any(s => s.Channel == FoodScopeChannel.Shop && s.PlaceId == row.PlaceId && matches(row, s)))
                    refuse("Saved food authority has no corresponding population scope");
        }
    }

    public sealed class FoodProductPolicySource
    {
        private readonly Func<LoadedNameImage?> names;
        private readonly Func<FoodProductMetadataResolver> config;
        private readonly Func<FoodProductMetadataLoadedNames?, FoodProductMetadataSnapshot> api;
        private readonly Action<string>? report;
        private readonly Func<FoodProductMetadataLoadedNames?, FoodProductMetadataSnapshot>? preview;
        private LoadedNameImage? image;
        private FoodProductMetadataLoadedNames? loaded;
        private string imageFailure = "";
        private FoodProductMetadataResolver? lastConfig, failedConfig;
        private FoodProductMetadataSnapshot? lastSnapshot;
        private FoodProductMetadataLoadedNames? failedLoaded;
        private FoodProductPolicy current = FoodProductPolicy.OriginalThree;

        public FoodProductPolicySource(Func<LoadedNameImage?> names, Func<FoodProductMetadataResolver> config,
            Func<FoodProductMetadataLoadedNames?, FoodProductMetadataSnapshot> api, Action<string>? report = null,
            Func<FoodProductMetadataLoadedNames?, FoodProductMetadataSnapshot>? preview = null)
        {
            this.preview = preview;
            this.names = names ?? throw new ArgumentNullException(nameof(names));
            this.config = config ?? throw new ArgumentNullException(nameof(config));
            this.api = api ?? throw new ArgumentNullException(nameof(api));
            this.report = report;
        }
        public FoodProductPolicy Preview
        {
            get
            {
                if (preview == null) return current;
                var next = names(); var previewNames = loaded;
                if (!ReferenceEquals(next, image))
                {
                    previewNames = null;
                    if (next != null && next.Refusal == FoodEligibilityRefusal.None)
                        try { previewNames = new FoodProductMetadataLoadedNames(next.Names); } catch (ArgumentException) { }
                }
                var resolver = config();
                if (failedConfig != null && ReferenceEquals(resolver, failedConfig) && ReferenceEquals(previewNames, failedLoaded)) return current;
                try
                {
                    var snapshot = preview(previewNames);
                    return ReferenceEquals(resolver, lastConfig) && ReferenceEquals(snapshot, lastSnapshot) && ReferenceEquals(previewNames, current.LoadedNames)
                        ? current : new FoodProductPolicy(resolver.WithApi(snapshot), previewNames);
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { return FoodProductPolicy.OriginalThree; }
            }
        }
        public long Publications { get; private set; }
        public long PublishAttempts { get; private set; }
        public string Failure { get; private set; } = "";

        public FoodProductPolicy Current
        {
            get
            {
                var next = names();
                if (!ReferenceEquals(next, image))
                {
                    image = next; loaded = null; imageFailure = "";
                    if (next != null && next.Refusal == FoodEligibilityRefusal.None)
                    {
                        try { loaded = new FoodProductMetadataLoadedNames(next.Names); }
                        catch (ArgumentException e) { imageFailure = "loaded-name image refused: " + e.Message; }
                    }
                }
                var resolver = config();
                if (failedConfig != null && ReferenceEquals(resolver, failedConfig) && ReferenceEquals(loaded, failedLoaded)) return current;
                try
                {
                    PublishAttempts++;
                    var snapshot = api(loaded);
                    if (!ReferenceEquals(resolver, lastConfig) || !ReferenceEquals(snapshot, lastSnapshot) || !ReferenceEquals(loaded, current.LoadedNames))
                    {
                        current = new FoodProductPolicy(resolver.WithApi(snapshot), loaded);
                        lastConfig = resolver; lastSnapshot = snapshot; Publications++;
                    }
                    failedConfig = null; failedLoaded = null;
                    Fail(imageFailure);
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                {
                    current = FoodProductPolicy.OriginalThree; lastConfig = null; lastSnapshot = null;
                    failedConfig = resolver; failedLoaded = loaded;
                    Fail(e.GetType().Name + ": " + e.Message);
                }
                return current;
            }
        }

        private void Fail(string message)
        {
            if (message == Failure) return;
            Failure = message;
            if (message.Length > 0) report?.Invoke(message);
        }
    }
}
