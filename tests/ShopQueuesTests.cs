using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PersistentCity.Core;
using Xunit;

public sealed class ShopQueuesTests
{
    private const string Shop = "shop-a";

    private static CitizenState Person(char queuePatience)
    {
        var traits = ResidentTraits.Generate(1, "p");
        var bands = traits.Bands.ToCharArray(); bands[(int)ResidentTrait.QueuePatience] = queuePatience; traits.Bands = new string(bands);
        return new CitizenState { Traits = traits };
    }

    [Fact]
    public void ALineGrowsWhenServiceIsSlowAndEmptiesAgain()
    {
        var queues = new ShopQueues();
        for (int i = 0; i < 3; i++) queues.Join(Shop, 600, 1, 15);
        Assert.Equal(12, queues.Wait(Shop, 600));
        Assert.Equal(2, queues.Wait(Shop, 610));
        Assert.Equal(0, queues.Wait(Shop, 613));
        for (int i = 0; i < 3; i++) queues.Join("fast", 600, 1, 60);
        Assert.Equal(3, queues.Wait("fast", 600));
    }

    [Fact]
    public void RegularsWaitLongerThanStrangersAndPatientPeopleLongerThanImpatientOnes()
    {
        Assert.Equal(6, ShopQueues.Patience(Person('2'), false));
        Assert.Equal(15, ShopQueues.Patience(Person('2'), true));
        Assert.True(ShopQueues.Patience(Person('0'), false) < ShopQueues.Patience(Person('4'), false));
        Assert.Equal(16, ShopQueues.Patience(Person('2'), false, ShoppingRules.For(ShoppingRules.Hairdresser)!.VisitMinutes), 6);
        Assert.Equal(18, ShopQueues.Patience(Person('2'), false, 120));
    }

    [Fact]
    public void LoadingACityKeepsTheLine()
    {
        var receipts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (int minute in new[] { 600, 601, 601, 602 })
            receipts[new PurchaseRequest("p" + receipts.Count.ToString(CultureInfo.InvariantCulture), Shop, PurchaseIntention.Need(ShoppingRules.Gifts), Money.FromCents(100), minute).Key] = "paid|1.00|x";
        var played = new ShopQueues(); var loaded = new ShopQueues();
        foreach (int minute in new[] { 600, 601, 601, 602 }) played.Join(Shop, minute, 1, 15);
        loaded.Restore(receipts, _ => 15);
        Assert.Equal(14, loaded.Wait(Shop, 602));
        Assert.Equal(played.Wait(Shop, 602), loaded.Wait(Shop, 602));
    }

    [Fact]
    public void OfficeClientsFollowTheAreaAndAreSharedByYourOwnOffices()
    {
        Assert.Equal(20, OfficeClients.Local(2000, 1));
        Assert.Equal(OfficeClients.Local(2000, 1), 2 * OfficeClients.Local(2000, 2));
        Assert.Equal(0, OfficeClients.Local(0, 1));
        var city = new CityState();
        city.Places.Add(new Place { Id = "a", Kind = PlaceKind.Work, District = "north" });
        city.Places.Add(new Place { Id = "b", Kind = PlaceKind.Work, District = "south" });
        foreach (string work in new[] { "a", "b", "a", "" }) city.Citizens.Add(new CitizenState { DayPlaceId = work });
        var workers = OfficeClients.Workers(city);
        Assert.Equal((2, 1, 2), (workers["north"], workers["south"], workers.Count));
    }

    private static Place ShopAt(string id, double x, string type = ShoppingRules.Gifts) => new()
    { Id = id, Name = id, Kind = PlaceKind.Shop, BusinessType = type, District = "d", Position = new(x, 0, 0), Capacity = 10, OpenMinute = 0, CloseMinute = 1440 };

    private static CitizenState InLine(params PlanItem[] later)
    {
        var items = new List<PlanItem> { new(PlanItemKind.Need, Activity.Shop, "a", 600, 660, 660, PlanPriority.Optional) };
        items.AddRange(later);
        var person = Person('2');
        person.Identity = new CitizenIdentity { Id = "p", Name = "P", District = "d", Age = 35 };
        person.Preferences = new TravelPreferences(); person.PlaceId = "a"; person.Activity = Activity.Shop; person.ActivityUntilMinute = 660;
        person.Plan = new DayPlan(0, 1, ShiftType.Day, 0, "", items);
        person.Plan.Restore(0, PlanItemState.Active, PlanMissCause.None);
        return person;
    }

    private static bool Leave(CitizenState person, params Place[] shops)
        => ShoppingTrips.GoElsewhere(person, ShoppingRules.For(ShoppingRules.Gifts)!, new ShoppingMarket(shops, null, 80, 1), shops[0], "", 621, 1);

