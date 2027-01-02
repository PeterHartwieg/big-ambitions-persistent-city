using System;
using System.Collections.Generic;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests
{
    public sealed class StationaryCrowdsTests
    {
        private sealed class FakeZone
        {
            public bool Alive = true;
            public bool Visible;
            public int Clears;
            public int VisibilityResets;
        }

        [Theory]
        [InlineData(StationarySpawnKind.Ordinary, true, false)]
        [InlineData(StationarySpawnKind.Homeless, true, false)]
        [InlineData(StationarySpawnKind.StreetPerformer, true, true)]
        [InlineData(StationarySpawnKind.Ordinary, false, true)]
        [InlineData(StationarySpawnKind.Homeless, false, true)]
        [InlineData(StationarySpawnKind.StreetPerformer, false, true)]
        public void SpawnPolicySuppressesOrdinaryStandersAndHomelessWhileKeepingStreetPerformers(
            StationarySpawnKind kind, bool overruling, bool expected)
        {
            Assert.Equal(expected, StationaryCrowdPolicy.AllowsSpawn(kind, overruling));
        }

        [Fact]
        public void ClearAllClearsBothVisibleAndNonVisibleZonesAndResetsVisibility()
        {
            var inView = new FakeZone { Visible = true };
            var offView = new FakeZone { Visible = false };
            var result = StationaryCrowdPolicy.ClearAll(
                new[] { inView, offView },
                Array.Empty<FakeZone>(),
                z => z.Alive,
                z => z.Visible,
                z => z.Clears++,
                z => { z.Visible = false; z.VisibilityResets++; });

            Assert.Equal(2, result.Cleared);
            Assert.Equal(1, result.InView);
            Assert.Equal(0, result.ExtraZones);
            Assert.Equal(1, inView.Clears);
            Assert.Equal(1, inView.VisibilityResets);
            Assert.False(inView.Visible);
            Assert.Equal(1, offView.Clears);
            Assert.Equal(1, offView.VisibilityResets);
            Assert.False(offView.Visible);
        }

        [Fact]
        public void ClearAllDeduplicatesRegisteredAndSceneZonesAndCatchesExtraSceneZones()
        {
            var shared = new FakeZone { Visible = true };
            var registeredOnly = new FakeZone { Visible = false };
            var sceneOnlyHidden = new FakeZone { Visible = false };
            var sceneOnlyVisible = new FakeZone { Visible = true };
            var destroyed = new FakeZone { Alive = false, Visible = true };

            var result = StationaryCrowdPolicy.ClearAll(
                new FakeZone?[] { shared, null, registeredOnly, destroyed, shared },
                new FakeZone?[] { shared, sceneOnlyHidden, sceneOnlyVisible, null, destroyed, sceneOnlyHidden },
                z => z.Alive,
                z => z.Visible,
                z => z.Clears++,
                z => { z.Visible = false; z.VisibilityResets++; });

            Assert.Equal(4, result.Cleared);
            Assert.Equal(2, result.InView);
            Assert.Equal(2, result.ExtraZones);
            Assert.Equal(1, shared.Clears);
            Assert.Equal(1, registeredOnly.Clears);
            Assert.Equal(1, sceneOnlyHidden.Clears);
            Assert.Equal(1, sceneOnlyVisible.Clears);
            Assert.False(sceneOnlyVisible.Visible);
            Assert.Equal(0, destroyed.Clears);
        }

        [Fact]
        public void ClearAllHandlesNullSources()
        {
            var result = StationaryCrowdPolicy.ClearAll<FakeZone>(
                null,
                null,
                z => z.Alive,
                z => z.Visible,
                z => z.Clears++,
                z => z.Visible = false);

            Assert.Equal(0, result.Cleared);
            Assert.Equal(0, result.InView);
            Assert.Equal(0, result.ExtraZones);
        }
    }
}
