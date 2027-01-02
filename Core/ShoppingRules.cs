using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct ShopOffer
    {
        public ShopOffer(string itemId, Money price, Money normalPrice, int units, bool entry = false, double fit = 1)
        {
            if (string.IsNullOrEmpty(itemId)) throw new ArgumentException("Empty item.", nameof(itemId));
            if (price <= Money.Zero || normalPrice <= Money.Zero) throw new ArgumentOutOfRangeException(nameof(price));
            ItemId = itemId; Price = price; NormalPrice = normalPrice; Units = units; Entry = entry; Fit = Math.Max(0, Math.Min(1, fit));
        }
        public string ItemId { get; }
        public Money Price { get; }
        public Money NormalPrice { get; }
        public int Units { get; }
        public bool Entry { get; }
        public double Fit { get; }
        public bool Main => Fit >= 1;
        public double Ratio => (double)Price.Units / NormalPrice.Units;
    }

    public interface IShopOffers
    {
        IReadOnlyList<ShopOffer> Offers(string venueId);
        int ServicePercent(string venueId);
        double Load(string venueId);
        int Seats(string venueId);
        double AdStrength(string venueId);
        bool LeftToGame(string venueId);
    }

    public sealed class ShoppingProfile
    {
        internal ShoppingProfile(string type, PlaceKind kind, int sharePercent, int intervalDays, int spreadDays, int minimumItems, int maximumItems,
            int typicalItemCents, double priceAversion)
        {
            Type = type; Kind = kind; SharePercent = sharePercent; MinimumItems = minimumItems; MaximumItems = maximumItems;
            TypicalItemCents = typicalItemCents; PriceAversion = priceAversion;
            Need = new NeedProfile(type, intervalDays, spreadDays, 4000, 8000, 16000);
        }
        public string Type { get; }
        private readonly string[] itemKeys = new string[32];
        internal string ItemKey(int item)
            => item < -1 || item + 1 >= itemKeys.Length ? Type + ":" + item.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : itemKeys[item + 1] ??= Type + ":" + item.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public PlaceKind Kind { get; }
        internal int Index { get; set; }
        public int SharePercent { get; }
        public int MinimumItems { get; }
        public int MaximumItems { get; }
        public int TypicalItemCents { get; }
        public double PriceAversion { get; }
        public NeedProfile Need { get; }
        public double IncomeLean { get; internal set; }
        public double HouseholdLean { get; internal set; }
        public double CommuterWeight { get; internal set; } = 1;
        public bool PreferEveningOrWeekend { get; internal set; }
        public bool SpecialPlace { get; internal set; }
        public double DearItemTilt { get; internal set; } = -.5;
        public double Loyalty { get; internal set; } = 1;
        public bool Luxury { get; internal set; }
        public bool LuxuryWhenDear { get; internal set; }
        public int MinimumAge { get; internal set; }
        public int MaximumAge { get; internal set; } = 200;
        public int TouristBasisPoints { get; internal set; }
        public int VisitMinutes { get; internal set; } = 15;
        public double EarliestMinute { get; internal set; } = 600;
        public int SavingDays { get; internal set; }
        public int FullRange { get; internal set; } = 4;
        public int LargestParty { get; internal set; } = 1;
        public int SeatsPerScreen { get; internal set; }
        public bool Show => LargestParty > 1;
    }

    public static class ShoppingRules
    {
        public const string Supermarket = "ba:businesstype_supermarket", FruitAndVegetables = "ba:businesstype_fruitandvegetablestore",
            Liquor = "ba:businesstype_liquorstore", Clothing = "ba:businesstype_clothingstore", Electronics = "ba:businesstype_electronicsstore",
            Jewelry = "ba:businesstype_jewelrystore", Gifts = "ba:businesstype_giftshop", Florist = "ba:businesstype_florist",
            Books = "ba:businesstype_bookstore", Cinema = "ba:businesstype_cinema", Theater = "ba:businesstype_theater", Gym = "ba:businesstype_gym",
            Nightclub = "ba:businesstype_nightclub", Hairdresser = "ba:businesstype_hairdresser",
            Furniture = "ba:businesstype_furniturestore", Appliances = "ba:businesstype_appliancestore",
            Toys = "ba:businesstype_toys", OfficeSupply = "ba:businesstype_officesupplystore",
            Bank = "ba:businesstype_bank", Clinic = "ba:businesstype_clinic",
            TravelAgency = "ba:businesstype_travelagency", Casino = "ba:businesstype_casino";

        public const int MaximumStops = 3;
        public const double NearbyMetres = 250, NearbyWalkMinutes = 25, LuxuryStreetMetres = 150, LuxuryDemandGain = .5;
        public const int CommuterWorkdaysPerWeek = 4;
        public const double CommuterShare = 1.0 / 3, TouristPriceCare = .6, PassingVisitorGain = 3, ExtraItemChance = .2;
        public const double ShowDemandGain = 1.5, ShowPull = 1, UsualScreens = 3, LateArrivalMinutes = 150;

        private static readonly ShoppingProfile[] Rows =
        {
            new ShoppingProfile(Supermarket, PlaceKind.Shop, 100, 2, 1, 4, 8, 600, 3) { TouristBasisPoints = 1200, DearItemTilt = .5, FullRange = 5 },
            new ShoppingProfile(FruitAndVegetables, PlaceKind.Shop, 75, 6, 2, 5, 8, 250, 2) { TouristBasisPoints = 800 },
            new ShoppingProfile(Liquor, PlaceKind.Shop, 75, 10, 3, 1, 3, 1500, 1.4) { TouristBasisPoints = 500, MinimumAge = 21 },
            new ShoppingProfile(Clothing, PlaceKind.Shop, 100, 80, 20, 1, 3, 7500, 2) { TouristBasisPoints = 600, VisitMinutes = 25, LuxuryWhenDear = true },
            new ShoppingProfile(Electronics, PlaceKind.Shop, 75, 330, 70, 1, 1, 45000, 5) { TouristBasisPoints = 100, SavingDays = 5, FullRange = 6 },
            new ShoppingProfile(Jewelry, PlaceKind.Shop, 60, 300, 75, 1, 1, 16000, 1.5) { TouristBasisPoints = 120, IncomeLean = 1, DearItemTilt = -1, SavingDays = 7, FullRange = 2, Luxury = true },
            new ShoppingProfile(Gifts, PlaceKind.Shop, 100, 30, 10, 1, 2, 2200, 1.2) { TouristBasisPoints = 3000 },
            new ShoppingProfile(Florist, PlaceKind.Shop, 100, 30, 10, 1, 3, 3000, 1) { TouristBasisPoints = 50, FullRange = 2 },
            new ShoppingProfile(Books, PlaceKind.Shop, 45, 30, 10, 1, 3, 2500, 1.6) { TouristBasisPoints = 180 },
            new ShoppingProfile(Hairdresser, PlaceKind.Shop, 100, 35, 10, 1, 2, 8500, 1.2) { TouristBasisPoints = 50, Loyalty = 2.5, VisitMinutes = 40 },
            new ShoppingProfile(Cinema, PlaceKind.Leisure, 100, 14, 4, 2, 3, 1100, 1.2) { TouristBasisPoints = 600, VisitMinutes = 120, LargestParty = 4, SeatsPerScreen = 25 },
            new ShoppingProfile(Theater, PlaceKind.Leisure, 10, 14, 4, 1, 2, 6000, .7) { TouristBasisPoints = 200, IncomeLean = 1, VisitMinutes = 120, LargestParty = 4 },
            new ShoppingProfile(Gym, PlaceKind.Leisure, 35, 2, 1, 1, 1, 2000, 1.4) { Loyalty = 3, MinimumAge = 16, VisitMinutes = 60 },
            new ShoppingProfile(Nightclub, PlaceKind.Leisure, 50, 14, 3, 1, 3, 1500, 1.4) { TouristBasisPoints = 400, LargestParty = 4, MinimumAge = 21, MaximumAge = 45, VisitMinutes = 120, EarliestMinute = 1320 },
            new ShoppingProfile(Furniture, PlaceKind.Shop, 65, 45, 15, 1, 2, 35000, 2.5) { IncomeLean = .7, HouseholdLean = .35, CommuterWeight = .2, VisitMinutes = 40, SavingDays = 7, PreferEveningOrWeekend = true, SpecialPlace = true },
            new ShoppingProfile(Appliances, PlaceKind.Shop, 55, 45, 15, 1, 1, 45000, 2.5) { IncomeLean = .7, HouseholdLean = .35, CommuterWeight = .2, VisitMinutes = 35, SavingDays = 7, PreferEveningOrWeekend = true, SpecialPlace = true },
            new ShoppingProfile(Toys, PlaceKind.Shop, 40, 45, 15, 1, 2, 3000, 1.5) { HouseholdLean = .4, TouristBasisPoints = 400, VisitMinutes = 20, SpecialPlace = true },
            new ShoppingProfile(OfficeSupply, PlaceKind.Shop, 25, 60, 15, 1, 3, 2500, 1.5) { CommuterWeight = .5, VisitMinutes = 15, SpecialPlace = true },
            new ShoppingProfile(Bank, PlaceKind.Shop, 60, 35, 10, 1, 1, 500, .5) { CommuterWeight = .4, VisitMinutes = 20, SpecialPlace = true },
            new ShoppingProfile(Clinic, PlaceKind.Shop, 80, 45, 15, 1, 1, 5000, .6) { TouristBasisPoints = 20, CommuterWeight = .2, VisitMinutes = 35, SpecialPlace = true },
            new ShoppingProfile(TravelAgency, PlaceKind.Shop, 30, 90, 20, 1, 1, 15000, 1.2) { IncomeLean = .8, CommuterWeight = 0, VisitMinutes = 25, SpecialPlace = true },
            new ShoppingProfile(Casino, PlaceKind.Leisure, 25, 21, 7, 1, 2, 5000, 1) { TouristBasisPoints = 500, IncomeLean = .5, MinimumAge = 21, VisitMinutes = 120, EarliestMinute = 1140, SpecialPlace = true },
        };

        static ShoppingRules()
        {
            for (int i = 0; i < Rows.Length; i++) Rows[i].Index = i;
        }

        public static IReadOnlyList<ShoppingProfile> Profiles => Rows;

        public static ShoppingProfile? For(string? type)
        {
            foreach (var row in Rows) if (row.Type == type) return row;
            return null;
        }

        public static double IncomeLevel(int baseIncomeCents) => Math.Max(-1, Math.Min(1, Math.Log(Math.Max(1, baseIncomeCents) / 20000.0, 2)));

        public static double PriceCare(ShoppingProfile profile, double incomeLevel, bool tourist, Holiday? holiday = null)
            => (holiday?.PriceCare ?? 1) * profile.PriceAversion * Math.Pow(2, -.6 * incomeLevel) * (tourist ? TouristPriceCare : 1);

        public static double WillingShare(double ratio, double care) => ratio <= 1 ? 1 : Math.Exp(-care * Math.Pow(ratio - 1, 1.5));

        public static bool Takes(ShoppingProfile profile, CitizenState person, double incomeLevel, int seed, int householdSize = 1)
        {
            int age = person.Identity.Age;
            if (age < profile.MinimumAge || age > profile.MaximumAge) return false;
            double household = 1 + profile.HouseholdLean * Math.Min(3, Math.Max(0, householdSize - 1));
            double persona = profile.Type == Toys && person.Identity.Persona == Persona.Parent ? 1.5 : 1;
            double share = Math.Min(1, profile.SharePercent / 100.0 * Math.Pow(2, profile.IncomeLean * incomeLevel) * household * persona);
            return Uniform(seed, person.Identity.Id, profile.Type, "takes", 0) < share;
        }

        public static double VisitorChance(ShoppingProfile profile, CitizenState person, double incomeLevel, double demandGain, int seed, Holiday? holiday = null)
        {
            double chance;
            double group = person.IsVisitor ? VisitorTable.GroupOf(person.Identity.Id, seed).Weight(profile.Type) : 1;
            if (CitySpending.Tourist(person) || holiday?.Themed(profile.Type) == true)
                chance = profile.TouristBasisPoints / 10000.0 * Math.Pow(2, profile.IncomeLean * incomeLevel) * group;
            else
                chance = profile.CommuterWeight > 0 && Takes(profile, person, incomeLevel, seed)
                    ? 7.0 / profile.Need.IntervalDays * CommuterShare / CommuterWorkdaysPerWeek * profile.CommuterWeight * group : 0;
            return Math.Min(1, chance * (1 + demandGain) * (holiday != null && (CitySpending.Tourist(person) || holiday.Themed(profile.Type)) ? holiday.DemandFor(profile.Type) : 1));
        }

        public static bool VisitorWants(ShoppingProfile profile, CitizenState person, double incomeLevel, double demandGain, int day, int seed, double gain = 1, Holiday? holiday = null)
            => person.Identity.Age >= profile.MinimumAge && person.Identity.Age <= profile.MaximumAge
                && Uniform(seed, person.Identity.Id, profile.Type, "visitor", day) < gain * VisitorChance(profile, person, incomeLevel, demandGain, seed, holiday);

        public static double Stars(ShoppingProfile profile, double servicePercent, double priceRatio, int seats)
        {
            if (!profile.Show) return 0;
            double stars = .8 * (servicePercent - 50) / 50 + (priceRatio > 1 ? 1 - priceRatio : .5 * (1 - priceRatio));
            if (profile.SeatsPerScreen > 0) stars += .5 * Math.Log(Math.Max(1, seats / profile.SeatsPerScreen) / UsualScreens, 2);
            return Math.Max(-1, Math.Min(1, stars));
        }

        public static IReadOnlyList<PurchaseLine> PartyBasket(ShoppingProfile profile, IReadOnlyList<ShopOffer> offers, string personId, double incomeLevel, bool tourist,
            Money ceiling, int day, int seed, out Money companions, Holiday? holiday = null, double ease = 1, double help = 0)
        {
            companions = Money.Zero;
            var own = Basket(profile, offers, personId, incomeLevel, tourist, ceiling, day, seed, holiday, ease, help);
            if (own.Count == 0 || !profile.Show) return own;
            var all = new List<PurchaseLine>(own);
            int party = 1 + (int)(Uniform(seed, personId, profile.Type, "party", day) * profile.LargestParty);
            for (int i = 1; i < party; i++)
                foreach (var line in Basket(profile, offers, personId + "+" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), incomeLevel, tourist, ceiling, day, seed, holiday))
                { all.Add(line); companions += line.Price; }
            return all;
        }

        public static double ShowStart(ShoppingProfile profile, string personId, int day, int seed)
        {
            if (profile.EarliestMinute >= 1200) return profile.EarliestMinute + Math.Floor(Uniform(seed, personId, "show", "start", day) * LateArrivalMinutes);
            double at = Uniform(seed, personId, "show", "start", day) * ShowHours;
            for (int hour = 12; hour < 22; hour++) if ((at -= ShowHour(hour)) < 0) return hour * 60;
            return 1200;
        }
        private const double ShowHours = 2 * .5 + 4 * .75 + 4;
        private static double ShowHour(int hour) => hour < 14 ? .5 : hour < 18 ? .75 : 1;

        public static IReadOnlyList<PurchaseLine> Basket(ShoppingProfile profile, IReadOnlyList<ShopOffer> offers, string personId, double incomeLevel, bool tourist,
            Money ceiling, int day, int seed, Holiday? holiday = null, double ease = 1, double help = 0)
        {
            var lines = new List<PurchaseLine>();
            double care = ease * PriceCare(profile, incomeLevel, tourist, holiday);
            string Key(int item) => profile.ItemKey(item);
            var left = ceiling;
            bool entry = false;
            for (int i = 0; i < offers.Count && !entry; i++)
            {
                var offer = offers[i];
                if (!offer.Entry) continue;
                entry = true;
                if (offer.Units < 1 || offer.Price > left || Uniform(seed, personId, Key(-1), "accept", day) >= WillingShare(offer.Ratio, care)) return lines;
                lines.Add(new PurchaseLine(offer.ItemId, offer.Price, true)); left -= offer.Price;
            }
            int wanted = profile.MinimumItems + (int)(Uniform(seed, personId, profile.Type, "items", day) * (profile.MaximumItems - profile.MinimumItems + 1));
            double ratio = ShoppingMarket.PriceRatio(offers);
            if (ratio < 1) wanted = (int)Math.Floor(wanted * (1 + .5 * profile.PriceAversion * (1 - ratio)) + Uniform(seed, personId, profile.Type, "more", day));
            if (help > 0 && Uniform(seed, personId, profile.Type, "helped", day) < ShopHelpers.MoreItemChance * help) wanted++;
            var taken = new int[offers.Count];
            var weights = new double[offers.Count];
            int range = 0;
            foreach (var offer in offers) if (offer.Main && !offer.Entry && offer.Units > 0) range++;
            double found = FoundShare(range, profile.FullRange);
            found += (1 - found) * ShopHelpers.FindsRestShare * help;
            for (int n = lines.Count; n < wanted; n++)
            {
                if (found < 1 && Uniform(seed, personId, Key(n), "found", day) >= found) continue;
                double all = 0;
                for (int i = 0; i < offers.Count; i++)
                {
                    var offer = offers[i];
                    weights[i] = offer.Entry || offer.Units <= taken[i] || offer.Price > left || lines.Count == 0 && !offer.Main ? 0
                        : Appeal(profile, offer, incomeLevel, help) * WillingShare(offer.Ratio, care) / (1 + 2 * taken[i]);
                    all += weights[i];
                }
                if (!(all > 0)) break;
                double at = Uniform(seed, personId, Key(n), "pick", day) * all;
                int chosen = offers.Count - 1;
                for (int i = 0; i < offers.Count; i++) { at -= weights[i]; if (at < 0) { chosen = i; break; } }
                while (weights[chosen] == 0) chosen--;
                if (Uniform(seed, personId, Key(n), "accept", day) >= WillingShare(offers[chosen].Ratio, care)) continue;
                taken[chosen]++; left -= offers[chosen].Price;
                lines.Add(new PurchaseLine(offers[chosen].ItemId, offers[chosen].Price, lines.Count == 0));
            }
            if (lines.Count > 0 && profile.MaximumItems <= 3) AddExtra();
            return lines;

            void AddExtra()
            {
                double all = 0;
                for (int i = 0; i < offers.Count; i++)
                    all += weights[i] = offers[i].Entry || offers[i].Main || offers[i].Units <= taken[i] || offers[i].Price > left ? 0
                        : Appeal(profile, offers[i], incomeLevel, help) * WillingShare(offers[i].Ratio, care);
                if (Uniform(seed, personId, profile.Type, "extra", day) >= ExtraItemChance * Math.Min(1, all)) return;
                double at = Uniform(seed, personId, profile.Type, "extra-pick", day) * all;
                int chosen = -1;
                for (int i = 0; i < offers.Count && (chosen < 0 || at >= 0); i++) { at -= weights[i]; if (weights[i] > 0) chosen = i; }
                lines.Add(new PurchaseLine(offers[chosen].ItemId, offers[chosen].Price, false));
            }
        }

        private static double FoundShare(int range, int full) => .4 + .6 * Math.Min(1, range / (double)full);

        private static double Appeal(ShoppingProfile profile, ShopOffer offer, double incomeLevel, double help)
        {
            double tilt = Math.Pow((double)offer.NormalPrice.Units / Money.FromCents(profile.TypicalItemCents).Units, profile.DearItemTilt + .5 * incomeLevel + ShopHelpers.DearerTilt * help);
            return offer.Main ? tilt : offer.Fit * Math.Min(1, tilt) * Math.Min(1, (double)Money.FromCents(profile.TypicalItemCents).Units / offer.NormalPrice.Units);
        }

        public static Money TypicalSpend(ShoppingProfile profile, string personId, double incomeLevel, int day, int seed)
        {
            int items = profile.MinimumItems + (int)(Uniform(seed, personId, profile.Type, "items", day) * (profile.MaximumItems - profile.MinimumItems + 1));
            return Money.FromCents((long)(items * profile.TypicalItemCents * Math.Pow(2, .4 * incomeLevel)));
        }

        internal static double Uniform(int seed, string person, string key, string purpose, int day)
            => (StableRandom.Finish(StableRandom.AppendDecimal(StableRandom.Append(StableRandom.Append(StableRandom.Append(StableRandom.Append(
                StableRandom.Append(StableRandom.Begin(seed), person), ":shopping:"), key), ':'), purpose), day)) + .5) / (uint.MaxValue + 1.0);
    }

    public sealed class ShopView
    {
        internal ShopView(Place place, ShoppingProfile profile, bool served, int range, double ratio, double service, double load, bool luxury, double stars = 0)
        { Stars = stars; Place = place; Profile = profile; Served = served; Range = range; Ratio = ratio; Service = service; Load = load; Luxury = luxury; }
        public Place Place { get; }
        public ShoppingProfile Profile { get; }
        public bool Served { get; }
        public int Range { get; }
        public double Ratio { get; }
        public double Service { get; }
        public double Load { get; }
        public bool Luxury { get; }
        public double Stars { get; }
        public double LuxuryStreet { get; internal set; }
        public bool Department { get; internal set; }
        public double Elegance { get; internal set; }
        public double Help { get; internal set; }
        public double HelpNow { get; internal set; }
        public IReadOnlyList<FreeExtra> Extras { get; internal set; } = Array.Empty<FreeExtra>();
        internal double PriceEase => 1 - GrandShops.EleganceEase * Math.Max(0, Elegance);
        internal double StationMetres { get; set; }
        internal ShopView[] Alone => alone ??= new[] { this };
        private ShopView[]? alone;
        internal int StoreMask { get; set; }
        internal int MainType { get; set; }
        internal int NearbyTypesMask { get; set; }
        public double DemandGain => ShoppingRules.LuxuryDemandGain * LuxuryStreet + ShoppingRules.ShowDemandGain * Math.Max(0, Stars)
            + GrandShops.EleganceDemandGain * Math.Max(0, Elegance);
        public double Ad { get; internal set; }
    }

    public sealed class ShoppingMarket
    {
        public const double DistanceScaleMetres = 600, ChoiceSpread = .5, OutsideOption = -4, CompanionPull = .5, AdReach = .3, AdPull = .2;
        public const int OutsideRange = 10;
        public const double TravelMargin = 1.5, TravelSlackMinutes = 5, LongestTravelMinutes = 180;
        public const double LuxuryItemMultiple = 1.5;
        private readonly double clockRate;
        private readonly LabourMarketState? labour;
        private readonly List<Place> portals = new List<Place>();
        private readonly Dictionary<string, List<ShopView>> byType = new Dictionary<string, List<ShopView>>(StringComparer.Ordinal);
        private readonly Dictionary<string, ShopView> byPlace = new Dictionary<string, ShopView>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<ShopView>> departments = new Dictionary<string, List<ShopView>>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> bestGain = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<StoreManagerErrandKind, List<Place>> errands = new Dictionary<StoreManagerErrandKind, List<Place>>();
        private static readonly IReadOnlyList<Place> NoErrands = Array.Empty<Place>();

        internal ShoppingMarket(IReadOnlyList<Place> places, IPurchaseMarket? market, double walkMetresPerMinute, double clockRate, RivalMoves? rivals = null, int seed = 0, LabourMarketState? labour = null)
        {
            WalkMetresPerMinute = walkMetresPerMinute > 0 ? walkMetresPerMinute : 80; this.clockRate = clockRate; this.labour = labour;
            var shopAddresses = new HashSet<string>(StringComparer.Ordinal);
            foreach (var place in places)
            {
                if (PortalPlaces.Is(place)) portals.Add(place);
                if (place.Kind == PlaceKind.Shop && BusinessTypes.AddressKey(place.Id) is { } key) shopAddresses.Add(key);
            }
            foreach (var place in places)
            {
                var errand = StoreManagers.ErrandKindForPlace(place.BusinessType);
                if (errand == StoreManagerErrandKind.None) continue;
                bool include = place.Kind == PlaceKind.Shop
                    || place.Kind == PlaceKind.Work && StoreManagers.IsWholesalerType(place.BusinessType)
                        && (BusinessTypes.AddressKey(place.Id) is not { } workKey || !shopAddresses.Contains(workKey));
                if (!include) continue;
                if (!errands.TryGetValue(errand, out var bucket)) errands.Add(errand, bucket = new List<Place>());
                bucket.Add(place);
            }
            var offers = market as IShopOffers;
            var grand = market as IGrandShops;
            var leisure = LeisureVenues.Ids(places);
            foreach (var place in places)
            {
                var profile = ShoppingRules.For(place.BusinessType);
                if (profile == null || !LeisureVenues.Sells(place, profile, leisure)) continue;
                if (offers != null && offers.LeftToGame(place.Id)) continue;
                bool served = offers != null && market!.Serves(place.Id);
                ShopView view;
                bool empty = false;
                if (served)
                {
                    var list = offers!.Offers(place.Id);
                    int range = 0;
                    foreach (var offer in list) if (offer.Units > 0 && offer.Main) range++;
                    empty = range == 0;
                    if (empty && (grand == null || !ConnectedShops.Goods(profile.Type))) continue;
                    double ratio = PriceRatio(list), service = offers.ServicePercent(place.Id);
                    view = new ShopView(place, profile, true, range, ratio, service, offers.Load(place.Id), profile.Luxury || Dear(list, profile),
                        ShoppingRules.Stars(profile, service, ratio, profile.Show ? offers.Seats(place.Id) : 0));
                }
                else view = new ShopView(place, profile, false, OutsideRange, rivals?.PriceFactor(place.Id, seed) ?? 1, 50 + (rivals?.ExtraService(place.Id, seed) ?? 0), 0, profile.Luxury);
                if (served) view.Ad = offers!.AdStrength(place.Id);
                byPlace.Add(place.Id, view);
                if (!empty)
                {
                    if (!byType.TryGetValue(profile.Type, out var row)) byType.Add(profile.Type, row = new List<ShopView>());
                    row.Add(view); view.StoreMask = 1 << profile.Index;
                }
                view.MainType = profile.Index;
                if (!served || grand == null || profile.Kind != PlaceKind.Shop) continue;
                var setting = grand.Setting(place.Id);
                Furnish(view, setting);
                if (ConnectedShops.Goods(profile.Type)) AddDepartments(view, grand, setting, empty);
                if (empty && view.StoreMask == 0) byPlace.Remove(place.Id);
            }
            var grid = new Dictionary<(int X, int Z), List<ShopView>>();
            foreach (var view in byPlace.Values)
            {
                var cell = NearbyCell(view.Place.Position);
                if (!grid.TryGetValue(cell, out var bucket)) grid.Add(cell, bucket = new List<ShopView>(4));
                bucket.Add(view);
            }
            foreach (var view in byPlace.Values)
            {
                var cell = NearbyCell(view.Place.Position);
                int mask = 0, neighbours = 0;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue((cell.X + dx, cell.Z + dz), out var bucket)) continue;
                        for (int i = 0; i < bucket.Count; i++)
                        {
                            var other = bucket[i];
                            double distance = Position.Distance(other.Place.Position, view.Place.Position);
                            if (distance <= ShoppingRules.NearbyMetres) mask |= other.StoreMask;
                            if (view.Luxury && other.Luxury && !ReferenceEquals(other, view) && distance <= ShoppingRules.LuxuryStreetMetres) neighbours++;
                        }
                    }
                view.NearbyTypesMask = mask;
                if (view.Luxury) view.LuxuryStreet = 1 - Math.Pow(2, -neighbours / 2.0);
            }
            foreach (var view in byPlace.Values) view.StationMetres = StationMetres(view.Place.Position);
            foreach (var store in departments.Values)
                foreach (var view in store)
                {
                    var main = byPlace[view.Place.Id];
                    view.StoreMask = main.StoreMask; view.MainType = main.MainType; view.NearbyTypesMask = main.NearbyTypesMask; view.StationMetres = main.StationMetres;
                    if (view.Luxury) view.LuxuryStreet = main.LuxuryStreet;
                }
            foreach (var row in byType.Values)
                foreach (var view in row) bestGain[view.Profile.Type] = Math.Max(view.DemandGain, DemandGain(view.Profile.Type));
        }

        private static void Furnish(ShopView view, ShopSetting setting)
        {
            view.Help = setting.Help; view.HelpNow = setting.HelpNow;
            view.Extras = setting.Extras ?? Array.Empty<FreeExtra>();
            if (view.Luxury) view.Elegance = GrandShops.Elegance(setting);
        }

        private void AddDepartments(ShopView main, IGrandShops grand, ShopSetting setting, bool empty)
        {
            var store = new List<ShopView>();
            if (!empty) store.Add(main);
            foreach (var profile in ShoppingRules.Profiles)
            {
                if (profile.Type == main.Profile.Type || !ConnectedShops.Goods(profile.Type)) continue;
                var list = grand.Department(main.Place.Id, profile.Type);
                int range = 0;
                foreach (var offer in list) if (offer.Units > 0 && offer.Main) range++;
                if (!GrandShops.IsDepartment(profile, range)) continue;
                var view = new ShopView(main.Place, profile, true, range, PriceRatio(list), main.Service, main.Load, profile.Luxury || Dear(list, profile)) { Ad = main.Ad, Department = true };
                Furnish(view, setting);
                if (!byType.TryGetValue(profile.Type, out var row)) byType.Add(profile.Type, row = new List<ShopView>());
                row.Add(view); store.Add(view); main.StoreMask |= 1 << profile.Index;
            }
            if (store.Count > (empty ? 0 : 1)) departments.Add(main.Place.Id, store);
        }

        internal IReadOnlyList<ShopView> Store(string placeId) => departments.TryGetValue(placeId, out var store) ? store
            : byPlace.TryGetValue(placeId, out var view) ? view.Alone : Array.Empty<ShopView>();

        private static (int X, int Z) NearbyCell(Position at)
            => ((int)Math.Floor(at.X / ShoppingRules.NearbyMetres), (int)Math.Floor(at.Z / ShoppingRules.NearbyMetres));

        public double WalkMetresPerMinute { get; }
        internal HolidayCalendar? Holidays { get; set; }
        public IEnumerable<string> Types => byType.Keys;
        public ShopView? Find(string placeId) => byPlace.TryGetValue(placeId, out var view) ? view : null;
        public bool Sells(string type) => byType.ContainsKey(type);
        public double DemandGain(string type) => bestGain.TryGetValue(type, out double best) ? best : 0;
        internal IReadOnlyList<Place> ErrandPlaces(StoreManagerErrandKind kind)
            => errands.TryGetValue(kind, out var list) ? list : NoErrands;

        internal bool AnyNear(string type, Position at, double metres)
        {
            if (byType.TryGetValue(type, out var row)) foreach (var view in row) if (Position.Distance(at, view.Place.Position) <= metres) return true;
            return false;
        }

        public static double PriceRatio(IReadOnlyList<ShopOffer> offers)
        {
            double sum = 0; int count = 0;
            foreach (var offer in offers) if (offer.Entry) return offer.Ratio; else if (offer.Units > 0 && offer.Main) { sum += offer.Ratio; count++; }
            return count == 0 ? 1 : sum / count;
        }

        private static bool Dear(IReadOnlyList<ShopOffer> offers, ShoppingProfile profile)
        {
            double sum = 0; int count = 0;
            foreach (var offer in offers) if (!offer.Entry && offer.Main) { sum += offer.NormalPrice.Units; count++; }
            return count > 0 && profile.LuxuryWhenDear && sum / count >= LuxuryItemMultiple * Money.FromCents(profile.TypicalItemCents).Units;
        }

        internal double TravelMinutes(CitizenState person, Position from, Position to)
            => Math.Ceiling(TravelMargin * FirstRoutines.FastestMinutes(person.Preferences, from, to, WalkMetresPerMinute, clockRate, portals) + TravelSlackMinutes);

        internal double StationMetres(Position at) => portals.Count == 0 ? 0 : FirstRoutines.Nearest(at, portals);

        internal double TravelMinutes(CitizenState person, Position from, double fromStation, ShopView to)
            => Math.Ceiling(TravelMargin * FirstRoutines.FastestMinutes(person.Preferences, from, to.Place.Position, WalkMetresPerMinute, clockRate, fromStation + to.StationMetres) + TravelSlackMinutes);

        internal double Utility(ShopView view, double metres, double care, string lastVenue, double level = 0)
        {
            double value = -metres * (1 - AdReach * view.Ad) * (1 - GrandShops.EleganceReach * Math.Max(0, view.Elegance)) / DistanceScaleMetres + AdPull * view.Ad + .3 * Math.Log(1 + view.Range, 2) + .8 * (view.Service - 50) / 50
                - Math.Max(0, view.Load - .8) * (view.Place.Id == lastVenue ? 2.5 : 5) + view.LuxuryStreet + ShoppingRules.ShowPull * view.Stars;
            value += GrandShops.ElegancePull * view.Elegance * (view.Elegance > 0 ? 1 + .5 * level : 1) - (view.Department ? GrandShops.DepartmentPenalty : 0) + ShopHelpers.Pull * view.Help;
            value += view.Ratio > 1 ? -2 * care * view.PriceEase * Math.Pow(view.Ratio - 1, 1.5) : care * (1 - view.Ratio);
            return view.Place.Id == lastVenue ? value + view.Profile.Loyalty + ShopHelpers.Loyalty * view.Help : value;
        }

        internal ShopView? Choose(ShoppingProfile profile, Position anchor, double withinMetres, double care, string lastVenue, string personId, int day, int seed,
            Func<ShopView, bool> open, Func<ShopView, double>? companions = null, double level = 0, CitizenState? person = null)
        {
            if (!byType.TryGetValue(profile.Type, out var row)) return null;
            bool departments = GrandShops.BuysInDepartments(profile, personId, seed);
            double playerPreference = LabourCustomerEffect.PlayerShopPreference(labour, person, day, level);
            double playerUtilityShift = playerPreference == 1.0 ? 0.0 : ChoiceSpread * Math.Log(playerPreference);
            ShopView? best = null; double bestValue = double.NegativeInfinity;
            foreach (var view in row)
            {
                double metres = Position.Distance(anchor, view.Place.Position);
                if (metres > withinMetres || view.Department && !departments || !open(view) || view.Served && ShopQuality.Avoids(personId, view.Service, seed)) continue;
                double value = Utility(view, metres, care, lastVenue, level);
                if (person != null && view.Extras.Count > 0)
                    value += FreeExtras.Loyalty * (view.Place.Id == lastVenue ? 1 : FreeExtras.FirstVisitShare) * FreeExtras.Appeal(view.Extras, view.Luxury, person.Identity, person.Traits, level, seed);
                if (view.Served && playerUtilityShift != 0.0) value += playerUtilityShift;
                if (value < OutsideOption) continue;
                if (companions != null) value += companions(view);
                value -= ChoiceSpread * Math.Log(-Math.Log(ShoppingRules.Uniform(seed, personId, view.Place.Id, "venue", day)));
                if (value > bestValue) { best = view; bestValue = value; }
            }
            return best;
        }
    }
}
