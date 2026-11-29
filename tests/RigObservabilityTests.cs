using System;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using PersistentCity.Core;
using PersistentCity.Runtime;
using Xunit;

namespace PersistentCity.Tests;

public sealed class RigObservabilityTests
{
    static BigInteger Tenths(long tenthsOfCent) => (BigInteger)tenthsOfCent * Money.UnitsPerCent / 10;

    static RivalOutflowView Sample()
    {
        var amounts = new[] { BigInteger.Zero, Tenths(48565), Tenths(3017950), Tenths(-4) };
        var days = amounts.Select((units, i) => new RivalOutflowDay(10 + i, true, false, units, i)).ToArray();
        return new RivalOutflowView(days, amounts.Aggregate(BigInteger.Zero, (a, b) => a + b), 6);
    }

    [Fact]
    public void EconomyProjectionShowsTwoDecimalsAndNoNegativeZero()
    {
        var lines = EconomyPanelLines.Rival(Sample());
        Assert.Equal(new[] { "Day 10: $0.00 · 0 purchases", "Day 11: $48.57 · 1 purchases", "Day 12: $3017.95 · 2 purchases", "Day 13: $0.00 · 3 purchases" }, lines.Days);
        Assert.StartsWith("Rival availability: estimated · Rival food outflow · last 14 days including today: $3066.51 in 6 recorded purchases", lines.Summary);
        foreach (string line in lines.Days.Append(lines.Summary))
        {
            Assert.DoesNotContain("-$0.00", line);
            Assert.All(Regex.Matches(line, @"-?\$[0-9.,]+").Cast<Match>(), m => Assert.Matches(@"^-?\$\d+\.\d{2}$", m.Value));
        }
    }

    [Fact]
    public void EconomyProjectionEqualsThePanelText()
    {
        var view = Sample(); var lines = EconomyPanelLines.Rival(view);
        string shown = string.Concat(new[] { lines.Summary }.Concat(lines.Days).Select(l => l + Environment.NewLine));
        Assert.Equal(shown + Environment.NewLine, Block(view));
        Assert.Equal(Block(null), EconomyPanelLines.Rival(null).Summary + Environment.NewLine);
        Assert.Empty(EconomyPanelLines.Rival(null).Days);
    }

    static string Block(RivalOutflowView? view)
    {
        var text = new StringBuilder(); EconomyPanelLines.AppendRivalBlock(text, view); return text.ToString();
    }

    [Fact]
    public void ShopStatusLineIsEmptyForManagedShopsAndNamesThePauseOtherwise()
    {
        foreach (string status in new[] { "", "Waiting for business ownership" })
        {
            var text = new StringBuilder(); EconomyPanelLines.AppendShopPaused(text, status);
            Assert.Equal(status.Length == 0 ? "" : EconomyPanelLines.ShopPaused(status) + Environment.NewLine, text.ToString());
        }
        Assert.Equal("", EconomyPanelLines.ShopPaused(""));
        Assert.Equal("Waiting for business ownership. Resident sales are paused for this shop.", EconomyPanelLines.ShopPaused("Waiting for business ownership"));
    }

