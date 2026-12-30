using System;

namespace PersistentCity.Core
{
    public sealed partial class FoodCommerce
    {
        private void TakeSeat(ResidentMeal meal, CitizenState person)
        {
            if (meal.TargetKind == FoodAlternativeKind.Player && market is IFoodFloor floor) floor.Seat(meal, () => (FloorGuest(meal, person), CheckoutTicket(meal, city.State.Minute)));
        }

        private ShopGuest FloorGuest(ResidentMeal meal, CitizenState person)
        {
            var here = city.FindPlace(meal.PlaceId);
            bool regular = WaitShare(meal, person, meal.BusinessId) == ShopQueues.Regular;
            var normal = NormalPrice(meal.ProductId);
            var guest = city.FoodGuest(person, here, regular, meal.ProductId, meal.Price, normal > Money.Zero ? meal.Price.Units / (double)normal.Value.Units : 1,
                city.CompetitorsNear(here, place => state.Shops.Exists(s => s.PlaceId == place.Id)));
            guest.Traits = Traits(meal, person);
            int taste = FoodProducts.Known(meal.ProductId) ? ExtraTaste(meal, person, meal.ProductId)
                : ProductPolicy().TasteBand(meal.ProductId, guest.Traits, city.State.Seed, meal.ResidentId);
            var cuisine = MenuFocus.Of(meal.ProductId);
            guest.Loves = taste > ResidentTraits.Neutral || cuisine != Cuisine.None && cuisine == MenuFocus.Favourite(city.State.Seed, meal.ResidentId);
            guest.PatienceMinutes = meal.HostSlot > 0 ? meal.Excursion?.MaximumQueueMinutes ?? ShopQueues.UsualMinutes : ShopQueues.Patience(person, regular);
            return guest;
        }

        private bool AtFloor(ResidentMeal meal, CitizenState person, double now, out bool served)
        {
            served = false;
            if (meal.TargetKind != FoodAlternativeKind.Player || !(market is IFoodFloor floor)) return false;
            switch (floor.Stage(meal))
            {
                case FoodFloorStage.Served: served = true; return false;
                case FoodFloorStage.LeftQueue:
                    floor.Release(meal);
                    if (meal.HostSlot == 0) Experience(meal, ShopExperience.Queue, now);
                    if (!LookElsewhere(meal)) Finish(meal, MealStatus.Missed, "Queue exceeds patience on arrival");
                    return true;
                case FoodFloorStage.Waiting:
                    double next = now + 1, stay = next + MealRhythm.EatingMinutes(meal.Kind);
                    if (meal.HostSlot > 0 ? next > meal.Deadline : meal.ExistingStop && next >= Math.Min(person.ActivityUntilMinute, person.NextEventMinute))
                    { floor.Release(meal); return false; }
                    if (!meal.ExistingStop && meal.HostSlot == 0 && person.MealOuting != null && !person.MealOuting.Returning && person.Phase == CitizenPhase.AtPlace
                        && person.PlaceId == meal.PlaceId && person.NextEventMinute < stay) city.ExtendMealStay(person, stay);
                    meal.DueAt = next;
                    return true;
                default: return false;
            }
        }
    }
}
