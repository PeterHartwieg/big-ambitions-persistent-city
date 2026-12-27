using System;
using System.Linq;
using PersistentCity.MovementEquivalence;
using Xunit;

namespace PersistentCity.Tests;

public sealed class MovementEquivalenceTests
{
    private const int Residents = 96;
    private static MovementOptions Small(Action<MovementOptions>? change = null)
    {
        var options = SelfChecks.Small("test", Residents);
        change?.Invoke(options);
        return options;
    }
    private static MovementOptions Plain(Action<MovementOptions>? change = null)
        => Small(o => { o.Driver = false; change?.Invoke(o); });

    private static readonly Lazy<MovementResult> PlainRun = new(() => MovementRun.Run(Plain()));

    private static void EqualsPlain(MovementResult arm, string name)
    {
        var comparison = Equivalence.Compare(arm, PlainRun.Value);
        Assert.True(comparison.Identical, name + ": " + string.Join(" ", comparison.Equal.Where(e => !e.Value).Select(e => e.Key)));
    }

    [Fact]
    public void FrameRateAndAMidJourneyReloadDoNotChangeTheCity()
    {
        var plain = PlainRun.Value;
        Assert.True(plain.Metrics["journeys.walk.count"] > 0 && plain.Metrics["journeys.car.count"] > 0 && plain.Metrics["meals.ownSales"] > 0
            && plain.QueuedFifoSamples > 0, "the fixture must walk, drive, queue and buy");
        var reload = MovementRun.Run(Plain(o => { o.FramesPerSecond = 30; o.ReloadMidJourney = true; }));
        Assert.True(reload.Reloads == 1 && reload.InFlightAtReload > 0);
        EqualsPlain(reload, "bodies-off 30 fps reload");
    }

    [Fact]
    public void ReloadingWithBodiesBoundDoesNotChangeTheCity()
    {
        var reload = MovementRun.Run(Small(o => { o.Focus = FocusPath.AwayReturn; o.Bodies.Pedestrians = 1; o.Bodies.Vehicles = 1;
            o.Bodies.AcquisitionFailurePercent = 50; o.FramesPerSecond = 30; o.ReloadMidJourney = true; }));
        Assert.True(reload.Reloads == 1 && reload.BodiesAtReload > 0);
        EqualsPlain(reload, "away/return 1/1 50 % 30 fps reload");
    }

    [Fact]
    public void HiddenTravelWithSlowBodiesDoesNotChangeTheCity()
    {
        var hidden = MovementRun.Run(Small(o => { o.Focus = FocusPath.Sweep; o.Bodies.AcquisitionFailurePercent = 10;
            o.Bodies.Lag = LagModel.SlowHeadCar; o.HiddenTravel = true; }));
        Assert.True(hidden.Metrics["bodies.hiddenTravelFrames"] > 0 && hidden.Metrics["bodies.carFrames"] > 0 && hidden.Metrics["bodies.walkerFrames"] > 0);
        EqualsPlain(hidden, "sweep 48/24 10 % slow head cars hidden travel");
    }
}