    [Fact]
    public void EconomyDiagnosticsReadShopStatusWithoutContractOrOwnershipEffects()
    {
        string root = CapabilityReportTests.Root();
        string panel = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Runtime", "FoodEconomyPanel.cs"));
        int start = panel.IndexOf("public object EconomyPanelDiagnostics", StringComparison.Ordinal);
        int end = panel.IndexOf("private string BuildEconomyText()", start, StringComparison.Ordinal);
        string getter = panel.Substring(start, end - start);
        Assert.Contains("QuietScopeStatus(", getter); Assert.Contains("QuietUnmanagedShopStatuses()", getter);
        Assert.DoesNotContain(".ScopeStatus(", getter); Assert.DoesNotContain(".UnmanagedShopStatuses()", getter);
        string market = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Runtime", "NativeFoodMarket.cs"))
            + System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Runtime", "FoodContractDiagnostics.cs"));
        Assert.Contains("if (statusReadOnly) { quietEffects[reg] = ContractInterest(key, reg) ? FoodContractEffect.Refused : FoodContractEffect.Invalidated; return; }\n            contracts.Invalidate(key);", market);
        Assert.Contains("if (!statusReadOnly) contracts.Rebase(key, catalogue.Revision)", market);
        Assert.Contains("if (statusReadOnly) { quietEffects[r] = FoodContractEffect.Refused; return; }\n            contractLastRefusal = \"menu: \" + menu; RefuseContract(r);", market);
        Assert.Contains("? livePolicy.Peek(quietPolicy ??= ProductPolicySource?.Preview", market);
        Assert.Contains("statusReadOnly && quietEffects.TryGetValue(r, out var effect) ? FoodShopStatus.After(LiveShopFacts(r), effect)", market);
        Assert.Contains("statusReadOnly ? NativeFoodOwnership.Peek(r) : NativeFoodOwnership.Find(r)", market);
        Assert.Contains("statusReadOnly ? (cachedBags ??= authoredBagPolicies.Cached)", market);
    }

    static FoodShopFacts ServingShop() => new()
    {
        CheckoutEligible = true, RentedByPlayer = true, Established = true, TypeKnown = true, FullService = true,
        Bags = FoodBagPolicy.PaperBags, MenuCount = 3, MenuLimit = 8, Contract = FoodContractImageState.Serving, ContractFailure = "", CanServe = true
    };

    [Fact]
    public void StaleContractStatusMatchesThePanelWithoutTouchingTheContract()
    {
        var serving = ServingShop();
        var refusedByPanel = serving; refusedByPanel.ContractRefused = true;
        var invalidatedByPanel = serving; invalidatedByPanel.Contract = FoodContractImageState.Pending;
        Assert.Equal(FoodShopStatus.ContractRefused, FoodShopStatus.Explain(FoodShopStatus.After(serving, FoodContractEffect.Refused)));
        Assert.Equal(FoodShopStatus.Explain(refusedByPanel), FoodShopStatus.Explain(FoodShopStatus.After(serving, FoodContractEffect.Refused)));
        Assert.Equal(FoodShopStatus.ContractPending, FoodShopStatus.Explain(FoodShopStatus.After(serving, FoodContractEffect.Invalidated)));
        Assert.Equal(FoodShopStatus.Explain(invalidatedByPanel), FoodShopStatus.Explain(FoodShopStatus.After(serving, FoodContractEffect.Invalidated)));
        Assert.Equal("", FoodShopStatus.Explain(FoodShopStatus.After(serving, FoodContractEffect.None)));
        Assert.Equal(FoodContractImageState.Serving, serving.Contract); Assert.False(serving.ContractRefused);
    }

    [Fact]
    public void PolicyPeekDoesNotChangeTheRebuildFallback()
    {
        var loaded = new FoodProductPolicy(FoodProductMetadataResolver.Empty, new FoodProductMetadataLoadedNames(new[] { FoodProducts.HotDog }));
        var other = new FoodProductPolicy(FoodProductMetadataResolver.Empty, new FoodProductMetadataLoadedNames(new[] { FoodProducts.HotDog }));
        var fresh = new FoodLivePolicy();
        Assert.Same(loaded, fresh.Peek(loaded, true));
        Assert.Same(FoodProductPolicy.OriginalThree, fresh.Peek(FoodProductPolicy.OriginalThree, true));
        Assert.Same(FoodProductPolicy.OriginalThree, fresh.Resolve(FoodProductPolicy.OriginalThree, true));
        var live = new FoodLivePolicy();
        Assert.Same(loaded, live.Resolve(loaded, false));
        Assert.Same(other, live.Peek(other, true));
        Assert.Same(loaded, live.Peek(FoodProductPolicy.OriginalThree, true));
        Assert.Same(loaded, live.Resolve(FoodProductPolicy.OriginalThree, true));
        Assert.Same(FoodProductPolicy.OriginalThree, live.Peek(FoodProductPolicy.OriginalThree, false));
    }

