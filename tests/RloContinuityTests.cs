using System;
using System.Collections.Generic;
using System.Linq;
using PersistentCity.Compatibility;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;
using Fake = RealLifeOverhaul.Flare;

namespace PersistentCity.Tests
{
    [Collection(RloCompatibilityTests.SharedFlareState)]
    public sealed class RloContinuityTests
    {
        private readonly RloIdentityAdapter adapter = new RloIdentityAdapter();
        public RloContinuityTests() { CityApiHooks.Reset(); RealLifeOverhaul.GoingPublic.InSession = false; }

        private static Fake.FlareDirector Flare(int seed = 1000) => new Fake.FlareDirector
        {
            File = new Fake.FlareFile { Seed = seed }, Running = true,
            Citizens = Enumerable.Range(0, 400).Select(i => new Fake.FlareCitizen
            {
                Index = i, First = "Given" + i, Last = "Family" + i, District = "district" + i % 3,
                Age = 20 + i % 60, Female = i % 2 == 0, Persona = (Fake.FlarePersona)(i % 8)
            }).ToList()
        };

        private static void Serve(Fake.FlareDirector city)
        {
            CityApiHooks.Seed = city.File!.Seed;
            CityApiHooks.Citizens = city.Citizens.Select(c => new CityApiHooks.Citizen(c.Index, c.First, c.Last, c.District, c.Age, c.Female,
                c.Persona.ToString(), Fake.FlareAvatarRules.Citizen(city.File.Seed, c.Index).Seed)).ToList();
        }

        private static CityState Create(RloReadResult ready)
        {
            var homes = Enumerable.Range(0, 40).Select(i => new Place { Id = "home" + i, Name = "Home " + i, Kind = PlaceKind.Home, Capacity = 12,
                District = "district" + i % 3, Position = new Position(i * 30, 0, 0) }).ToArray();
            return Population.CreateFromHousing(ready.Identities, homes, ready.PopulationKey, ready.SourceVersion, ready.CitySeed, 600);
        }

        private static string? SaveAfter(RloReadResult read, CityState state) => DonorReads.Continues(read.Reason) ? SaveCodec.Write(state) : null;

        [Theory]
        [InlineData(0, DonorReadReason.Ready)]
        [InlineData(1, DonorReadReason.Off)]
        [InlineData(2, DonorReadReason.NotYet)]
        [InlineData(3, DonorReadReason.Refreshing)]
        [InlineData(4, DonorReadReason.Shared)]
        [InlineData(5, DonorReadReason.Failed)]
        public void EveryBridgeStatusMapsToItsReasonClass(int status, DonorReadReason reason)
        {
            Serve(Flare());
            var rlo = StandIn.Build("0.99.0");
            var state = Create(adapter.Read(rlo));
            CityApiHooks.CitizensStatus = status;
            var read = adapter.Read(rlo);
            Assert.Equal(reason, read.Reason);
            Assert.Equal(status == 0 ? RloReadStatus.Ready : status == 5 ? RloReadStatus.Incompatible : RloReadStatus.NotReady, read.Status);
            if (status == 5) Assert.Equal("ContractException: RLO's CityApi reported a fault.", read.Message);
            Assert.Equal(status == 0, read.MatchesPopulation(state));
            Assert.Equal(status != 4, DonorReads.Continues(reason));
            Assert.Equal(status is 2 or 3, DonorReads.Starting(reason));
        }

        [Fact]
        public void ApiFaultsAndEmptyAnswersAreClassed()
        {
            Serve(Flare());
            var rlo = StandIn.Build("0.99.0");
            CityApiHooks.Throw = true;
            var thrown = adapter.Read(rlo);
            Assert.Equal((RloReadStatus.Incompatible, DonorReadReason.Incompatible), (thrown.Status, thrown.Reason));
            CityApiHooks.Throw = false; CityApiHooks.Seed = 0;
            Assert.Equal(DonorReadReason.NotYet, adapter.Read(rlo).Reason);
            Serve(Flare()); CityApiHooks.Citizens.Clear();
            Assert.Equal(DonorReadReason.NotYet, adapter.Read(rlo).Reason);
            Assert.Equal(DonorReadReason.Missing, adapter.Read(null).Reason);
            Assert.True(DonorReads.Continues(DonorReadReason.Missing));
        }

