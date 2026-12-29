using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

internal static class SyntheticCity
{
    internal const double StartMinute = 1440 + 6 * 60;
    private const int ShopsPerStreet = 8;
    private const double ShoppingStreetMetres = 200;
    private const int ConsumersPerPerson = CityBalance.ConsumerRepresentationFactor;

    internal static List<HoursSpec> Daily(int from, int to) => Enumerable.Range(0, 7).Select(d => new HoursSpec { Day = d, From = from, To = to }).ToList();

    private static ShopSpec Shop(string id, string place, int mealsPerHour) => new()
    {
        BusinessId = id, PlaceId = place, MealsPerHour = mealsPerHour, Hours = Daily(7 * 60, 22 * 60),
        PricesCents = new(StringComparer.Ordinal) { [FoodProducts.Burger] = 1250, [FoodProducts.Croissant] = 924, [FoodProducts.HotDog] = 1669 },
    };
    internal static List<ShopSpec> DefaultShops() => Enumerable.Range(0, 3).Select(i => Shop("shop-" + i, "place-shop-" + i, 60)).ToList();
    internal static List<ShopSpec> DefaultRivals() => Enumerable.Range(0, 3).Select(i => Shop("rival-" + i, "place-rival-" + i, 0)).ToList();

    private static List<Place> Places(SyntheticSpec spec, IEnumerable<ShopSpec> shops, IEnumerable<ShopSpec> rivals, IReadOnlyList<GoodsSpec> goods)
    {
        if (spec.NonFoodShopsPerType < 0 || spec.NonFoodRivalsPerType < 0) throw new HarnessInputException("the number of non-food shops cannot be negative");
        if (spec.Homes < 1 || spec.Workplaces < 1 || spec.LeisurePlaces < 1 || spec.Stations < 0 || !(spec.SpreadMetres > 0) || !(spec.WorkplaceSquareMetres > 0))
            throw new HarnessInputException("a synthetic city needs homes, workplaces, leisure places and a positive size");
        var random = new Random(spec.LayoutSeed);
        Position Next() => new((random.NextDouble() - .5) * spec.SpreadMetres, 0, (random.NextDouble() - .5) * spec.SpreadMetres);
        string N(int i) => i.ToString("0000", CultureInfo.InvariantCulture);
        var places = new List<Place>();
        for (int i = 0; i < spec.Homes; i++)
            places.Add(new Place { Id = "home:" + N(i), Name = "Home " + i, Kind = PlaceKind.Home, Capacity = 7, ResidentialAreaSquareMetres = 160, Position = Next() });
        for (int i = 0; i < spec.Workplaces; i++)
            places.Add(new Place { Id = "address:work:" + N(i) + ":work", Name = "Work " + i, Kind = PlaceKind.Work, Position = Next(),
                Capacity = WorkplaceCapacityPolicy.Work(spec.WorkplaceSquareMetres, false), EvidenceSource = WorkplaceCapacityPolicy.Evidence,
                BusinessType = i % 5 == 0 ? "ba:businesstype_webdevelopmentagency" : "ba:businesstype_giftshop",
                WeeklyHours = Enumerable.Range(0, i % 5 == 0 ? 5 : 7).Select(d => new OpeningWindow { Day = d, FromMinute = 8 * 60, ToMinute = i % 5 == 0 ? 18 * 60 : 22 * 60 }).ToList() });
        for (int i = 0; i < spec.LeisurePlaces; i++)
            places.Add(new Place { Id = "leisure:" + N(i), Name = "Park " + i, Kind = PlaceKind.Leisure, Capacity = 64, Position = Next() });
        foreach (var shop in shops.Concat(rivals).OrderBy(s => s.BusinessId, StringComparer.Ordinal))
            places.Add(new Place { Id = shop.PlaceId, Name = shop.BusinessId, Kind = PlaceKind.Shop, Capacity = 16, Position = Next() });
        var streets = Enumerable.Range(0, goods.Count == 0 ? 0 : 1 + goods.Count / ShopsPerStreet).Select(_ => Next()).ToArray();
        foreach (var shop in goods.OrderBy(g => g.BusinessId, StringComparer.Ordinal))
        {
            var street = streets[random.Next(streets.Length)];
            places.Add(new Place { Id = shop.PlaceId, Name = shop.BusinessId, Kind = shop.FormerShop ? PlaceKind.Shop : ShoppingRules.For(shop.BusinessType)!.Kind, Capacity = 16,
                Position = new(street.X + (random.NextDouble() - .5) * ShoppingStreetMetres, 0, street.Z + (random.NextDouble() - .5) * 30) });
        }
        Equip(places, goods);
        if (spec.Areas) foreach (var place in places) place.District = Area(spec, place.Position);
        return places;
    }

