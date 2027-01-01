using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AI.Citizens;
using AI.Customers.CustomerEntries;
using BigAmbitions.Characters;
using BigAmbitions.DayNightCycle;
using BigAmbitions.Items;
using BigAmbitions.Tags;
using Buildings;
using Buildings.BuildingTypes.Shared.Dirtiness;
using Characters.EmojiSystem;
using Entities;
using HarmonyLib;
using Helpers;
using PersistentCity.Core;
using Player.HUD.ItemWarningIcons;
using UI;
using UnityEngine;
using UnityEngine.UI;

namespace PersistentCity.Runtime
{
    internal static class NativeShopFloor
    {
        internal const int MostVisible = 40;
        private const double SpawnMinutes = 10, LongestVisitMinutes = 90, SeatedAfterMinutes = 30, BookedAfterMinutes = 2;
        private const float SpeakGapSeconds = 2.5f, SpeechSeconds = 4.5f, SpeakWithinSeconds = 8f, LookAgainSeconds = .15f;
        private const string PatchId = "persistentcity.shop-floor";
        private static readonly Harmony patches = new Harmony(PatchId);
        private static readonly List<Visit> visits = new List<Visit>();
        private static readonly List<Body> crowd = new List<Body>();
        private static readonly Dictionary<string, Visit> meals = new Dictionary<string, Visit>(StringComparer.Ordinal);
        private static readonly RecentRemarks lately = new RecentRemarks();
        private static readonly List<Speech> speeches = new List<Speech>();
        private static MethodInfo? leave;
        private static Func<string, CitizenIdentity?>? people;
        private static Action<string>? warn;
        private static object? save;
        private static BuildingRegistration? shop;
        private static Body? spawning;
        private static bool patched, drawing;
        private static double clock;
        private static float quietUntil;
        private static readonly List<CharacterEmojiExpression> shown = new List<CharacterEmojiExpression>();
        private static readonly List<BubbleBox> taken = new List<BubbleBox>();
        private static readonly List<Graphic> drawn = new List<Graphic>();
        private static readonly Vector3[] corners = new Vector3[4];
        private static BubbleBox reach = new BubbleBox(-170, -30, 170, 90);

        internal static long Arrived { get; private set; }
        internal static long Paid { get; private set; }
        internal static long LeftQueue { get; private set; }
        internal static long SoldAtOnce { get; private set; }
        internal static long EmptyHanded { get; private set; }
        internal static long Remarks { get; private set; }
        internal static long Unsaid { get; private set; }
        internal static double WaitedMinutes { get; private set; }
        internal static double VisitMinutes { get; private set; }

        private sealed class Speech { internal Customer Customer = null!; internal CustomerEntry Entry = null!; internal CustomerRemark Remark; internal string Product = ""; internal float At, LookAgain; }

        internal sealed class Body
        {
            internal CustomerEntry Entry = null!;
            internal CitizenIdentity? Identity;
            internal ShopGuest? Guest;
            internal IReadOnlyList<PurchaseLine> Asked = Array.Empty<PurchaseLine>();
            internal IReadOnlyList<PurchaseLine> Took = Array.Empty<PurchaseLine>();
            internal PurchaseFamily Family;
            internal Timestamp? Since;
            internal Customer? Customer;
            internal CitizenData? Citizen;
            internal double From, Waited, CompletedAt = -1;
            internal bool Crowd, Spawned, Done, Lost, LeftQueue, Spoken;
        }

        internal sealed class Visit : IFloorVisit
        {
            internal readonly List<Body> Bodies = new List<Body>();
            internal IReadOnlyList<PurchaseLine> Asked = Array.Empty<PurchaseLine>();
            internal PurchaseFamily Family;
            internal Action<int> Sold = _ => { };
            internal ResidentMeal? Meal;
            internal string Intent = "";
            internal FoodMealTicket? Ticket;
            internal IReadOnlyList<PurchaseLine> Took => Bodies.Count == 1 ? Bodies[0].Took : Bodies.SelectMany(b => b.Took).ToArray();
            public FloorStage Stage
            {
                get
                {
                    bool lost = false, queue = false, took = false;
                    foreach (var body in Bodies)
                    {
                        if (!body.Done) return FloorStage.Shopping;
                        lost |= body.Lost; queue |= body.LeftQueue; took |= body.Took.Count > 0;
                    }
                    return took ? FloorStage.Served : queue ? FloorStage.LeftQueue : lost ? FloorStage.Released : FloorStage.Served;
                }
            }
            public Money OwnPaid => Bodies.Count == 0 ? Money.Zero : Money.Sum(Bodies[0].Took.Select(l => l.Price));
            public IPurchaseNative Checkout => new FloorCheckout(Family, Asked, Took, Sold);
        }

