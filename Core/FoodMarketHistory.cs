using System;
using System.Collections.Generic;
using System.Linq;

namespace PersistentCity.Core
{
    public sealed class FoodBuyerDistrict
    {
        public string DistrictId { get; set; } = "";
        public long Purchases { get; set; }
    }
    public sealed class FoodProductSales
    {
        private bool opaqueIdentity;
        public bool HasOpaqueIdentity() => opaqueIdentity;
        public void PreserveOpaqueIdentity() => opaqueIdentity = true;
        public string ProductId { get; set; } = "";
        public long Purchases { get; set; }
        public Money Revenue { get; set; }
        public long[] PurchaseMeals { get; set; } = new long[4];
    }
    public sealed class FoodShopDay
    {
        public bool StockoutObserved { get; set; }
        public MealPeriodCauses PeriodCauses { get; set; } = new MealPeriodCauses();
        public int Day { get; set; }
        public string PlaceId { get; set; } = "";
        public string BusinessId { get; set; } = "";
        public long OffersConsidered { get; set; }
        public long ChosenOffers { get; set; }
        public long PriceRejections { get; set; }
        public long AccessRejections { get; set; }
        public long ClosedRejections { get; set; }
        public long StockRejections { get; set; }
        public long StaffRejections { get; set; }
        public long ServiceRejections { get; set; }
        public long UnknownEvidence { get; set; }
        public long PreferredAlternatives { get; set; }
        public long Purchases { get; set; }
        public long ExistingStopPurchases { get; set; }
        public Money Revenue { get; set; }
        public long[] PurchaseHours { get; set; } = new long[24];
        public long[] PurchaseMeals { get; set; } = new long[4];
        public List<FoodProductSales> ProductSales { get; set; } = new List<FoodProductSales>();
        public List<FoodBuyerDistrict> BuyerDistricts { get; set; } = new List<FoodBuyerDistrict>();
    }
    public sealed partial class FoodCommerce
    {
        private readonly Dictionary<(int Day, string PlaceId, string BusinessId), FoodShopDay> historyByKey = new Dictionary<(int, string, string), FoodShopDay>();
        private List<FoodShopDay>? historySource;
        private int historyIndexedCount = -1;
        private int historyPrunedThroughDay = int.MinValue;

        private void EnsureHistoryIndex()
        {
            var rows = state.History;
            if (ReferenceEquals(historySource, rows) && historyIndexedCount == rows.Count) return;
            historyByKey.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var key = (row.Day, row.PlaceId, row.BusinessId);
                if (!historyByKey.ContainsKey(key)) historyByKey.Add(key, row);
            }
            historySource = rows;
            historyIndexedCount = rows.Count;
            historyPrunedThroughDay = int.MinValue;
        }

        private FoodShopDay? FindShopDay(string place, string business, int day)
        {
            EnsureHistoryIndex();
            return historyByKey.TryGetValue((day, place, business), out var row) ? row : null;
        }

