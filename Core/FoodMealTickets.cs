using System;
using System.Collections.Generic;
using System.Linq;

namespace PersistentCity.Core
{
    public sealed partial class FoodCommerce
    {
        private FoodAlternativeObservation? matchedRival;

        private int ExtraTaste(ResidentMeal meal, CitizenState person, string product)
            => FoodMenuPolicy.Taste(Traits(meal, person), city.State.Seed, meal.ResidentId, product);

        private int HeldTaste(ResidentMeal meal, CitizenState person, FoodDecisionShop shop, string product)
            => FoodProducts.Known(product) ? ExtraTaste(meal, person, product) : HeldDynamic(shop, product)?.TasteBand ?? ExtraTaste(meal, person, product);

        private Money? NormalPrice(string product) => market is IFoodNormalPrices prices ? prices.NormalPrice(product) : null;

        private bool Craves(ResidentMeal meal, string product, int taste)
            => FoodChoicePolicy.Craves(city.State.Seed, meal.ResidentId, meal.Day, product, taste);

        private bool AcceptsPrice(ResidentMeal meal, CitizenState person, string product, Money price, int taste, string placeId, bool withMeal, bool competition = true, double priceRoom = 1)
            => !(NormalPrice(product) is Money normal) || normal <= Money.Zero || price <= normal
                || (double)price.Units <= normal.Units * (1 + priceRoom * (FoodChoicePolicy.PriceLimit(city.State.Seed, meal.ResidentId, meal.Day, Traits(meal, person),
                    meal.Budget?.DailyIncomeCents, taste, Craves(meal, product, taste), competition,
                    FoodChoicePolicy.ElasticityAt(product, city.FindPlace(placeId).BusinessType, withMeal)) - 1));

        private static bool RealMeal(ResidentMeal meal, string product) => !CoffeeRuns.Is(meal.Kind) && FoodChoicePolicy.Filling(product, meal.Kind) == 1;

        private readonly Dictionary<string, (int Player, int Rival)> competitionScratch = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        private FoodDecisionState? competitionDecision;

        private void PrepareCompetition(FoodDecisionState decision)
        {
            if (ReferenceEquals(competitionDecision, decision)) return;
            competitionScratch.Clear();
            var shops = decision.Shops;
            for (int i = 0; i < shops.Count; i++)
            {
                var shop = shops[i];
                bool player = shop.AlternativeKind == FoodAlternativeKind.Player;
                var offers = shop.Offers;
                for (int j = 0; j < offers.Count; j++)
                {
                    string product = offers[j].ProductId;
                    competitionScratch.TryGetValue(product, out var counts);
                    competitionScratch[product] = player ? (counts.Player + 1, counts.Rival) : (counts.Player, counts.Rival + 1);
                }
            }
            competitionDecision = decision;
        }

        private bool HasCompetition(FoodDecisionState decision, FoodDecisionShop shop, string product)
        {
            PrepareCompetition(decision);
            if (!competitionScratch.TryGetValue(product, out var counts)) return false;
            return shop.AlternativeKind == FoodAlternativeKind.Player ? counts.Rival > 0 : counts.Player > 0 || counts.Rival > 1;
        }

        private FoodMealTicket PlanTicket(ResidentMeal meal, CitizenState person, string businessId, string product, Money price,
            IEnumerable<FoodExtraOffer> menu, Money allowance)
            => FoodMealExtras.Plan(city.State.Seed, meal.ResidentId, meal.Day, meal.Kind, businessId,
                new FoodTicketLine(product, price), menu, allowance);

