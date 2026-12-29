using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class MealsOnTheWayTests
{
    private sealed class Walk : ICommuteTimingPlanner, IFoodWalkingPace
    {
        public double WalkingMetresPerMinute => 6;
        public Route? Plan(Place a, Place b, double at, TravelPreferences p) => new() { Legs = new() { new RouteLeg {
            From = a.Position, To = b.Position, Mode = TravelMode.Walk, Minutes = Math.Max(.01, Position.Distance(a.Position, b.Position) / 6) } } };
    }

    private static CitySimulator City(int people)
    {
        var places = Enumerable.Range(0, people / 4).Select(i => new Place { Id = "home:" + i, Name = "Home", Kind = PlaceKind.Home, Capacity = 4,
            Position = new(-120, 0, i) }).ToList();
        places.Add(new Place { Id = "work", Name = "Work", Kind = PlaceKind.Work, Capacity = people, Position = new(120, 0, 20) });
        places.Add(new Place { Id = "park", Name = "Park", Kind = PlaceKind.Leisure, Capacity = people, Position = new(120, 0, 60) });
        places.Add(new Place { Id = "shop", Name = "Shop", Kind = PlaceKind.Shop, Capacity = people, Position = new(0, 0, 20) });
        var state = Population.Create(Enumerable.Range(0, people).Select(n => new CitizenIdentity { Id = "r" + n, Name = "R" + n, Age = 25 + n % 35,
            Persona = Persona.Commuter }).ToArray(), places, "on-the-way", "0.40.4", 77, 1440);
        state.Food = new FoodCommerceState { MealRhythmVersion = MealRhythm.PolicyVersion, RepresentationFactor = 1, ChoiceStartsDay = 1,
            Shops = new() { new FoodScope { PlaceId = "shop", BusinessId = "b", ProductId = FoodProducts.Croissant } } };
        var city = new CitySimulator(state, new Walk());
        city.AttachFoodMarket(new WeightedFoodChoiceTests.Market { Shops = new[] { new FoodBusiness { Id = "b", PlaceId = "shop", Name = "Shop", MealsPerHour = 600,
            Hours = Enumerable.Range(0, 7).Select(d => new OpeningWindow { Day = d, FromMinute = 0, ToMinute = 1440 }).ToList(),
            Offers = new() { new FoodOffer { ProductId = FoodProducts.Croissant, Price = Money.FromCents(300), Units = 100000 } } } } });
        return city;
    }

    [Fact]
    public void PeopleEatOnTheWayAndGoStraightOnToWorkOrHome()
    {
        var city = City(200);
        var trips = new Dictionary<string, (string From, MealKind Kind, double At)>();
        var legs = new List<(string Id, string From, string To, MealKind Kind)>();
        var late = new List<double>();
        city.ActivityObserved += (id, p, now) =>
        {
            if (p.Phase != CitizenPhase.Travelling)
            {
                if (p.Phase == CitizenPhase.AtPlace && p.Activity == Activity.Work && trips.TryGetValue(id + "|work", out var bound))
                { late.Add(now - bound.At); trips.Remove(id + "|work"); }
                return;
            }
            if (p.MealOuting is { Returning: false } outing && p.DestinationId == "shop" && outing.ResumeEvent == now)
                trips[id] = (p.PlaceId, city.State.Food!.Residents.Single(m => m.ResidentId == id).Kind, now);
            else if (p.PlaceId == "shop" && trips.Remove(id, out var trip))
            {
                legs.Add((id, trip.From, p.DestinationId, trip.Kind));
                if (p.DestinationActivity == Activity.Work) trips[id + "|work"] = ("shop", trip.Kind, p.CommutePreparation.WorkStartsAt);
            }
        };
        for (double t = city.State.Minute + 60; t <= 4 * 1440; t += 60)
        {
            while (!city.AdvanceTo(t, 64).CaughtUp) { }
            if (t % 180 == 0) Assert.Equal("", SaveCodec.Read(SaveCodec.Write(city.State)).Error);
        }
        Assert.Contains(legs, l => l.Kind == MealKind.Breakfast && l.From.StartsWith("home") && l.To == "work");
        Assert.Contains(legs, l => l.Kind == MealKind.Dinner && l.From == "park" && l.To.StartsWith("home"));
        Assert.DoesNotContain(legs, l => l.Kind == MealKind.Breakfast && l.From.StartsWith("home") && l.To.StartsWith("home"));
        Assert.Contains(legs, l => l.Kind == MealKind.Dinner && l.From.StartsWith("home") && l.To.StartsWith("home"));
        Assert.NotEmpty(late);
        Assert.All(late, l => Assert.True(l <= CitySimulator.OnwardWorkGraceMinutes + 5, l.ToString()));
    }

    [Theory]
    [InlineData(50, 0, 0)] [InlineData(-50, 0, 10)] [InlineData(0, 50, 6)]
    public void AShopOnTheRouteCountsAsCloserThanADetour(double x, double z, double expected)
        => Assert.Equal(expected, FoodCommerce.DetourMinutes(new Position(0, 0, 0), new Position((float)x, 0, (float)z), new Position(100, 0, 0), 10), 0);
}