    [Fact]
    public void QuietPolicyReadsTheFinishedCatalogueBeforeTheLiveSourceRefreshesAndPublishesNothing()
    {
        const string dumplings = "foodtrucks:itemname_dumplings";
        var menu = new System.Collections.Generic.List<string> { dumplings };
        LoadedNameImage? image = null; int publishes = 0, previews = 0;
        var source = new FoodProductPolicySource(() => image, () => FoodProductMetadataResolver.Empty,
            _ => { publishes++; return FoodProductMetadataSnapshot.Empty; }, null, _ => { previews++; return FoodProductMetadataSnapshot.Empty; });
        var live = new FoodLivePolicy();
        var rebuilding = live.Resolve(source.Current, true);
        Assert.Null(rebuilding.LoadedNames); Assert.Equal(1, publishes);
        image = new LoadedNameImage(2, new[] { dumplings }, FoodEligibilityRefusal.None);
        var quiet = live.Peek(source.Preview, false);
        Assert.Equal(1, publishes); Assert.Equal(1, source.Publications); Assert.Equal(1, previews);
        Assert.True(quiet.LoadedNames!.Contains(dumplings));
        Assert.Equal(FoodLiveMenuRefusal.NotLoaded, FoodMenuPolicy.LiveMenu(menu, rebuilding));
        var panel = live.Resolve(source.Current, false);
        Assert.Equal(2, publishes);
        Assert.Equal(FoodMenuPolicy.LiveMenu(menu, panel), FoodMenuPolicy.LiveMenu(menu, quiet));
        Assert.NotEqual(FoodLiveMenuRefusal.NotLoaded, FoodMenuPolicy.LiveMenu(menu, quiet));
        Assert.Same(source.Current, source.Preview);
    }

    static CalendarHoldFacts Facts(bool retime = false, bool rebuild = false, int rebuilt = 0, bool ready = true, double lag = 0,
        int due = 0, bool planning = false, double waiting = 150.4)
        => new CalendarHoldFacts(retime, rebuild, rebuilt, ready, lag, due, planning, 1920, waiting);

    public static TheoryData<string, string> Holds() => new()
    {
        { "first-morning", "Persistent City: calendar held 150 s while 412 residents start the 08:00 plans; routes are being planned. Ctrl+F8: details." },
        { "one", "Persistent City: calendar held 150 s while 1 resident starts the 08:00 plans. Ctrl+F8: details." },
        { "planning", "Persistent City: calendar held 150 s while resident routes are planned for 08:00. Ctrl+F8: details." },
        { "events", "Persistent City: calendar held 150 s while the 08:00 city events finish. Ctrl+F8: details." },
        { "lag", "Persistent City: calendar held 150 s while residents catch up (2.5 game min behind). Ctrl+F8: details." },
        { "retime", "Persistent City: calendar held 150 s while journeys adjust to the new game speed. Ctrl+F8: details." },
        { "rebuild", "Persistent City: calendar held 150 s while resident routes are rebuilt for the new game speed (37 done). Ctrl+F8: details." },
        { "roads", "Persistent City: calendar held 150 s while the road network is prepared. Ctrl+F8: details." },
    };

    static CalendarHoldFacts Case(string name) => name switch
    {
        "first-morning" => Facts(due: 412, planning: true),
        "one" => Facts(due: 1),
        "planning" => Facts(planning: true),
        "events" => Facts(),
        "lag" => Facts(lag: 2.5, due: 412),
        "retime" => Facts(retime: true, ready: false),
        "rebuild" => Facts(rebuild: true, rebuilt: 37),
        _ => Facts(ready: false),
    };

    [Fact]
    public void DiagnosticHeldLineIsEmptyOnceTheWaitEnds()
    {
        Assert.Equal(CalendarHold.Line(Facts(due: 412, planning: true)), CalendarHold.ActiveLine(Facts(due: 412, planning: true)));
        Assert.Equal("", CalendarHold.ActiveLine(Facts(due: 412, planning: true, waiting: 0)));
        Assert.Equal("", CalendarHold.ActiveLine(Facts(waiting: double.NaN)));
        Assert.StartsWith("Persistent City: calendar held 0 s while", CalendarHold.Line(Facts(waiting: 0)));
    }