        private static readonly Queue<string> heard = new Queue<string>();

        internal static object Report() => new
        {
            inside = shop?.BusinessName, crowd = crowd.Count, visits = visits.Count, meals = meals.Count, Arrived, Paid, LeftQueue, SoldAtOnce, EmptyHanded, Remarks, Unsaid,
            averageVisitMinutes = Paid == 0 ? 0 : VisitMinutes / Paid, averageWaitMinutes = Paid == 0 ? 0 : WaitedMinutes / Paid,
            people = visits.SelectMany(v => v.Bodies).Take(12).Select(b => (b.Identity?.Name ?? "company") + "|" + b.Customer?.citizenData?.Name + "|" + b.Customer?.tpc.appearanceSetter.data.name + "|"
                + b.Customer?.state + "|" + b.Waited.ToString("F1") + "/" + b.Guest?.PatienceMinutes.ToString("F1") + "|" + string.Join("+", b.Entry.order.entries.Select(e => e.itemName))).ToArray(),
            heard = heard.ToArray(),
        };

        internal static bool Attach(Func<string, CitizenIdentity?> find, Action<string> log, out string missing)
        {
            missing = "";
            people = find; warn = log; save = SaveGameManager.Current; Clear();
            if (patched) return true;
            var draw = AccessTools.Method(typeof(IndoorCustomerSpawner), "TrySpawnCustomer", Type.EmptyTypes);
            var spawn = AccessTools.Method(typeof(IndoorCustomerSpawner), "SpawnCustomer", new[] { typeof(CustomerEntry) });
            var citizen = AccessTools.Method(typeof(CitizenHelper), "CreateRandomCitizenDataFromNeighborhood", new[] { typeof(string) });
            var look = AccessTools.Method(typeof(Customer), "SetAppearance", Type.EmptyTypes);
            var price = AccessTools.Method(typeof(CitizenData), "IsPriceAcceptable", new[] { typeof(string), typeof(float) });
            var basket = AccessTools.Method(typeof(SelfServiceCustomer), "Init", Type.EmptyTypes);
            leave = AccessTools.Method(typeof(Customer), "InstantlyLeave", Type.EmptyTypes);
            missing = draw == null ? "IndoorCustomerSpawner.TrySpawnCustomer" : spawn == null ? "IndoorCustomerSpawner.SpawnCustomer"
                : citizen == null ? "CitizenHelper.CreateRandomCitizenDataFromNeighborhood" : look == null ? "Customer.SetAppearance"
                : price == null ? "CitizenData.IsPriceAcceptable" : basket == null ? "SelfServiceCustomer.Init" : leave == null ? "Customer.InstantlyLeave" : "";
            if (missing.Length > 0) return false;
            patches.Patch(draw, prefix: Hook(nameof(BeginDraw)), finalizer: Hook(nameof(EndDraw)));
            patches.Patch(spawn, prefix: Hook(nameof(BeginSpawn)), postfix: Hook(nameof(AfterSpawn)), finalizer: Hook(nameof(EndSpawn)));
            patches.Patch(citizen, postfix: Hook(nameof(NameCitizen)));
            patches.Patch(look, prefix: Hook(nameof(Dress)));
            patches.Patch(price, prefix: new HarmonyMethod(typeof(NativeShopFloor), nameof(AgreedPrice)) { priority = Priority.First });
            patches.Patch(basket, postfix: Hook(nameof(KeepWholeBasket)));
            patched = true;
            return true;
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(NativeShopFloor), name);

        internal static void Detach()
        {
            Clear(); people = null; save = null;
            if (!patched) return;
            patched = false;
            patches.UnpatchAll(PatchId);
        }

        private static void Clear()
        {
            visits.Clear(); crowd.Clear(); meals.Clear(); speeches.Clear(); lately.Clear(); shop = null; spawning = null; drawing = false;
        }

        private static bool TimeMachine => InstanceBehavior<UIs>.Instance?.timeMachine is { } machine && machine != null && machine.isRunning;

