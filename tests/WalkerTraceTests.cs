using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class WalkerTraceTests
{
    private static WalkerStep Step(double x, bool minute = true, double speed = 2, bool red = false, bool path = true, double player = 20)
        => new WalkerStep(new Position(x, 0, 0), minute, speed, false, red, path, player, .2);

    private static List<string> Walk(WalkerStep last, WalkerStep after, bool touching = false)
    {
        var lines = new List<string>(); var trace = new WalkerTrace { Write = lines.Add };
        trace.Detail(true);
        for (int i = 0; i < 4; i++) { trace.Begin(i, i * .02); trace.Observe("a", i == 3 ? last : Step(i * .04), .02, i * .02, (_, _) => touching); }
        trace.Begin(4, .08); trace.Observe("a", after, .02, .08, (_, _) => touching);
        return lines;
    }

    [Theory]
    [InlineData(false, 0, false, true, 20, false, WalkerStopCause.ClockHeld)]
    [InlineData(true, 0, false, true, 20, false, WalkerStopCause.CaughtUp)]
    [InlineData(true, 2, true, true, 20, false, WalkerStopCause.RedLight)]
    [InlineData(true, 2, false, false, 20, false, WalkerStopCause.NoPath)]
    [InlineData(true, 2, false, true, .8, false, WalkerStopCause.Player)]
    [InlineData(true, 2, false, true, 20, true, WalkerStopCause.OtherPerson)]
    [InlineData(true, 2, false, true, 20, false, WalkerStopCause.Unknown)]
    public void AStopNamesItsCause(bool minute, double speed, bool red, bool path, double player, bool touching, WalkerStopCause cause)
    {
        var at = Step(.12, minute, speed, red, path, player);
        Assert.Contains("cause=" + cause, Assert.Single(Walk(at, at, touching)));
    }

    [Fact]
    public void TheMinuteSummaryCountsStopsPathsAndJumps()
    {
        var lines = new List<string>(); var trace = new WalkerTrace { Write = lines.Add };
        double x = 0;
        for (int i = 0; i < 100; i++)
        {
            trace.Begin(i, i * .02);
            if (i == 30) trace.Path("b", default, WalkerPathCause.NextCorner, true, i * .02);
            if (i < 40 || i > 44) x += .04;
            trace.Observe("a", Step(x, i < 39 || i > 43, i < 39 || i > 43 ? 2 : 0), .02, i * .02);
        }
        trace.Jump("a", default, new Position(3, 0, 0), "faded out");
        trace.Begin(100, 61);
        string line = Assert.Single(lines);
        Assert.Contains("people=1 ", line); Assert.Contains("stops=1 under_half_a_second=1 causes=[ClockHeld=1]", line);
        Assert.Contains("new_paths=1 [NextCorner=1]", line); Assert.Contains("stops_after_someone_elses=1", line); Assert.Contains("jumps=1", line);
    }

    [Fact]
    public void AWalkerKeepsAnEvenPaceWhileTheCityTakesMostOfASecondOverANewMinute()
    {
        const double frame = 1.0 / 60, pace = 2;
        double clock = 0, logical = 0, body = 0, slowest = pace, fastest = 0;
        for (int i = 0; i < 3600; i++)
        {
            clock += pace * frame;
            if (i % 180 >= 50) logical = clock;
            double lag = logical - body, speed = WalkerFollow.CommandSpeed(pace * WalkerFollow.PaceFactor(lag + clock - logical), lag, frame);
            body += speed * frame;
            Assert.True(body <= logical + 1e-9);
            if (i > 360) { slowest = System.Math.Min(slowest, speed); fastest = System.Math.Max(fastest, speed); }
        }
        Assert.InRange(slowest, 1.7, pace); Assert.InRange(fastest, 1.7, pace); Assert.InRange(clock - body, 1, WalkerFollow.CatchUpMetres);
    }
}