    [Theory, MemberData(nameof(Holds))]
    public void HeldLineNamesCauseAndProgress(string name, string expected)
    {
        var facts = Case(name);
        Assert.Equal(expected, CalendarHold.Line(facts));
        Assert.Contains(CalendarHold.Cause(facts), CalendarHold.Detail(facts));
        Assert.StartsWith("Calendar held now for 150.4 s while ", CalendarHold.Detail(facts));
    }

    static HudStatus Hud(bool failed = false, bool preparing = false, bool ours = true, bool refused = false, double waiting = 0,
        bool clipped = false, bool panel = false)
        => CalendarHold.Hud(failed, preparing, ours, refused, waiting, clipped, panel);

    [Fact]
    public void RoadPreparationHoldOnOurCityShowsTheRoadNetworkLine()
    {
        Assert.Equal(HudStatus.Held, Hud(preparing: true, waiting: .29));
        Assert.Equal(HudStatus.Held, Hud(preparing: true, waiting: .1));
        Assert.Equal("Persistent City: calendar held 0 s while the road network is prepared. Ctrl+F8: details.",
            CalendarHold.ActiveLine(Facts(ready: false, waiting: .1)));
        Assert.Equal("Persistent City: calendar held 24 s while the road network is prepared. Ctrl+F8: details.",
            CalendarHold.ActiveLine(Facts(ready: false, waiting: 24.6)));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, ours: false, waiting: 24));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, waiting: 0));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, refused: true, waiting: 24));
        Assert.Equal(HudStatus.Paused, Hud(failed: true, preparing: true, waiting: 24));
    }

    [Fact]
    public void AHoldBeforeSimulationAttachmentOnOurBoundClockShowsTheRoadNetworkLine()
    {
        bool ours = CalendarHold.HoldOwner(cityAttached: false, clockBoundToSave: true);
        Assert.Equal(HudStatus.Held, Hud(preparing: true, ours: ours, waiting: .4259203));
        Assert.Equal("Persistent City: calendar held 0 s while the road network is prepared. Ctrl+F8: details.",
            CalendarHold.Line(new CalendarHoldFacts(false, false, 0, false, 0, 0, false, 480, .4259203)));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, ours: ours, waiting: 0));
        Assert.Equal("", CalendarHold.ActiveLine(new CalendarHoldFacts(false, false, 0, false, 0, 0, false, 480, 0)));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, ours: CalendarHold.HoldOwner(false, false), waiting: .42));
        Assert.True(CalendarHold.HoldOwner(true, false));
    }

    [Fact]
    public void ResidentPlanHoldShowsTheResidentsAndRoutesLine()
    {
        Assert.Equal(HudStatus.Held, Hud(waiting: 95, clipped: true));
        Assert.Equal(HudStatus.Held, Hud(waiting: .1));
        Assert.Equal("Persistent City: calendar held 0 s while 1452 residents start the 08:00 plans; routes are being planned. Ctrl+F8: details.",
            CalendarHold.ActiveLine(Facts(due: 1452, planning: true, waiting: .1)));
        Assert.Equal("Persistent City: calendar held 95 s while 1452 residents start the 08:00 plans; routes are being planned. Ctrl+F8: details.",
            CalendarHold.ActiveLine(Facts(due: 1452, planning: true, waiting: 95.3)));
    }

    [Fact]
    public void ReleasedHoldDrawsNoStaleHeldLine()
    {
        Assert.Equal(HudStatus.None, Hud(waiting: 0));
        Assert.Equal(HudStatus.Boundary, Hud(waiting: 0, clipped: true));
        Assert.Equal(HudStatus.None, Hud(waiting: double.NaN));
        Assert.Equal("", CalendarHold.ActiveLine(Facts(waiting: 0)));
    }

    [Fact]
    public void RefusedCityKeepsTheRefusedBox()
    {
        Assert.Equal(HudStatus.Refused, Hud(refused: true));
        Assert.Equal(HudStatus.Refused, Hud(refused: true, waiting: 148, clipped: true));
        Assert.False(CalendarHold.Shown(true, 148));
        Assert.Equal(HudStatus.None, Hud(refused: true, panel: true));
    }

    [Fact]
    public void OpenEconomyPanelHidesTheHeldLine()
    {
        Assert.Equal(HudStatus.None, Hud(waiting: 95, panel: true));
        Assert.Equal(HudStatus.None, Hud(waiting: .1, panel: true));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, waiting: 24, panel: true));
        Assert.Equal(HudStatus.Preparing, Hud(preparing: true, waiting: .1, panel: true));
        Assert.Equal(HudStatus.None, Hud(waiting: 0, clipped: true, panel: true));
        Assert.Equal(HudStatus.None, Hud(ours: false, waiting: 95));
    }

    [Fact]
    public void HudAndDiagnosticsShareOneHeldLineDecision()
    {
        string root = CapabilityReportTests.Root();
        string panel = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Runtime", "FoodEconomyPanel.cs"));
        string status = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Runtime", "AccountingStatus.cs"));
        int gui = panel.IndexOf("private void OnGUI()", StringComparison.Ordinal);
        string draw = panel.Substring(gui, panel.IndexOf("var input = Event.current;", gui, StringComparison.Ordinal) - gui);
        Assert.Contains("double waiting = NativeCityClock.WaitingSeconds;\n            var hud = HudStatusNow(preparing, waiting);", draw);
        Assert.Equal(2, Regex.Matches(draw, Regex.Escape("DrawStatusLine(HeldLine(waiting))")).Count);
        Assert.Equal(2, Regex.Matches(draw, Regex.Escape("hud == HudStatus.Held")).Count);
        Assert.DoesNotContain("PacingAffected", draw);
        Assert.Contains("double waiting = NativeCityClock.WaitingSeconds;\n                string drawnHeld = HudStatusNow(HudPreparing(), waiting) == HudStatus.Held ? HeldLine(waiting) : \"\";", status);
        Assert.Contains("waitingSeconds = waiting,", status);
        Assert.Contains("heldLine = drawnHeld, heldLineVisible = drawnHeld.Length > 0,", status);
    }

    [Fact]
    public void HeldTextKeepsItsRefreshCadenceAcrossBriefHolds()
    {
        double step = CalendarHold.TextRefreshSeconds;
        var plans = CalendarHold.Phase(false, false, true);
        Assert.False(CalendarHold.RefreshText(10, 10 + step / 2, .02, .03, plans, plans));
        Assert.False(CalendarHold.RefreshText(10, 10 + step / 2, .05, .02, plans, plans));
        Assert.True(CalendarHold.RefreshText(10 + step, 10 + step, .02, .03, plans, plans));
        Assert.True(CalendarHold.RefreshText(10, 10 + step / 2, .02, 148, plans, plans));
        Assert.True(CalendarHold.RefreshText(10, 10 + step / 2, .02, step, plans, plans));
    }

    [Fact]
    public void NewHoldPhaseRefreshesTheHeldTextBeforeTheDeadline()
    {
        double step = CalendarHold.TextRefreshSeconds;
        var roads = CalendarHold.Phase(false, false, false);
        var plans = CalendarHold.Phase(false, false, true);
        Assert.Equal(CalendarHold.Classify(Facts(ready: false)), roads);
        Assert.Equal(CalendarHold.Classify(Facts(due: 412, planning: true)), plans);
        Assert.True(CalendarHold.RefreshText(10, 10 + step / 2, .27, .40, plans, roads));
        Assert.True(CalendarHold.RefreshText(10, 10 + step / 2, .45, .40, plans, roads));
        Assert.True(CalendarHold.RefreshText(10, 10 + step / 2, .1, .05, roads, plans));
        Assert.Equal(CalendarHold.Classify(Facts(retime: true, ready: false)), CalendarHold.Phase(true, false, false));
        Assert.Equal(CalendarHold.Classify(Facts(rebuild: true)), CalendarHold.Phase(false, true, true));
    }
}