        private static bool Here(BuildingRegistration reg) => NativeSalePath.PlayerInside(reg) && !TimeMachine;

        internal static bool IsOpen(BuildingRegistration reg)
        {
            if (!patched || people == null || !ReferenceEquals(save, SaveGameManager.Current) || !Here(reg) || !BuildingManager.Instance.isOpen) return false;
            var type = BuildingManager.Instance.businessType;
            return type != null && type.spawnCustomers && !type.spawnCustomersOnlyOnEnter && visits.Count(v => v.Stage == FloorStage.Shopping) < MostVisible;
        }

        internal static int Waiting(BuildingRegistration reg)
            => Here(reg) ? visits.Where(v => v.Family == PurchaseFamily.CinemaTheater && v.Stage == FloorStage.Shopping).Sum(v => v.Bodies.Count) : 0;

        private static bool Governs(BuildingRegistration reg) => reg.RentedByPlayer && (NativeSalePath.FoodOwned(reg) || NativePurchaseMarket.Welcomes(reg));

        internal static bool Owns(Customer customer) => Find(customer.customerEntry) != null;

        internal static List<CustomerEntry>? Draw(Address address)
        {
            if (!drawing || !patched || people == null || !ReferenceEquals(save, SaveGameManager.Current)) return null;
            var reg = BuildingManager.Instance?.buildingRegistration;
            if (reg == null || reg.Address != address || !Governs(reg)) return null;
            var arrivals = new List<CustomerEntry>();
            foreach (var body in Bodies()) if (!body.Entry.completed && !body.Spawned && !body.Done) arrivals.Add(body.Entry);
            return arrivals;
        }

        private static IEnumerable<Body> Bodies()
        {
            foreach (var body in crowd) yield return body;
            foreach (var visit in visits) foreach (var body in visit.Bodies) yield return body;
        }

        private static Body? Find(CustomerEntry? entry)
        {
            if (entry == null) return null;
            foreach (var body in Bodies()) if (ReferenceEquals(body.Entry, entry)) return body;
            return null;
        }

        internal static Visit Welcome(BuildingRegistration reg, PurchaseFamily family, IReadOnlyList<PurchaseLine> basket, string? entry, Func<ShopGuest> describe, Action<int> sold)
        {
            var guest = describe();
            var visit = new Visit { Family = family, Asked = basket, Sold = sold };
            string? fee = PurchaseAdapters.For(family).AppendsEntranceFee ? entry : null;
            var expectations = ShopExpectations.For(reg);
            foreach (var lines in FloorCheckout.People(basket, entry))
            {
                bool first = visit.Bodies.Count == 0;
                visit.Bodies.Add(new Body
                {
                    Identity = first ? guest.Identity : null, Guest = first ? guest : null, Asked = lines, Family = family, From = Now(),
                    Entry = new CustomerEntry { spawnTime = TimeHelper.Now(), order = new Order { customerDemandTypes = new List<string>(expectations),
                        entries = lines.Where(l => l.ItemId != fee || !l.Mandatory).Select(l => new OrderEntry { itemName = l.ItemId }).ToList() } },
                });
            }
            visits.Add(visit);
            Arrived += visit.Bodies.Count;
            return visit;
        }

        internal static void Seat(BuildingRegistration reg, ResidentMeal meal, ShopGuest guest, FoodMealTicket? ticket)
        {
            if (meals.ContainsKey(meal.IntentId)) return;
            var visit = Welcome(reg, PurchaseFamily.FullService, PurchaseContract.FoodBasket(meal.ProductId, meal.Price, ticket?.Extras), null, () => guest, _ => { });
            visit.Meal = meal; visit.Intent = meal.IntentId; visit.Ticket = ticket;
            meals[meal.IntentId] = visit;
        }

        internal static FoodFloorStage StageOf(ResidentMeal meal)
        {
            if (!meals.TryGetValue(meal.IntentId, out var visit)) return FoodFloorStage.None;
            switch (visit.Stage)
            {
                case FloorStage.Shopping: return FoodFloorStage.Waiting;
                case FloorStage.LeftQueue: return FoodFloorStage.LeftQueue;
                case FloorStage.Served: return FoodFloorStage.Served;
                default: Forget(visit); return FoodFloorStage.None;
            }
        }

        internal static FoodMealTicket? TicketOf(ResidentMeal meal) => meals.TryGetValue(meal.IntentId, out var visit) ? visit.Ticket : null;

