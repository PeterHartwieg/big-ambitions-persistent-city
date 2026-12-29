using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

internal static class SyntheticCity
{
    internal const double StartMinute = 1440 + 6 * 60;
    private const int ConsumersPerPerson = CityBalance.ConsumerRepresentationFactor;

    internal static List<HoursSpec> Daily(int from, int to) => Enumerable.Range(0, 7).Select(d => new HoursSpec { Day = d, From = from, To = to }).ToList();

    private static ShopSpec Shop(string id, string place, int mealsPerHour) => new()
    {
        BusinessId = id, PlaceId = place, MealsPerHour = mealsPerHour, Hours = Daily(7 * 60, 22 * 60),
        PricesCents = new(StringComparer.Ordinal) { [FoodProducts.Burger] = 1250, [FoodProducts.Croissant] = 924, [FoodProducts.HotDog] = 1669 },
    };
    internal static List<ShopSpec> DefaultShops() => Enumerable.Range(0, 3).Select(i => Shop("shop-" + i, "place-shop-" + i, 60)).ToList();
    internal static List<ShopSpec> DefaultRivals() => Enumerable.Range(0, 3).Select(i => Shop("rival-" + i, "place-rival-" + i, 0)).ToList();

    private static List<Place> Places(SyntheticSpec spec, IEnumerable<ShopSpec> shops, IEnumerable<ShopSpec> rivals)
    {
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
                Capacity = WorkplaceCapacityPolicy.Work(spec.WorkplaceSquareMetres, false), EvidenceSource = WorkplaceCapacityPolicy.Evidence });
        for (int i = 0; i < spec.LeisurePlaces; i++)
            places.Add(new Place { Id = "leisure:" + N(i), Name = "Park " + i, Kind = PlaceKind.Leisure, Capacity = 64, Position = Next() });
        foreach (var shop in shops.Concat(rivals).OrderBy(s => s.BusinessId, StringComparer.Ordinal))
            places.Add(new Place { Id = shop.PlaceId, Name = shop.BusinessId, Kind = PlaceKind.Shop, Capacity = 16, Position = Next() });
        return places;
    }

    internal static PopulationFillCatalogue Catalogue(SyntheticSpec spec, IEnumerable<ShopSpec> shops, IEnumerable<ShopSpec> rivals)
    {
        var places = Places(spec, shops, rivals);
        return new PopulationFillCatalogue(places, places.Where(p => p.Kind == PlaceKind.Work)
            .Select(p => new CensusWorkplace { WorkPlaceId = p.Id, AreaSquareMetres = spec.WorkplaceSquareMetres }).ToList());
    }

    internal static CityState Build(SyntheticSpec spec, IReadOnlyList<ShopSpec> shops, IReadOnlyList<ShopSpec> rivals, int seed)
    {
        var donors = Enumerable.Range(0, 10).Select(n => new CitizenIdentity
        {
            Id = "c" + n, Name = "Resident " + n, Age = n == 9 ? 71 : n >= 7 ? 12 + n : 24 + n * 3,
            Persona = n == 9 ? Persona.Retiree : n >= 7 ? Persona.Student : n % 3 == 0 ? Persona.Foodie : n % 3 == 1 ? Persona.Commuter : Persona.Parent,
        }).ToArray();
        var state = Population.CreateFromHousing(donors, Places(spec, shops, rivals), "balance-harness", "0.45.0", seed, StartMinute);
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