    internal static void Equip(List<Place> places, IReadOnlyList<GoodsSpec> goods)
    {
        if (goods.Count == 0) return;
        var byId = places.ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var shop in goods)
        {
            var place = byId[shop.PlaceId];
            place.BusinessType = shop.BusinessType;
            place.WeeklyHours = shop.Hours.Select(h => new OpeningWindow { Day = h.Day, FromMinute = h.From, ToMinute = h.To }).ToList();
        }
    }

    private static readonly string[] AreaGrid =
    {
        "ba:neighborhood_uptown", "ba:neighborhood_murrayhill", "ba:neighborhood_cedarheights",
        "ba:neighborhood_hellskitchen", "ba:neighborhood_midtown", "ba:neighborhood_garmentdistrict",
        "ba:neighborhood_industrycity", "ba:neighborhood_lowermanhattan", "ba:neighborhood_thehamptons",
    };
    private static string Area(SyntheticSpec spec, Position at)
    {
        int Cell(double value) => Math.Clamp((int)((value / spec.SpreadMetres + .5) * 3), 0, 2);
        return AreaGrid[Cell(at.Z) * 3 + Cell(at.X)];
    }

    internal static PopulationFillCatalogue Catalogue(SyntheticSpec spec, IEnumerable<ShopSpec> shops, IEnumerable<ShopSpec> rivals, IReadOnlyList<GoodsSpec> goods)
    {
        var places = Places(spec, shops, rivals, goods);
        return new PopulationFillCatalogue(places, places.Where(p => p.Kind == PlaceKind.Work)
            .Select(p => new CensusWorkplace { WorkPlaceId = p.Id, AreaSquareMetres = spec.WorkplaceSquareMetres }).ToList());
    }

    internal static CityState Build(SyntheticSpec spec, IReadOnlyList<ShopSpec> shops, IReadOnlyList<ShopSpec> rivals, int seed, IReadOnlyList<GoodsSpec> goods)
    {
        var donors = Enumerable.Range(0, 10).Select(n => new CitizenIdentity
        {
            Id = "c" + n, Name = "Resident " + n, Age = n == 9 ? 71 : n >= 7 ? 12 + n : 24 + n * 3,
            Persona = n == 9 ? Persona.Retiree : n >= 7 ? Persona.Student : n % 3 == 0 ? Persona.Foodie : n % 3 == 1 ? Persona.Commuter : Persona.Parent,
        }).ToArray();
        var state = Population.CreateFromHousing(donors, Places(spec, shops, rivals, goods), "balance-harness", "0.45.0", seed, StartMinute);
        var stations = new Random(unchecked(spec.LayoutSeed * 31 + 1));
        PortalPlaces.Add(state, Enumerable.Range(0, spec.Stations).Select(i => new PortalStation("subway:" + i.ToString("00", CultureInfo.InvariantCulture),
            new Position((stations.NextDouble() - .5) * spec.SpreadMetres, 0, (stations.NextDouble() - .5) * spec.SpreadMetres))).ToArray());
        state.Food = new FoodCommerceState
        {
            MealRhythmVersion = MealRhythm.PolicyVersion, HouseholdFinanceVersion = HouseholdFinance.PolicyVersion, RepresentationFactor = ConsumersPerPerson,
            ChoiceStartsDay = 1, AwarenessStartsDay = 1, RivalStartsDay = 1,
            Shops = shops.Select(s => new FoodScope { PlaceId = s.PlaceId, BusinessId = s.BusinessId, ProductId = s.PricesCents.Keys.First(),
                AdditionalProductIds = s.PricesCents.Keys.Skip(1).ToList() }).ToList(),
        };
        return state;
    }
}
