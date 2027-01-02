using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ShopFloorTests
{
    private sealed class Body : IFloorVisit
    {
        internal PurchaseRequest Request = null!;
        internal ShopGuest Guest = null!;
        internal double From;
        internal Money Balance;
        internal FloorStage Ends;
        internal Func<double> Clock = null!;
        internal Func<IReadOnlyList<PurchaseLine>, IReadOnlyList<PurchaseLine>> Buys = lines => lines;
        public FloorStage Stage => Clock() < From + 12 ? FloorStage.Shopping : Ends;
        internal Func<IReadOnlyList<PurchaseLine>, IReadOnlyList<PurchaseLine>>? Mine;
        public Money OwnPaid => Money.Sum((Mine ?? Buys)(Request.Basket!).Select(l => l.Price));
        public IPurchaseNative Checkout => new FloorCheckout(PurchaseFamily.SelfService, Request.Basket!, Buys(Request.Basket!), _ => { });
    }

    private sealed class Shop : IPurchaseMarket, IShopOffers, IShopFloor
    {
        internal string Watched = "";
        internal FloorStage Ends = FloorStage.Served;
        internal Func<IReadOnlyList<PurchaseLine>, IReadOnlyList<PurchaseLine>> Buys = lines => lines;
        internal Func<double> Clock = () => 0;
        internal readonly List<string> All = new();
        internal readonly List<Body> Bodies = new();
        internal readonly List<PurchaseRequest> AtOnce = new();
        internal bool Everywhere;
        internal Func<string, Money>? Wallet;
        internal Func<IReadOnlyList<PurchaseLine>, IReadOnlyList<PurchaseLine>>? Mine;
        internal ShopOffer[] Goods = { new ShopOffer("a", Money.FromCents(600), Money.FromCents(600), 1000) };
        public IFloorVisit? Receive(PurchaseRequest request, Func<ShopGuest> guest)
        {
            if (request.VenueId != Watched && !Everywhere) return null;
            Bodies.Add(new Body { Mine = Mine, Balance = Wallet?.Invoke(request.ResidentId) ?? Money.Zero, Request = request, Guest = guest(), From = Clock(), Ends = Ends, Clock = Clock, Buys = Buys });
            return Bodies[Bodies.Count - 1];
        }
        public bool Serves(string venueId) => All.Contains(venueId);
        public IReadOnlyList<string> Venues => All;
        public IDictionary<string, string> Receipts { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public void Guarded(Action unit) => unit();
        public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason)
        {
            refusal = PurchaseRefusal.None; reason = ""; AtOnce.Add(request);
            return new NeedPurchaseTests.Native { Family = PurchaseFamily.SelfService, Basket = request.Basket! };
        }
        public IReadOnlyList<ShopOffer> Offers(string venueId) => Goods;
        public int ServicePercent(string venueId) => 80;
        public double Load(string venueId) => 0;
        public int Seats(string venueId) => 100;
        public double AdStrength(string venueId) => 0;
        public bool LeftToGame(string venueId) => false;
    }

    private static (Shop Shop, List<ShoppingVisit> Visits, CitySimulator City) Run(FloorStage ends, Func<IReadOnlyList<PurchaseLine>, IReadOnlyList<PurchaseLine>>? buys = null)
    {
        var (state, food) = WorkplaceCapacityTests.Fresh(3, 5150);
        var market = new Shop { Ends = ends };
        if (buys != null) market.Buys = buys;
        foreach (var place in state.Places.Where(p => p.Kind == PlaceKind.Shop)) { place.BusinessType = ShoppingRules.Gifts; market.All.Add(place.Id); }
        market.Watched = market.All[0];
        var city = new CitySimulator(state, new FreshCityTraceTests.Walk());
        market.Clock = () => city.State.Minute;
        city.AttachFoodMarket(food); city.AttachPurchases(market); city.AttachShoppingRules();
        var visits = new List<ShoppingVisit>(); city.ShoppingObserver = visits.Add;
        for (double at = Math.Ceiling(state.Minute) + 5; at <= 6 * 1440; at += 5) while (!city.AdvanceTo(at, 128).CaughtUp) { }
        Assert.NotEmpty(market.Bodies);
        foreach (var person in city.State.Citizens) if (person.Wallet != null) Assert.True(HouseholdFinance.CashConserved(person.Wallet));
        return (market, visits.Where(v => v.VenueId == market.Watched && market.Bodies.Any(b => b.Request.ResidentId == v.PersonId && v.Minute >= b.From + 11 && v.Minute < b.From + 60)).ToList(), city);
    }

    [Fact]
    public void ACityPersonInTheStorePaysOnceTheyHaveBeenServed()
    {
        var (market, visits, city) = Run(FloorStage.Served);
        Assert.InRange(market.Bodies.Count - visits.Count, 0, city.FloorVisits);
        Assert.All(visits, v => Assert.True(v.Bought && v.Served && v.Paid > Money.Zero));
        Assert.All(visits, v => Assert.Contains(market.Bodies, b => b.Request.ResidentId == v.PersonId && v.Minute >= Math.Floor(b.From + 12)));
        Assert.DoesNotContain(market.AtOnce, r => r.VenueId == market.Watched);
        Assert.All(market.Bodies, b => Assert.Equal("a", b.Guest.Product));
        Assert.Contains(visits, v => city.FindCitizen(v.PersonId)!.Needs?.Find(ShoppingRules.Gifts)?.LastVenue == market.Watched);
    }

    [Fact]
    public void WhoeverLeavesTheQueueInTheStorePaysNothingAndTriesAnotherShop()
    {
        var (market, visits, _) = Run(FloorStage.LeftQueue);
        Assert.NotEmpty(visits);
        Assert.All(visits, v => Assert.False(v.Bought));
        Assert.Contains(market.AtOnce, r => market.Bodies.Any(b => b.Request.ResidentId == r.ResidentId && r.Minute > b.From && r.Minute < b.From + 240));
    }

    [Fact]
    public void WhenThePlayerLeavesTheRestIsSoldAtOnce()
    {
        var (market, visits, _) = Run(FloorStage.Released);
        Assert.NotEmpty(visits);
        Assert.All(visits, v => Assert.True(v.Bought));
        Assert.Contains(market.AtOnce, r => r.VenueId == market.Watched);
    }

    [Fact]
    public void EmptyShelvesInTheStoreSellNothing()
    {
        var (_, visits, _) = Run(FloorStage.Served, _ => Array.Empty<PurchaseLine>());
        Assert.NotEmpty(visits);
        Assert.All(visits, v => Assert.False(v.Bought));
    }

    [Fact]
    public void OnlyTheAgreedGoodsAreChargedAndACheaperPriceIsPassedOn()
    {
        PurchaseLine Line(string id, int cents, bool must = false) => new(id, Money.FromCents(cents), must);
        var asked = new[] { Line("a", 500), Line("a", 500), Line("b", 300) };
        var took = FloorCheckout.Took(asked, new[] { ("a", Money.FromCents(400)), ("bag", Money.FromCents(10)), ("b", Money.FromCents(350)) });
        Assert.Equal(Money.FromCents(400), Assert.Single(took).Price);
        var wallet = new ResidentBudget { OpeningBalance = Money.FromCents(5000), Balance = Money.FromCents(5000) };
        var request = new PurchaseRequest("p", "s", PurchaseIntention.Need(ShoppingRules.Gifts), Money.FromCents(2000), 600, asked);
        var result = PurchaseContract.Run(request, wallet, new Dictionary<string, string>(), new FloorCheckout(PurchaseFamily.SelfService, asked, took, _ => { }));
        Assert.True(result.IsBought);
        Assert.Equal(Money.FromCents(4600), wallet.Balance);
        var people = FloorCheckout.People(new[] { Line("ticket", 1000, true), Line("popcorn", 300), Line("ticket", 1000, true), Line("ticket", 1000, true) }, "ticket");
        Assert.Equal(new[] { 2, 1, 1 }, people.Select(p => p.Count));
        Assert.Single(FloorCheckout.People(asked, null));
    }

    [Fact]
    public void SomebodyInTheStoreStillBuysAfterASaveAndReload()
    {
        var (state, food) = WorkplaceCapacityTests.Fresh(3, 5150);
        var market = new Shop { Ends = FloorStage.Served };
        foreach (var place in state.Places.Where(p => p.Kind == PlaceKind.Shop)) { place.BusinessType = ShoppingRules.Gifts; market.All.Add(place.Id); }
        market.Watched = market.All[0];
        var city = new CitySimulator(state, new FreshCityTraceTests.Walk());
        market.Clock = () => city.State.Minute;
        void Attach() { city.AttachFoodMarket(food); city.AttachPurchases(market); city.AttachShoppingRules(); }
        Attach();
        double at = Math.Ceiling(state.Minute);
        while (city.FloorVisits == 0 && at < 6 * 1440) while (!city.AdvanceTo(at += 1, 128).CaughtUp) { }
        int before = city.State.FloorShoppers.Count;
        Assert.True(before >= 1);
        string person = city.State.FloorShoppers[0];
        city = new CitySimulator(PersistentCity.Persistence.SaveCodec.Read(PersistentCity.Persistence.SaveCodec.Write(city.State)).State!, new FreshCityTraceTests.Walk());
        Attach();
        var visits = new List<ShoppingVisit>(); city.ShoppingObserver = visits.Add;
        while (!city.AdvanceTo(at += 1, 128).CaughtUp) { }
        Assert.Equal(before, city.FloorVisits);
        for (int i = 0; i < 15; i++) while (!city.AdvanceTo(at += 1, 128).CaughtUp) { }
        Assert.True(Assert.Single(visits, v => v.PersonId == person).Bought);
        Assert.DoesNotContain(person, city.State.FloorShoppers);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(6, true)]
    public void APartyOnlyEntersWhenThereAreSeatsForAllOfIt(int sold, bool enters)
    {
        var tickets = Enumerable.Repeat(new PurchaseLine("ticket", Money.FromCents(500), true), 4).ToArray();
        var native = new NeedPurchaseTests.Native { Family = PurchaseFamily.CinemaTheater, Basket = tickets, ServedThisHour = sold, CapacityThisHour = 10 };
        var wallet = new ResidentBudget { OpeningBalance = Money.FromCents(5000), Balance = Money.FromCents(5000) };
        var result = PurchaseContract.Run(new PurchaseRequest("p", "s", PurchaseIntention.Need(ShoppingRules.Cinema), Money.FromCents(4000), 600, tickets), wallet, new Dictionary<string, string>(), new SeatsOnly(native));
        Assert.Equal(enters, result.IsBought);
        if (!enters) Assert.Equal(PurchaseRefusal.VenueFull, result.Refusal);
    }

    private sealed class SeatsOnly : IPurchaseNative
    {
        private readonly NeedPurchaseTests.Native inner;
        internal SeatsOnly(NeedPurchaseTests.Native inner) { this.inner = inner; }
        public PurchaseFamily Family => inner.Family;
        public IReadOnlyList<PurchaseLine> Basket => inner.Basket;
        public int ServedThisHour => inner.ServedThisHour;
        public int CapacityThisHour => inner.CapacityThisHour;
        public int? NativeHourlyCount => null;
        public PurchaseNativeOutcome Sell(IReadOnlyList<PurchaseLine> lines) => inner.Sell(lines);
        public void Undo() => inner.Undo();
        public void Commit() => inner.Commit();
    }

    [Fact]
    public void WhoeverGetsNothingDoesNotPayForTheirCompany()
    {
        var (state, food) = WorkplaceCapacityTests.Fresh(3, 5150);
        var market = new Shop { Ends = FloorStage.Served, Goods = new[] { new ShopOffer("ticket", Money.FromCents(1000), Money.FromCents(1000), 1000, true) } };
        foreach (var place in state.Places.Where(p => p.Kind == PlaceKind.Shop || p.Kind == PlaceKind.Leisure)) { place.BusinessType = ShoppingRules.Cinema; market.All.Add(place.Id); }
        var city = new CitySimulator(state, new FreshCityTraceTests.Walk());
        market.Clock = () => city.State.Minute; market.Everywhere = true;
        market.Buys = lines => lines.Count < 2 ? lines : lines.Skip(1).ToArray();
        market.Mine = lines => lines.Count < 2 ? lines : Array.Empty<PurchaseLine>();
        city.AttachFoodMarket(food); city.AttachPurchases(market); city.AttachShoppingRules();
        int parties = 0, unharmed = 0;
        city.ShoppingObserver = visit =>
        {
            var body = market.Bodies.Last(b => b.Request.ResidentId == visit.PersonId);
            if (!visit.Bought || body.Request.Basket!.Count < 2) return;
            parties++;
            if (body.Balance == city.FindCitizen(visit.PersonId)!.Wallet!.Balance) unharmed++;
        };
        market.Wallet = id => city.FindCitizen(id)!.Wallet!.Balance;
        for (double at = Math.Ceiling(state.Minute) + 5; at <= 6 * 1440; at += 5) while (!city.AdvanceTo(at, 128).CaughtUp) { }
        Assert.True(parties > 3 && unharmed * 10 >= parties * 8, unharmed + " of " + parties);
    }

    private sealed class Counter : IFoodMarket, IFoodBusinessAuthority, IFoodFloor
    {
        internal readonly WeightedFoodChoiceTests.Market Inner;
        internal Counter(WeightedFoodChoiceTests.Market inner) { Inner = inner; }
        internal FoodFloorStage Now = FoodFloorStage.Waiting;
        internal ShopGuest? Guest;
        internal string Seated = "";
        internal int Released;
        public double EarliestMinute => 0;
        public IReadOnlyList<FoodBusiness> Read(double at) => Inner.Read(at);
        public bool CanServe(string businessId) => true;
        public void Seat(ResidentMeal meal, Func<(ShopGuest Guest, FoodMealTicket? Ticket)> guest) { if (Seated.Length > 0) return; Seated = meal.IntentId; Guest = guest().Guest; }
        public FoodFloorStage Stage(ResidentMeal meal) => meal.IntentId == Seated ? Now : FoodFloorStage.None;
        public FoodMealTicket? Ticket(ResidentMeal meal) => null;
        public void Release(ResidentMeal meal) { Released++; Now = FoodFloorStage.None; }
        public FoodSale Buy(ResidentMeal m, double at)
        {
            var sale = Inner.Buy(m, at);
            return Now == FoodFloorStage.Served && sale.Paid ? new FoodSale(true, sale.Reason, null, null, mainPaid: Charged = m.Price - Money.FromCents(1)) : sale;
        }
        internal Money Charged;
    }

    [Theory]
    [InlineData(FoodFloorStage.Served)]
    [InlineData(FoodFloorStage.LeftQueue)]
    [InlineData(FoodFloorStage.None)]
    public void AMealInTheRestaurantIsPaidWhenItIsHandedOver(FoodFloorStage ends)
    {
        var (prepared, inner, planner) = WeightedFoodChoiceTests.Ready(13, 12);
        var market = new Counter(inner);
        var city = new CitySimulator(prepared.State, planner); city.AttachFoodMarket(market, LegacyFoodChoice.Settings());
        var meal = city.State.Food!.Residents[0]; double at = meal.DesiredAt;
        while (market.Seated.Length == 0 && at < meal.DesiredAt + 60) city.AdvanceTo(at += .5, 1);
        Assert.Equal(meal.ProductId, market.Guest!.Product);
        string intent = meal.IntentId; Money asked = meal.Price;
        while (!city.AdvanceTo(at + 8, 1).CaughtUp) { }
        Assert.Equal(MealStatus.Serving, meal.Status); Assert.DoesNotContain(intent, inner.Orders);
        market.Now = ends;
        while (!city.AdvanceTo(at + 12, 1).CaughtUp) { }
        Assert.Equal(ends != FoodFloorStage.LeftQueue, inner.Orders.Contains(intent));
        Assert.Equal(ends == FoodFloorStage.LeftQueue ? 1 : 0, market.Released);
        if (ends == FoodFloorStage.Served) { Assert.Equal(market.Charged, meal.Price); Assert.True(meal.Price < asked); }
        if (ends == FoodFloorStage.LeftQueue) Assert.NotEqual(MealStatus.Paid, meal.Status); else Assert.Equal(MealStatus.Paid, meal.Status);
    }

    private static ShopGuest Guest(int n, char patience = '2', char hurry = '2', char price = '2')
    {
        var traits = ResidentTraits.Generate(1, "p"); var bands = "2222222222".ToCharArray();
        bands[(int)ResidentTrait.QueuePatience] = patience; bands[(int)ResidentTrait.TimePressure] = hurry; bands[(int)ResidentTrait.PriceSensitivity] = price;
        traits.Bands = new string(bands);
        return new ShopGuest(new CitizenIdentity { Id = "p" + n, Name = "P" }, 3, 7) { Traits = traits, Product = "a", Competitors = 2 };
    }

    private static Dictionary<string, int> Heard(Action<ShopGuest> facts, ShopImpression shop, double waited = 4, char hurry = '2', char price = '2')
    {
        var heard = new Dictionary<string, int>();
        for (int n = 0; n < 4000; n++)
        {
            var guest = Guest(n, hurry: hurry, price: price); facts(guest);
            if (CustomerRemarks.Leaving(guest, shop, waited, true) is not CustomerRemark said) continue;
            string key = said.Key.Substring(CustomerRemarks.Prefix.Length);
            heard[key] = heard.TryGetValue(key, out int count) ? count + 1 : 1;
        }
        return heard;
    }

    [Fact]
    public void PeopleSaySomethingOnlyNowAndThenAndOnlyWhatIsTrue()
    {
        var plain = new ShopImpression(55, 55, 55); var good = new ShopImpression(80, 80, 75); var poor = new ShopImpression(30, 30, 30);
        Assert.Empty(Heard(_ => { }, plain));
        var regular = Heard(g => { g.Regular = g.Loves = true; }, good, 1, '4');
        Assert.InRange(regular.Values.Sum(), 1200, 1600);
        Assert.True(regular["favorite_product"] > 200 && regular["hurry_regular"] > 200);
        Assert.False(regular.ContainsKey("first_good"));
        Assert.True(Heard(g => g.PriceRatio = 1.15, good).ContainsKey("worth_price"));
        Assert.False(Heard(g => { g.PriceRatio = 1.15; g.Competitors = 0; }, good).ContainsKey("worth_price"));
        Assert.False(Heard(g => g.PriceRatio = 1.15, plain).ContainsKey("worth_price"));
        Assert.False(Heard(g => g.Regular = true, good, 9, '4').ContainsKey("hurry_regular"));
        Assert.True(Heard(_ => { }, plain, 9, '4').ContainsKey("hurry_slow"));
        Assert.True(Heard(g => g.PriceRatio = 1.4, plain, price: '4').ContainsKey("steep_product"));
        var bad = Heard(_ => { }, poor);
        Assert.True(bad.ContainsKey("dirty") && bad.ContainsKey("service_poor"));
        Assert.True(Heard(_ => { }, new ShopImpression(55, 95, 55)).ContainsKey("clean"));
        Assert.False(Heard(_ => { }, new ShopImpression(55, 95, 55, true)).ContainsKey("clean"));
        Assert.Null(CustomerRemarks.Leaving(Guest(1), good, 1, false));
        Assert.Equal("left_queue_hurry", CustomerRemarks.LeftQueue(Guest(1, hurry: '4')).Key.Substring(CustomerRemarks.Prefix.Length));
    }

    [Fact]
    public void AShopWithLittleToRemarkOnNeverFallsSilentAndSeldomRepeatsItselfAtOnce()
    {
        var clean = new ShopImpression(50, 90, 50); var recent = new RecentRemarks(); var heard = new List<string>();
        for (int n = 0; n < 600; n++)
        {
            var guest = Guest(n); guest.PriceRatio = .9;
            if (CustomerRemarks.Arrival(guest, clean, recent) is CustomerRemark arriving) heard.Add(arriving.Key);
            if (CustomerRemarks.Leaving(guest, clean, 2, true, recent) is CustomerRemark leaving) heard.Add(leaving.Key);
        }
        Assert.Equal(2, heard.Distinct().Count());
        Assert.InRange(heard.Count, 120, 180);
        Assert.InRange(heard.Zip(heard.Skip(1)).Count(pair => pair.First == pair.Second), 0, heard.Count / 10);
    }

    [Fact]
    public void SomebodyWhoseRemarkWasJustMadeSaysAnotherTrueOne()
    {
        var good = new ShopImpression(80, 90, 85); var recent = new RecentRemarks(); int wanted = 0, said = 0;
        for (int n = 0; n < 600; n++)
        {
            if (CustomerRemarks.Leaving(Guest(n), good, 1, true) == null) continue;
            wanted++;
            if (CustomerRemarks.Leaving(Guest(n), good, 1, true, recent) != null) said++;
        }
        Assert.InRange(said, wanted / 2, wanted);
    }

    [Fact]
    public void ABubbleOnlyTakesRoomNobodyElseCovers()
    {
        var reach = new BubbleBox(-100, -20, 100, 80);
        var first = reach.At(500, 300, 1.5f);
        Assert.True(first.Overlaps(reach.At(700, 330, 1.5f)));
        Assert.False(first.Overlaps(reach.At(810, 300, 1.5f)));
        Assert.False(first.Overlaps(reach.At(500, 460, 1.5f)));
        var back = first.From(500, 300, 1.5f);
        Assert.Equal((-100f, -20f, 100f, 80f), (back.Left, back.Bottom, back.Right, back.Top));
        var both = reach.Around(new BubbleBox(-150, 0, 50, 90));
        Assert.Equal((-150f, -20f, 100f, 90f), (both.Left, both.Bottom, both.Right, both.Top));
    }

    [Fact]
    public void EveryRemarkFitsInABubble()
    {
        Assert.All(CustomerRemarks.All.Values, text => Assert.InRange(text.Length, 10, 75));
        for (int n = 0; n < 400; n++)
        {
            var guest = Guest(n); guest.Product = ""; guest.Regular = guest.Loves = true; guest.PriceRatio = n % 2 == 0 ? .8 : 1.6;
            foreach (var said in new[] { CustomerRemarks.Arrival(guest, new ShopImpression(90, 90, 90)), CustomerRemarks.Leaving(guest, new ShopImpression(90, 90, 90), 1, true) })
                if (said is CustomerRemark remark) { Assert.True(CustomerRemarks.All.ContainsKey(remark.Key)); Assert.DoesNotContain("{0}", remark.English); }
        }
    }
}
