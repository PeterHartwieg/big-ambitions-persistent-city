using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

internal sealed class BalanceMarket : IFoodMarket, ILocalFoodMarket, IFoodTicketMarket, IFoodTicketEvidence, IFoodCandidateMarket, IFoodBusinessAuthority,
    IFoodFailureMarket, IFoodSaleEvidence, IFoodAwarenessRevision, IRivalFoodMarket, IWorkplaceAvailability, IFoodProductPolicyMarket, IFoodPriceLimits
{
    internal const int UnlimitedStock = 100000;
    internal sealed class Tally { public long Meals, Items, RevenueUnits; public readonly long[] Hours = new long[24]; }
    private sealed class NoCapture : IDisposable { internal static readonly NoCapture Instance = new(); public void Dispose() { } }

    private readonly SortedDictionary<string, ShopSpec> shops = new(StringComparer.Ordinal), rivals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<OpeningWindow>> hours = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Position> positions = new(StringComparer.Ordinal);
    private readonly HashSet<string> rivalPlaces = new(StringComparer.Ordinal), paid = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Money Total, FoodTicketLine[] Extras)> sales = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Business, string Product), int> stock = new();
    private long stockDay = -1;
    internal long Epoch { get; private set; } = -1;
    internal long DuplicateOrders { get; private set; }
    internal long RevenueUnits { get; private set; }
    internal SortedDictionary<(int Day, string Business), Tally> Sales { get; } = new();

    internal BalanceMarket(IEnumerable<ShopSpec> own, IEnumerable<ShopSpec> others, CityState state, FoodProductMetadataResolver metadata, IReadOnlyDictionary<string, int>? normal = null)
    {
        normalPrices = normal ?? NormalPricesCents;
        districts = state.Places.ToDictionary(p => p.Id, p => p.District, StringComparer.Ordinal);
        foreach (var shop in own) shops.Add(shop.BusinessId, shop);
        foreach (var rival in others) { rivals.Add(rival.BusinessId, rival); rivalPlaces.Add(rival.PlaceId); }
        var policy = Policy(shops.Values, metadata);
        foreach (var shop in shops.Values)
            if (shop.PricesCents.Keys.FirstOrDefault(p => !policy.Executable(p)) is { } unsold)
                throw new HarnessInputException(shop.BusinessId + " lists " + unsold + ", which the mod does not treat as food under this configuration");
        ProductPolicy = policy;
        var places = state.Places.ToDictionary(p => p.Id, p => p.Position, StringComparer.Ordinal);
        foreach (var shop in shops.Values.Concat(rivals.Values))
        {
            positions[shop.BusinessId] = places[shop.PlaceId];
            hours[shop.BusinessId] = shop.Hours.Select(h => new OpeningWindow { Day = h.Day, FromMinute = h.From, ToMinute = h.To }).ToList();
        }
    }

    internal static readonly IReadOnlyDictionary<string, int> NormalPricesCents = new Dictionary<string, int>(StringComparer.Ordinal)
    { [FoodProducts.Croissant] = 720, ["ba:itemname_donut"] = 380, [FoodProducts.HotDog] = 1165, [FoodProducts.Burger] = 1250 };
    private static readonly IReadOnlyDictionary<string, (int Working, int Middle, int Upper)> ClassMix = new Dictionary<string, (int, int, int)>(StringComparer.OrdinalIgnoreCase)
    { ["garment"] = (70, 22, 8), ["hell"] = (6, 82, 12), ["industry"] = (80, 18, 2), ["lower"] = (77, 19, 4), ["midtown"] = (0, 6, 94), ["murray"] = (65, 11, 24), ["hamptons"] = (2, 18, 80) };
    internal static double? Index(string district)
    {
        foreach (var (name, mix) in ClassMix)
            if (district.Contains(name, StringComparison.OrdinalIgnoreCase)) return (1.2 * mix.Working + 1.4 * mix.Middle + 1.7 * mix.Upper) / (mix.Working + mix.Middle + mix.Upper);
        return null;
    }
    private readonly Dictionary<(string Product, string District), (double Reference, bool Monopoly)> references = new();
    private readonly IReadOnlyDictionary<string, int> normalPrices;
    private readonly Dictionary<string, string> districts;
    public Money? MaximumPrice(string productId, string district, FoodPriceClass priceClass)
    {
        if (!normalPrices.TryGetValue(productId, out int normal)) return null;
        if (!references.TryGetValue((productId, district), out var known))
        {
            bool Here(ShopSpec s) => districts[s.PlaceId] == district && s.PricesCents.ContainsKey(productId);
            var sellers = shops.Values.Concat(rivals.Values).Where(Here).Select(s => s.PricesCents[productId]).ToArray();
            references[(productId, district)] = known = (Math.Min(normal, sellers.DefaultIfEmpty(normal).Min()), shops.Values.Any(Here) && !rivals.Values.Any(Here));
        }
        double limit = Math.Max(priceClass == FoodPriceClass.Upper ? 1.7 : priceClass == FoodPriceClass.Middle ? 1.4 : 1.2, Index(district) ?? 0);
        return Money.FromCents((int)Math.Ceiling(known.Reference * (limit + (known.Monopoly ? .3 : 0))));
    }
    public IFoodProductPolicy ProductPolicy { get; }
    private static FoodProductPolicy Policy(IEnumerable<ShopSpec> own, FoodProductMetadataResolver metadata)
    {
        try { return new FoodProductPolicy(metadata, new FoodProductMetadataLoadedNames(own.SelectMany(s => s.PricesCents.Keys).Distinct(StringComparer.Ordinal).ToArray())); }
        catch (ArgumentException error) { throw new HarnessInputException("a shop lists an invalid product name: " + error.Message); }
    }

    internal void Enter(long epoch)
    {
        if (epoch <= Epoch) throw new InvalidOperationException("The harness clock must move forward.");
        Epoch = epoch;
        if (epoch / 1440 == stockDay) return;
        stockDay = epoch / 1440;
        foreach (var shop in shops.Values)
            foreach (var row in shop.DailyStock) stock[(shop.BusinessId, row.Key)] = row.Value;
    }

    public double EarliestMinute => Math.Floor(Epoch / 60.0) * 60;
    public long AwarenessRevision => 1;
    public bool WorkplaceOpen(string placeId, double minute) => true;

    private int Units(string business, string product) => stock.TryGetValue((business, product), out int units) ? units : UnlimitedStock;
    private FoodBusiness Business(ShopSpec shop) => new()
    {
        Id = shop.BusinessId, PlaceId = shop.PlaceId, Name = shop.BusinessId, MealsPerHour = shop.MealsPerHour, CustomerServicePercent = shop.ServicePercent,
        Hours = hours[shop.BusinessId],
        Offers = shop.PricesCents.Select(p => new FoodOffer { ProductId = p.Key, Price = Money.FromCents(p.Value), Units = Units(shop.BusinessId, p.Key) }).ToList(),
    };
    public IReadOnlyList<FoodBusiness> Read(double minute) => shops.Values.Select(Business).ToArray();
    public IReadOnlyList<FoodBusiness> ReadLocal(Place origin, double minute, double walkingToleranceMetres, int maximumCandidates)
    {
        if (shops.Count <= maximumCandidates) return Read(minute);
        return shops.Values.Select(s => (Shop: s, Metres: Position.Distance(origin.Position, positions[s.BusinessId]))).Where(s => s.Metres <= walkingToleranceMetres)
            .OrderBy(s => s.Metres).ThenBy(s => s.Shop.BusinessId, StringComparer.Ordinal).Take(maximumCandidates).Select(s => Business(s.Shop)).ToArray();
    }
    public FoodBusiness? ReadBusiness(string businessId, double minute) => shops.TryGetValue(businessId, out var shop) ? Business(shop) : null;
    public FoodBusiness? ReadFailureBusiness(string businessId, string placeId, double minute) => ReadBusiness(businessId, minute);
    public FoodBusiness? CaptureBusiness(string businessId, double minute) => ReadBusiness(businessId, minute);
    public IDisposable BeginCapture(double minute) => NoCapture.Instance;
    public bool IsCandidate(FoodScope scope) => shops.ContainsKey(scope.BusinessId);
    public bool CanServe(string businessId) => shops.ContainsKey(businessId);
    public bool SellsExtras(string businessId) => shops.ContainsKey(businessId);
    public bool IsConfirmedPaid(ResidentMeal meal) => paid.Contains(meal.IntentId);
    public bool TryConfirmedTicket(ResidentMeal meal, out Money total, out IReadOnlyList<FoodTicketLine> extras)
    {
        bool found = sales.TryGetValue(meal.IntentId, out var sale);
        total = found ? sale.Total : Money.Zero; extras = found ? sale.Extras : Array.Empty<FoodTicketLine>();
        return found;
    }

    public FoodSale Buy(ResidentMeal meal, double minute) => Sell(meal, minute, null);
    public FoodSale BuyTicket(ResidentMeal meal, FoodMealTicket ticket, double minute) => Sell(meal, minute, ticket);
    private FoodSale Sell(ResidentMeal meal, double minute, FoodMealTicket? ticket)
    {
        if (minute < EarliestMinute || minute >= EarliestMinute + 60) return new FoodSale(false, "Outside the checkout hour");
        if (meal.TargetKind != FoodAlternativeKind.Player) throw new InvalidOperationException("A rival meal reached an owned checkout.");
        if (!shops.TryGetValue(meal.BusinessId, out var shop)) return new FoodSale(false, "Business unavailable");
        if (shop.MealsPerHour <= 0) return new FoodSale(false, "No staffed counter");
        if (!Open(shop, minute)) return new FoodSale(false, "Closed");
        var price = ticket?.Main.Price ?? meal.Price;
        if (!Sells(shop, meal.ProductId, price)) return new FoodSale(false, "Timestamped price changed", priceChanged: true);
        if (Units(shop.BusinessId, meal.ProductId) <= 0) return new FoodSale(false, "Out of stock");
        if (!paid.Add(meal.IntentId)) { DuplicateOrders++; return new FoodSale(false, "Duplicate order"); }
        Take(shop.BusinessId, meal.ProductId);
        var sold = new List<FoodTicketLine>();
        if (ticket != null)
            foreach (var extra in ticket.Extras)
            {
                if (!Sells(shop, extra.ProductId, extra.Price) || Units(shop.BusinessId, extra.ProductId) <= 0) break;
                Take(shop.BusinessId, extra.ProductId); sold.Add(extra); price += extra.Price;
            }
        sales[meal.IntentId] = (price, sold.ToArray());
        var key = ((int)(meal.ServiceAt / 1440), shop.BusinessId);
        if (!Sales.TryGetValue(key, out var tally)) Sales[key] = tally = new Tally();
        tally.Meals++; tally.Items += 1 + sold.Count; tally.RevenueUnits += price.Units; tally.Hours[(int)(meal.ServiceAt % 1440) / 60]++;
        RevenueUnits += price.Units;
        return new FoodSale(true, "Sold", null, sold);
    }
    private static bool Sells(ShopSpec shop, string product, Money price) => shop.PricesCents.TryGetValue(product, out int cents) && Money.FromCents(cents) == price;
    private void Take(string business, string product) { if (stock.TryGetValue((business, product), out int units)) stock[(business, product)] = units - 1; }
    private static bool Open(ShopSpec shop, double minute)
    {
        int day = ((int)(minute / 1440) + 6) % 7, at = (int)(minute % 1440);
        foreach (var h in shop.Hours) if (h.Day == day && at >= h.From && at < h.To) return true;
        return false;
    }

    public long RivalRevision => 1;
    public void CloseRivals() { }
    public bool NeedsRivalRefresh(double minute) => false;
    public void ContinueRivalRefresh(double minute) { }
    public IEnumerable<FoodScope> RivalScopes => rivals.Values.Select(r => new FoodScope { AlternativeKind = FoodAlternativeKind.Rival, BusinessId = r.BusinessId,
        PlaceId = r.PlaceId, ProductId = r.PricesCents.Keys.First(), AdditionalProductIds = r.PricesCents.Keys.Skip(1).ToList() });
    public bool IsRivalCandidate(FoodScope scope) => rivals.TryGetValue(scope.BusinessId, out var rival) && rival.PlaceId == scope.PlaceId;
    public bool RivalAtPlace(string place) => rivalPlaces.Contains(place);
    public FoodAlternativeObservation? ReadRival(string businessId) => !rivals.TryGetValue(businessId, out var rival) ? null
        : new FoodAlternativeObservation(rival.BusinessId, rival.PlaceId, "Harness Street", 1, 0, "ba:businesstype_fastfoodrestaurant", "harness-rival", FoodAlternativeKind.Rival,
            true, true, false, rival.ServicePercent, 0, rival.PricesCents.Select(p => new FoodAdvertisedOffer(p.Key, Money.FromCents(p.Value))),
            rival.Hours.Select(h => new FoodAdvertisedHours(h.Day, h.From, h.To)));
}

