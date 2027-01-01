using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AI.Citizens;
using AI.Customers.CustomerEntries;
using BigAmbitions.Items;
using Buildings;
using Buildings.Retail.Businesses.Gym;
using Buildings.Retail.Businesses.Hairdresser;
using Buildings.Retail.Simulation;
using Entities;
using HarmonyLib;
using Helpers;
using Helpers.BusinessSimulation;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal sealed class NativeSalePath : IPurchaseNative
    {
        private static BuildingRegistration? selling;
        private static NativeSalePath? current;
        private static MethodInfo? process, refill, capacity, accepts, quiet;
        private static bool settingUp;
        private static bool patched;
        private const string PatchId = "persistentcity.sale-path";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static bool DeferRefillWhileSelling(object[] __args)
        {
            if (selling == null) return true;
            if (current != null && __args.Length == 1 && __args[0] is ItemInstance instance) current.refills.Add(instance);
            return false;
        }

        private static bool DecidedPrice(string itemName, float price, ref bool __result)
        {
            if (current == null || !current.decided || !Money.TryFromNative(price, out var asked)) return true;
            foreach (var line in current.Basket)
                if (line.ItemId == itemName && line.Price == asked) { __result = true; return false; }
            return true;
        }

        private static bool BoothAlreadyDirty() => !settingUp;

        private static bool EnsurePatched()
        {
            if (patched) return true;
            refill ??= AccessTools.Method(typeof(ReStockingHelper), "RefillSingleItemWithLimit", new[] { typeof(ItemInstance) });
            accepts ??= AccessTools.Method(typeof(CitizenData), "IsPriceAcceptable", new[] { typeof(string), typeof(float) });
            if (refill == null || accepts == null) return false;
            patches.Patch(accepts, prefix: new HarmonyMethod(typeof(NativeSalePath), nameof(DecidedPrice)) { priority = Priority.First });
            quiet ??= AccessTools.Method(typeof(NightclubBusinessSimulator), "AddDirtToDJBoothsInUse", Type.EmptyTypes);
            if (quiet == null) return false;
            patches.Patch(quiet, prefix: new HarmonyMethod(typeof(NativeSalePath), nameof(BoothAlreadyDirty)));
            patches.Patch(refill, prefix: new HarmonyMethod(typeof(NativeSalePath), nameof(DeferRefillWhileSelling)) { priority = Priority.First });
            patched = true;
            return true;
        }

        internal static void Unpatch()
        {
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }
        internal static bool IsSelling(BuildingRegistration reg) => ReferenceEquals(selling, reg);

        private readonly object save;
        private readonly BuildingRegistration reg;
        private readonly BusinessType type;
        private readonly CustomerEntry? claimed;
        private readonly string? fee;
        private readonly int hour;
        private readonly bool decided;
        internal readonly Dictionary<string, object?> Evidence = new Dictionary<string, object?>(StringComparer.Ordinal);
        private readonly List<(List<CargoInstance> list, CargoInstance[] cargo, int[] amounts, float[] prices)> stock = new List<(List<CargoInstance>, CargoInstance[], int[], float[])>();
        private static CollectionVersionReader<Dictionary<string, ItemInstance>>? furnitureVersion;
        private static bool furnitureVersionBound;
        private static readonly CargoInstance[] EmptyCargo = Array.Empty<CargoInstance>();
        private static readonly int[] EmptyAmounts = Array.Empty<int>();
        private static readonly float[] EmptyPrices = Array.Empty<float>();
        private Dictionary<string, ItemInstance>? itemMap;
        private int itemCount = -1, itemVersion;
        private string[]? itemIds;
        private int ordersBefore = -1, claimedSlot = -1;
        private readonly List<ItemInstance> refills = new List<ItemInstance>();

        private NativeSalePath(object save, BuildingRegistration reg, BusinessType type, PurchaseFamily family, CustomerEntry? claimed, string? fee, IReadOnlyList<PurchaseLine> basket,
            bool decided = false)
        { this.decided = decided; this.save = save; this.reg = reg; this.type = type; Family = family; this.claimed = claimed; this.fee = fee; Basket = basket; hour = SaveGameManager.Current.Hour; }

        public PurchaseFamily Family { get; }
        public IReadOnlyList<PurchaseLine> Basket { get; }
        public int ServedThisHour { get; internal set; }
        public int CapacityThisHour { get; internal set; }
        public int? NativeHourlyCount { get; internal set; }
        internal int StaffedCapacity { get; private set; }
        internal static bool PlayerInside(BuildingRegistration reg)
            => BuildingManager.IsInsideBuilding && BuildingManager.Instance != null && ReferenceEquals(BuildingManager.Instance.buildingRegistration, reg);

        internal static PurchaseFamily FamilyOf(BusinessSimulator? simulator)
        {
            var t = simulator?.GetType();
            return t == typeof(FullServiceBusinessSimulator) ? PurchaseFamily.FullService
                : t == typeof(SelfServiceBusinessSimulator) ? PurchaseFamily.SelfService
                : t == typeof(HairdresserBusinessSimulator) ? PurchaseFamily.Hairdresser
                : t == typeof(GymBusinessSimulator) ? PurchaseFamily.Gym
                : t == typeof(CinemaTheaterBusinessSimulator) ? PurchaseFamily.CinemaTheater
                : t == typeof(NightclubBusinessSimulator) ? PurchaseFamily.Nightclub : PurchaseFamily.Unsupported;
        }

        internal static bool FoodOwned(BuildingRegistration reg)
            => NativeFoodOwnership.Row(NativeFoodMarket.PlaceId(reg))?.OwnsHour(NativeFoodOwnership.Hour) == true;

        internal static int NativeEntriesThisHour(BuildingRegistration reg)
        {
            var save = SaveGameManager.Current;
            int count = 0;
            foreach (var entry in CustomerEntriesHelper.GetEntriesByAddress(reg.Address) ?? new List<CustomerEntry>())
                if (entry?.spawnTime != null && entry.spawnTime.Day == save.Day && entry.spawnTime.Hour == save.Hour) count++;
            return count;
        }

        internal static NativeSalePath? PrepareBasket(BuildingRegistration reg, IReadOnlyList<PurchaseLine> basket, out string refusal)
        {
            var type = BusinessTypeHelper.GetData(reg.businessTypeName);
            var family = FamilyOf(type?.simulator);
            refusal = type == null || !ConnectedShops.Connects(reg.businessTypeName, family) ? "Shop is not connected to the shopping rules" : "";
            return refusal.Length > 0 ? null : new NativeSalePath(SaveGameManager.Current, reg, type!, family, null,
                PurchaseAdapters.For(family).AppendsEntranceFee ? NativeShelves.Entry(reg, type!, family) : null, basket, decided: true);
        }

        internal static NativeSalePath? Prepare(BuildingRegistration reg, out PurchaseFamily family, out string refusal)
        {
            var basket = new List<PurchaseLine>(); family = PurchaseFamily.Unsupported; refusal = "";
            var type = BusinessTypeHelper.GetData(reg.businessTypeName);
            family = FamilyOf(type?.simulator);
            if (type == null || family == PurchaseFamily.Unsupported) { refusal = "Unsupported simulator " + (type?.simulator?.GetType().FullName ?? "none"); return null; }
            var adapter = PurchaseAdapters.For(family);
            var save = SaveGameManager.Current;
            CustomerEntry? claimed = null;
            if (!FoodOwned(reg))
                foreach (var entry in CustomerEntriesHelper.GetEntriesByAddress(reg.Address) ?? new List<CustomerEntry>())
                    if (entry != null && !entry.completed && entry.spawnTime != null && entry.spawnTime.Day == save.Day && entry.spawnTime.Hour == save.Hour
                        && entry.order?.entries != null && entry.order.entries.Count > 0 && entry.order.entries.Count <= 32)
                    { claimed = entry; break; }
            string? fee = adapter.AppendsEntranceFee && type.hasEntranceFee ? BusinessTypeHelper.GetEntranceFeeNameForBusinessType(type) : null;
            if (fee != null && !Line(fee, reg, true, basket)) { refusal = "Entrance fee " + fee + " has no supported price"; return null; }
            if (claimed != null && RloOverrule.QuotesClaimedLines(RloOverrules.Living.Current.State))
            {
                foreach (var entry in claimed.order.entries)
                    if (entry == null || !Line(entry.itemName, reg, IsTicket(entry.itemName), basket)) { refusal = "Claimed entry has an unpriced line"; return null; }
            }
            else if (adapter.TicketFirst)
            {
                string? ticket = reg.cachedAvailableProducts?.FirstOrDefault(p => IsTicket(p) && Price(p, reg).HasValue);
                if (ticket == null || !Line(ticket, reg, true, basket)) { refusal = "No priced ticket to write an entry for"; return null; }
            }
            else
            {
                string? product = reg.cachedAvailableProducts?.FirstOrDefault(p => p != fee && !IsTicket(p) && Price(p, reg).HasValue);
                if (product == null || !Line(product, reg, false, basket)) { refusal = "No priced product to write an entry for"; return null; }
            }
            return new NativeSalePath(save, reg, type, family, claimed, fee, basket);
        }

        private static bool IsTicket(string item) => ItemsGetter.GetByName(item)?.HasTag(BigAmbitions.Tags.TagRef.Itemtag.isticket) == true;
        private static Money? Price(string item, BuildingRegistration reg)
            => Money.TryFromNative(ItemHelper.GetPrice(item, reg), out var price) ? price : (Money?)null;
        private static bool Line(string item, BuildingRegistration reg, bool mandatory, List<PurchaseLine> basket)
        {
            var price = Price(item, reg);
            if (!price.HasValue) return false;
            basket.Add(new PurchaseLine(item, price.Value, mandatory)); return true;
        }

        internal bool Claimed => claimed != null;
        internal bool Adult { get; set; } = true;
        internal IReadOnlyList<FreeExtra> Given { get; private set; } = Array.Empty<FreeExtra>();
        internal string SimulatorName => type.simulator.GetType().Name;

        public PurchaseNativeOutcome Sell(IReadOnlyList<PurchaseLine> lines)
        {
            process ??= AccessTools.Method(typeof(RetailBusinessSimulator), "ProcessCustomer", new[] { typeof(CustomerEntry) });
            if (process == null) return PurchaseNativeOutcome.Interrupted("RetailBusinessSimulator.ProcessCustomer(CustomerEntry) not found");
            var customer = new CustomerEntry { spawnTime = TimeHelper.Now(), order = new Order {
                entries = lines.Where(l => l.ItemId != fee || !l.Mandatory).Select(l => new OrderEntry { itemName = l.ItemId }).ToList(),
                customerDemandTypes = claimed?.order.customerDemandTypes != null ? new List<string>(claimed.order.customerDemandTypes) : ShopExpectations.For(reg) } };
            var friends = lines.Where(l => l.ItemId == fee && l.Mandatory).Skip(1).Select(l => new OrderEntry { itemName = l.ItemId, price = ItemHelper.GetPrice(l.ItemId, reg),
                available = true, priceAccceptable = true, paid = true, processed = true }).ToArray();
            customer.order.entries.AddRange(friends);
            int orders = reg.unprocessedCompletedOrders.Count;
            var simulator = UnityEngine.Object.Instantiate(type.simulator);
            Exception? failure = null;
            try
            {
                if (decided && !EnsurePatched()) return PurchaseNativeOutcome.Interrupted("Sale hooks not found");
                settingUp = decided;
                try { simulator.SetUp(reg, hour); }
                finally { settingUp = false; }
                if (!ReferenceEquals(save, SaveGameManager.Current) || SaveGameManager.Current.Hour != hour || !reg.RentedByPlayer
                    || !reg.HasEstablishedBusiness || !BusinessHelper.IsBusinessOpen(reg) || !decided && BuildingManager.IsInsideBuilding
                    || lines.Any(l => Price(l.ItemId, reg) != l.Price))
                    return PurchaseNativeOutcome.Interrupted("Save, hour, opening, player position or a price changed during native setup");
                if (Family == PurchaseFamily.CinemaTheater && BusinessHelper.ShouldWarnTheaterHasNoActors(reg))
                    return PurchaseNativeOutcome.Refused(PurchaseRefusal.VenueNotReady, "Theatre has no actors");
                capacity ??= AccessTools.Method(typeof(RetailBusinessSimulator), "GetMaxCustomerCapacityThisHour");
                if (capacity == null || capacity.GetParameters().Length != 0)
                    return PurchaseNativeOutcome.Interrupted("RetailBusinessSimulator.GetMaxCustomerCapacityThisHour() not found");
                int staffed = Convert.ToInt32(capacity.Invoke(simulator, null));
                StaffedCapacity = staffed;
                if (!decided) Evidence["staffedCapacityThisHour"] = staffed;
                if (Family == PurchaseFamily.CinemaTheater ? ServedThisHour + PurchaseContract.Guests(Basket) > staffed : staffed <= 0)
                    return PurchaseNativeOutcome.Refused(PurchaseRefusal.VenueFull, "Venue served its staffed capacity this hour (" + staffed + ")");
                if (!EnsurePatched()) return PurchaseNativeOutcome.Interrupted("ReStockingHelper.RefillSingleItemWithLimit(ItemInstance) not found");
                Capture();
                refills.Clear();
                selling = reg; current = this;
                try { process.Invoke(simulator, new object[] { customer }); }
                catch (Exception error) { failure = error is TargetInvocationException { InnerException: { } inner } ? inner : error; }
            }
            finally
            {
                selling = null; current = null;
                UnityEngine.Object.Destroy(simulator);
            }
            bool completed = customer.order.completed;
            int added = reg.unprocessedCompletedOrders.Count - orders;
            if (!decided)
            {
                Evidence["orderCompleted"] = completed; Evidence["ordersAdded"] = added;
                Evidence["entries"] = customer.order.entries.Select(e => new { e.itemName, e.price, e.available, e.priceAccceptable, e.paid }).ToArray();
                if (failure != null) Evidence["nativeException"] = failure.Message;
            }
            if (failure == null && !completed && added == 0 && customer.order.entries.All(e => !e.processed && !e.paid || friends.Contains(e)))
                return PurchaseNativeOutcome.Refused(PurchaseRefusal.VenueNotReady, "Native processor skipped the order (" + PurchaseAdapters.For(Family).NotReady + ")");
            if (added != 1 || !completed)
                throw new InvalidOperationException("Native order booking is uncertain (" + added + " orders added)", failure);
            var paid = new List<PurchaseLine>();
            var skipped = new List<string>();
            foreach (var entry in customer.order.entries)
            {
                if (!entry.paid || ItemsGetter.GetByName(entry.itemName)?.HasTag(BigAmbitions.Tags.TagRef.Itemtag.isbag) == true) continue;
                if (entry.price == 0f) continue;
                if (Money.TryFromNative(entry.price, out var price)) paid.Add(new PurchaseLine(entry.itemName, price, entry.itemName == fee));
                else skipped.Add(entry.itemName);
            }
            if (!decided && skipped.Count > 0) Evidence["unpricedPaidEntries"] = skipped;
            if (claimed != null)
            {
                claimed.completed = true;
                var list = CustomerEntriesHelper.GetEntriesByAddress(reg.Address);
                claimedSlot = list?.IndexOf(claimed) ?? -1;
                if (claimedSlot >= 0) list!.RemoveAt(claimedSlot);
                if (!decided)
                {
                    Evidence["claimedEntryRetired"] = claimedSlot >= 0;
                    Evidence["sameHourRegenerationMayAddOneEntry"] = claimedSlot >= 0;
                }
            }
            return PurchaseNativeOutcome.Processed(paid, skipped.Count);
        }

        private static CollectionVersionReader<Dictionary<string, ItemInstance>>? FurnitureVersion()
        {
            if (!furnitureVersionBound)
            {
                furnitureVersion = CollectionVersionReader<Dictionary<string, ItemInstance>>.Bind(out _);
                furnitureVersionBound = true;
            }
            return furnitureVersion;
        }

        private void Capture()
        {
            stock.Clear(); ordersBefore = reg.unprocessedCompletedOrders.Count;
            if (reg.itemInstances == null || reg.itemInstances.Count > 2000) throw new InvalidOperationException("Unsupported native item list.");
            foreach (var instance in reg.itemInstances.Values)
            {
                var list = instance?.cargoInstances;
                if (list == null) continue;
                int count = list.Count;
                if (count == 0)
                {
                    stock.Add((list, EmptyCargo, EmptyAmounts, EmptyPrices));
                    continue;
                }
                var cargo = new CargoInstance[count];
                var amounts = new int[count];
                var prices = new float[count];
                for (int i = 0; i < count; i++)
                {
                    var c = list[i];
                    cargo[i] = c;
                    amounts[i] = c?.amount ?? 0;
                    prices[i] = c?.pricePerUnit ?? 0f;
                }
                stock.Add((list, cargo, amounts, prices));
            }
            var versionReader = FurnitureVersion();
            itemMap = reg.itemInstances;
            itemCount = reg.itemInstances.Count;
            if (versionReader != null)
            {
                itemVersion = versionReader.Read(reg.itemInstances);
                itemIds = null;
            }
            else itemIds = reg.itemInstances.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        public void Commit()
        {
            var pending = refills.ToArray();
            refills.Clear();
            int done = 0;
            foreach (var instance in pending)
            {
                try { refill!.Invoke(null, new object[] { instance }); done++; }
                catch (Exception error) { if (!decided) Evidence["refillFailed"] = (error is TargetInvocationException { InnerException: { } inner } ? inner : error).Message; }
            }
            if (!decided) Evidence["refillsReplayed"] = done;
            else Given = NativeDepartments.HandOut(reg, Adult);
        }

        public void Undo()
        {
            refills.Clear();
            if (ordersBefore < 0) return;
            var versionReader = FurnitureVersion();
            bool sameItems = itemIds == null && versionReader != null
                ? ReferenceEquals(reg.itemInstances, itemMap) && reg.itemInstances.Count == itemCount && versionReader.Read(reg.itemInstances) == itemVersion
                : itemIds != null && ReferenceEquals(reg.itemInstances, itemMap) && reg.itemInstances.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(itemIds, StringComparer.Ordinal);
            if (!sameItems)
                throw new InvalidOperationException("Building items changed during the sale; restore refused.");
            foreach (var (list, cargo, amounts, prices) in stock)
            {
                list.Clear(); list.AddRange(cargo);
                for (int i = 0; i < cargo.Length; i++) if (cargo[i] != null) { cargo[i].amount = amounts[i]; cargo[i].pricePerUnit = prices[i]; }
            }
            int added = reg.unprocessedCompletedOrders.Count - ordersBefore;
            if (added < 0) throw new InvalidOperationException("Native orders were removed during the sale; restore refused.");
            reg.unprocessedCompletedOrders.RemoveRange(ordersBefore, added);
            if (claimed != null)
            {
                claimed.completed = false;
                var list = CustomerEntriesHelper.GetEntriesByAddress(reg.Address);
                if (claimedSlot >= 0 && list != null && !list.Contains(claimed)) list.Insert(Math.Min(claimedSlot, list.Count), claimed);
            }
            if (!decided) Evidence["nativeRestored"] = true;
        }
    }

    internal sealed class NativePurchaseMarket : IPurchaseMarket, IShopOffers, IShopFloor, IGrandShops
    {
        private readonly IDictionary<string, string> receipts;
        private readonly Action<Action> guarded;
        private readonly Dictionary<string, BuildingRegistration> served = new Dictionary<string, BuildingRegistration>(StringComparer.Ordinal);
        private readonly List<string> venues = new List<string>();
        private readonly Dictionary<string, int> soldThisHour = new Dictionary<string, int>(StringComparer.Ordinal);
        private long refreshedHour = long.MinValue, soldHour = long.MinValue;
        private int prunedDay = int.MinValue;
        private static NativePurchaseMarket? taking;
        private readonly object? save = SaveGameManager.Current;
        private readonly HashSet<string> owned = new HashSet<string>(StringComparer.Ordinal);
        private readonly ShopQueues queues = new ShopQueues();
        private bool queuesRestored;
        private readonly ShopHours hours = new ShopHours();
        private readonly Func<bool> shopping;
        private readonly Dictionary<BuildingRegistration, (bool Open, IReadOnlyList<ShopOffer> Offers)> cachedOffers
            = new Dictionary<BuildingRegistration, (bool, IReadOnlyList<ShopOffer>)>();
        private int cachedOffersFrame = int.MinValue;

        internal NativePurchaseMarket(IDictionary<string, string> receipts, Action<Action> guarded, Func<bool> shopping)
        {
            this.shopping = shopping ?? throw new ArgumentNullException(nameof(shopping));
            taking = this;
            this.receipts = receipts ?? throw new ArgumentNullException(nameof(receipts));
            this.guarded = guarded ?? throw new ArgumentNullException(nameof(guarded));
        }

        internal static void Release() => taking = null;

        internal static bool TakesBatch(BuildingRegistration reg, long hour)
        {
            var market = taking;
            if (market == null || !ReferenceEquals(market.save, SaveGameManager.Current) || !market.shopping() || !Connected(reg)) return false;
            foreach (var entry in CustomerEntriesHelper.GetEntriesByAddress(reg.Address) ?? new List<CustomerEntry>())
                if (entry?.spawnTime != null && entry.spawnTime.Hour == hour % 24) entry.completed = true;
            return true;
        }

        private static bool Connected(BuildingRegistration reg)
            => reg.RentedByPlayer && reg.HasEstablishedBusiness && !NativeSalePath.FoodOwned(reg)
                && ConnectedShops.Connects(reg.businessTypeName, NativeSalePath.FamilyOf(BusinessTypeHelper.GetData(reg.businessTypeName)?.simulator));

        public bool LeftToGame(string venueId) { Refresh(); return owned.Contains(venueId) && !served.ContainsKey(venueId); }

        public IReadOnlyList<ShopOffer> Offers(string venueId)
        {
            Refresh();
            if (!served.TryGetValue(venueId, out var reg) || !Connected(reg)) return Array.Empty<ShopOffer>();
            if (NativeSalePath.PlayerInside(reg))
                return NativeShelves.Read(reg, NativeSalePath.FamilyOf(BusinessTypeHelper.GetData(reg.businessTypeName)?.simulator));
            int frame = UnityEngine.Time.frameCount;
            if (frame != cachedOffersFrame) { cachedOffers.Clear(); cachedOffersFrame = frame; }
            bool open = BusinessHelper.IsBusinessOpen(reg);
            if (cachedOffers.TryGetValue(reg, out var entry) && entry.Open == open)
                return entry.Offers;
            var read = NativeShelves.Read(reg, NativeSalePath.FamilyOf(BusinessTypeHelper.GetData(reg.businessTypeName)?.simulator));
            cachedOffers[reg] = (open, read);
            return read;
        }

        public IReadOnlyList<ShopOffer> Department(string venueId, string type) => NativeDepartments.Offers(Offers(venueId), type);

        public ShopSetting Setting(string venueId)
        {
            Refresh();
            if (!served.TryGetValue(venueId, out var reg) || reg.satisfaction == null) return default;
            var space = NativeBuildingLimit.Space(reg);
            return new ShopSetting(reg.satisfaction.facility, space?.Fitting ?? 0, space?.Wanted ?? 0, NativeDepartments.Extras(reg), NativeShopHelpers.Help(reg), NativeShopHelpers.Help(reg, SaveGameManager.Current.Hour));
        }

        public IReadOnlyList<FreeExtra> GivenOut { get; private set; } = Array.Empty<FreeExtra>();

        public int ServicePercent(string venueId)
        {
            Refresh();
            var rating = served.TryGetValue(venueId, out var reg) ? reg.satisfaction : null;
            return rating == null ? 50 : (int)Math.Round(NativeBuildingLimit.Comfort(reg!) * ShopQuality.Rating(rating.customerService, rating.cleanliness, rating.facility));
        }

        public double AdStrength(string venueId)
        {
            Refresh();
            return served.TryGetValue(venueId, out var reg) && reg.promotion != null ? ShopQuality.AdStrength(reg.promotion.marketing) : 0;
        }

        public int Seats(string venueId) { Refresh(); return served.TryGetValue(venueId, out var reg) ? Math.Max(0, reg.customerCapacity) : 0; }

        public double Load(string venueId)
        {
            Refresh();
            return served.TryGetValue(venueId, out var reg) ? hours.Load(PurchaseContract.Building(venueId), Hour(), receipts, reg.customerCapacity) : 0;
        }

        public IDictionary<string, string> Receipts => receipts;
        public void Guarded(Action unit) => guarded(unit);
        public IReadOnlyList<string> Venues { get { Refresh(); return venues; } }
        public bool Serves(string venueId) { Refresh(); return served.ContainsKey(venueId); }

        private static long Hour()
        {
            var save = SaveGameManager.Current;
            return save == null ? long.MinValue : save.Day * 24L + save.Hour;
        }

        private void Refresh()
        {
            long hour = Hour();
            if (hour == refreshedHour) return;
            refreshedHour = hour;
            served.Clear(); venues.Clear(); owned.Clear(); cachedOffers.Clear();
            var controllers = CityManager.Instance?.cityBuildingControllers;
            if (controllers == null) return;
            foreach (var c in controllers)
            {
                var reg = c?.buildingRegistration;
                if (reg == null || !reg.RentedByPlayer || !reg.HasEstablishedBusiness || NativeSalePath.FoodOwned(reg)) continue;
                string shop = NativeFoodMarket.PlaceId(reg);
                owned.Add(shop); owned.Add(Leisure(shop));
                if (Connected(reg)) foreach (var id in new[] { shop, Leisure(shop) }) if (!served.ContainsKey(id)) { served.Add(id, reg); venues.Add(id); }
            }
        }

        private static string Leisure(string shop) => shop.Substring(0, shop.Length - ":shop".Length) + ":leisure";

        public IPurchaseNative? Open(PurchaseRequest request, out PurchaseRefusal refusal, out string reason)
        {
            refusal = PurchaseRefusal.None; reason = "";
            int day = (int)(request.Minute / 1440);
            if (day != prunedDay) { prunedDay = day; PurchaseContract.Prune(receipts, day); }
            if (!Serves(request.VenueId) || !served.TryGetValue(request.VenueId, out var reg))
            { refusal = PurchaseRefusal.Unsupported; reason = "Not a supported player business"; return null; }
            if (!BusinessHelper.IsBusinessOpen(reg)) { refusal = PurchaseRefusal.Closed; reason = "Closed"; return null; }
            cachedOffers.Remove(reg);
            string place = NativeFoodMarket.PlaceId(reg);
            var native = NativeSalePath.PrepareBasket(reg, request.Basket ?? Array.Empty<PurchaseLine>(), out string why);
            if (native == null) { refusal = PurchaseRefusal.VenueNotReady; reason = why; return null; }
            string building = PurchaseContract.Building(NativeFoodMarket.PlaceId(reg));
            int sold = Sold(building, request.Minute / 60);
            native.ServedThisHour = sold + (native.Family == PurchaseFamily.CinemaTheater ? NativeShopFloor.Waiting(reg) : 0);
            native.Adult = request.Adult;
            native.CapacityThisHour = Math.Max(0, reg.customerCapacity);
            native.NativeHourlyCount = NativeSalePath.NativeEntriesThisHour(reg);
            if (!queuesRestored) { queuesRestored = true; queues.Restore(receipts, shop => served.TryGetValue(shop, out var known) ? hours.Capacity(shop, known.customerCapacity) : 0); }
            bool line = native.Family != PurchaseFamily.CinemaTheater;
            int perHour = 0;
            return new Counted(native, staffed => { hours.SawCapacity(place, staffed); perHour = staffed; }, delta =>
            {
                cachedOffers.Remove(reg);
                soldThisHour.TryGetValue(building, out int now); soldThisHour[building] = Math.Max(0, now + delta);
                if (!line) return;
                if (delta > 0) queues.Join(building, request.Minute, delta, perHour); else queues.Leave(building, -delta, perHour);
            }) { WaitMinutes = line ? queues.Wait(building, request.Minute) : (double?)null, Given = extras => GivenOut = extras };
        }

        private int Sold(string building, long hour)
        {
            if (hour != soldHour)
            {
                soldThisHour.Clear(); soldHour = hour;
                foreach (var pair in PurchaseContract.ServedInHour(receipts, hour)) soldThisHour[pair.Key] = pair.Value;
            }
            return soldThisHour.TryGetValue(building, out int sold) ? sold : 0;
        }

        internal static bool Welcomes(BuildingRegistration reg)
            => taking != null && ReferenceEquals(taking.save, SaveGameManager.Current) && taking.shopping() && Connected(reg);

        internal static List<(string Resident, long Minute, int Guests)> Present(BuildingRegistration reg, long from)
            => taking == null ? new List<(string, long, int)>() : PurchaseContract.Since(taking.receipts, PurchaseContract.Building(NativeFoodMarket.PlaceId(reg)), from);

        public IFloorVisit? Receive(PurchaseRequest request, Func<ShopGuest> guest)
        {
            if (request.Basket == null || !Serves(request.VenueId) || !served.TryGetValue(request.VenueId, out var reg) || !NativeShopFloor.IsOpen(reg)) return null;
            var type = BusinessTypeHelper.GetData(reg.businessTypeName);
            var family = NativeSalePath.FamilyOf(type?.simulator);
            string place = NativeFoodMarket.PlaceId(reg), building = PurchaseContract.Building(place);
            if (family == PurchaseFamily.CinemaTheater && Sold(building, request.Minute / 60) + NativeShopFloor.Waiting(reg) + PurchaseContract.Guests(request.Basket) > hours.Capacity(place, reg.customerCapacity)) return null;
            string? entry = NativeShelves.Entry(reg, type!, family);
            cachedOffers.Remove(reg);
            return NativeShopFloor.Welcome(reg, family, request.Basket, entry, guest,
                count =>
                {
                    cachedOffers.Remove(reg);
                    GivenOut = count > 0 ? NativeDepartments.HandOut(reg, request.Adult) : Array.Empty<FreeExtra>();
                    long hour = (long)SaveGameManager.Current.Day * 24 + SaveGameManager.Current.Hour;
                    bool counted = hour != soldHour;
                    int before = Sold(building, hour);
                    if (!counted) soldThisHour[building] = before + count;
                });
        }

        private sealed class Counted : IPurchaseNative, IPurchaseQueue
        {
            private readonly NativeSalePath inner; private readonly Action<int> count, staffed;
            private int counted;
            public double? WaitMinutes { get; internal set; }
            internal Action<IReadOnlyList<FreeExtra>>? Given;
            public Counted(NativeSalePath inner, Action<int> staffed, Action<int> count) { this.inner = inner; this.staffed = staffed; this.count = count; }
            public PurchaseFamily Family => inner.Family;
            public IReadOnlyList<PurchaseLine> Basket => inner.Basket;
            public int ServedThisHour => inner.ServedThisHour;
            public int CapacityThisHour => inner.CapacityThisHour;
            public int? NativeHourlyCount => inner.NativeHourlyCount;
            public PurchaseNativeOutcome Sell(IReadOnlyList<PurchaseLine> lines)
            {
                var outcome = inner.Sell(lines);
                staffed(inner.StaffedCapacity);
                if (outcome.Sold) count(counted = PurchaseContract.Guests(lines));
                return outcome;
            }
            public void Undo()
            {
                inner.Undo();
                if (counted > 0) { count(-counted); counted = 0; }
            }
            public void Commit() { inner.Commit(); Given?.Invoke(inner.Given); }
        }
    }
}
