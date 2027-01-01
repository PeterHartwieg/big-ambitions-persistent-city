using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

internal sealed class FreshCity
{
    private const double BedsPerResident = 10.0 / 9;
    private static readonly IReadOnlyDictionary<string, string[]> RivalMenus = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["ba:businesstype_fastfoodrestaurant"] = new[] { "burger", "hotdog", "frenchfries", "sodacan" },
        ["ba:businesstype_coffeeshop"] = new[] { "cupofcoffee", "cupoftea", "croissant", "donut", "cupcake" },
    };
    private readonly string places;
    private readonly int residents;
    private readonly List<CitizenIdentity> people;
    private readonly PortalStation[] stations;
    private readonly string populationKey, overhaul, districts;
    internal IReadOnlyList<Place> Places { get; }
    internal List<ShopSpec> Rivals { get; }

    internal FreshCity(CityState save, int asked, List<string> notes)
    {
        residents = asked > 0 ? asked : CityBalance.CityResidentTotal;
        var owned = save.Food!.Shops.Where(s => s.AlternativeKind == FoodAlternativeKind.Player).Select(s => s.PlaceId).ToHashSet(StringComparer.Ordinal);
        stations = save.Places.Where(PortalPlaces.Is).Select(p => new PortalStation(p.Id, p.Position)).ToArray();
        var kept = save.Places.Where(p => !PortalPlaces.Is(p)).ToList();
        foreach (var place in kept.Where(p => owned.Contains(p.Id))) { place.BusinessType = ""; place.WeeklyHours = new List<OpeningWindow>(); }
        Enlarge(kept, asked > 0, notes);
        people = save.SourceIdentities; populationKey = save.PopulationKey; overhaul = save.RloVersion;
        places = JsonConvert.SerializeObject(kept); districts = JsonConvert.SerializeObject(save.Food.Districts);
        Places = kept;
        Rivals = kept.Where(p => p.Kind == PlaceKind.Shop && p.WeeklyHours.Count > 0 && RivalMenus.ContainsKey(p.BusinessType)).Select(p => new ShopSpec
        {
            BusinessId = "rival-" + p.Id, PlaceId = p.Id,
            PricesCents = new(RivalMenus[p.BusinessType].ToDictionary(BalanceEconomy.Item, BalanceEconomy.NormalCents), StringComparer.Ordinal),
            Hours = p.WeeklyHours.SelectMany(Windows).ToList(),
        }).ToList();
        notes.Add("Day 1 of a new city built from the save's buildings: " + Rivals.Count + " food rivals sell a standard menu at normal prices.");
    }

    private void Enlarge(List<Place> places, bool evenly, List<string> notes)
    {
        var homes = places.Where(p => p.Kind == PlaceKind.Home).ToList();
        long beds = homes.Sum(p => (long)p.Capacity), needed = (long)Math.Ceiling(residents * BedsPerResident);
        if (beds == 0 || beds >= needed) return;
        static string Area(Place place) => place.District[(place.District.LastIndexOf('_') + 1)..];
        bool measured = !evenly && homes.All(h => AreaSizes.ContainsKey(Area(h)));
        foreach (var area in homes.GroupBy(h => measured ? Area(h) : ""))
            Scale(area.ToList(), measured ? AreaSizes[area.Key].Beds : needed);
        if (!evenly) foreach (var area in places.Where(p => p.Kind == PlaceKind.Work && p.Capacity > 0 && AreaSizes.ContainsKey(Area(p))).GroupBy(Area))
            Scale(area.ToList(), area.Sum(p => (long)p.Capacity) + AreaSizes[area.Key].Commuters * 100 / PopulationCensusPolicy.WorkFillPercent);
        notes.Add("The save is from before homes and offices had room by storeys (" + beds + " beds). " + (measured ? "Beds and jobs were raised to the totals measured per area in the game" : "Homes were enlarged evenly")
            + ", but towers and houses in one area grew by the same factor.");
    }
    private static void Scale(List<Place> places, long total)
    {
        double factor = (double)total / places.Sum(p => (long)p.Capacity);
        foreach (var place in places) place.Capacity = (int)Math.Ceiling(place.Capacity * factor);
    }
    private static readonly IReadOnlyDictionary<string, (int Beds, int Commuters)> AreaSizes = new Dictionary<string, (int, int)>(StringComparer.Ordinal)
    {
        ["cedarheights"] = (12245, 375), ["uptown"] = (9829, 625), ["midtown"] = (6191, 1060), ["hellskitchen"] = (4478, 375), ["murrayhill"] = (3225, 690),
        ["garmentdistrict"] = (2220, 625), ["industrycity"] = (2165, 625), ["lowermanhattan"] = (1934, 625),
    };

    private static IEnumerable<HoursSpec> Windows(OpeningWindow window)
    {
        if (window.ToMinute > window.FromMinute) return new[] { new HoursSpec { Day = window.Day, From = window.FromMinute, To = window.ToMinute } };
        var late = new HoursSpec { Day = window.Day, From = window.FromMinute, To = 1440 };
        return window.ToMinute == 0 ? new[] { late } : new[] { late, new HoursSpec { Day = (window.Day + 1) % 7, From = 0, To = window.ToMinute } };
    }

    private List<Place> Equipped(IReadOnlyList<ShopSpec> shops, IReadOnlyList<GoodsSpec> goods)
    {
        var copy = JsonConvert.DeserializeObject<List<Place>>(places)!;
        SyntheticCity.Equip(copy, goods);
        foreach (var shop in shops)
        {
            var place = copy.First(p => p.Id == shop.PlaceId);
            place.BusinessType = shop.BusinessType;
            place.WeeklyHours = shop.Hours.Select(h => new OpeningWindow { Day = h.Day, FromMinute = h.From, ToMinute = h.To }).ToList();
        }
        return copy;
    }

    internal CityState State(int seed, IReadOnlyList<ShopSpec> shops, IReadOnlyList<GoodsSpec> goods)
    {
        var state = Population.CreateFromHousing(people, Equipped(shops, goods), populationKey, overhaul, seed, SyntheticCity.StartMinute, residents);
        PortalPlaces.Add(state, stations);
        state.Food = new FoodCommerceState
        {
            MealRhythmVersion = MealRhythm.PolicyVersion, HouseholdFinanceVersion = HouseholdFinance.PolicyVersion, RepresentationFactor = 1,
            Shops = shops.Select(s => new FoodScope { PlaceId = s.PlaceId, BusinessId = s.BusinessId, ProductId = s.PricesCents.Keys.First(), AdditionalProductIds = s.PricesCents.Keys.Skip(1).ToList() }).ToList(),
        };
        JsonConvert.PopulateObject("{\"Districts\":" + districts + "}", state.Food);
        state.Food.StartChoices((int)(state.Minute / 1440));
        return state;
    }

    internal PopulationFillCatalogue Fill(IReadOnlyList<ShopSpec> shops, IReadOnlyList<GoodsSpec> goods)
    {
        var all = Equipped(shops, goods);
        return new PopulationFillCatalogue(all, all.Where(p => p.Kind == PlaceKind.Work).Select(p => new CensusWorkplace { WorkPlaceId = p.Id, Jobs = p.Capacity }).ToList());
    }
}
