using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;

namespace PersistentCity.BalanceHarness;

public sealed class HarnessInputException : Exception { public HarnessInputException(string message) : base(message) { } }

public sealed class HoursSpec
{
    public int Day { get; set; }
    public int From { get; set; }
    public int To { get; set; }
}

public sealed class ShopSpec
{
    public string BusinessId { get; set; } = "";
    public string PlaceId { get; set; } = "";
    public string BusinessType { get; set; } = "ba:businesstype_fastfoodrestaurant";
    public SortedDictionary<string, int> PricesCents { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> DailyStock { get; set; } = new(StringComparer.Ordinal);
    public int MealsPerHour { get; set; }
    public int ServicePercent { get; set; } = 50;
    public int? CleanlinessPercent { get; set; }
    public int? InteriorPercent { get; set; }
    public double Comfort { get; set; } = 1;
    public int MarketingPercent { get; set; }
    public List<HoursSpec> Hours { get; set; } = new();
    public ShopSpec Copy() => JsonConvert.DeserializeObject<ShopSpec>(JsonConvert.SerializeObject(this), CityFile.Strict)!;
}

public sealed class TravelSpec
{
    public double WalkDetour { get; set; } = 1.3;
    public double RoadDetour { get; set; } = 1.3;
    public double CarKilometresPerHour { get; set; } = 25;
}

public sealed class SyntheticSpec
{
    public int Homes { get; set; } = 152;
    public int Workplaces { get; set; } = 40;
    public double WorkplaceSquareMetres { get; set; } = 500;
    public double SpreadMetres { get; set; } = 1200;
    public int LayoutSeed { get; set; } = 7;
    public int LeisurePlaces { get; set; } = 6;
    public int Stations { get; set; } = 6;
    public bool Areas { get; set; }
    public int NonFoodShopsPerType { get; set; }
    public int NonFoodRivalsPerType { get; set; }
}

public sealed class CityFile
{
    public string? Save { get; set; }
    public bool Fresh { get; set; }
    public string? Capacities { get; set; }
    public int Residents { get; set; }
    public SyntheticSpec? Synthetic { get; set; }
    public List<ShopSpec>? Shops { get; set; }
    public List<ShopSpec> Rivals { get; set; } = new();
    public List<GoodsSpec>? Goods { get; set; }
    public string? RivalCapture { get; set; }
    public TravelSpec? Travel { get; set; }
    public bool ReplaceShops { get; set; }
    public SortedDictionary<string, int>? NormalPricesCents { get; set; }

    internal static readonly JsonSerializerSettings Strict = new() { MissingMemberHandling = MissingMemberHandling.Error, ObjectCreationHandling = ObjectCreationHandling.Replace };
    public static T Parse<T>(string path)
    {
        if (!File.Exists(path)) throw new HarnessInputException("file not found: " + path);
        try { return JsonConvert.DeserializeObject<T>(File.ReadAllText(path), Strict) ?? throw new HarnessInputException(path + " is empty"); }
        catch (JsonException error) { throw new HarnessInputException(path + ": " + error.Message); }
    }
}

public sealed class BalanceCity
{
    public const string StateKey = "persistentcity:state_v1";
    public const int MealsPerCounterHour = 30;
    private readonly string? payload;
    private readonly SyntheticSpec? synthetic;
    private readonly FreshCity? fresh;
    public IReadOnlyList<ShopSpec> Shops { get; }
    public IReadOnlyList<ShopSpec> Rivals { get; }
    public IReadOnlyList<GoodsSpec> Goods { get; }
    public TravelSpec Travel { get; }
    public List<string> Notes { get; } = new();
    public bool FromSave => payload != null;
    internal bool IsFresh => fresh != null;
    internal IReadOnlyList<Place> FreshPlaces => fresh?.Places ?? throw new HarnessInputException("this needs a city file with a Save and \"Fresh\": true");
    private IReadOnlyDictionary<string, int> Capacities { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);
    private int Residents { get; init; }
    internal bool Grown => Capacities.Count > 0 || Residents > 0;
    private readonly bool replaceShops;
    internal IReadOnlyDictionary<string, int> NormalPricesCents { get; }

