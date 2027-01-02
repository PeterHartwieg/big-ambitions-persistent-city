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
    [InlineData(2.5, false)]
    [InlineData(2.65, true)]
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
            poses.AddRange(Play(gait, 3, WalkerGait.MinimumGaitSeconds + 1.5, frame));
            poses.AddRange(Play(gait, 2, WalkerGait.MinimumGaitSeconds + 1.5, frame));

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
        Play(jogging, 3, WalkerGait.MinimumGaitSeconds + 1, 1.0 / 60);
        for (int i = 0; i < 300; i++)
        {
            double speed = i % 2 == 0 ? WalkerGait.StopJogMetresPerSecond + 0.05 : WalkerGait.StartJogMetresPerSecond - 0.05;
            walking.Advance(speed, 1.0 / 60);
            jogging.Advance(speed, 1.0 / 60);
            Assert.False(walking.Jogging);
            Assert.True(jogging.Jogging);
        }
    }

    [Fact]
    public void SlightBriskWalkDoesNotStartJogging()
    {
        const double frame = 1.0 / 60;
        foreach (double speed in new[] { 2.1, 2.3, 2.45, WalkerGait.StartJogMetresPerSecond - 0.01 })
        {
            var gait = new WalkerGait();
            var poses = Play(gait, speed, 5, frame);
            Assert.All(poses, p => Assert.False(p.Jogging));
        }
    }

    [Fact]
    public void MinimumGaitCommitmentPreventsShortIntermittentJogStutter()
    {
        const double frame = 1.0 / 60;
        var gait = new WalkerGait();
        for (int i = 0; i < 600 && !gait.Jogging; i++) gait.Advance(3.0, frame);
        Assert.True(gait.Jogging);

        var duringHold = Play(gait, 2.0, WalkerGait.MinimumGaitSeconds - 0.2, frame);
        Assert.All(duringHold, p => Assert.True(p.Jogging));

        for (int i = 0; i < 600 && gait.Jogging; i++) gait.Advance(2.0, frame);
        Assert.False(gait.Jogging);

        var walkHold = Play(gait, 3.0, WalkerGait.MinimumGaitSeconds - 0.2, frame);
        Assert.All(walkHold, p => Assert.False(p.Jogging));

        Play(gait, 3.0, 1.5, frame);
        Assert.True(gait.Jogging);
    }

    [Fact]
    public void AlternatingShortBurstsDoNotStutterBetweenWalkAndJog()
    {
        const double frame = 1.0 / 60;
        var gait = new WalkerGait();
        bool last = gait.Jogging;
        int changes = 0;
        for (int burst = 0; burst < 12; burst++)
        {
            double speed = burst % 2 == 0 ? 2.8 : 2.0;
            foreach (var pose in Play(gait, speed, 0.5, frame))
            {
                if (pose.Jogging != last) { changes++; last = pose.Jogging; }
            }
        }
        Assert.InRange(changes, 1, 3);
    }

    [Fact]
    public void SharpSlowdownExitsJoggingWithoutWaitingForFullHold()
    {
        const double frame = 1.0 / 60;
        var gait = new WalkerGait();
        for (int i = 0; i < 600 && !gait.Jogging; i++) gait.Advance(3.0, frame);
        Assert.True(gait.Jogging);

        Play(gait, WalkerGait.ForceWalkMetresPerSecond - 0.2, WalkerGait.BlendSeconds + 0.8, frame);
        Assert.False(gait.Jogging);
    }

    [Fact]
    public void DisallowingJogStartPreventsNewJogWhileExistingJoggersEaseOut()
    {
        const double frame = 1.0 / 60;
        var walking = new WalkerGait();
        for (int i = 0; i < 300; i++)
        {
            walking.Advance(3.0, frame, allowStartJog: false);
            Assert.False(walking.Jogging);
        }

        var jogging = new WalkerGait();
        for (int i = 0; i < 600 && !jogging.Jogging; i++) jogging.Advance(3.0, frame, allowStartJog: true);
        Assert.True(jogging.Jogging);
        for (int i = 0; i < 300; i++) jogging.Advance(2.0, frame, allowStartJog: false);
        Assert.False(jogging.Jogging);
    }

    [Fact]
    public void BriefNavigationStopPreservesCooldownInsteadOfAllowingImmediateRejog()
    {
        const double frame = 1.0 / 60;
        var gait = new WalkerGait();
        for (int i = 0; i < 600 && !gait.Jogging; i++) gait.Advance(3.0, frame);
        Assert.True(gait.Jogging);

        gait.Advance(0, frame);
        Assert.False(gait.Jogging);

        var afterStop = Play(gait, 3.0, WalkerGait.MinimumGaitSeconds - 0.2, frame);
        Assert.All(afterStop, p => Assert.False(p.Jogging));

        Play(gait, 3.0, 1.5, frame);
        Assert.True(gait.Jogging);
    }
}
