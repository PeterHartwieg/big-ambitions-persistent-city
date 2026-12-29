using System;
using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests;

public sealed class WalkerGaitTests
{
    private readonly record struct Pose(double Blend, double Motion, bool Jogging)
    {
        public double Strides => Motion * (Jogging ? WalkerGait.JogClipStrides : WalkerGait.WalkClipStrides);
    }

    private static double Cycle(double strides) => strides - Math.Round(strides);

    private static List<Pose> Play(WalkerGait gait, double speed, double seconds, double frame)
    {
        var poses = new List<Pose>();
        for (double t = 0; t < seconds; t += frame)
        {
            gait.Advance(speed, frame);
            poses.Add(new Pose(gait.Blend, gait.MotionTime, gait.Jogging));
        }
        return poses;
    }

    [Theory]
    [InlineData(1.2, false)]
    [InlineData(2.0, false)]
    [InlineData(2.5, true)]
    [InlineData(3.0, true)]
    public void ASteadyPacePlaysOneClipWithPlantedFeetAtAHumanCadence(double speed, bool jogging)
    {
        const double frame = 1.0 / 60;
        var gait = new WalkerGait();
        Play(gait, speed, 2, frame);
        var steady = Play(gait, speed, 4, frame);

        Assert.All(steady, p => Assert.Equal(jogging ? WalkerGait.JogBlend : WalkerGait.WalkBlend, p.Blend));
        double clips = (steady[^1].Motion - steady[0].Motion) / ((steady.Count - 1) * frame);
        Assert.Equal(speed, clips * (jogging ? WalkerGait.JogClipMetres : WalkerGait.WalkClipMetres), 6);
        double stepsPerMinute = 120 * (steady[^1].Strides - steady[0].Strides) / ((steady.Count - 1) * frame);
        Assert.InRange(stepsPerMinute, 80, 195);
    }

    [Theory]
    [InlineData(1.0 / 144)]
    [InlineData(1.0 / 30)]
    [InlineData(0.15)]
    public void ChangingGaitKeepsTheStridePhaseAndNeverRunsBackwards(double frame)
    {
        for (int start = 0; start < 40; start++)
        {
            var gait = new WalkerGait();
            Play(gait, 2, 1 + start * 0.037, frame);
            var poses = new List<Pose> { new(gait.Blend, gait.MotionTime, gait.Jogging) };
            poses.AddRange(Play(gait, 3, 1.5, frame));
            poses.AddRange(Play(gait, 2, 1.5, frame));

            int changes = 0;
            for (int i = 1; i < poses.Count; i++)
            {
                Pose before = poses[i - 1], after = poses[i];
                Assert.True(after.Motion > before.Motion);
                Assert.True(Math.Abs(after.Blend - before.Blend) <= (WalkerGait.JogBlend - WalkerGait.WalkBlend) * frame / WalkerGait.BlendSeconds + 1e-9);
                if (before.Jogging == after.Jogging) continue;
                changes++;
                double outgoing = before.Jogging ? WalkerGait.JogClipStrides : WalkerGait.WalkClipStrides;
                double played = outgoing * (before.Jogging ? 2 : 3) * frame / (before.Jogging ? WalkerGait.JogClipMetres : WalkerGait.WalkClipMetres);
                Assert.Equal(0, Cycle(outgoing * (after.Motion - before.Motion) - played), 9);
                double walk = after.Motion * WalkerGait.WalkClipStrides, jog = after.Motion * WalkerGait.JogClipStrides;
                Assert.InRange(Math.Abs(Cycle(walk - jog)), 0, 3 * frame);
            }
            Assert.Equal(2, changes);
        }
    }

    [Fact]
    public void PaceWobbleBetweenTheThresholdsDoesNotFlipTheGait()
    {
        var walking = new WalkerGait();
        var jogging = new WalkerGait();
        Play(jogging, 3, 1, 1.0 / 60);
        for (int i = 0; i < 300; i++)
        {
            double speed = i % 2 == 0 ? 2.12 : 2.23;
            walking.Advance(speed, 1.0 / 60);
            jogging.Advance(speed, 1.0 / 60);
            Assert.False(walking.Jogging);
            Assert.True(jogging.Jogging);
        }
    }
}
