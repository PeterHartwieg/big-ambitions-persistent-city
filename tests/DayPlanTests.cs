using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class DayPlanTests
{
    private const int Seed = 7;
    private const string Id = "person";
    private static int Shift => (int)(StableRandom.Hash(Id + ":hours", Seed) % 31) - 15;
    private const double Monday = 1440;

    private sealed class Routes : IRoutePlanner
    {
        public bool Reachable = true;
        public double Minutes = 12;
        public double? ShopMinutes;
        public Route? Plan(Place from, Place to, double departureMinute, TravelPreferences preferences)
            => !Reachable && to.Kind != PlaceKind.Home ? null : new Route
            {
                Legs = new List<RouteLeg> { new() { From = from.Position, To = to.Position, Mode = TravelMode.Walk,
                    Minutes = to.Kind == PlaceKind.Shop ? ShopMinutes ?? Minutes : Minutes } }
            };
    }

    private static CityState City(Persona persona, double minute = Monday, bool work = false, bool shop = false, bool leisure = false)
    {
        var places = new List<Place> { new() { Id = "home", Name = "Home", District = "d", Kind = PlaceKind.Home, Capacity = 1, Position = new Position(0, 0, 0) } };
        if (work) places.Add(new Place { Id = "work", Name = "Work", District = "d", Kind = PlaceKind.Work, Capacity = 2, Position = new Position(100, 0, 0) });
        if (work) places.Add(new Place { Id = "work2", Name = "Work 2", District = "d", Kind = PlaceKind.Work, Capacity = 2, Position = new Position(150, 0, 0) });
        if (shop) places.Add(new Place { Id = "shop", Name = "Shop", District = "d", Kind = PlaceKind.Shop, Capacity = 1, Position = new Position(200, 0, 0) });
        if (leisure) places.Add(new Place { Id = "leisure", Name = "Leisure", District = "d", Kind = PlaceKind.Leisure, Capacity = 1, Position = new Position(300, 0, 0) });
        var city = Population.Create(new[] { new CitizenIdentity { Id = Id, Name = "Person", District = "d", Age = 30, Persona = persona } },
            places, "test-population", "0.40.4", Seed, minute);
        if (work) city.Citizens[0].DayPlaceId = "work";
        return city;
    }

    private static (int Index, PlanItem Item) Item(DayPlan plan, PlanItemKind kind)
    {
        for (int i = 0; i < plan.Items.Count; i++) if (plan.Items[i].Kind == kind) return (i, plan.Items[i]);
        throw new InvalidOperationException("No " + kind + " item.");
    }

    private static string Definitions(DayPlan plan) => plan.Day + "/" + plan.Seed + "/" + plan.Shift + "/" + plan.WorkplaceId + ":" + string.Join(";",
        plan.Items.Select(i => i.Kind + "," + i.Activity + "," + i.VenueId + "," + i.EarliestStart + "," + i.LatestStart + "," + i.EndsAt + "," + i.Priority + "," + i.Meal));

    private static Dictionary<string, Place> Index(CityState city) => city.Places.ToDictionary(p => p.Id, StringComparer.Ordinal);

    [Fact]
    public void ThePlanIsDrawnOnceAtTheDayBoundaryFromTheRoutineDrawsAndSaved()
    {
        var city = City(Persona.Foodie, work: true, shop: true);
        var engine = new CitySimulator(city, new Routes());
        engine.AdvanceTo(Monday + 600);
        var person = city.Citizens[0];
        var plan = person.Plan!;
        Assert.Equal(1, plan.Day);
        var (workAt, work) = Item(plan, PlanItemKind.Work);
        Assert.Equal(("work", Monday + 510 + Shift, Monday + 990 + Shift), (work.VenueId, work.EarliestStart, work.EndsAt));
        Assert.Equal(PlanItemState.Active, plan.StateOf(workAt));
        var need = Item(plan, PlanItemKind.Need).Item;
        Assert.Equal(("shop", Monday + 1050 + Shift), (need.VenueId, need.EarliestStart));
        var unplanned = CitySimulator.CloneForEvent(person); unplanned.Plan = null;
        var again = DayPlanner.Generate(unplanned, Seed, 1, city.Places, Index(city), meals: false);
        Assert.Equal(Definitions(again), Definitions(plan));
        var fresh = City(Persona.Foodie, work: true, shop: true).Citizens[0];
        Assert.Equal(work.EarliestStart, DailyRoutine.WorkOnDay(fresh, Seed, Monday + 1)!.Value.StartsAt);
        engine.AdvanceTo(Monday + 1100);
        engine.AdvanceTo(2 * Monday + 600);
        Assert.Equal(2, person.Plan!.Day);
        Assert.Equal(PlanItemState.Active, person.Plan.StateOf(Item(person.Plan, PlanItemKind.Work).Index));
    }

    [Fact]
    public void AReloadMidDayContinuesTheSavedPlanAndChangedInputsWaitForTomorrow()
    {
        var reference = City(Persona.Foodie, work: true, shop: true);
        var engine = new CitySimulator(reference, new Routes());
        engine.AdvanceTo(Monday + 700);
        string saved = SaveCodec.Write(reference);
        var read = SaveWire.Read(saved);
        Assert.Equal(SaveReadStatus.Loaded, read.Status);
        Assert.True(read.State!.Citizens[0].Plan!.SameAs(reference.Citizens[0].Plan!));
        var resumed = new CitySimulator(read.State, new Routes());
        engine.AdvanceTo(3 * Monday);
        resumed.AdvanceTo(3 * Monday);
        Assert.Equal(SaveCodec.Write(engine.State), SaveCodec.Write(resumed.State));

        var changed = SaveWire.Read(saved).State!;
        var workplace = changed.Places.Single(p => p.Id == "work");
        workplace.OpenMinute = 700; workplace.CloseMinute = 1300;
        var today = Definitions(changed.Citizens[0].Plan!);
        var city = new CitySimulator(changed, new Routes());
        city.AdvanceTo(Monday + 1439);
        var person = changed.Citizens[0];
        Assert.Equal(today, Definitions(person.Plan!));
        Assert.Contains(person.RecentVisits, v => v.Activity == Activity.Work && v.AtMinute < Monday + 700);
        city.AdvanceTo(2 * Monday + 800);
        var tomorrow = Item(person.Plan!, PlanItemKind.Work).Item;
        Assert.Equal(2 * Monday + 510 + Shift, tomorrow.EarliestStart);
        Assert.Equal((3 * Monday + 700, 3 * Monday + 1180), (person.Plan!.NextWork!.EarliestStart, person.Plan.NextWork.EndsAt));
    }

    [Fact]
    public void ALateArrivalShortensTheItemAndAnArrivalAfterTheDeadlineIsMissedLate()
    {
        var city = City(Persona.Foodie, work: true, shop: true);
        var routes = new Routes { Minutes = 90, ShopMinutes = 60 };
        var engine = new CitySimulator(city, routes);
        engine.AdvanceTo(Monday + 1440 - 1);
        var person = city.Citizens[0];
        var plan = person.Plan!;
        var (workAt, work) = Item(plan, PlanItemKind.Work);
        Assert.Equal(PlanItemState.Done, plan.StateOf(workAt));
        var arrival = person.RecentVisits.Single(v => v.Activity == Activity.Work);
        Assert.Equal(work.EarliestStart + 90, arrival.AtMinute);
        var (needAt, _) = Item(plan, PlanItemKind.Need);
        Assert.Equal((PlanItemState.Missed, PlanMissCause.Late), (plan.StateOf(needAt), plan.CauseOf(needAt)));
        engine.AdvanceTo(2 * Monday + 1000);
        Assert.Equal(2 * Monday + 510 + Shift, Item(person.Plan!, PlanItemKind.Work).Item.EarliestStart);
    }

    [Fact]
    public void AClosedVenueIsMissedClosedAndAnUnreachableOneMissedNoRoute()
    {
        var closed = City(Persona.Foodie, shop: true);
        var shop = closed.Places.Single(p => p.Id == "shop"); shop.OpenMinute = 0; shop.CloseMinute = 0;
        new CitySimulator(closed, new Routes()).AdvanceTo(2 * Monday - 1);
        var plan = closed.Citizens[0].Plan!;
        var (at, _) = Item(plan, PlanItemKind.Need);
        Assert.Equal((PlanItemState.Missed, PlanMissCause.Closed), (plan.StateOf(at), plan.CauseOf(at)));
        Assert.Equal(1, closed.Citizens[0].MissedActivities);

        var unreachable = City(Persona.Foodie, shop: true);
        new CitySimulator(unreachable, new Routes { Reachable = false }).AdvanceTo(2 * Monday - 1);
        plan = unreachable.Citizens[0].Plan!;
        (at, _) = Item(plan, PlanItemKind.Need);
        Assert.Equal((PlanItemState.Missed, PlanMissCause.NoRoute), (plan.StateOf(at), plan.CauseOf(at)));
        Assert.Equal("home", unreachable.Citizens[0].PlaceId);
    }

    [Fact]
    public void AnAttendedItemIsDoneAndAMissedOneIsNotRetriedAfterReload()
    {
        var city = City(Persona.Foodie, shop: true);
        var shop = city.Places.Single(p => p.Id == "shop"); shop.OpenMinute = 0; shop.CloseMinute = 0;
        var engine = new CitySimulator(city, new Routes());
        engine.AdvanceTo(Monday + 1050 + Shift + 10);
        var reloaded = SaveWire.Read(SaveCodec.Write(city)).State!;
        reloaded.Places.Single(p => p.Id == "shop").CloseMinute = 1440;
        new CitySimulator(reloaded, new Routes()).AdvanceTo(2 * Monday - 1);
        var plan = reloaded.Citizens[0].Plan!;
        var (at, _) = Item(plan, PlanItemKind.Need);
        Assert.Equal(PlanItemState.Missed, plan.StateOf(at));
        Assert.DoesNotContain(reloaded.Citizens[0].RecentVisits, v => v.Activity == Activity.Shop);

        var open = City(Persona.Foodie, shop: true);
        new CitySimulator(open, new Routes()).AdvanceTo(2 * Monday - 1);
        plan = open.Citizens[0].Plan!;
        Assert.Equal(PlanItemState.Done, plan.StateOf(Item(plan, PlanItemKind.Need).Index));
    }

    private static CityState Town()
    {
        var places = new List<Place>();
        for (int i = 0; i < 6; i++) places.Add(new Place { Id = "home" + i, Name = "P", District = "d", Kind = PlaceKind.Home, Capacity = 8, Position = new Position(i * 40, 0, 0) });
        places.Add(new Place { Id = "office", Name = "P", District = "d", Kind = PlaceKind.Work, Capacity = 30, Position = new Position(500, 0, 0), OpenMinute = 600, CloseMinute = 1260 });
        places.Add(new Place { Id = "factory", Name = "P", District = "d", Kind = PlaceKind.Work, Capacity = 30, Position = new Position(0, 500, 0) });
        places.Add(new Place { Id = "school", Name = "P", District = "d", Kind = PlaceKind.Study, Capacity = 30, Position = new Position(250, 250, 0) });
        for (int i = 0; i < 3; i++) places.Add(new Place { Id = "shop" + i, Name = "P", District = "d", Kind = PlaceKind.Shop, Capacity = 10, Position = new Position(100 * i, 300, 0), OpenMinute = 480, CloseMinute = 1140 });
        for (int i = 0; i < 3; i++) places.Add(new Place { Id = "fun" + i, Name = "P", District = "d", Kind = PlaceKind.Leisure, Capacity = 10, Position = new Position(300, 100 * i, 0), OpenMinute = 900, CloseMinute = 1380 });
        var people = Enumerable.Range(0, 40).Select(i => new CitizenIdentity { Id = "p" + i, Name = "P" + i, District = "d", Age = i % 8 == 4 ? 70 : 30, Persona = (Persona)(i % 8) });
        return Population.Create(people, places, "town", "0.40.4", Seed, Monday);
    }

    [Fact]
    public void TwoCadencesReplayTheSamePlansAndStatesExactly()
    {
        var a = new CitySimulator(Town(), new Routes { Minutes = 17 });
        var b = new CitySimulator(Town(), new Routes { Minutes = 17 });
        for (int day = 1; day <= 4; day++)
        {
            double target = Monday * (day + 1);
            a.AdvanceTo(target);
            while (!b.IsCaughtUpTo(target)) b.AdvanceFrameSlice(target, 1);
            Assert.Equal(SaveCodec.Write(a.State), SaveCodec.Write(b.State));
        }
        var plans = a.State.Citizens.Select(c => c.Plan).Where(p => p != null).ToList();
        Assert.Contains(plans, p => p!.Items.Any(i => i.Kind == PlanItemKind.Work && i.VenueId == "office" && i.EarliestStart % 1440 >= 600));
        Assert.Contains(plans, p => Enumerable.Range(0, p!.Items.Count).Any(i => p.StateOf(i) == PlanItemState.Done));
    }

    [Theory]
    [InlineData(Persona.Commuter, 600)]
    [InlineData(Persona.Parent, 600)]
    [InlineData(Persona.NightOwl, 720)]
    public void AShiftFitsInsideTheWorkplaceHoursWithoutShortening(Persona persona, int expected)
    {
        var city = City(persona, work: true);
        var person = city.Citizens[0];
        var index = Index(city);
        var template = DailyRoutine.WorkOnDay(person, Seed, Monday)!.Value;
        Assert.Equal(480, template.EndsAt - template.StartsAt);
        Assert.Equal(template.StartsAt, DailyRoutine.WorkOnDay(person, Seed, Monday, index)!.Value.StartsAt);
        var work = city.Places.Single(p => p.Id == "work");
        work.OpenMinute = 600; work.CloseMinute = 1200;
        var fitted = DailyRoutine.WorkOnDay(person, Seed, Monday, index)!.Value;
        Assert.Equal((Monday + expected, Monday + expected + 480), (fitted.StartsAt, fitted.EndsAt));
        work.CloseMinute = 1000;
        Assert.Equal(template.StartsAt, DailyRoutine.WorkOnDay(person, Seed, Monday, index)!.Value.StartsAt);
    }

    [Fact]
    public void AJobChangeReplansTodaysWorkItemAndKeepsEveryOtherState()
    {
        var city = City(Persona.Foodie, work: true, shop: true);
        var person = city.Citizens[0];
        var index = Index(city);
        person.Plan = DayPlanner.Generate(person, Seed, 1, city.Places, index, meals: false);
        var (needAt, _) = Item(person.Plan, PlanItemKind.Need);
        person.Plan.Restore(needAt, PlanItemState.Missed, PlanMissCause.Closed);
        person.DayPlaceId = "work2";
        DayPlanExecutor.Ensure(person, Seed, Monday + 300, city.Places, index, meals: false);
        var plan = person.Plan!;
        var works = Enumerable.Range(0, plan.Items.Count).Where(i => plan.Items[i].Kind == PlanItemKind.Work).ToList();
        Assert.Equal(2, works.Count);
        Assert.Equal(PlanItemState.Cancelled, plan.StateOf(works.Single(i => plan.Items[i].VenueId == "work")));
        Assert.Equal(PlanItemState.Pending, plan.StateOf(works.Single(i => plan.Items[i].VenueId == "work2")));
        Assert.Equal("work2", plan.WorkplaceId);
        Assert.Equal("work2", DailyRoutine.WorkOnDay(person, Seed, Monday + 300, index)!.Value.PlaceId);
        Assert.Equal((PlanItemState.Missed, PlanMissCause.Closed), (plan.StateOf(Item(plan, PlanItemKind.Need).Index), plan.CauseOf(Item(plan, PlanItemKind.Need).Index)));
        person.DayPlaceId = "";
        DayPlanExecutor.Ensure(person, Seed, Monday + 301, city.Places, index, meals: false);
        Assert.Null(DailyRoutine.WorkOnDay(person, Seed, Monday + 301, index));
    }

    [Fact]
    public void MealWindowsAreDrawnIntoThePlanAndReadBackUnchanged()
    {
        var city = City(Persona.Commuter, work: true);
        var person = city.Citizens[0];
        var expected = new[] { MealKind.Breakfast, MealKind.Lunch, MealKind.Dinner }
            .Select(k => (MealRhythm.DesiredAt(person, Seed, 1, k), MealRhythm.ExpiresAt(person, Seed, 1, k))).ToArray();
        person.Plan = DayPlanner.Generate(person, Seed, 1, city.Places, Index(city), meals: true);
        var meals = person.Plan.Items.Where(i => i.Kind == PlanItemKind.Meal).ToList();
        Assert.Equal(new[] { MealKind.Breakfast, MealKind.Lunch, MealKind.Dinner }, meals.Select(m => m.Meal).OrderBy(m => m));
        Assert.Equal(expected, new[] { MealKind.Breakfast, MealKind.Lunch, MealKind.Dinner }
            .Select(k => (MealRhythm.DesiredAt(person, Seed, 1, k), MealRhythm.ExpiresAt(person, Seed, 1, k))).ToArray());
        Assert.All(meals, m => Assert.Equal("", m.VenueId));
    }

    [Fact]
    public void PlansRoundTripOnTheWireAndBrokenPlansAreRefused()
    {
        var town = new CitySimulator(Town(), new Routes { Minutes = 17 });
        town.AdvanceTo(Monday + 1000);
        string payload = SaveCodec.Write(town.State);
        var read = SaveWire.Read(payload);
        Assert.Equal(SaveReadStatus.Loaded, read.Status);
        for (int i = 0; i < town.State.Citizens.Count; i++)
            Assert.True(read.State!.Citizens[i].Plan!.SameAs(town.State.Citizens[i].Plan!), town.State.Citizens[i].Identity.Id);
        Assert.Equal(payload, SaveCodec.Write(read.State!));

        string Edit(Func<string, string> change)
        {
            var root = JObject.Parse(payload);
            var citizen = root["Citizens"]![0]!;
            citizen["Plan"] = change((string)citizen["Plan"]!);
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }
        string plan = (string)JObject.Parse(payload)["Citizens"]![0]!["Plan"]!;
        var parts = plan.Split('|');
        var item = parts[6].Split(';')[0];
        string missedWithoutCause = item.Substring(0, 4) + "40" + item.Substring(6);
        Assert.Equal(SaveReadStatus.Invalid, SaveWire.Read(Edit(p => p.Replace(item, missedWithoutCause))).Status);
        Assert.Equal(SaveReadStatus.Invalid, SaveWire.Read(Edit(p => "1|5|" + string.Join("|", parts.Skip(2)))).Status);
        var fields = item.Split(',');
        Assert.Equal(SaveReadStatus.Invalid, SaveWire.Read(Edit(p => p.Replace(item, fields[0] + "," + fields[1] + "," + fields[2] + ".0," + fields[3]))).Status);
        Assert.Equal(SaveReadStatus.Invalid, SaveWire.Read(Edit(p => p.Replace(item, item + "," + fields[3]))).Status);
        Assert.Equal(SaveReadStatus.Invalid, SaveWire.Read(Edit(p => p + ";")).Status);
    }


    [Theory]
    [InlineData(Persona.Commuter, 120, 600, 120)]
    [InlineData(Persona.Commuter, 1320, 600, 120)]
    [InlineData(Persona.NightOwl, 1320, 600, 120)]
    [InlineData(Persona.NightOwl, 1080, 120, 1080)]
    [InlineData(Persona.Commuter, 1080, 120, 1080)]
    [InlineData(Persona.Parent, 0, 480, 0)]
    [InlineData(Persona.Commuter, 240, 720, 240)]
    public void AFittedShiftStartsOnItsOwnCalendarDay(Persona persona, int open, int close, int expected)
    {
        var city = City(persona, work: true);
        var work = city.Places.Single(p => p.Id == "work"); work.OpenMinute = open; work.CloseMinute = close;
        var index = Index(city);
        for (int day = 1; day <= 4; day++)
        {
            var shift = DailyRoutine.WorkOnDay(city.Citizens[0], Seed, day * 1440.0, index)!.Value;
            Assert.Equal((day * 1440.0 + expected, day * 1440.0 + expected + 480), (shift.StartsAt, shift.EndsAt));
        }
    }

    [Fact]
    public void HoursChangedDuringAnOvernightShiftDoNotExtendItsSavedEnd()
    {
        var reference = City(Persona.Commuter, work: true);
        var work = reference.Places.Single(p => p.Id == "work"); work.OpenMinute = 1320; work.CloseMinute = 360;
        var engine = new CitySimulator(reference, new Routes());
        engine.AdvanceTo(Monday + 1410);
        Assert.Equal((CitizenPhase.AtPlace, Activity.Work, 2 * Monday + 360), (reference.Citizens[0].Phase, reference.Citizens[0].Activity, reference.Citizens[0].ActivityUntilMinute));
        var read = SaveWire.Read(SaveCodec.Write(reference)).State!;
        foreach (var city in new[] { reference, read })
        {
            var place = city.Places.Single(p => p.Id == "work"); place.OpenMinute = 1380; place.CloseMinute = 420;
        }
        var resumed = new CitySimulator(read, new Routes());
        engine.AdvanceTo(2 * Monday + 400); resumed.AdvanceTo(2 * Monday + 400);
        Assert.Equal(SaveCodec.Write(reference), SaveCodec.Write(read));
        foreach (var person in new[] { reference.Citizens[0], read.Citizens[0] })
        {
            Assert.Equal((CitizenPhase.AtPlace, "home"), (person.Phase, person.PlaceId));
            Assert.Contains(person.RecentVisits, v => v.Activity == Activity.Home && v.AtMinute == 2 * Monday + 360 + 12);
            Assert.Equal(2, person.Plan!.Day);
            Assert.Equal(2 * Monday + 1320, Item(person.Plan, PlanItemKind.Work).Item.EarliestStart);
        }
    }

    [Theory]
    [InlineData(1080, 120, 2940)]
    [InlineData(120, 600, 3060)]
    public void ShiftsAcrossMidnightOrBeforeTheBoundaryAreAttendedPaidAndSurviveReload(int open, int close, double reloadAt)
    {
        CitySimulator Build()
        {
            var city = AttendanceWageTests.Fresh(42, count: 3);
            var work = city.State.Places.Single(p => p.Id == "work"); work.OpenMinute = open; work.CloseMinute = close;
            return city;
        }
        var reference = Build();
        AttendanceWageTests.Advance(reference, reloadAt);
        Assert.Contains(reference.State.Citizens, p => p.Activity == Activity.Work && p.Phase == CitizenPhase.AtPlace);
        var reloaded = new CitySimulator(SaveWire.Read(SaveCodec.Write(reference.State)).State!, new AttendanceWageTests.Routes());
        reloaded.AttachFoodMarket(new AttendanceWageTests.Market());
        AttendanceWageTests.Advance(reference, 3 * Monday + 700); AttendanceWageTests.Advance(reloaded, 3 * Monday + 700);
        Assert.Equal(SaveCodec.Write(reference.State), SaveCodec.Write(reloaded.State));
        var budgets = reference.State.Food!.Residents.ToDictionary(r => r.ResidentId, r => r.Budget!);
        foreach (var person in reference.State.Citizens)
        {
            for (int day = 1; day <= 2; day++)
                Assert.Single(person.RecentVisits, v => v.Activity == Activity.Work && v.AtMinute >= day * 1440.0 + open && v.AtMinute <= day * 1440.0 + open + 2);
            Assert.Equal(0, EmploymentWages.RecentMisses(person.Accrual, 3));
            Assert.True(budgets[person.Identity.Id].Ledger.EmploymentIncome.Units > 0);
            var plan = person.Plan!;
            if (plan.Day == 2) Assert.Equal(PlanItemState.Done, plan.StateOf(Item(plan, PlanItemKind.Work).Index));
        }
    }

    [Fact]
    public void AShiftAtTheDayBoundaryIsSavedBeforeItBeginsAndNotRepeatedAfterReloadWithNewHours()
    {
        var city = City(Persona.Commuter, work: true);
        var work = city.Places.Single(p => p.Id == "work"); work.OpenMinute = 240; work.CloseMinute = 720;
        var engine = new CitySimulator(city, new Routes());
        engine.AdvanceTo(Monday + 180);
        var saved = city.Citizens[0].Plan!;
        Assert.Equal(0, saved.Day);
        Assert.Equal(Monday + 240, saved.NextWork!.EarliestStart);
        var read = SaveWire.Read(SaveCodec.Write(city)).State!;
        var place = read.Places.Single(p => p.Id == "work"); place.OpenMinute = 480; place.CloseMinute = 960;
        var resumed = new CitySimulator(read, new Routes());
        resumed.AdvanceTo(2 * Monday - 1);
        var person = read.Citizens[0];
        var visits = person.RecentVisits.Where(v => v.Activity == Activity.Work && v.AtMinute >= Monday && v.AtMinute < 2 * Monday).ToList();
        Assert.Single(visits);
        Assert.Equal(Monday + 480 + 12, visits[0].AtMinute);
        var (at, item) = Item(person.Plan!, PlanItemKind.Work);
        Assert.Equal((Monday + 240, PlanItemState.Done), (item.EarliestStart, person.Plan!.StateOf(at)));
        Assert.Equal(2 * Monday + 480, person.Plan.NextWork!.EarliestStart);
    }

    [Fact]
    public void AnOptionalItemThatWouldOverlapAFittedShiftIsLeftOut()
    {
        var city = City(Persona.Foodie, work: true, shop: true);
        var work = city.Places.Single(p => p.Id == "work"); work.OpenMinute = 720; work.CloseMinute = 1230;
        var index = Index(city);
        var plan = DayPlanner.Generate(city.Citizens[0], Seed, 1, city.Places, index, meals: false);
        var shift = Item(plan, PlanItemKind.Work).Item;
        Assert.Equal(Monday + 720, shift.EarliestStart);
        Assert.DoesNotContain(plan.Items, i => i.Kind == PlanItemKind.Need);
        Assert.All(plan.Items.Where(i => i.Priority == PlanPriority.Optional),
            i => Assert.True(i.EndsAt <= shift.EarliestStart - DayPlanner.WorkTravelAllowance || i.EarliestStart >= shift.EndsAt));
        Assert.Equal(Activity.Work, DailyRoutine.At(city.Citizens[0], Seed, Monday + 1050 + Shift + 1, index).Activity);
        new CitySimulator(city, new Routes()).AdvanceTo(2 * Monday - 1);
        var person = city.Citizens[0];
        Assert.Equal(Monday + 720 + 12, person.RecentVisits.Single(v => v.Activity == Activity.Work).AtMinute);
        Assert.DoesNotContain(person.RecentVisits, v => v.Activity == Activity.Shop && v.AtMinute < 2 * Monday);
    }

    [Fact]
    public void AWorkRouteThatNeverOpensIsMissedNoRoute()
    {
        var city = City(Persona.Commuter, work: true);
        new CitySimulator(city, new Routes { Reachable = false }).AdvanceTo(2 * Monday - 1);
        var plan = city.Citizens[0].Plan!;
        var (at, _) = Item(plan, PlanItemKind.Work);
        Assert.Equal((PlanItemState.Missed, PlanMissCause.NoRoute), (plan.StateOf(at), plan.CauseOf(at)));
    }

    [Fact]
    public void AJobChangeAfterMidnightAddsNoEndedShift()
    {
        var city = City(Persona.Commuter, work: true);
        var person = city.Citizens[0];
        var index = Index(city);
        person.Plan = DayPlanner.Generate(person, Seed, 1, city.Places, index, meals: false);
        person.DayPlaceId = "work2";
        DayPlanExecutor.Ensure(person, Seed, 2 * Monday + 60, city.Places, index, meals: false);
        var plan = person.Plan!;
        Assert.Equal(1, plan.Day);
        Assert.DoesNotContain(plan.Items, i => i.Kind == PlanItemKind.Work && i.VenueId == "work2");
        Assert.Equal("work2", plan.NextWork!.VenueId);
        Assert.Equal(2 * Monday + 510 + Shift, DailyRoutine.WorkOnDay(person, Seed, 2 * Monday + 60, index)!.Value.StartsAt);
    }

    [Fact]
    public void MealItemsFollowTheFoodRecordAndContinueAcrossReload()
    {
        var reference = AttendanceWageTests.Fresh(42, count: 6);
        AttendanceWageTests.Advance(reference, Monday + 700);
        var reloaded = new CitySimulator(SaveWire.Read(SaveCodec.Write(reference.State)).State!, new AttendanceWageTests.Routes());
        reloaded.AttachFoodMarket(new AttendanceWageTests.Market());
        AttendanceWageTests.Advance(reference, 2 * Monday - 1); AttendanceWageTests.Advance(reloaded, 2 * Monday - 1);
        Assert.Equal(SaveCodec.Write(reference.State), SaveCodec.Write(reloaded.State));
        foreach (var person in reference.State.Citizens)
        {
            var plan = person.Plan!;
            var record = reference.State.Food!.Residents.Single(r => r.ResidentId == person.Identity.Id);
            for (int i = 0; i < plan.Items.Count; i++)
            {
                if (plan.Items[i].Kind != PlanItemKind.Meal) continue;
                Assert.True(DayPlan.Terminal(plan.StateOf(i)), person.Identity.Id + " " + plan.Items[i].Meal + " " + plan.StateOf(i));
                var outcome = record.Today?.Day == plan.Day ? record.Today.Find(plan.Items[i].Meal) : null;
                if (outcome?.Status == MealOutcomeStatus.ChoseAlternative) Assert.Equal(PlanItemState.Cancelled, plan.StateOf(i));
                if (outcome?.Status == MealOutcomeStatus.Bought) Assert.Equal(PlanItemState.Done, plan.StateOf(i));
                if (outcome?.Status == MealOutcomeStatus.Skipped) Assert.Equal(PlanItemState.Missed, plan.StateOf(i));
            }
        }
    }

    [Fact]
    public void ARetriedMealReplacesAnEarlierDeclineAcrossReload()
    {
        var city = AttendanceWageTests.Fresh(42);
        AttendanceWageTests.Advance(city, Monday + 700);
        var person = city.State.Citizens[0];
        Assert.Equal(1, person.Plan!.Day);
        var record = new ResidentMeal { ResidentId = person.Identity.Id, Day = 1, Kind = MealKind.Lunch, Status = MealStatus.Pending,
            Today = new ResidentFoodToday { Day = 1 } };
        record.Today.Meals.Add(new MealOutcomeRecord { Kind = MealKind.Lunch, Status = MealOutcomeStatus.ChoseAlternative });
        PlanItemState Lunch(CitizenState p) { var plan = p.Plan!; return plan.StateOf(Enumerable.Range(0, plan.Items.Count).Single(i => plan.Items[i].Meal == MealKind.Lunch)); }
        DayPlanExecutor.SyncMeals(person, record);
        Assert.Equal(PlanItemState.Cancelled, Lunch(person));
        var read = SaveWire.Read(SaveCodec.Write(city.State)).State!;
        var reloaded = read.Citizens[0];
        Assert.Equal(PlanItemState.Cancelled, Lunch(reloaded));
        record.Status = MealStatus.Travelling; DayPlanExecutor.SyncMeals(reloaded, record);
        Assert.Equal(PlanItemState.Travelling, Lunch(reloaded));
        record.Status = MealStatus.Paid; record.Today.Meals[0].Status = MealOutcomeStatus.Bought; DayPlanExecutor.SyncMeals(reloaded, record);
        Assert.Equal(PlanItemState.Done, Lunch(reloaded));
        record.Today.Meals[0].Status = MealOutcomeStatus.Skipped; DayPlanExecutor.SyncMeals(reloaded, record);
        Assert.Equal(PlanItemState.Missed, Lunch(reloaded));
        record.Today.Meals[0].Status = MealOutcomeStatus.Bought; DayPlanExecutor.SyncMeals(reloaded, record);
        Assert.Equal(PlanItemState.Done, Lunch(reloaded));
    }

    [Fact]
    public void MealStatesMatchTheFoodRecordsAtEveryFrameBoundary()
    {
        var (state, market) = PersistentCity.EconomyInterventions.EconomyFixture.Build(3, 24);
        var city = PersistentCity.EconomyInterventions.EconomyFixture.Attach(state, market, new PersistentCity.EconomyInterventions.EconomyRoutes(market), fresh: true);
        int checkedStates = 0, inProgress = 0;
        long start = (long)state.Minute;
        market.Enter(start); Assert.True(city.BeginAccountingObservations(start));
        for (long epoch = start + 1; epoch <= (long)(2 * Monday + 1200); epoch++)
        {
            double ending = AccountingClock.PreviousEpochTarget(epoch);
            while (!city.IsCaughtUpTo(ending)) { city.AdvanceFrameSlice(ending, 2); Check(); }
            market.Enter(epoch); Assert.True(city.BeginAccountingObservations(epoch));
        }
        Assert.True(checkedStates > 1000 && inProgress > 50, checkedStates + " checked, " + inProgress + " in progress");

        void Check()
        {
            foreach (var record in state.Food!.Residents)
            {
                var person = city.FindCitizen(record.HostId);
                if (person?.Plan == null) continue;
                var copy = CitySimulator.CloneForEvent(person);
                DayPlanExecutor.SyncMeals(copy, record);
                Assert.True(copy.Plan!.SameAs(person.Plan), person.Identity.Id + " at " + state.Minute);
                checkedStates++;
                if (record.Status == MealStatus.Travelling || record.Status == MealStatus.Serving) inProgress++;
            }
        }
    }

    [Fact]
    public void MealStatesMapEveryFoodOutcome()
    {
        var city = City(Persona.Commuter, work: true);
        var person = city.Citizens[0];
        person.Plan = DayPlanner.Generate(person, Seed, 1, city.Places, Index(city), meals: true);
        var record = new ResidentMeal { ResidentId = Id, Day = 1, Kind = MealKind.Dinner, Status = MealStatus.Travelling,
            Today = new ResidentFoodToday { Day = 1 } };
        record.Today.Meals.Add(new MealOutcomeRecord { Kind = MealKind.Breakfast, Status = MealOutcomeStatus.Bought });
        record.Today.Meals.Add(new MealOutcomeRecord { Kind = MealKind.Lunch, Status = MealOutcomeStatus.Skipped, Reason = MealReasonCode.ShopClosed });
        DayPlanExecutor.SyncMeals(person, record);
        PlanItemState State(MealKind kind, out PlanMissCause cause)
        {
            var plan = person.Plan!;
            int i = Enumerable.Range(0, plan.Items.Count).Single(x => plan.Items[x].Meal == kind);
            cause = plan.CauseOf(i); return plan.StateOf(i);
        }
        Assert.Equal(PlanItemState.Done, State(MealKind.Breakfast, out _));
        Assert.Equal((PlanItemState.Missed, PlanMissCause.Closed), (State(MealKind.Lunch, out var lunch), lunch));
        Assert.Equal(PlanItemState.Travelling, State(MealKind.Dinner, out _));
        record.Status = MealStatus.Serving; DayPlanExecutor.SyncMeals(person, record);
        Assert.Equal(PlanItemState.Active, State(MealKind.Dinner, out _));
        record.Today.Meals.Add(new MealOutcomeRecord { Kind = MealKind.Dinner, Status = MealOutcomeStatus.ChoseAlternative });
        record.Day = 2; record.Kind = MealKind.Breakfast; record.Status = MealStatus.Pending;
        DayPlanExecutor.SyncMeals(person, record);
        Assert.Equal(PlanItemState.Cancelled, State(MealKind.Dinner, out _));
    }

    [Fact]
    public void TheWageWindowFollowsThePlanWhenHoursChangeBeforeTheDayIsDrawn()
    {
        CitySimulator Build()
        {
            var city = AttendanceWageTests.Fresh(42, count: 3);
            var work = city.State.Places.Single(p => p.Id == "work"); work.OpenMinute = 600; work.CloseMinute = 1200;
            return city;
        }
        var reference = Build();
        AttendanceWageTests.Advance(reference, Monday + 300);
        var reloaded = new CitySimulator(SaveWire.Read(SaveCodec.Write(reference.State)).State!, new AttendanceWageTests.Routes());
        reloaded.AttachFoodMarket(new AttendanceWageTests.Market());
        AttendanceWageTests.Advance(reference, Monday + 1300); AttendanceWageTests.Advance(reloaded, Monday + 1300);
        foreach (var city in new[] { reference, reloaded })
        {
            var work = city.State.Places.Single(p => p.Id == "work"); work.OpenMinute = 540; work.CloseMinute = 1260;
            Assert.All(city.State.Citizens, p => Assert.Equal(2 * Monday + 600, p.Plan!.NextWork!.EarliestStart));
        }
        AttendanceWageTests.Advance(reference, 4 * Monday); AttendanceWageTests.Advance(reloaded, 4 * Monday);
        Assert.Equal(SaveCodec.Write(reference.State), SaveCodec.Write(reloaded.State));
        var budgets = reference.State.Food!.Residents.ToDictionary(r => r.ResidentId, r => r.Budget!);
        foreach (var person in reference.State.Citizens)
        {
            Assert.Equal(0, EmploymentWages.RecentMisses(person.Accrual, 3));
            Assert.InRange(person.Accrual.AttendedMinutes, 470, 480);
            var work = person.RecentVisits.Where(v => v.Activity == Activity.Work).ToDictionary(v => (int)(v.AtMinute / 1440), v => v.AtMinute % 1440);
            Assert.InRange(work[1], 600, 602); Assert.InRange(work[2], 600, 602); Assert.InRange(work[3], 540, 542);
            Assert.True(budgets[person.Identity.Id].Ledger.EmploymentIncome.Units > 0);
        }
    }

    private static string WithoutPlans(string payload) => System.Text.RegularExpressions.Regex.Replace(payload, "\"(Plan|Needs)\":(null|\"[^\"]*\"),", "");

    [Fact]
    public void WithoutThePlanFieldsTheWriterGoldensAreTheBytesFromBeforeDayPlans()
    {
        foreach (var (seed, pin) in new[] { (42, "7fecd6196fa070ca88e118ffc1a95d40111f9d998b5955b6eea46ac2e3660011"),
            (9217, "4646448fd53ed89dea62a6e163c1f8b091318f2134b3c745474a17a506ddedf0") })
        {
            var wages = AttendanceWageTests.Fresh(seed); AttendanceWageTests.Advance(wages, 1440 + 1100);
            string sha = EconomicLedgerTests.Sha(WithoutPlans(SaveCodec.Write(wages.State)));
            Assert.True(pin == sha, "golden " + seed + ": " + sha);
        }
        string visitors = WithoutPlans(SaveCodec.Write(VisitorRoutineTests.Running(2, 30).State));
        Assert.True("a2c19e34c555c11655b035f9566558b94a463ab15f76108e76175d8b4c121e23 14195" == EconomicLedgerTests.Sha(visitors) + " " + visitors.Length, EconomicLedgerTests.Sha(visitors) + " " + visitors.Length);
        string full = SaveCodec.Write(ChangeJournalTests.Fixture(5150));
        Assert.Equal(Corpus(Path.Combine("schema-01", "full.json")), full);
        Assert.Equal(Corpus("retired-pre-plan-full.json"), WithoutPlans(full));
    }

    private static string Corpus(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ReaderCorpus", file));

    [Fact]
    public void ACityWrittenBeforeDayPlansIsRefusedWithStartANewCityAndKept()
    {
        string old = Corpus("retired-pre-plan-full.json");
        var read = SaveCodec.Read(old);
        Assert.Contains("before day plans", read.Error);
        Assert.Equal(CityState.CurrentSchema, SaveCodec.DevelopmentSchemaOf(old));
        Assert.Contains("older development build", Assert.Throws<SaveValidationException>(() => SaveCodec.RequireExecutableCapabilities(old)).Message);

        var data = new Dictionary<string, string>(StringComparer.Ordinal) { [SaveStore.StateKey] = old, ["rlo:state"] = "owned by RLO" };
        var keys = new Dictionary<string, string>(data, StringComparer.Ordinal);
        var fresh = CurrentSchemaOnlyTests.City(); fresh.PopulationKey = JObject.Parse(old)["PopulationKey"]!.ToString();
        var session = SaveSession.Open(data, fresh.PopulationKey);
        Assert.Equal(SaveReadStatus.DevelopmentSchema, session.InitialReadResult.Status);
        Assert.False(session.WriteTo(data, fresh).Success); Assert.False(SaveStore.WriteTo(data, fresh).Success);
        foreach (var (key, value) in keys) Assert.Same(value, data[key]);
        string current = Corpus(Path.Combine("schema-01", "full.json"));
        Assert.Null(SaveCodec.DevelopmentSchemaOf(current));
    }

    [Fact]
    public void RetireesGoOutDuringDaytimeOnWeekdaysAndWeekends()
    {
        var city = City(Persona.Retiree, shop: true, leisure: true);
        var retiree = city.Citizens[0];
        var index = Index(city);
        var shopMinutes = new HashSet<double>();
        var leisureMinutes = new HashSet<double>();
        for (int day = 1; day <= 14; day++)
        {
            var plan = DayPlanner.Generate(retiree, Seed, day, city.Places, index, meals: false);
            Assert.DoesNotContain(plan.Items, i => i.Kind == PlanItemKind.Work);
            double midnight = day * 1440.0;
            var shop = plan.Items.SingleOrDefault(i => i.Kind == PlanItemKind.Need);
            var leisure = Item(plan, PlanItemKind.Leisure).Item;
            if (shop != null)
            {
                double shopOfDay = shop.EarliestStart - midnight;
                shopMinutes.Add(shopOfDay);
                Assert.InRange(shopOfDay, DayPlanner.RetireeShopFromMinute + Shift, DayPlanner.RetireeShopFromMinute + DayPlanner.RetireeShopSpreadMinutes - 1 + Shift);
                Assert.Equal(45, shop.EndsAt - shop.EarliestStart);
                Assert.True(shop.EndsAt <= leisure.EarliestStart);
            }
            double leisureOfDay = leisure.EarliestStart - midnight;
            leisureMinutes.Add(leisureOfDay);
            Assert.InRange(leisureOfDay, DayPlanner.RetireeLeisureFromMinute + Shift, DayPlanner.RetireeLeisureFromMinute + DayPlanner.RetireeLeisureSpreadMinutes - 1 + Shift);
            Assert.Equal(120, leisure.EndsAt - leisure.EarliestStart);
        }
        Assert.True(shopMinutes.Count >= 4);
        Assert.True(leisureMinutes.Count >= 6);
        Assert.True(shopMinutes.Max() - shopMinutes.Min() >= 60);
        Assert.True(leisureMinutes.Max() - leisureMinutes.Min() >= 60);

        var workerCity = City(Persona.Foodie, work: true, shop: true, leisure: true);
        var workerPlan = DayPlanner.Generate(workerCity.Citizens[0], Seed, 1, workerCity.Places, Index(workerCity), meals: false);
        Assert.Equal(Monday + 1050 + Shift, Item(workerPlan, PlanItemKind.Need).Item.EarliestStart);

        var visitorCity = City(Persona.Retiree, shop: true, leisure: true);
        var visitorRetiree = visitorCity.Citizens[0];
        visitorRetiree.Visitor = new VisitorPerson { Id = visitorRetiree.Identity.Id, Stay = new VisitorStay { Pattern = VisitorPattern.DayVisit } };
        var visitorIndex = Index(visitorCity);
        int presentDays = 0, absentDays = 0;
        for (int day = 1; day <= 21; day++)
        {
            var keys = RoutineKeys.For(visitorRetiree, Seed);
            var quiet = new DailyRhythm.Lookup(visitorRetiree, keys);
            var routine = DayPlanner.Draw(visitorRetiree, keys, day, visitorIndex, ref quiet);
            bool expectedPresent = VisitorSchedules.PresentOn(visitorRetiree, keys, day);
            Assert.Equal(expectedPresent, routine.Present);
            if (!expectedPresent) { absentDays++; continue; }
            presentDays++;
            double midnight = day * 1440.0;
            Assert.InRange(routine.ShopFrom - midnight, DayPlanner.RetireeShopFromMinute + Shift, DayPlanner.RetireeShopFromMinute + DayPlanner.RetireeShopSpreadMinutes - 1 + Shift);
            Assert.InRange(routine.LeisureFrom - midnight, DayPlanner.RetireeLeisureFromMinute + Shift, DayPlanner.RetireeLeisureFromMinute + DayPlanner.RetireeLeisureSpreadMinutes - 1 + Shift);
        }
        Assert.True(presentDays > 0 && absentDays > 0);
    }
}