internal sealed class OutsideVisits : IOrdinaryVisitOwnership
{
    private readonly Dictionary<string, OrdinaryVisitClass> kinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> owned;
    private long hour;
    private bool active;
    internal OutsideVisits(CityState state, IEnumerable<ShopSpec> shops)
    {
        hour = (long)(state.Minute / 60);
        owned = new HashSet<string>(shops.Select(s => s.PlaceId), StringComparer.Ordinal);
        foreach (var place in state.Places)
            if (place.Kind == PlaceKind.Shop || place.Kind == PlaceKind.Leisure) kinds[place.Id] = Kind(place);
    }
    private static OrdinaryVisitClass Kind(Place place) => (place.Kind, place.BusinessType) switch
    {
        (PlaceKind.Leisure, "ba:businesstype_gym" or "ba:businesstype_nightclub" or "ba:businesstype_cinema" or "ba:businesstype_theater") => OrdinaryVisitClass.Leisure,
        (PlaceKind.Shop, "ba:businesstype_giftshop" or "ba:businesstype_clothingstore" or "ba:businesstype_jewelrystore" or "ba:businesstype_florist" or "ba:businesstype_electronicsstore") => OrdinaryVisitClass.Retail,
        _ => OrdinaryVisitClass.ActivityOnly,
    };
    public bool Pending => false;
    public void Continue() { }
    public void ObserveBoundary(double minute) { long next = (long)(minute / 60); if (next > hour) { hour = next; active = true; } }
    public bool TryGet(string placeId, out OrdinaryVisitTerms terms)
    {
        terms = default;
        if (!active || !kinds.TryGetValue(placeId, out var kind)) return false;
        terms = new OrdinaryVisitTerms(hour, owned.Contains(placeId), kind);
        return true;
    }
}