    private BalanceCity(string? payload, SyntheticSpec? synthetic, List<ShopSpec>? shops, List<ShopSpec> rivals, TravelSpec? travel,
        bool replaceShops = false, IReadOnlyDictionary<string, int>? normalPrices = null, List<GoodsSpec>? goods = null)
    {
        this.payload = payload; this.synthetic = synthetic; this.replaceShops = replaceShops;
        var normal = new Dictionary<string, int>(BalanceMarket.NormalPricesCents, StringComparer.Ordinal);
        if (normalPrices != null) foreach (var (product, cents) in normalPrices) normal[product] = cents > 0 ? cents : throw new HarnessInputException("the normal price of " + product + " must be positive");
        NormalPricesCents = normal;
        if (replaceShops && (payload == null || shops == null)) throw new HarnessInputException("ReplaceShops needs a Save and a list of Shops");
        if (payload != null)
        {
            var state = Load(payload);
            Shops = shops ?? SaveFacts.Shops(state, Notes);
            Travel = travel ?? SaveFacts.Travel(state, Notes);
            foreach (var shop in Shops)
            {
                if (replaceShops)
                {
                    if (!state.Places.Any(p => p.Id == shop.PlaceId && p.Kind == PlaceKind.Shop)) throw new HarnessInputException("the save has no shop place " + shop.PlaceId + " for " + shop.BusinessId);
                    continue;
                }
                var scope = state.Food!.Shops.FirstOrDefault(s => s.BusinessId == shop.BusinessId && s.AlternativeKind == FoodAlternativeKind.Player)
                    ?? throw new HarnessInputException("the save has no owned food shop " + shop.BusinessId);
                shop.PlaceId = scope.PlaceId;
            }
            foreach (var rival in rivals)
                if (!state.Places.Any(p => p.Id == rival.PlaceId)) throw new HarnessInputException("the save has no place " + rival.PlaceId + " for rival " + rival.BusinessId);
            if (rivals.Count == 0) Notes.Add("No rivals are listed, so residents only compare your shops with eating at home. A save does not hold rival menus.");
        }
        else
        {
            Shops = shops ?? SyntheticCity.DefaultShops();
            Travel = travel ?? new TravelSpec();
            foreach (var shop in Shops.Concat(rivals)) if (shop.PlaceId.Length == 0) shop.PlaceId = "place-" + shop.BusinessId;
            Notes.Add("Synthetic city: use it to compare settings with each other, not as evidence about your real city.");
        }
        Rivals = rivals;
        Goods = goods ?? (synthetic == null ? new List<GoodsSpec>() : GoodsCatalogue.Create(synthetic.NonFoodShopsPerType, synthetic.NonFoodRivalsPerType));
        foreach (var shop in Goods) if (shop.PlaceId.Length == 0 && payload == null) shop.PlaceId = "place-" + shop.BusinessId;
        if (payload != null)
        {
            var known = Load(payload).Places.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            if (Goods.FirstOrDefault(g => !known.Contains(g.PlaceId)) is { } lost) throw new HarnessInputException("the save has no place " + lost.PlaceId + " for " + lost.BusinessId);
        }
        Validate();
        var unpriced = Shops.Concat(Rivals).SelectMany(s => s.PricesCents.Keys).Where(p => !NormalPricesCents.ContainsKey(p)).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        if (unpriced.Length > 0) Notes.Add("No normal price is known for " + string.Join(", ", unpriced) + ", so residents have no price limit for it here. The game has one.");
    }