        private FoodShopDay ShopDay(string place, string business, int day)
        {
            EnsureHistoryIndex();
            var rows = state.History;
            if (day > historyPrunedThroughDay)
            {
                int cutoff = day - 13;
                int kept = 0;
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (row.Day < cutoff)
                    {
                        var removedKey = (row.Day, row.PlaceId, row.BusinessId);
                        if (historyByKey.TryGetValue(removedKey, out var indexed) && ReferenceEquals(indexed, row))
                            historyByKey.Remove(removedKey);
                        continue;
                    }
                    if (kept != i) rows[kept] = row;
                    kept++;
                }
                if (kept != rows.Count) rows.RemoveRange(kept, rows.Count - kept);
                historyIndexedCount = rows.Count;
                historyPrunedThroughDay = day;
            }
            var key = (day, place, business);
            if (historyByKey.TryGetValue(key, out var history)) return history;
            history = new FoodShopDay { Day = day, PlaceId = place, BusinessId = business };
            rows.Add(history);
            historyByKey.Add(key, history);
            historyIndexedCount = rows.Count;
            return history;
        }
        private static FoodBusiness RecordedBusiness(IReadOnlyList<FoodBusiness> businesses, string id)
        {
            for (int i = 0; i < businesses.Count; i++) if (businesses[i].Id == id) return businesses[i];
            throw new InvalidOperationException("Sequence contains no matching element");
        }
        private void RecordChoices(FoodIntent intent, IReadOnlyList<FoodBusiness> businesses, MealKind period)
        {
            string? cachedBusinessId = null;
            FoodBusiness? cachedShop = null;
            FoodShopDay? cachedRow = null;
            var choices = intent.Choices;
            int periodOffset = (int)MealRhythm.Period(period) * 4;
            for (int i = 0; i < choices.Count; i++)
            {
                var choice = choices[i];
                FoodBusiness shop;
                FoodShopDay? row;
                if (cachedBusinessId != null && string.Equals(cachedBusinessId, choice.BusinessId, StringComparison.Ordinal))
                {
                    shop = cachedShop!;
                    if (shop.AlternativeKind == FoodAlternativeKind.Rival) continue;
                    row = cachedRow!;
                }
                else
                {
                    shop = RecordedBusiness(businesses, choice.BusinessId);
                    cachedBusinessId = choice.BusinessId;
                    cachedShop = shop;
                    if (shop.AlternativeKind == FoodAlternativeKind.Rival) { cachedRow = null; continue; }
                    row = cachedRow = ShopDay(shop.PlaceId, shop.Id, intent.Day);
                }
                row.OffersConsidered++;
                string reason = choice.Reason;
                int cause = reason == "No staffed counter" ? 0 : reason.StartsWith("Out of stock", StringComparison.Ordinal) ? 1
                    : reason == "Closed or too late" ? 3
                    : reason == "Service unavailable" || reason.Contains("queue") || reason.Contains("Service and return") ? 2 : -1;
                if (cause >= 0 && !choice.ScoreCents.HasValue)
                {
                    int cell = periodOffset + cause;
                    if (row.PeriodCauses.Counts[cell] < MealPeriodCauses.MaximumCount) row.PeriodCauses.Counts[cell]++;
                    if (cause == 1) row.StockoutObserved = true;
                }
                if (reason.StartsWith("Chosen:", StringComparison.Ordinal) && intent.Status == FoodIntentStatus.Travelling) row.ChosenOffers++;
                else if (choice.ScoreCents.HasValue) row.PreferredAlternatives++;
                else if (reason == "Over allowance") row.PriceRejections++;
                else if (reason == "No staffed counter") row.StaffRejections++;
                else if (reason.StartsWith("Out of stock", StringComparison.Ordinal)) row.StockRejections++;
                else if (reason == "Closed or too late") row.ClosedRejections++;
                else if (reason == "Service unavailable" || reason.Contains("queue") || reason.Contains("Service and return")) row.ServiceRejections++;
                else if (reason.Contains("unknown") || reason.Contains("unavailable")) row.UnknownEvidence++;
                else row.AccessRejections++;
            }
        }
        private bool CanSettle(ResidentMeal meal)
        {
            if (!Money.TryAdd(meal.Spent, meal.Price, out _)
                || meal.Budget == null && !Money.TryAdd(meal.DayAllowanceUsed, meal.Price, out _)) return false;
            int purchaseDay = (int)(city.State.Minute / 1440);
            var row = FindShopDay(meal.PlaceId, meal.BusinessId, purchaseDay);
            FoodProductSales? product = null;
            if (row != null)
            {
                var sales = row.ProductSales;
                for (int i = 0; i < sales.Count; i++)
                    if (sales[i].ProductId == meal.ProductId) { product = sales[i]; break; }
            }
            return (row == null || Money.TryAdd(row.Revenue, meal.Price, out _))
                && (product == null || Money.TryAdd(product.Revenue, meal.Price, out _));
        }
        private void RecordPurchase(ResidentMeal meal, IReadOnlyList<FoodTicketLine>? extras = null)
        {
            int purchaseDay = (int)(meal.ServiceAt / 1440);
            if (purchaseDay < (int)(city.State.Minute / 1440) - 13) return;
            var row = ShopDay(meal.PlaceId, meal.BusinessId, purchaseDay);
            string district = city.FindPlace(Owner(meal)!.HomeId).District;
            var mainRevenue = meal.Price;
            if (extras != null)
                foreach (var extra in extras) { mainRevenue -= extra.Price; RecordLine(row, meal, extra.ProductId, extra.Price, district); }
            RecordLine(row, meal, meal.ProductId, mainRevenue, district);
        }
        private static void RecordLine(FoodShopDay row, ResidentMeal meal, string productId, Money revenue, string district)
        {
            row.Purchases++; row.Revenue += revenue;
            if (meal.ExistingStop) row.ExistingStopPurchases++;
            row.PurchaseHours[(int)(meal.ServiceAt % 1440 / 60)]++;
            int mealPeriod = (int)MealRhythm.Period(meal.Kind);
            row.PurchaseMeals[mealPeriod]++;
            FoodProductSales? product = null;
            var sales = row.ProductSales;
            for (int i = 0; i < sales.Count; i++)
                if (sales[i].ProductId == productId) { product = sales[i]; break; }
            if (product == null) { product = new FoodProductSales { ProductId = productId }; sales.Add(product); }
            product.Purchases++; product.Revenue += revenue;
            product.PurchaseMeals[mealPeriod]++;
            FoodBuyerDistrict? group = null;
            var districts = row.BuyerDistricts;
            for (int i = 0; i < districts.Count; i++)
                if (districts[i].DistrictId == district) { group = districts[i]; break; }
            if (group == null) { group = new FoodBuyerDistrict { DistrictId = district }; districts.Add(group); }
            group.Purchases++;
        }
    }
    public static class FoodEconomyInsight
    {
        public static object Capture(CityState city)
        {
            var food = city.Food ?? throw new InvalidOperationException("No enrolled food economy.");
            var budgets = food.Residents.Where(m => m.Budget != null).Select(m => m.Budget!).ToArray();
            return new {
                minute = city.Minute, residents = food.Residents.Count, physicalResidents = city.Citizens.Count, representedConsumers = food.Residents.Count, representationFactor = city.Citizens.Count > 0 && food.Residents.Count % city.Citizens.Count == 0 ? food.Residents.Count / city.Citizens.Count : food.RepresentationFactor, storedRosterFactor = food.RepresentationFactor,
                unresolvedConsumers = food.Residents.Count(m => m.Status == MealStatus.Uncertain || m.Excursion?.Unresolved == true), financePolicy = food.HouseholdFinanceVersion, mealPolicy = food.MealRhythmVersion,
                boundary = food.HouseholdFinanceVersion == 0 ? "Temporary allowance experiment" : HouseholdFinance.Evidence,
                balances = Total(budgets.Select(b => b.Balance)), openingSavings = Total(budgets.Select(b => b.OpeningBalance)),
                income = Total(budgets.Select(b => b.IncomeReceived)), essentials = Total(budgets.Select(b => b.EssentialsPaid)),
                householdFood = Total(budgets.Select(b => b.HomeFoodPaid)), preparedFood = Total(budgets.Select(b => b.PreparedFoodSpent)),
                heldPurchases = Total(budgets.Select(b => b.HeldPurchase)), arrears = Total(budgets.Select(b => b.Arrears)),
                unfundedFoodDays = budgets.Sum(b => b.DaysWithoutHomeFood),
                incomeSources = budgets.GroupBy(b => b.IncomeSource.ToString()).ToDictionary(g => g.Key, g => g.Count()),
                purchases = food.Residents.Sum(m => m.Purchases), existingStopPurchases = food.Residents.Sum(m => m.ExistingStopPurchases),
                currentDecisions = food.Residents.GroupBy(m => m.Status.ToString()).ToDictionary(g => g.Key, g => g.Count()),
                history = food.History.OrderBy(h => h.Day).ThenBy(h => h.PlaceId, StringComparer.Ordinal).ThenBy(h => h.BusinessId, StringComparer.Ordinal).ToArray(),
                historyMeaning = "Observed offers and confirmed purchases within enrolled shops; repeated decisions are not unique people or total district demand. Revenue is not profit." };
        }
        private static string Total(IEnumerable<Money> amounts) => Money.TotalCentsText(amounts);
    }
}
