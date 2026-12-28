using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Core;
using Xunit;
using Xunit.Abstractions;

namespace PersistentCity.Tests;

public sealed class Gr5BodyMergeTests
{
    private const int Header = 32, Pointer = 8, Pose = 64, Combine = 80;
    private readonly ITestOutputHelper output;
    public Gr5BodyMergeTests(ITestOutputHelper output) { this.output = output; }

    private sealed class Body
    {
        public int[] Bones = Array.Empty<int>();
        public int[][] Materials = Array.Empty<int[]>();
    }

    private static Body RandomBody(Random dice)
    {
        int renderers = 1 + dice.Next(14);
        var body = new Body { Bones = new int[renderers], Materials = new int[renderers][] };
        for (int r = 0; r < renderers; r++)
        {
            body.Bones[r] = dice.Next(4) == 0 ? dice.Next(1, 120) : 64;
            body.Materials[r] = Enumerable.Range(0, 1 + dice.Next(3)).Select(_ => dice.Next(6)).ToArray();
        }
        return body;
    }

    private static List<(int Material, List<(int Renderer, int Submesh)> Entries)> NativeGrouping(Body body)
    {
        var groups = new Dictionary<int, List<(int, int)>>();
        for (int r = 0; r < body.Bones.Length; r++)
            for (int j = 0; j < body.Materials[r].Length; j++)
            {
                int material = body.Materials[r][j];
                if (groups.ContainsKey(material)) groups[material].Add((r, j));
                if (!groups.ContainsKey(material)) groups.Add(material, new List<(int, int)> { (r, j) });
            }
        return groups.Select(g => (g.Key, g.Value)).ToList();
    }

    private static void Fill(BodyMergePlan plan, Body body)
    {
        plan.Clear();
        for (int r = 0; r < body.Bones.Length; r++)
        {
            int at = plan.AddRenderer(body.Bones[r]);
            for (int j = 0; j < body.Materials[r].Length; j++) plan.AddSubmesh(at, j, body.Materials[r][j]);
        }
        plan.Build();
    }

    [Fact]
    public void ThePlanGroupsSubmeshesAndBonesInTheNativeCombinersOrder()
    {
        var dice = new Random(0x15D);
        var plan = new BodyMergePlan();
        for (int round = 0; round < 500; round++)
        {
            var body = RandomBody(dice);
            Fill(plan, body);
            var native = NativeGrouping(body);
            Assert.Equal(native.Count, plan.Groups);
            var nativeBones = new List<(int Renderer, int Bone)>();
            var planBones = new List<(int Renderer, int Bone)>();
            for (int g = 0; g < native.Count; g++)
            {
                Assert.Equal(native[g].Material, plan.Material(g));
                Assert.Equal(native[g].Entries.Count, plan.GroupLength(g));
                int groupBones = 0;
                for (int e = 0; e < native[g].Entries.Count; e++)
                {
                    var entry = plan.Entry(plan.GroupStart(g) + e);
                    Assert.Equal(native[g].Entries[e], (entry.Renderer, entry.Submesh));
                    for (int k = 0; k < body.Bones[native[g].Entries[e].Renderer]; k++) nativeBones.Add((native[g].Entries[e].Renderer, k));
                    for (int k = 0; k < plan.RendererBones(entry.Renderer); k++) planBones.Add((entry.Renderer, k));
                    groupBones += body.Bones[entry.Renderer];
                }
                Assert.Equal(groupBones, plan.GroupBones(g));
            }
            Assert.Equal(nativeBones, planBones);
            Assert.Equal(nativeBones.Count, plan.TotalBones);
            Assert.Equal(body.Bones.Sum(), plan.SourceBones);
            for (int r = 0; r < body.Bones.Length; r++) Assert.Equal(body.Bones.Take(r).Sum(), plan.RendererBoneStart(r));
        }
    }

    [Fact]
    public void PlanningABodyMergeAllocatesNothingAfterWarmUp()
    {
        var dice = new Random(0x15E);
        var bodies = Enumerable.Range(0, 64).Select(_ => RandomBody(dice)).ToArray();
        var plan = new BodyMergePlan();
        foreach (var body in bodies) Fill(plan, body);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int round = 0; round < 10; round++) foreach (var body in bodies) Fill(plan, body);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static long Bytes(long length, int element) => Header + length * element;

    [Fact]
    public void OneFastMergeFailureSendsEveryLaterMergeToTheNativeCombiner()
    {
        var gate = new BodyMergeGate();
        Assert.True(gate.Allows);
        gate.Fail();
        Assert.False(gate.Allows);
        gate.Fail();
        Assert.False(gate.Allows);
    }
}