        [Fact]
        public void ASavedCityKeepsItsPeopleWhateverRloAnswers()
        {
            Serve(Flare());
            var rlo = StandIn.Build("0.99.0");
            var state = Create(adapter.Read(rlo));
            var data = new Dictionary<string, string> { [SaveStore.StateKey] = SaveCodec.Write(state) };
            string kept = data[SaveStore.StateKey];
            var own = FoundingCitizens.For("a city");

            var opened = new List<SaveSession> { SaveSession.OpenStored(data, own.PopulationKey) };
            foreach (int status in new[] { 1, 2, 3, 5 })
            {
                CityApiHooks.CitizensStatus = status;
                var read = adapter.Read(rlo);
                Assert.Equal(kept, SaveAfter(read, state));
                opened.Add(SaveSession.OpenStored(data, own.PopulationKey));
            }
            Serve(Flare(seed: 2000)); CityApiHooks.CitizensStatus = 0;
            var different = adapter.Read(rlo);
            Assert.False(different.MatchesPopulation(state));
            Assert.Equal(kept, SaveAfter(different, state));
            opened.Add(SaveSession.OpenStored(data, different.PopulationKey));
            foreach (var session in opened)
            {
                Assert.Equal(SaveReadStatus.Loaded, session.InitialReadResult.Status);
                Assert.Equal(kept, SaveCodec.Write(session.InitialReadResult.State!));
            }
            Assert.NotEqual(SaveReadStatus.Loaded, SaveSession.Open(data, own.PopulationKey).InitialReadResult.Status);
        }

        [Fact]
        public void WithoutRloNobodyIsReservedAndACityOfItsOwnPeopleIgnoresRlosIndexes()
        {
            var own = FoundingCitizens.For("a city");
            var guard = new RloPhysicalReservations(null, own.Identities);
            guard.Update();
            Assert.True(guard.Ready); Assert.Empty(guard.ReservedCitizenIds);
            Assert.False(guard.IsReserved("p3")); Assert.False(guard.IsReservedNativePedestrian(new object(), new object()));
            Assert.Null(RloPhysicalReservations.Last);

            Serve(Flare());
            guard = new RloPhysicalReservations(StandIn.Build("0.99.0"), own.Identities);
            Assert.True(guard.Ready, guard.LastError);
            Assert.All(own.Identities, person => Assert.False(guard.IsReserved(person.Id)));
        }

        [Fact]
        public void ReservationsReserveNobodyUnderOffAndEveryoneUnderNotYetOrRefreshing()
        {
            Serve(Flare());
            var rlo = StandIn.Build("0.99.0");
            var ready = adapter.Read(rlo);
            var guard = new RloPhysicalReservations(rlo, ready.Identities);
            Assert.True(guard.Ready, guard.LastError);
            Assert.True(RloPhysicalReservations.Last!.Ready && RloPhysicalReservations.Last.Complete);
            CityApiHooks.ReservedStatus = CityApiHooks.BodiesStatus = 1;
            guard.Update();
            Assert.True(guard.Ready); Assert.False(guard.IsReserved("c3"));
            Assert.True(RloPhysicalReservations.Last!.Complete);
            foreach (int status in new[] { 2, 3 })
            {
                CityApiHooks.ReservedStatus = CityApiHooks.BodiesStatus = status;
                guard.Update();
                Assert.True(guard.Ready); Assert.True(guard.IsReserved("c3")); Assert.True(guard.IsReserved("pc:9"));
                Assert.False(RloPhysicalReservations.Last!.Complete); Assert.True(RloPhysicalReservations.Last.Ready);
                var inputs = CapabilityReportTests.Healthy(); inputs.ReservationsComplete = false;
                Assert.Equal(CapabilityState.Off, CapabilitySnapshot.Build(inputs).State(CapabilityId.RloReservations));
            }
            CityApiHooks.ReservedStatus = 0; CityApiHooks.BodiesStatus = 5;
            guard.Update();
            var stopped = RloPhysicalReservations.Last!;
            Assert.False(stopped.Ready); Assert.Contains("ReadReservedBodies", stopped.Error);
            Assert.Equal(RloReadStatus.Ready, adapter.Read(rlo).Status);
            var report = CapabilityReportTests.Healthy();
            report.ReservationsReady = stopped.Ready; report.ReservationsComplete = stopped.Complete; report.ReservationsError = stopped.Error;
            var built = CapabilitySnapshot.Build(report);
            Assert.Equal(CapabilityState.Off, built.State(CapabilityId.RloReservations));
            Assert.Equal(CapabilityState.Active, built.State(CapabilityId.RloDonor));
            CityApiHooks.LanesStatus = 1;
            Assert.Empty(new RloRoadSpeedOverrides(rlo).Capture());
            foreach (int status in new[] { 2, 3 })
            {
                CityApiHooks.LanesStatus = status;
                Assert.Throws<RloRoadSpeedsNotReadyException>(() => new RloRoadSpeedOverrides(rlo).Capture());
            }
            foreach (int status in new[] { 4, 5 })
            {
                CityApiHooks.LanesStatus = status;
                Assert.IsNotType<RloRoadSpeedsNotReadyException>(Assert.ThrowsAny<InvalidOperationException>(() => new RloRoadSpeedOverrides(rlo).Capture()));
            }
        }