        private FoodMealTicket? CheckoutTicket(ResidentMeal meal, double now)
        {
            if (!(market is IFoodTicketMarket tickets) || !tickets.SellsExtras(meal.BusinessId)) return null;
            var person = Owner(meal);
            var business = person == null ? null : ReadBusiness(meal.BusinessId, now);
            if (business == null || business.Id != meal.BusinessId || business.PlaceId != meal.PlaceId) return null;
            var scope = FindScope(meal.PlaceId, meal.BusinessId);
            if (scope == null) return null;
            var menu = new List<FoodExtraOffer>(business.Offers.Count);
            var policy = ProductPolicy();
            foreach (var offer in business.Offers)
            {
                if (!offer.Units.HasValue || !policy.Executable(offer.ProductId) || !scope.ContainsProduct(offer.ProductId)) continue;
                reservations.TryGetValue(ReservationKey(meal.PlaceId, offer.ProductId), out int held);
                int taste = FoodProducts.Known(offer.ProductId) ? ExtraTaste(meal, person!, offer.ProductId)
                    : policy.TasteBand(offer.ProductId, Traits(meal, person!), city.State.Seed, meal.ResidentId);
                if (!AcceptsPrice(meal, person!, offer.ProductId, offer.Price, taste, meal.PlaceId, RealMeal(meal, meal.ProductId))) continue;
                menu.Add(new FoodExtraOffer(offer.ProductId, offer.Price, Math.Max(0, offer.Units.Value - held), FoodChoicePolicy.ExtraLiking(offer.ProductId, Traits(meal, person!), taste)));
            }
            var ticket = PlanTicket(meal, person!, meal.BusinessId, meal.ProductId, meal.Price, menu, CurrentAllowance(meal));
            return ticket.Extras.Count == 0 ? null : ticket;
        }

        private static Money MainPaid(Money asked, FoodSale result)
        {
            if (!(result.MainPaid is Money paid)) return asked;
            return paid > Money.Zero && paid <= asked ? paid : throw new InvalidOperationException("Seller charged more than the agreed price.");
        }

        private static IReadOnlyList<FoodTicketLine> SoldExtras(FoodMealTicket? ticket, FoodSale result)
        {
            var sold = result.SoldExtras;
            if (sold.Count == 0) return sold;
            if (ticket == null || !result.Paid) throw new InvalidOperationException("Seller reported extras outside the ticket.");
            int next = 0;
            foreach (var line in sold)
            {
                while (next < ticket.Extras.Count && !(ticket.Extras[next].ProductId == line.ProductId && ticket.Extras[next].Price >= line.Price)) next++;
                if (next == ticket.Extras.Count) throw new InvalidOperationException("Seller reported extras outside the ticket.");
                next++;
            }
            return sold;
        }

        private FoodMealTicket? RivalTicket(ResidentMeal meal)
        {
            var observation = matchedRival; var person = Owner(meal);
            if (observation == null || person == null || observation.Id != meal.BusinessId) return null;
            var policy = ProductPolicy();
            var menu = new List<FoodExtraOffer>(observation.Offers.Count);
            foreach (var o in observation.Offers)
            {
                if (!policy.Executable(o.ProductId)) continue;
                int taste = policy.TasteBand(o.ProductId, Traits(meal, person), city.State.Seed, meal.ResidentId);
                if (AcceptsPrice(meal, person, o.ProductId, o.Price, taste, meal.PlaceId, RealMeal(meal, meal.ProductId)))
                    menu.Add(new FoodExtraOffer(o.ProductId, o.Price, null, FoodChoicePolicy.ExtraLiking(o.ProductId, Traits(meal, person), taste)));
            }
            var ticket = PlanTicket(meal, person, meal.BusinessId, meal.ProductId, meal.Price, menu, CurrentAllowance(meal));
            return ticket.Extras.Count == 0 ? null : ticket;
        }

        private static Money CurrentAllowance(ResidentMeal meal)
            => meal.Budget != null ? HouseholdFinance.SpendingLimit(meal.Budget) : Money.Max(Money.Zero, meal.Allowance - meal.DayAllowanceUsed);

        private FoodMealTicket? CandidateTicket(ResidentMeal meal, CitizenState person, FoodDecisionShop shop, string product, Money price, Money allowance)
        {
            var menu = new List<FoodExtraOffer>(shop.Offers.Count);
            if (!CandidateMenu(meal, person, shop, product, menu)) return null;
            return PlanTicket(meal, person, shop.BusinessId, product, price, menu, allowance);
        }

        private readonly List<FoodExtraOffer>[] candidateMenus = { new List<FoodExtraOffer>(), new List<FoodExtraOffer>() };
        private readonly bool[] candidateMenuSells = new bool[2], candidateMenuReady = new bool[2];
        private FoodDecisionShop? candidateMenuShop;

