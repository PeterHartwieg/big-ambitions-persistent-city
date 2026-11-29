using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class CalendarHoldTests
{
    private static CalendarHoldFacts Facts(bool retime = false, bool rebuild = false, bool routes = true, double lag = 0,
        int due = 0, bool planning = false, double minute = 8 * 60, double waited = 150.9)
        => new CalendarHoldFacts(retime, rebuild, 37, routes, lag, due, planning, minute, waited);

    [Fact]
    public void AZeroLagFirstMorningHoldNamesTheResidentsStillStartingTheirPlans()
    {
        var facts = Facts(due: 412, planning: true);
        Assert.Equal(CalendarHoldReason.MinuteWork, CalendarHold.Classify(facts));
        Assert.Equal("Persistent City: calendar held 150 s while 412 residents start the 08:00 plans; routes are being planned. Ctrl+F8: details.",
            CalendarHold.Line(facts));
        Assert.DoesNotContain("catch up", CalendarHold.Line(facts));
        Assert.Contains("150.9 s", CalendarHold.Detail(facts));
        Assert.Contains("1 resident starts the 08:00 plans", CalendarHold.Line(Facts(due: 1)));
        Assert.Contains("9999+ residents", CalendarHold.Line(Facts(due: CalendarHold.MaximumCountedResidents)));
        Assert.Contains("resident routes are planned for 08:00", CalendarHold.Line(Facts(planning: true)));
        Assert.Contains("the 08:00 city events finish", CalendarHold.Line(Facts()));
    }

    [Fact]
    public void EveryHoldCauseHasItsOwnExplanation()
    {
        Assert.Contains("new game speed", CalendarHold.Line(Facts(retime: true, lag: 3)));
        Assert.Contains("rebuilt for the new game speed (37 done)", CalendarHold.Line(Facts(rebuild: true)));
        Assert.Contains("road network is prepared", CalendarHold.Line(Facts(routes: false)));
        Assert.Contains("catch up (0.7 game min behind)", CalendarHold.Line(Facts(lag: .7)));
        Assert.Equal(CalendarHoldReason.MinuteWork, CalendarHold.Classify(Facts(lag: .001)));
        Assert.Contains("Ctrl+F8: details.", CalendarHold.Line(Facts(routes: false)));
    }

    [Fact]
    public void ClockTextWrapsDaysAndRejectsInvalidMinutes()
    {
        Assert.Equal("08:00", CalendarHold.Clock(3 * 1440 + 480.9));
        Assert.Equal("23:59", CalendarHold.Clock(1439.5));
        Assert.Equal("--:--", CalendarHold.Clock(double.NaN));
        Assert.Contains("held 0 s", CalendarHold.Line(Facts(waited: double.NaN)));
    }

    private sealed class Walk : IRoutePlanner
    {
        public Route Plan(Place a, Place b, double at, TravelPreferences p)
            => new Route { Legs = new() { new RouteLeg { From = a.Position, To = b.Position, Mode = TravelMode.Walk, Minutes = 5 } } };
    }

    [Fact]
    public void DueResidentsCountsOnlyEventsThroughTheHeldMinute()
    {
        const double now = 1440 + 480;
        var ids = Enumerable.Range(0, 6).Select(i => new CitizenIdentity { Id = "r" + i, Name = "R" + i, Age = 30, AppearanceSeed = i + 1 }).ToList();
        var places = new List<Place> { new Place { Id = "work", Name = "Work", Kind = PlaceKind.Work, Capacity = 64, Position = new Position(100, 0, 0) } };
        for (int i = 0; i < 6; i++) places.Add(new Place { Id = "home" + i, Name = "Home", Kind = PlaceKind.Home, Capacity = 1, Position = new Position(i * 10, 0, 0) });
        var state = PersistentCity.Core.Population.Create(ids, places, "hold-count", "0.40.4", 3, now);
        for (int i = 0; i < 6; i++)
        {
            var c = state.Citizens[i];
            c.HomeId = c.PlaceId = "home" + i; c.DayPlaceId = "work"; c.MealOuting = null;
            c.Phase = CitizenPhase.AtPlace; c.NextEventMinute = i < 4 ? now : now + 30; c.ActivityUntilMinute = c.NextEventMinute;
        }
        var city = new CitySimulator(state, new Walk());
        int held = city.DueResidentsThrough(now);
        Assert.InRange(held, 1, 6);
        Assert.True(city.DueResidentsThrough(now + 60) >= held);
        Assert.Equal(Math.Min(held, 2), city.DueResidentsThrough(now, 2));
        Assert.Equal(0, city.DueResidentsThrough(now - 1440));
    }
}