        internal static IReadOnlyList<PurchaseLine>? Take(ResidentMeal meal)
        {
            if (!meals.TryGetValue(meal.IntentId, out var visit)) return null;
            Forget(visit);
            return visit.Stage == FloorStage.Served ? visit.Took : null;
        }

        internal static void Release(ResidentMeal meal)
        {
            if (!meals.TryGetValue(meal.IntentId, out var visit)) return;
            Forget(visit);
            foreach (var body in visit.Bodies) if (!body.Done) SendAway(body);
        }

        private static void Forget(Visit visit) { visits.Remove(visit); if (visit.Intent.Length > 0) meals.Remove(visit.Intent); }

        private static double Now()
        {
            var current = SaveGameManager.Current;
            return current.Day * 1440.0 + current.Hour * 60.0 + current.Minute;
        }

        internal static void Update()
        {
            if (!patched || people == null) return;
            if (!ReferenceEquals(save, SaveGameManager.Current)) { Clear(); return; }
            double now = Now(), passed = Math.Max(0, Math.Min(5, now - clock));
            clock = now;
            var inside = BuildingManager.IsInsideBuilding && BuildingManager.Instance != null ? BuildingManager.Instance.buildingRegistration : null;
            if (inside != null && (TimeMachine || !Governs(inside))) inside = null;
            if (!ReferenceEquals(shop, inside))
            {
                if (shop != null) { foreach (var body in Bodies()) if (!body.Done) Close(body, shop); crowd.Clear(); speeches.Clear(); lately.Clear(); }
                shop = inside;
                if (shop != null) Fill(shop);
            }
            if (shop == null) { visits.RemoveAll(Settled); return; }
            foreach (var body in Bodies()) if (!body.Done) Follow(body, shop, now, passed);
            foreach (var visit in visits)
                if (visit.Meal != null && visit.Stage == FloorStage.Shopping && (visit.Meal.IntentId != visit.Intent || visit.Meal.Status != MealStatus.Serving))
                {
                    foreach (var body in visit.Bodies) if (!body.Done) SendAway(body);
                    meals.Remove(visit.Intent);
                }
            visits.RemoveAll(Settled);
            crowd.RemoveAll(body => body.Done);
            Speak();
        }

        private static bool Settled(Visit visit) => visit.Stage != FloorStage.Shopping
            && (visit.Meal == null || !meals.ContainsKey(visit.Intent) || visit.Meal.IntentId != visit.Intent || visit.Meal.Status != MealStatus.Serving && meals.Remove(visit.Intent));

        private static void Fill(BuildingRegistration reg)
        {
            var type = BuildingManager.Instance.businessType;
            var family = NativeSalePath.FamilyOf(type?.simulator);
            if (type == null || !type.spawnCustomers || family != PurchaseFamily.Gym && family != PurchaseFamily.Nightclub && family != PurchaseFamily.CinemaTheater || !NativePurchaseMarket.Welcomes(reg)) return;
            double now = Now();
            long stay = ShoppingRules.For(reg.businessTypeName)?.VisitMinutes ?? 60;
            string? ticket = family == PurchaseFamily.CinemaTheater ? NativeShelves.Entry(reg, type, family) : null;
            var present = NativePurchaseMarket.Present(reg, (long)now - stay);
            for (int i = present.Count - 1; i >= 0 && crowd.Count < MostVisible; i--)
                for (int guest = 0; guest < present[i].Guests && crowd.Count < MostVisible; guest++)
                {
                    var since = TimeHelper.Now();
                    since.AddMinutes(-(int)(now - present[i].Minute));
                    var entries = new List<OrderEntry>();
                    if (ticket != null) entries.Add(new OrderEntry { itemName = ticket, available = true, processed = true });
                    crowd.Add(new Body { Crowd = true, Family = family, From = present[i].Minute, Since = since, Identity = guest == 0 ? people!(present[i].Resident) : null,
                        Entry = new CustomerEntry { spawnTime = since, order = new Order { entries = entries } } });
                }
        }