        private void ForgetCandidateMenus()
        {
            candidateMenuShop = null;
            for (int i = 0; i < 2; i++) { candidateMenus[i].Clear(); candidateMenuReady[i] = false; }
        }

        private Money? CandidateTotal(ResidentMeal meal, CitizenState person, FoodDecisionShop shop, string product, Money price, Money allowance)
        {
            if (candidateMenuShop != shop) { ForgetCandidateMenus(); candidateMenuShop = shop; }
            int kind = RealMeal(meal, product) ? 1 : 0;
            var menu = candidateMenus[kind];
            if (!candidateMenuReady[kind]) { candidateMenuSells[kind] = CandidateMenu(meal, person, shop, product, menu); candidateMenuReady[kind] = true; }
            return !candidateMenuSells[kind] ? (Money?)null
                : FoodMealExtras.PlanTotal(city.State.Seed, meal.ResidentId, meal.Day, meal.Kind, shop.BusinessId, new FoodTicketLine(product, price), menu, allowance);
        }

        private bool CandidateMenu(ResidentMeal meal, CitizenState person, FoodDecisionShop shop, string main, List<FoodExtraOffer> menu)
        {
            bool rival = shop.AlternativeKind == FoodAlternativeKind.Rival;
            if (!rival && !(market is IFoodTicketMarket t && t.SellsExtras(shop.BusinessId))) return false;
            var offers = shop.Offers;
            bool realMeal = RealMeal(meal, main);
            var traits = Traits(meal, person);
            for (int i = 0; i < offers.Count; i++)
            {
                var o = offers[i];
                bool known = FoodProducts.Known(o.ProductId);
                bool dynamic = o.Metadata != null && o.Metadata.Revision == 2 && o.Metadata.MealClass == FoodMealClass.Food;
                if (!known && !dynamic || !rival && o.Units < 0) continue;
                int taste = known ? ExtraTaste(meal, person, o.ProductId) : o.Metadata!.TasteBand;
                if (AcceptsPrice(meal, person, o.ProductId, o.Price, taste, shop.PlaceId, realMeal))
                    menu.Add(new FoodExtraOffer(o.ProductId, o.Price, rival ? (int?)null : o.Units,
                        FoodChoicePolicy.ExtraLiking(o.ProductId, traits, taste)));
            }
            return true;
        }

        private IReadOnlyList<FoodMealTicket> CandidateTickets(ResidentMeal meal, CitizenState person, FoodDecisionState d, FoodIntent intent)
        {
            var tickets = new List<FoodMealTicket>();
            Money allowance = CurrentAllowance(meal);
            foreach (var choice in intent.Choices)
            {
                if (!choice.ScoreCents.HasValue) continue;
                var shop = d.Shops.FirstOrDefault(s => s.BusinessId == choice.BusinessId);
                var ticket = shop == null ? null : CandidateTicket(meal, person, shop, choice.ProductId, choice.Price, allowance);
                if (ticket != null) tickets.Add(ticket);
            }
            return tickets;
        }

        private bool ConfirmedEvidence(ResidentMeal meal, out Money total, out IReadOnlyList<FoodTicketLine> extras)
        {
            total = meal.Price; extras = Array.Empty<FoodTicketLine>();
            if (market is IFoodTicketEvidence tickets)
            {
                if (!tickets.TryConfirmedTicket(meal, out total, out extras)) return false;
                var main = total;
                foreach (var line in extras) main -= line.Price;
                if (total > meal.Price || main <= Money.Zero || extras.Count > FoodMealExtras.MaximumExtras)
                    throw new InvalidOperationException("Confirmed ticket exceeds the held purchase.");
                return true;
            }
            return market is IFoodSaleEvidence evidence && evidence.IsConfirmedPaid(meal);
        }

        private void SettleConfirmed(ResidentMeal meal, Money total, IReadOnlyList<FoodTicketLine> extras, string reason)
        {
            var unsold = meal.Price - total;
            if (meal.Budget != null) { HouseholdFinance.ReleasePart(meal.Budget, unsold); HouseholdFinance.ConfirmPurchase(meal.Budget); }
            else meal.DayAllowanceUsed -= unsold;
            meal.Price = total;
            ConfirmPurchase(meal, reason, extras);
        }
    }
}
