using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class ResidentInspectorCardTests
{
    private const string HomeId = "address:Maple%20Street:12:home";
    private const string WorkId = "address:Harbor%20Road:4:work";
    private const string StudyId = "address:Campus%20Way:2:study";
    private const string ShopId = "address:Market%20Lane:3:shop";

    private static Dictionary<string, Place> Places() => new[]
    {
        new Place { Id = HomeId, Name = "Maple Street 12", Kind = PlaceKind.Home, Capacity = 4 },
        new Place { Id = WorkId, Name = "Harbor Logistics", Kind = PlaceKind.Work, Capacity = 4, Position = new(1, 0, 0) },
        new Place { Id = StudyId, Name = "City College", Kind = PlaceKind.Study, Capacity = 4, Position = new(1, 1, 0) },
        new Place { Id = ShopId, Name = "Corner Bakery", Kind = PlaceKind.Shop, Position = new(2, 0, 0) }
    }.ToDictionary(p => p.Id);

    private static (CityState city, CitizenState person, Dictionary<string, Place> places) Fixture(double minute = 1440 + 600)
    {
        var places = Places();
        var person = new CitizenState
        {
            Identity = new CitizenIdentity { Id = "pc:1", Name = "Ada Moreno", Age = 34, Persona = Persona.Commuter },
            HomeId = HomeId, DayPlaceId = WorkId, PlaceId = WorkId, Activity = Activity.Work, Phase = CitizenPhase.AtPlace,
            ActivityUntilMinute = 1440 + 1020, NextEventMinute = 1440 + 1020,
            Preferences = new TravelPreferences { WalkingToleranceMetres = 2000, OwnsCar = false, AllowTransit = true, FareWeightMinutes = 2 }
        };
        var city = new CityState
        {
            Minute = minute, Seed = 7, Places = places.Values.ToList(), Citizens = new() { person },
            Food = new FoodCommerceState { MealRhythmVersion = MealRhythm.PolicyVersion },
            Capabilities = new() { Active = true }
        };
        return (city, person, places);
    }

    private static ResidentInsight Capture(CityState city, CitizenState person, ResidentMeal? meal, Dictionary<string, Place> places)
        => ResidentInsight.Capture(city, person, meal, id => places.TryGetValue(id, out var p) ? p : null);

    [Fact]
    public void DefaultCardTrimsRedundantStoryAndInternalBoilerplate()
    {
        var (city, person, places) = Fixture();
        var insight = Capture(city, person, null, places);
        var card = ResidentInspectorCard.Build(insight);

        Assert.Equal("Ada Moreno, 34", card.Header);
        Assert.Equal("Resident · Commuter · Lives alone", card.RoleBadgePlain);
        Assert.Contains(ResidentInspectorCard.ResidentBadgeColor, card.RoleBadgeRich);
        Assert.Contains(ResidentInspectorCard.PersonaBadgeColor, card.RoleBadgeRich);
        Assert.Equal("Maple Street 12  ↗", card.HomeLabel);
        Assert.Equal("Work", card.WorkTitle);
        Assert.Equal("Harbor Logistics, Harbor Road 4  ↗", card.WorkLabel);
        Assert.Equal("", card.WorkStatus);

        Assert.Contains("At work at Harbor Logistics, Harbor Road 4", card.PlainBody);
        Assert.Contains("Stays until 17:00", card.PlainBody);
        Assert.DoesNotContain("Not travelling:", card.PlainBody);
        Assert.DoesNotContain("Lives at Maple Street", card.PlainBody);
        Assert.DoesNotContain("employed since day", card.PlainBody);
        Assert.DoesNotContain("sharing one home", card.PlainBody);
        Assert.DoesNotContain("TODAY'S MEALS", card.PlainBody);
        Assert.DoesNotContain("No meal record", card.PlainBody);
    }

    [Fact]
    public void TravellingActivityUsesActiveColorAndCompactWorkStatusesWork()
    {
        var (city, person, places) = Fixture(1440 + 500);
        person.Phase = CitizenPhase.Travelling;
        person.DestinationId = ShopId;
        person.DestinationActivity = Activity.Shop;
        person.NextEventMinute = 1440 + 515;
        person.DayPlaceId = StudyId;
        person.Identity.Persona = Persona.Student;
        var card = ResidentInspectorCard.Build(Capture(city, person, null, places));

        Assert.Equal("Studies", card.WorkTitle);
        Assert.Contains("Student", card.RoleBadgePlain);
        Assert.Contains("→ Heading to Corner Bakery, Market Lane 3, arriving about 08:35", card.PlainBody);
        Assert.Contains("<color=" + ResidentInspectorCard.ActiveColor + ">→ Heading to Corner Bakery", card.RichBody);

        person.DayPlaceId = "";
        person.Identity.Persona = Persona.Retiree;
        Assert.Equal("Retired", ResidentInspectorCard.Build(Capture(city, person, null, places)).WorkStatus);

        person.Identity.Persona = Persona.Foodie;
        Assert.Equal("None", ResidentInspectorCard.Build(Capture(city, person, null, places)).WorkStatus);

        person.DayPlaceId = "missing-place";
        Assert.Equal("Unknown", ResidentInspectorCard.Build(Capture(city, person, null, places)).WorkStatus);
    }

    [Fact]
    public void TraitsAreCappedToKeepCardScannable()
    {
        var (city, person, places) = Fixture();
        person.Traits = new ResidentTraits { Version = 1, Bands = "4023144330" };
        var insight = Capture(city, person, null, places);
        Assert.True(insight.Personality.Count > ResidentInspectorCard.MaxTraits);

        var card = ResidentInspectorCard.Build(insight);
        Assert.Contains("TRAITS", card.PlainBody);
        Assert.Contains("+" + (insight.Personality.Count - ResidentInspectorCard.MaxTraits) + " more", card.PlainBody);
    }

    [Fact]
    public void BudgetBandAndWarningsAreColorCodedWithoutNumbers()
    {
        var (city, person, places) = Fixture();
        var meal = new ResidentMeal
        {
            ResidentId = person.Identity.Id, AnchorId = person.Identity.Id, Slot = 0, Day = 1,
            Kind = MealKind.Lunch, Status = MealStatus.Pending, DesiredAt = 1440 + 720,
            Budget = new ResidentBudget { BaseIncomeCents = 28000, Balance = Money.FromCents(50000), LastPostedDay = 1, HomeFoodFundedDay = 1 }
        };
        var upper = ResidentInspectorCard.Build(Capture(city, person, meal, places));
        Assert.Contains("BUDGET", upper.PlainBody);
        Assert.Contains("Comfortable budget", upper.PlainBody);
        Assert.Contains("<color=" + ResidentInspectorCard.PositiveColor + ">Comfortable budget</color>", upper.RichBody);

        meal.Budget.BaseIncomeCents = 12000;
        meal.Budget.Arrears = Money.FromCents(500);
        var strained = ResidentInspectorCard.Build(Capture(city, person, meal, places));
        Assert.Contains("Modest budget", strained.PlainBody);
        Assert.Contains("Behind on bills", strained.PlainBody);
        Assert.Contains("<color=" + ResidentInspectorCard.NegativeColor + ">Behind on bills</color>", strained.RichBody);
    }

    [Fact]
    public void MealsHideUnknownSlotsAndColorCodeOutcomes()
    {
        var (city, person, places) = Fixture();
        var meal = new ResidentMeal
        {
            ResidentId = person.Identity.Id, AnchorId = person.Identity.Id, Slot = 0, Day = 1,
            Kind = MealKind.Dinner, Status = MealStatus.Travelling, PlaceId = ShopId, ProductId = FoodProducts.Croissant,
            Today = new ResidentFoodToday
            {
                Day = 1, Unrecorded = 0,
                Meals =
                {
                    new MealOutcomeRecord { Kind = MealKind.Breakfast, Status = MealOutcomeStatus.Bought, PlaceId = ShopId, ProductId = FoodProducts.Croissant },
                    new MealOutcomeRecord { Kind = MealKind.Lunch, Status = MealOutcomeStatus.Skipped, Reason = MealReasonCode.QueueTooLong }
                }
            }
        };
        var card = ResidentInspectorCard.Build(Capture(city, person, meal, places));
        Assert.Contains("TODAY'S MEALS", card.PlainBody);
        Assert.Contains("<color=" + ResidentInspectorCard.PositiveColor + ">bought croissant at Corner Bakery, Market Lane 3</color>", card.RichBody);
        Assert.Contains("<color=" + ResidentInspectorCard.WarningColor + ">skipped: the queue was too long</color>", card.RichBody);
        Assert.Contains("<color=" + ResidentInspectorCard.ActiveColor + ">on the way to Corner Bakery, Market Lane 3 for croissant</color>", card.RichBody);
        Assert.DoesNotContain("not recorded", card.PlainBody);
    }

    [Fact]
    public void VisitsAndOpinionsFilterInternalRivalLinesCapRecencyAndColorBySentiment()
    {
        var (city, person, places) = Fixture();
        var food = city.Food!;
        food.Shops.Add(new FoodScope { BusinessId = "own-1", PlaceId = ShopId, ProductId = FoodProducts.Croissant });
        food.BusinessReferences.Add(new BusinessReference { Slot = 0, BusinessId = "own-1", PlaceId = ShopId });
        food.BusinessReferences.Add(new BusinessReference { Slot = 1, BusinessId = "business:Market%20Lane:3:1:food:rival-owner", PlaceId = ShopId });
        person.Traits = new ResidentTraits { Version = 1, Bands = "2222202222" };
        var meal = new ResidentMeal
        {
            ResidentId = person.Identity.Id, AnchorId = person.Identity.Id, Slot = 0, Day = 1,
            Kind = MealKind.Lunch, Status = MealStatus.Pending, DesiredAt = 1440 + 720,
            Memory = new ConsumerMemory
            {
                Entries =
                {
                    new() { BusinessRef = 0, Day = 1, Served = 4, Affinity = 10, Outcome = ShopExperience.Served },
                    new() { BusinessRef = 1, Day = 1, Served = 1, Affinity = 2, Outcome = ShopExperience.Served }
                }
            }
        };

        var log = new VenueFeedbackLog();
        for (int i = 0; i < 6; i++)
            log.Add(new VenueEvent(1440 + 500 + i * 10, person.Identity.Id, ShopId,
                i == 4 ? VenueEventKind.Bought : i == 5 ? VenueEventKind.Refused : VenueEventKind.Visit,
                i == 5 ? PurchaseRefusal.Closed : PurchaseRefusal.None, PlanMissCause.None,
                i == 4 ? Money.FromCents(1200) : Money.Zero));

        var visits = VenueFeedbackPanel.ResidentVisits(log, person.Identity.Id, 1, id => places[id].Name);
        Assert.Equal(6, visits.Count);
        Assert.Equal(VenueFeedbackPanel.ResidentLines(log, person.Identity.Id, 1, id => places[id].Name), visits.Select(v => v.Text).ToList());

        var insight = Capture(city, person, meal, places);
        Assert.Contains(insight.MemoryWords, w => w.IndexOf("native service unobserved", StringComparison.OrdinalIgnoreCase) >= 0);

        var card = ResidentInspectorCard.Build(insight, visits);
        Assert.Contains("RECENT VISITS & OPINIONS", card.PlainBody);
        Assert.Contains("• A regular at Corner Bakery, Market Lane 3", card.PlainBody);
        Assert.Contains("<color=" + ResidentInspectorCard.PositiveColor + ">• A regular at Corner Bakery, Market Lane 3</color>", card.RichBody);
        Assert.DoesNotContain("modeled", card.PlainBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("native service unobserved", card.PlainBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<color=" + ResidentInspectorCard.PositiveColor + ">+ 09:00 bought at Corner Bakery for $12</color>", card.RichBody);
        Assert.Contains("<color=" + ResidentInspectorCard.NegativeColor + ">! 09:10 did not buy at Corner Bakery: the business was closed</color>", card.RichBody);
        Assert.DoesNotContain("08:20 visited", card.PlainBody);
        Assert.DoesNotContain("08:30 visited", card.PlainBody);
    }

    [Fact]
    public void InternalSkippedMealDiagnosticsAreSimplifiedInDefaultCardAndEmptyNameFallsBack()
    {
        var (city, person, places) = Fixture();
        person.Identity.Name = "";
        var meal = new ResidentMeal
        {
            ResidentId = person.Identity.Id, AnchorId = person.Identity.Id, Slot = 0, Day = 1,
            Kind = MealKind.Lunch, Status = MealStatus.Missed, ContextAttempts = 3,
            Reason = "Meal decision limit reached",
            Today = new ResidentFoodToday
            {
                Day = 1,
                Meals = { new MealOutcomeRecord { Kind = MealKind.Lunch, Status = MealOutcomeStatus.Skipped, Reason = MealReasonCode.Other } }
            }
        };
        var insight = Capture(city, person, meal, places);
        Assert.Contains("decision limit", insight.Meals[1].Text);

        var card = ResidentInspectorCard.Build(insight);
        Assert.Equal("Resident, 34", card.Header);
        Assert.Contains("Lunch: skipped", card.PlainBody);
        Assert.DoesNotContain("decision limit", card.PlainBody);
    }

    [Fact]
    public void RichTextTagsAreBalancedAndDynamicBracketsAreEscaped()
    {
        var (city, person, places) = Fixture();
        person.Identity.Name = "<Admin> Ada";
        places[WorkId].Name = "Cafe <Prime>";
        var card = ResidentInspectorCard.Build(Capture(city, person, null, places));

        Assert.DoesNotContain("<Admin>", card.RichBody);
        Assert.Contains("‹Prime›", card.RichBody);
        Assert.Equal(Count(card.RichBody, "<color="), Count(card.RichBody, "</color>"));
        Assert.Equal(Count(card.RichBody, "<b>"), Count(card.RichBody, "</b>"));
        Assert.Equal(Count(card.RoleBadgeRich, "<color="), Count(card.RoleBadgeRich, "</color>"));
        Assert.Equal(Count(card.RoleBadgeRich, "<b>"), Count(card.RoleBadgeRich, "</b>"));
    }

    private static int Count(string text, string token)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0) { count++; index += token.Length; }
        return count;
    }
}