        private static void Follow(Body body, BuildingRegistration reg, double now, double passed)
        {
            var order = body.Entry.order;
            if (!body.Spawned)
            {
                if (body.Entry.completed || now - body.From > SpawnMinutes && !body.Crowd || body.Crowd && now - body.From > 360) { body.Entry.completed = true; body.Done = body.Lost = true; }
                return;
            }
            var customer = body.Customer;
            bool gone = customer == null || !customer.gameObject.activeSelf || !ReferenceEquals(customer.customerEntry, body.Entry);
            if (body.Crowd)
            {
                Unbook(reg, order);
                body.Done = gone;
                return;
            }
            if (order.completed)
            {
                if (body.CompletedAt < 0) body.CompletedAt = now;
                bool booked = reg.unprocessedCompletedOrders.Exists(o => ReferenceEquals(o, order));
                if (!gone && !booked && now - body.CompletedAt < BookedAfterMinutes) return;
                if (!booked && Took(body).Count > 0) reg.unprocessedCompletedOrders.Add(order);
                if (!gone && body.Family == PurchaseFamily.CinemaTheater && customer!.tpc.isSittingOn == null && now - body.CompletedAt < SeatedAfterMinutes) return;
                Settle(body, reg, now);
                return;
            }
            if (gone) { Close(body, reg); return; }
            if (customer!.state == CustomerState.InWaitingLine || customer.state == CustomerState.MovingInWaitingLine) body.Waited += passed;
            bool counter = body.Family == PurchaseFamily.FullService || body.Family == PurchaseFamily.SelfService || body.Family == PurchaseFamily.Hairdresser;
            if (!counter || customer.state == CustomerState.BeingServed) return;
            double patience = body.Guest?.PatienceMinutes ?? ShopQueues.UsualMinutes;
            bool queue = body.Waited > patience;
            if (!queue && now - body.From < LongestVisitMinutes + patience) return;
            if (queue) { body.LeftQueue = true; LeftQueue++; }
            SendAway(body);
            RemoveEmpty(body, reg);
            if (!queue) { body.Lost = true; SoldAtOnce++; }
            else if (body.Guest != null) Say(body, CustomerRemarks.LeftQueue(body.Guest), .2f);
        }

        private static void Unbook(BuildingRegistration reg, Order order)
        {
            var orders = reg.unprocessedCompletedOrders;
            for (int i = orders.Count - 1; i >= 0; i--) if (ReferenceEquals(orders[i], order)) orders.RemoveAt(i);
        }

        private static void SendAway(Body body)
        {
            body.Done = true; body.Entry.completed = true;
            var customer = body.Customer;
            if (!body.Spawned || customer == null || !customer.gameObject.activeSelf || !ReferenceEquals(customer.customerEntry, body.Entry)) return;
            try { leave!.Invoke(customer, null); }
            catch (Exception error) { warn?.Invoke("A customer could not leave the queue: " + (error.InnerException ?? error).Message); }
        }

        private static void Settle(Body body, BuildingRegistration reg, double now)
        {
            var order = body.Entry.order;
            bool booked = false;
            for (int i = reg.unprocessedCompletedOrders.Count - 1; i >= 0; i--)
                if (ReferenceEquals(reg.unprocessedCompletedOrders[i], order)) { if (booked) reg.unprocessedCompletedOrders.RemoveAt(i); booked = true; }
            if (body.Family == PurchaseFamily.CinemaTheater)
                foreach (var entry in order.entries)
                    if (entry.available && entry.priceAccceptable && ItemsGetter.GetByName(entry.itemName)?.HasTag(TagRef.Itemtag.isticket) == true) entry.paid = entry.processed = true;
            if (booked) body.Took = Took(body);
            body.Done = true;
            if (body.Took.Count == 0) { EmptyHanded++; RemoveEmpty(body, reg); return; }
            Paid++; WaitedMinutes += body.Waited; VisitMinutes += now - body.From;
            if (body.Guest != null && !body.Spoken && CustomerRemarks.Leaving(body.Guest, Impression(reg), body.Waited, true, lately) is CustomerRemark remark)
                Say(body, remark, body.Family == PurchaseFamily.Gym ? 20 : .7f);
        }

        private static IReadOnlyList<PurchaseLine> Took(Body body)
        {
            var paid = new List<(string, Money)>();
            foreach (var entry in body.Entry.order.entries)
                if (entry.paid && entry.available && entry.priceAccceptable && Money.TryFromNative(entry.price, out var price)) paid.Add((entry.itemName, price));
            return FloorCheckout.Took(body.Asked, paid);
        }

