using System;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using PersistentCity.Core;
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
        Assert.Equal(EconomyPanelLines.RivalBlock(view), shown);
        Assert.Equal(EconomyPanelLines.RivalBlock(null), EconomyPanelLines.Rival(null).Summary);
        Assert.Empty(EconomyPanelLines.Rival(null).Days);
    }

    [Fact]
    public void ShopStatusLineIsEmptyForManagedShopsAndNamesThePauseOtherwise()
    {
        Assert.Equal("", EconomyPanelLines.ShopPaused(""));
        Assert.Equal("Waiting for business ownership. Resident sales are paused for this shop.", EconomyPanelLines.ShopPaused("Waiting for business ownership"));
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

    [Theory, MemberData(nameof(Holds))]
    public void HeldLineNamesCauseAndProgress(string name, string expected)
    {
        var facts = Case(name);
        Assert.Equal(expected, CalendarHold.Line(facts));
        Assert.Contains(CalendarHold.Cause(facts), CalendarHold.Detail(facts));
        Assert.StartsWith("Calendar held now for 150.4 s while ", CalendarHold.Detail(facts));
    }
}