    private BalanceCity(FreshCity fresh, IReadOnlyList<ShopSpec> shops, IReadOnlyList<ShopSpec> rivals, IReadOnlyList<GoodsSpec> goods, TravelSpec travel, IReadOnlyDictionary<string, int> normal, IEnumerable<string> notes)
    {
        this.fresh = fresh; Shops = shops; Goods = goods; Travel = travel; NormalPricesCents = normal; Notes.AddRange(notes);
        var taken = shops.Select(s => s.PlaceId).Concat(goods.Select(g => g.PlaceId)).ToList();
        if (taken.Distinct(StringComparer.Ordinal).Count() != taken.Count) throw new HarnessInputException("two shops stand at the same address");
        Rivals = rivals.Where(r => !taken.Contains(r.PlaceId)).ToList();
        var known = fresh.Places.Where(p => p.Kind is PlaceKind.Shop or PlaceKind.Leisure).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (taken.Concat(Rivals.Select(r => r.PlaceId)).FirstOrDefault(id => !known.Contains(id)) is { } lost) throw new HarnessInputException("the save has no shop place " + lost);
        Validate();
    }
    internal BalanceCity With(IReadOnlyList<ShopSpec> shops, IReadOnlyList<GoodsSpec> goods) => new(fresh!, shops, Rivals, goods, Travel, NormalPricesCents, Notes);
    internal static BalanceCity FreshFrom(CityState save, CityFile file)
    {
        var notes = new List<string>();
        var travel = file.Travel ?? SaveFacts.Travel(save, notes);
        var fresh = new FreshCity(save, file.Residents, notes);
        var normal = new Dictionary<string, int>(BalanceEconomy.NormalPricesCents, StringComparer.Ordinal);
        foreach (var (product, cents) in file.NormalPricesCents ?? new()) normal[product] = cents > 0 ? cents : throw new HarnessInputException("the normal price of " + product + " must be positive");
        return new BalanceCity(fresh, file.Shops ?? new(), file.Rivals.Count > 0 ? file.Rivals : fresh.Rivals, file.Goods ?? new(), travel, normal, notes);
    }