        [Fact]
        public void ReflectionFallbackClassesGoingPublicAsStopAndFlareOffAsTransient()
        {
            var flare = Flare();
            var assembly = typeof(Fake.FlareDirector).Assembly;
            var ready = adapter.ReadContract(assembly, "0.45.0", flare, true);
            Assert.Equal(RloReadStatus.Ready, ready.Status);

            RealLifeOverhaul.GoingPublic.InSession = true;
            var shared = adapter.ReadContract(assembly, "0.45.0", flare, true);
            Assert.Equal(DonorReadReason.Shared, shared.Reason);
            RealLifeOverhaul.GoingPublic.InSession = false;

            flare.Running = false;
            var off = adapter.ReadContract(assembly, "0.45.0", flare, true);
            Assert.Equal(DonorReadReason.Off, off.Reason);
            flare.Running = true;

            Assert.Equal(DonorReadReason.NotYet, adapter.ReadContract(assembly, "0.45.0", new Fake.FlareDirector { Running = true }, true).Reason);
            Assert.Equal(DonorReadReason.NotYet, adapter.ReadContract(assembly, "0.45.0", null, true).Reason);
            Assert.Equal(DonorReadReason.Ready, adapter.ReadContract(assembly, "0.45.0", flare, true).Reason);
        }

        [Fact]
        public void TheReportNamesTheTransientWindowAndTheRunningCity()
        {
            var inputs = CapabilityReportTests.Healthy();
            inputs.RloReason = DonorReadReason.Off; inputs.RloMessage = "RLO's Flare is switched off or not running.";
            var registry = CapabilitySnapshot.Build(inputs);
            string text = new CapabilityReport().Status(registry, "0.9.1", CapabilitySnapshot.Context(inputs));
            Assert.StartsWith("Persistent City capabilities (game 0.9.1): city running\n", text);
            Assert.Contains("rlo.donor optional off: RLO's Flare is switched off or not running. The city keeps the people it has. | scope: whole city", text);
            Assert.Equal(CapabilityState.Active, registry.State(CapabilityId.RloReservations));
            Assert.Equal(CapabilityState.Active, registry.State(CapabilityId.RloRoadSpeeds));

            inputs.RloReason = DonorReadReason.Refreshing;
            registry = CapabilitySnapshot.Build(inputs);
            Assert.Equal(CapabilityState.Active, registry.State(CapabilityId.RloReservations));
            Assert.Equal(CapabilityState.Active, registry.State(CapabilityId.RloRoadSpeeds));
            inputs.RoadSpeedWaiting = "RLO road speed overrides: ReadSlowedLanes: RLO is refreshing the city's citizens.";
            registry = CapabilitySnapshot.Build(inputs);
            Assert.Contains("Route preparation waits for a complete answer; the city keeps running and saving.", registry.Reason(CapabilityId.RloRoadSpeeds));
            Assert.True(registry.IsEnabled(CapabilityScope.MarketResearch));
            Assert.False(registry.IsEnabled(CapabilityScope.RouteTiming));
            inputs.RloReason = DonorReadReason.Ready;
            Assert.Equal(CapabilityState.Off, CapabilitySnapshot.Build(inputs).State(CapabilityId.RloRoadSpeeds));
            Assert.Equal(CapabilityState.Active, CapabilitySnapshot.Build(inputs).State(CapabilityId.RloDonor));
            inputs.RloReason = DonorReadReason.Refreshing; inputs.RoadSpeedWaiting = null;

            inputs.CityActive = false;
            Assert.Equal("start waiting for RLO", CapabilitySnapshot.Context(inputs));
            Assert.Contains("A new city waits for RLO's people.", CapabilitySnapshot.Build(inputs).Reason(CapabilityId.RloDonor));
            inputs.RloReason = DonorReadReason.Shared;
            Assert.Null(CapabilitySnapshot.Context(inputs));
            inputs.RloReason = DonorReadReason.Missing;
            Assert.Equal(CapabilityStartStatus.Ready, CapabilitySnapshot.Build(inputs).Start().Status);
            Assert.Equal(CapabilityState.Absent, CapabilitySnapshot.Build(inputs).State(CapabilityId.RloRoadSpeeds));
        }
    }
}
