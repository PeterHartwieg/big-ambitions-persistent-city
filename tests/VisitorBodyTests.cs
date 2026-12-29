using System;
using System.Linq;
using PersistentCity.Core;
using PersistentCity.MovementEquivalence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class VisitorBodyTests
{
    private static MovementOptions Visitors(Action<MovementOptions>? change = null)
    {
        var options = SelfChecks.Small("f5i", 300);
        options.Visitors = true;
        change?.Invoke(options);
        return options;
    }

    [Fact]
    public void VisitorBodiesAreBoundAcrossAReloadAndChangeNoOutcome()
    {
        var plain = MovementRun.Run(Visitors(o => o.Driver = false));
        Assert.True(plain.Metrics["visitors.arrivals"] > 0 && plain.Metrics["visitors.purchases"] > 0 && plain.Metrics["visitors.foodSpentUnits"] > 0,
            "the visitor fixture must travel, buy and pay");
        long frames = 0, travelling = 0;
        var reload = MovementRun.Run(Visitors(o =>
        {
            o.ReloadMidJourney = true;
            o.AfterFrame = (city, _) =>
            {
                if (frames++ % 600 != 0) return;
                Assert.True(city.ActiveJourneyIndexMatchesState());
                foreach (var routine in city.State.VisitorRoutines.Where(r => r.Phase == CitizenPhase.Travelling))
                {
                    travelling++;
                    Assert.Contains(routine, city.ActiveJourneys.BodyCandidates);
                }
            };
        }));
        Assert.True(travelling > 0 && reload.Reloads == 1 && reload.VisitorBodiesAtReload.Count > 0);
        Assert.True(reload.VisitorsReacquiredAfterReload > 0, "a visitor bound at the reload received a body again");
        var comparison = Equivalence.Compare(reload, plain);
        Assert.True(comparison.Identical, string.Join(" ", comparison.Equal.Where(e => !e.Value).Select(e => e.Key)));
        Assert.Equal(plain.Boundaries.Select(b => b.VisitorsSha256), reload.Boundaries.Select(b => b.VisitorsSha256));
    }
}