        private static void Close(Body body, BuildingRegistration reg)
        {
            var order = body.Entry.order;
            body.Entry.completed = true; body.Done = true;
            if (body.Crowd) { Unbook(reg, order); return; }
            bool booked = reg.unprocessedCompletedOrders.Exists(o => ReferenceEquals(o, order));
            if (!booked && order.completed && Took(body).Count > 0) { reg.unprocessedCompletedOrders.Add(order); booked = true; }
            if (booked) body.Took = Took(body);
            if (body.Took.Count > 0) { Paid++; return; }
            body.Lost = true; SoldAtOnce++;
            if (order.completed && !booked) return;
            foreach (var entry in order.entries)
                if (entry.processed && !entry.paid && entry.available && entry.priceAccceptable && (ItemsGetter.GetByName(entry.itemName).type & ItemType.ServiceProduct) == 0)
                    new CargoInstance(entry.itemName, 1, entry.wholesalePrice).ReturnToAShelf(reg.Address);
            order.completed = true;
            RemoveEmpty(body, reg);
        }

        private static void RemoveEmpty(Body body, BuildingRegistration reg)
        {
            var order = body.Entry.order;
            if (order.entries.Count == 0 || body.Lost) Unbook(reg, order);
        }

        private static ShopImpression Impression(BuildingRegistration reg)
            => reg.satisfaction == null ? new ShopImpression(50, 50, 50) : new ShopImpression(reg.satisfaction.customerService, reg.satisfaction.cleanliness, (int)(NativeBuildingLimit.Comfort(reg) * reg.satisfaction.facility),
                reg.dirtSpots?.Exists(spot => spot.dirtiness >= BuildingCleanliness.DirtinessNeededToShowVisualDirt) == true);

        private static void Say(Body body, CustomerRemark remark, float delay)
        {
            if (body.Customer == null) return;
            body.Spoken = true;
            speeches.Add(new Speech { Customer = body.Customer, Entry = body.Entry, Remark = remark, Product = body.Guest?.Product ?? "", At = Time.time + delay });
        }

        private static void Speak()
        {
            for (int i = 0; i < speeches.Count; i++)
            {
                var speech = speeches[i];
                if (Time.time < speech.At) continue;
                bool gone = speech.Customer == null || !speech.Customer.gameObject.activeSelf || !ReferenceEquals(speech.Customer.customerEntry, speech.Entry);
                bool canSpeak = !gone && Time.time >= quietUntil && Time.time >= speech.LookAgain && HasRoom(speech.Customer!.tpc);
                if (!gone && !canSpeak && Time.time < speech.At + SpeakWithinSeconds)
                {
                    if (Time.time >= quietUntil && Time.time >= speech.LookAgain) speech.LookAgain = Time.time + LookAgainSeconds;
                    continue;
                }
                speeches.RemoveAt(i--);
                if (!canSpeak) { Unsaid++; continue; }
                quietUntil = Time.time + SpeakGapSeconds;
                var icon = speech.Remark.Mood == RemarkMood.Happy ? CharacterEmojiName.CommonGreenHappy
                    : speech.Remark.Mood == RemarkMood.Mixed ? CharacterEmojiName.CommonYellowNeutral : CharacterEmojiName.CommonRedAngry;
                try
                {
                    var person = speech.Customer!.tpc;
                    person.StartCoroutine(person.ShowExpression(icon, SpeechSeconds));
                    string text = Words(speech.Remark, speech.Product);
                    if (person.characterEmojiExpression != null) person.characterEmojiExpression.SetText(text, null);
                    heard.Enqueue(speech.Customer!.citizenData.Name + ": " + text);
                    if (heard.Count > 40) heard.Dequeue();
                    Remarks++;
                }
                catch (Exception error) { warn?.Invoke("A customer's remark could not be shown: " + error.Message); }
            }
        }

