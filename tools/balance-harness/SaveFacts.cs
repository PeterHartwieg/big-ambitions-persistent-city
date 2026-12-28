using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;

namespace PersistentCity.BalanceHarness;

internal static class SaveFacts
{
    internal const int MinimumTravelSamples = 10;

    internal static List<ShopSpec> Shops(CityState state, List<string> notes)
    {
        var journal = new FoodChangeJournal(state.Food!, state.Economy);
        var shops = new List<ShopSpec>();
        foreach (var scope in state.Food!.Shops)
        {
            if (scope.AlternativeKind != FoodAlternativeKind.Player) continue;
            if (scope.Channel == FoodScopeChannel.Vehicle) { notes.Add(scope.BusinessId + " is a food vehicle and is left out."); continue; }
            var seen = journal.Find(scope.BusinessId);
            if (seen == null || seen.Supply.Length == 0 || seen.Hours.Length == 0)
            { notes.Add(scope.BusinessId + " is left out: the save holds no observed prices and hours for it."); continue; }
            int counters = Math.Max(0, seen.StaffedCounters);
            if (counters == 0)
                foreach (var change in seen.Changes) if (change.Kind == ShopChangeKind.StaffedCounters && change.Before > 0) counters = (int)change.Before;
            var shop = new ShopSpec { BusinessId = scope.BusinessId, PlaceId = scope.PlaceId, MealsPerHour = counters * BalanceCity.MealsPerCounterHour };
            foreach (var offer in seen.Supply)
            {
                shop.PricesCents[offer.ProductId] = checked((int)Math.Round((decimal)offer.PriceUnits / Money.UnitsPerCent, MidpointRounding.AwayFromZero));
                if (offer.Stock == 0) shop.DailyStock[offer.ProductId] = 0;
            }
            for (int i = 0; i < seen.Hours.Length; i += 2)
                if (seen.Hours[i] < seen.Hours[i + 1] && seen.Hours[i + 1] <= 1440)
                    shop.Hours.Add(new HoursSpec { Day = i / 128, From = seen.Hours[i], To = seen.Hours[i + 1] });
            notes.Add(shop.BusinessId + ": capacity assumed at " + BalanceCity.MealsPerCounterHour + " meals an hour for each of " + counters
                + (counters == 0 ? " staffed counters, so it sells nothing until MealsPerHour is set" : seen.StaffedCounters > 0 ? " staffed counters" : " counters staffed when it was last open") + "; in-stock products never run out.");
            shops.Add(shop);
        }
        return shops;
    }

    internal static TravelSpec Travel(CityState state, List<string> notes)
    {
        var walks = new List<double>(); var roads = new List<double>(); var speeds = new List<double>();
        foreach (var person in state.Citizens.Concat<CitizenState>(state.VisitorRoutines))
        {
            if (person.Journey == null) continue;
            foreach (var run in Runs(person.Journey))
            {
                double straight = Position.Distance(run[0].From, run[^1].To), length = run.Sum(l => Position.Distance(l.From, l.To));
                double moving = run.Where(l => Position.Distance(l.From, l.To) > 0).Sum(l => l.Minutes);
                if (straight < 20 || moving <= 0) continue;
                if (run[0].Mode == TravelMode.Walk) walks.Add(length / straight);
                else if (run[0].Mode == TravelMode.Car) { roads.Add(length / straight); speeds.Add(length / moving * state.TravelClockRate * 3.6); }
            }
        }
        var travel = new TravelSpec();
        if (walks.Count >= MinimumTravelSamples) travel.WalkDetour = Math.Max(1, Median(walks));
        if (roads.Count >= MinimumTravelSamples) { travel.RoadDetour = Math.Max(1, Median(roads)); travel.CarKilometresPerHour = Median(speeds); }
        notes.Add("Walking detour " + F(travel.WalkDetour) + (walks.Count >= MinimumTravelSamples ? " measured from " + walks.Count + " walks in the save." : " assumed: only " + walks.Count + " walks in the save."));
        notes.Add("Driving detour " + F(travel.RoadDetour) + " at " + F(travel.CarKilometresPerHour) + " km/h"
            + (roads.Count >= MinimumTravelSamples ? " measured from " + roads.Count + " drives in the save." : " assumed: only " + roads.Count + " drives in the save."));
        return travel;
    }

    private static IEnumerable<List<RouteLeg>> Runs(Route route)
    {
        var run = new List<RouteLeg>();
        foreach (var leg in route.Legs)
        {
            if (run.Count > 0 && run[0].Mode != leg.Mode) { yield return run; run = new List<RouteLeg>(); }
            run.Add(leg);
        }
        if (run.Count > 0) yield return run;
    }
    internal static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }
    private static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