    [Fact]
    public void WhoeverLeavesALongQueueGoesToAnotherShopOnTheSameTripAndNeverBackToOneAlreadyLeft()
    {
        var a = ShopAt("a", 0); var b = ShopAt("b", 100); var c = ShopAt("c", 200, ShoppingRules.Books);
        var person = InLine(new PlanItem(PlanItemKind.Need, Activity.Shop, "c", 660, 690, 690, PlanPriority.Optional));
        Assert.True(Leave(person, a, b, c));
        var plan = person.Plan!;
        Assert.Equal(new[] { "a", "b", "c" }, plan.Items.Select(i => i.VenueId));
        Assert.Equal((PlanItemState.Missed, PlanMissCause.Refused), (plan.StateOf(0), plan.CauseOf(0)));
        Assert.Equal((621, 621), (plan.Items[0].EndsAt, plan.Items[1].EarliestStart));
        Assert.Equal(plan.Items[1].EndsAt, plan.Items[2].EarliestStart);
        Assert.Equal((621, 621), (person.ActivityUntilMinute, person.NextEventMinute));

        person.PlaceId = "b"; person.ActivityUntilMinute = plan.Items[1].EndsAt;
        plan.Restore(1, PlanItemState.Active, PlanMissCause.None);
        Assert.False(ShoppingTrips.GoElsewhere(person, ShoppingRules.For(ShoppingRules.Gifts)!, new ShoppingMarket(new[] { a, b, c }, null, 80, 1), b, "", 630, 1));
    }

    [Fact]
    public void AfterAFartherShopTheNextStopLeavesEnoughTimeToGetThere()
    {
        var a = ShopAt("a", 0); var b = ShopAt("b", 2000); var c = ShopAt("c", -100, ShoppingRules.Books); var d = ShopAt("d", -200, ShoppingRules.Books);
        var person = InLine(new PlanItem(PlanItemKind.Need, Activity.Shop, "c", 660, 677, 677, PlanPriority.Optional), new PlanItem(PlanItemKind.Need, Activity.Shop, "d", 677, 694, 694, PlanPriority.Optional));
        Assert.True(Leave(person, a, b, c, d));
        var items = person.Plan!.Items;
        double back = new ShoppingMarket(new[] { a, b, c, d }, null, 80, 1).TravelMinutes(person, b.Position, c.Position);
        Assert.True(back > 17);
        Assert.Equal(items[1].EndsAt, items[2].EarliestStart);
        Assert.True(items[2].EndsAt - items[2].EarliestStart >= back + 15);
        Assert.Equal((items[2].EndsAt, items[2].EndsAt + 17), (items[3].EarliestStart, items[3].EndsAt));
    }

    [Fact]
    public void WithoutAnotherShopInReachOrTimeBeforeWorkTheTripEnds()
    {
        Assert.False(Leave(InLine(), ShopAt("a", 0)));
        Assert.False(Leave(InLine(), ShopAt("a", 0), ShopAt("b", 100000)));
        Assert.False(Leave(InLine(new PlanItem(PlanItemKind.Work, Activity.Work, "w", 700, 700, 1100, PlanPriority.Fixed)), ShopAt("a", 0), ShopAt("b", 100)));
    }

    private sealed class FullShop : IPurchaseMarket, IShopOffers
    {
        internal string Full = "";
        internal readonly List<string> All = new();
        public bool Serves(string venueId) => All.Contains(venueId);
        public IReadOnlyList<string> Venues => All;
        public IDictionary<string, string> Receipts { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public void Guarded(Action unit) => unit();
        public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason)
        {
            refusal = PurchaseRefusal.None; reason = "";
            return new PersistentCity.Tests.NeedPurchaseTests.Native { Family = PurchaseFamily.SelfService, Basket = request.Basket!, WaitMinutes = request.VenueId == Full ? 60 : 0 };
        }
        public IReadOnlyList<ShopOffer> Offers(string venueId) => new[] { new ShopOffer("a", Money.FromCents(600), Money.FromCents(600), 1000) };
        public int ServicePercent(string venueId) => 80;
        public double Load(string venueId) => 0;
        public int Seats(string venueId) => 100;
        public double AdStrength(string venueId) => 0;
        public bool LeftToGame(string venueId) => false;
    }

    [Fact]
    public void InARunningCityThePurchaseIsMadeAtTheOtherShopTheSameDay()
    {
        var (state, food) = PersistentCity.Tests.WorkplaceCapacityTests.Fresh(3, 5150);
        var market = new FullShop();
        foreach (var place in state.Places.Where(p => p.Kind == PlaceKind.Shop)) { place.BusinessType = ShoppingRules.Gifts; market.All.Add(place.Id); }
        market.Full = market.All[0];
        var city = new CitySimulator(state, new PersistentCity.Tests.FreshCityTraceTests.Walk());
        city.AttachFoodMarket(food); city.AttachPurchases(market); city.AttachShoppingRules();
        var visits = new List<ShoppingVisit>(); city.ShoppingObserver = visits.Add;
        while (!city.AdvanceTo(8 * 1440, 128).CaughtUp) { }
        var left = visits.Where(v => v.VenueId == market.Full).ToList();
        Assert.NotEmpty(left); Assert.All(left, v => Assert.False(v.Bought));
        Assert.Contains(left, l => visits.Any(v => v.PersonId == l.PersonId && v.Bought && v.VenueId != l.VenueId && v.Minute > l.Minute && v.Minute < l.Minute + 240));
    }
}