        private static bool HasRoom(ThirdPersonCharacter person)
        {
            var parent = InstanceBehavior<ItemWarningIconManager>.Instance?.emojiParent;
            var camera = GameManager.GetMainCamera();
            if (parent == null || camera == null) return true;
            parent.GetComponentsInChildren(false, shown);
            if (shown.Count == 0) return true;
            taken.Clear();
            foreach (var bubble in shown)
            {
                float scale = bubble.transform.lossyScale.x;
                if (bubble.inWorldTarget == null || scale <= 0) continue;
                bubble.GetComponentsInChildren(false, drawn);
                BubbleBox? covered = null;
                foreach (var graphic in drawn)
                {
                    graphic.rectTransform.GetWorldCorners(corners);
                    var part = new BubbleBox(corners[0].x, corners[0].y, corners[2].x, corners[2].y);
                    covered = covered?.Around(part) ?? part;
                }
                if (covered == null) continue;
                var at = bubble.transform.position;
                var full = covered.Value.From(at.x, at.y, scale);
                reach = reach.Around(full);
                taken.Add(full.At(at.x, at.y, parent.lossyScale.x));
            }
            var head = camera.WorldToScreenPoint(person.head.position);
            var wanted = reach.At(head.x, head.y, parent.lossyScale.x);
            foreach (var box in taken) if (box.Overlaps(wanted)) return false;
            return true;
        }

        private static string Words(CustomerRemark remark, string product)
        {
            string text = ModWords.Text(remark.Key, remark.English);
            return product.Length == 0 ? text : text.Replace("{0}", LocalizationHelper.GetItemLabel(product).ToString());
        }

        private static void BeginDraw() => drawing = true;
        private static void EndDraw() => drawing = false;

        private static void BeginSpawn(CustomerEntry customerEntry)
        {
            spawning = Find(customerEntry);
            if (spawning?.Since != null) customerEntry.spawnTime = spawning.Since;
        }

        private static void NameCitizen(CitizenData __result)
        {
            if (spawning == null || __result == null) return;
            spawning.Citizen = __result;
            var identity = spawning.Identity;
            if (identity == null) return;
            __result.Name = identity.Name; __result.Gender = identity.Female ? Gender.Female : Gender.Male;
            __result.Age = Mathf.Clamp(identity.Age, 18, 85) * DaysPerYear;
        }

        private static int DaysPerYear => SaveGameManager.Current?.gameVariables.daysPerYear ?? 60;

        private static void AfterSpawn(CustomerEntry customerEntry)
        {
            var body = spawning;
            if (body == null) return;
            for (int i = IndoorCustomerSpawner.Customers.Count - 1; i >= 0 && body.Customer == null; i--)
                if (ReferenceEquals(IndoorCustomerSpawner.Customers[i]?.customerEntry, customerEntry)) body.Customer = IndoorCustomerSpawner.Customers[i];
            body.Spawned = body.Customer != null;
            if (body.Spawned && body.Guest != null && body.Family != PurchaseFamily.Gym && shop != null
                && CustomerRemarks.Arrival(body.Guest, Impression(shop), lately) is CustomerRemark remark) Say(body, remark, 1.5f);
        }

        private static void EndSpawn() => spawning = null;

        private static bool Dress(Customer __instance)
        {
            var identity = Find(__instance.customerEntry)?.Identity;
            if (identity == null) return true;
            var state = UnityEngine.Random.state;
            try
            {
                PhysicalPedestrians.Pick(__instance.tpc.appearanceSetter, identity, DaysPerYear);
                if (__instance.tpc.appearanceSetter.data.elements == null || __instance.tpc.appearanceSetter.data.elements.Count == 0) return true;
                __instance.tpc.appearanceSetter.UpdateVisuals();
                return false;
            }
            catch (Exception error) { warn?.Invoke("A customer keeps the game's random look: " + error.Message); return true; }
            finally { UnityEngine.Random.state = state; }
        }

        private static bool AgreedPrice(CitizenData __instance, string itemName, float price, ref bool __result)
        {
            if (visits.Count == 0 || !Money.TryFromNative(price, out var asked)) return true;
            foreach (var visit in visits)
                foreach (var body in visit.Bodies)
                {
                    if (!ReferenceEquals(body.Citizen, __instance)) continue;
                    foreach (var line in body.Asked) if (line.ItemId == itemName) { __result = asked <= line.Price; return false; }
                    return true;
                }
            return true;
        }

        private static void KeepWholeBasket(SelfServiceCustomer __instance)
        {
            var body = Find(__instance.customerEntry);
            if (body == null || body.Crowd || __instance.order.entries.Count >= body.Asked.Count) return;
            foreach (var line in body.Asked)
                if (!__instance.order.entries.Exists(e => e.itemName == line.ItemId) || body.Asked.Count(l => l.ItemId == line.ItemId) > __instance.order.entries.Count(e => e.itemName == line.ItemId))
                    __instance.order.entries.Add(new OrderEntry { itemName = line.ItemId });
        }
    }
}