    public static BalanceCity FromFile(string path)
    {
        var file = CityFile.Parse<CityFile>(path);
        if (file.Save != null && file.Synthetic != null) throw new HarnessInputException("a city file has either Save or Synthetic, not both");
        string? payload = file.Save == null ? null : ReadPayload(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, file.Save));
        if (file.Residents < 0) throw new HarnessInputException("the number of residents cannot be negative");
        if ((file.Capacities != null || file.Residents > 0) && payload == null) throw new HarnessInputException("Capacities and Residents need a Save");
        if (file.RivalCapture != null)
        {
            if (file.Rivals.Count > 0) throw new HarnessInputException("a city file has either Rivals or RivalCapture, not both");
            file.Rivals = ReadRivals(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, file.RivalCapture));
        }
        if (file.Fresh)
        {
            if (payload == null || file.ReplaceShops || file.Capacities != null) throw new HarnessInputException("Fresh needs a Save and cannot be combined with ReplaceShops or Capacities");
            return FreshFrom(Load(payload), file);
        }
        return new BalanceCity(payload, payload == null ? file.Synthetic ?? new SyntheticSpec() : null, file.Shops, file.Rivals, file.Travel, file.ReplaceShops, file.NormalPricesCents, file.Goods) 
        {
            Residents = file.Residents,
            Capacities = file.Capacities == null ? new Dictionary<string, int>(StringComparer.Ordinal)
                : CityFile.Parse<Dictionary<string, int>>(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, file.Capacities)),
        };
    }
    public static BalanceCity FromPayload(string payload, List<ShopSpec>? shops = null, List<ShopSpec>? rivals = null, TravelSpec? travel = null)
        => new(payload, null, shops, rivals ?? new List<ShopSpec>(), travel);
    public static BalanceCity Create(SyntheticSpec? spec = null, List<ShopSpec>? shops = null, List<ShopSpec>? rivals = null, TravelSpec? travel = null)
        => new(null, spec ?? new SyntheticSpec(), shops, rivals ?? SyntheticCity.DefaultRivals(), travel);

    public static string ReadPayload(string path)
    {
        if (!File.Exists(path)) throw new HarnessInputException("file not found: " + path);
        string text = File.ReadAllText(path);
        if (Readable(text) is { } whole) return whole;
        try
        {
            if (JToken.Parse(text) is JContainer root)
                foreach (var property in root.DescendantsAndSelf().OfType<JProperty>().Where(p => p.Name == StateKey))
                {
                    text = property.Value.Type == JTokenType.String ? (string)property.Value! : property.Value.ToString(Formatting.None);
                    if (Readable(text) is { } inner) return inner;
                }
        }
        catch (JsonException) { }
        throw new HarnessInputException(path + " holds no readable " + StateKey + " payload: " + SaveCodec.Read(text).Error);
    }
    private static readonly Regex LongDecimal = new(@"(?<![\w.])\d+\.\d+(?:E[+-]?\d+)?(?![\w.])", RegexOptions.CultureInvariant);
    private static string? Readable(string text)
    {
        if (SaveCodec.Read(text).Status == SaveReadStatus.Loaded) return text;
        string shortened = LongDecimal.Replace(text, m => m.Value.Count(char.IsDigit) < 16 ? m.Value : double.Parse(m.Value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
        return SaveCodec.Read(shortened).Status == SaveReadStatus.Loaded ? shortened : null;
    }

    public static List<ShopSpec> ReadRivals(string path)
    {
        RivalMenuList? capture = null;
        try
        {
            var root = JToken.Parse(File.Exists(path) ? File.ReadAllText(path) : throw new HarnessInputException("file not found: " + path));
            capture = (root as JContainer)?.DescendantsAndSelf().OfType<JObject>().FirstOrDefault(o => o["RivalMenus"] is JArray)?.ToObject<RivalMenuList>();
        }
        catch (JsonException error) { throw new HarnessInputException(path + ": " + error.Message); }
        if (capture == null) throw new HarnessInputException(path + " holds no RivalMenus list");
        if (capture.RivalMenus.Count != capture.Listed - capture.Unread) throw new HarnessInputException(path + " is cut off: " + capture.RivalMenus.Count + " rivals of " + (capture.Listed - capture.Unread));
        return capture.RivalMenus.Select(r => new ShopSpec { BusinessId = r.BusinessId, PlaceId = r.PlaceId, ServicePercent = r.ServicePercent, PricesCents = r.PricesCents,
            Hours = r.Hours.Select(h => new HoursSpec { Day = h.Day, From = h.From, To = h.To }).ToList() }).ToList();
    }

    internal static CityState Load(string payload)
    {
        var read = SaveCodec.Read(payload);
        if (read.Status != SaveReadStatus.Loaded || read.State == null) throw new HarnessInputException("the saved city was refused: " + read.Status + " " + read.Error);
        if (read.State.Food == null) throw new HarnessInputException("the saved city has no food economy yet");
        return read.State;
    }

    private CityState LoadGrown()
    {
        var state = Load(payload!);
        foreach (var place in state.Places)
            if (Capacities.TryGetValue(place.Id, out int capacity)) place.Capacity = Math.Max(place.Capacity, capacity);
        try { if (Residents > 0) Population.GrowTo(state, Residents); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentOutOfRangeException) { throw new HarnessInputException("the saved city cannot hold " + Residents + " residents: " + error.Message); }
        return state;
    }

    public CityState NewState(int seed)
    {
        if (fresh != null) return fresh.State(seed, Shops, Goods);
        if (payload == null) return SyntheticCity.Build(synthetic!, Shops, Rivals, seed, Goods);
        var state = LoadGrown();
        SyntheticCity.Equip(state.Places, Goods);
        if (replaceShops)
        {
            state.Food!.Shops.RemoveAll(s => s.AlternativeKind == FoodAlternativeKind.Player);
            state.Food.Shops.AddRange(Shops.Select(s => new FoodScope { PlaceId = s.PlaceId, BusinessId = s.BusinessId, ProductId = s.PricesCents.Keys.First(), AdditionalProductIds = s.PricesCents.Keys.Skip(1).ToList() }));
            state.Economy.Shops.Clear();
            var places = state.Places.ToDictionary(p => p.Id, StringComparer.Ordinal);
            foreach (var shop in Shops.Concat(Rivals))
                places[shop.PlaceId].WeeklyHours = shop.Hours.Select(h => new OpeningWindow { Day = h.Day, FromMinute = h.From, ToMinute = h.To }).ToList();
        }
        if (seed == 0) return state;
        state.Seed = unchecked(state.Seed + seed);
        var visitors = state.Visitors.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var meal in state.Food!.Residents)
            if (visitors.Contains(meal.ResidentId)) meal.RepresentedTraits = ResidentTraits.Generate(state.Seed, meal.ResidentId);
        return state;
    }

    internal PopulationFillCatalogue? Fill(bool visitorAreas) => fresh != null ? fresh.Fill(Shops, Goods) : synthetic == null ? visitorAreas ? SavedFill() : null : SyntheticCity.Catalogue(synthetic, Shops, Rivals, Goods);

    private PopulationFillCatalogue SavedFill()
    {
        var places = LoadGrown().Places;
        return new PopulationFillCatalogue(places, places.Where(p => p.Kind == PlaceKind.Work)
            .Select(p => new CensusWorkplace { WorkPlaceId = p.Id, Jobs = p.Capacity }).ToList());
    }

    private void Validate()
    {
        if (Shops.Count == 0 && fresh == null) throw new HarnessInputException("the city has no owned food shop to balance");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shop in Shops.Concat(Rivals))
        {
            if (shop.BusinessId.Length == 0 || !ids.Add(shop.BusinessId)) throw new HarnessInputException("empty or repeated business id: " + shop.BusinessId);
            if (shop.PricesCents.Count == 0 || shop.PricesCents.Any(p => p.Value < 1)) throw new HarnessInputException(shop.BusinessId + " needs a positive price for every product");
            if (shop.PricesCents.Count > FoodMenuPolicy.MaximumOffers) throw new HarnessInputException(shop.BusinessId + " has more than " + FoodMenuPolicy.MaximumOffers + " products");
            if (shop.MealsPerHour < 0) throw new HarnessInputException(shop.BusinessId + " has a negative capacity");
            if (shop.DailyStock.Any(s => s.Value < 0 || !shop.PricesCents.ContainsKey(s.Key))) throw new HarnessInputException(shop.BusinessId + " stocks a product it does not sell, or a negative amount");
            if (shop.Hours.Any(h => h.Day < 0 || h.Day > 6 || h.From < 0 || h.From >= h.To || h.To > 1440)) throw new HarnessInputException(shop.BusinessId + " has invalid hours");
        }
        foreach (var shop in Goods)
        {
            if (shop.BusinessId.Length == 0 || !ids.Add(shop.BusinessId)) throw new HarnessInputException("empty or repeated business id: " + shop.BusinessId);
            if (ShoppingRules.For(shop.BusinessType) == null) throw new HarnessInputException(shop.BusinessId + " has the type " + shop.BusinessType + ", which has no shopping rules");
            if (shop.CustomersPerHour < 0) throw new HarnessInputException(shop.BusinessId + " has a negative capacity");
            if (!shop.Rival && shop.Items.Count == 0 || shop.Items.Any(i => i.ItemId.Length == 0 || i.PriceCents < 1 || i.NormalPriceCents < 1)) throw new HarnessInputException(shop.BusinessId + " needs items with a price and a normal price");
            if (shop.Hours.Any(h => h.Day < 0 || h.Day > 6 || h.From < 0 || h.From > 1439 || h.To < 0 || h.To > 1440 || h.From == h.To)) throw new HarnessInputException(shop.BusinessId + " has invalid hours");
        }
        if (!(Travel.WalkDetour >= 1) || !(Travel.RoadDetour >= 1) || !(Travel.CarKilometresPerHour > 0)) throw new HarnessInputException("travel detours must be at least 1 and the car speed positive");
    }
}
