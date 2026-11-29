using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using PersistentCity.Compatibility;
using PersistentCity.Core;
using PersistentCity.Persistence;
using Xunit;

namespace PersistentCity.Tests
{
    [Collection(RloCompatibilityTests.SharedFlareState)]
    public sealed class PopulationKeyCheckTests
    {
        private readonly RloIdentityAdapter adapter = new RloIdentityAdapter();
        private readonly Xunit.Abstractions.ITestOutputHelper output;

        public PopulationKeyCheckTests(Xunit.Abstractions.ITestOutputHelper output) { this.output = output; CityApiHooks.Reset(); }

        private static void Serve(int seed, int count = 400, Func<int, string>? district = null, Func<int, string>? last = null)
        {
            RealLifeOverhaul.GoingPublic.InSession = false;
            CityApiHooks.Seed = seed;
            CityApiHooks.Citizens = Enumerable.Range(0, count).Reverse().Select(i => new CityApiHooks.Citizen(i, "Given" + i, last?.Invoke(i) ?? "Family" + i,
                district?.Invoke(i) ?? "district" + i % 3, 20 + i % 60, i % 2 == 0, ((Persona)(i % 8)).ToString(), 7000 + i)).ToList();
        }

        private RloReadResult Read(int seed, Func<int, string>? district = null, Func<int, string>? last = null)
        {
            Serve(seed, district: district, last: last);
            var read = adapter.Read(StandIn.Build("1.0.35"));
            Assert.Equal(RloReadStatus.Ready, read.Status);
            return read;
        }

        private static Dictionary<string, string> Saved(RloReadResult source, out string payload)
        {
            var city = Population.CreateFromHousing(source.Identities,
                new[] { new Place { Id = "home", Name = "Home", Kind = PlaceKind.Home, Capacity = 1000 } }, source.PopulationKey, source.SourceVersion, source.CitySeed, 4680);
            payload = SaveCodec.Write(city);
            return new Dictionary<string, string>(StringComparer.Ordinal) { [SaveStore.StateKey] = payload };
        }

        [Theory]
        [InlineData(160)]
        [InlineData(399)]
        public void APartlyReadyRloPopulationNeverYieldsAPopulationKey(int ready)
        {
            Serve(1000, ready);
            var partial = adapter.Read(StandIn.Build("1.0.35"));
            Assert.NotEqual(RloReadStatus.Ready, partial.Status);
            Assert.Equal("", partial.PopulationKey);
            Assert.Empty(partial.Identities);

            Serve(1000); CityApiHooks.CitizensStatus = 3;
            var refreshing = adapter.Read(StandIn.Build("1.0.35"));
            Assert.Equal(RloReadStatus.NotReady, refreshing.Status);
            Assert.Equal("", refreshing.PopulationKey);
        }

        [Fact]
        public void ARefusalWhileRloSettlesIsRecheckedAndTheSameCityAttachesOnceTheKeyMatches()
        {
            var full = Read(1000);
            var data = Saved(full, out string payload);
            var unsettled = Read(1000, district: i => "district" + i % 4);
            Assert.NotEqual(full.PopulationKey, unsettled.PopulationKey);

            var refused = SaveSession.Open(data, unsettled.PopulationKey).InitialReadResult;
            Assert.Equal(SaveReadStatus.Invalid, refused.Status);
            Assert.Null(refused.State);
            Assert.Equal(full.PopulationKey, refused.OtherPopulation!.PopulationKey);
            Assert.Same(payload, data[SaveStore.StateKey]);

            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.True(retry.Refused(save, refused.OtherPopulation.PopulationKey, 10, "Population save refused: " + refused.Error));
            Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, unsettled.PopulationKey, 11));
            Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, null, 12));
            Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, Read(1000, district: i => "district" + i % 5).PopulationKey, 12.5));
            Assert.Equal(1, retry.Attempts);
            var settled = Read(1000);
            Assert.Equal(PopulationKeyRetryDecision.Start, retry.Decide(save, settled.PopulationKey, 13));

            var loaded = SaveSession.Open(data, settled.PopulationKey).InitialReadResult;
            Assert.Equal(SaveReadStatus.Loaded, loaded.Status);
            Assert.True(settled.MatchesPopulation(loaded.State!));
            Assert.Same(payload, data[SaveStore.StateKey]);
        }

        [Fact]
        public void AGenuinelyDifferentPopulationIsStillRefusedAndThePayloadKept()
        {
            var original = Read(1000);
            var data = Saved(original, out string payload);
            foreach (var other in new[] { Read(2000), Read(1000, last: i => i == 7 ? "Elsewhere" : "Family" + i) })
            {
                var refused = SaveSession.Open(data, other.PopulationKey).InitialReadResult;
                Assert.Equal(SaveReadStatus.Invalid, refused.Status);
                Assert.Contains("another population", refused.Error);
                Assert.Null(refused.State);
                Assert.False(other.MatchesPopulation(refused.OtherPopulation!));

                var save = new object();
                var retry = new PopulationKeyRetry();
                Assert.True(retry.Refused(save, refused.OtherPopulation!.PopulationKey, 100, "Population save refused: " + refused.Error));
                for (double t = 100; t < 100 + PopulationKeyRetry.WindowSeconds; t += 1)
                    Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, other.PopulationKey, t));
                Assert.Equal(1, retry.Attempts);
                Assert.Equal(PopulationKeyRetryDecision.Refuse, retry.Decide(save, other.PopulationKey, 100 + PopulationKeyRetry.WindowSeconds));
                Assert.Equal(PopulationKeyRetryDecision.Refuse, retry.Decide(save, original.PopulationKey, 100 + PopulationKeyRetry.WindowSeconds));
                Assert.Equal("Population save refused: Stored state belongs to another population.", retry.Refusal);
                Assert.Same(payload, data[SaveStore.StateKey]);
            }
        }

        [Fact]
        public void AnActivationReadThatIsRefreshingOrChangedIsRecheckedUntilTheFullKeyMatchesAgain()
        {
            var full = Read(1000);
            var data = Saved(full, out string payload);
            var worker = SaveSession.Open(data, full.PopulationKey).InitialReadResult;
            Assert.Equal(SaveReadStatus.Loaded, worker.Status);
            var state = worker.State!;
            Assert.True(full.MatchesPopulation(state));

            Serve(1000); CityApiHooks.CitizensStatus = 3;
            var refreshing = adapter.Read(StandIn.Build("1.0.35"));
            CityApiHooks.CitizensStatus = 0;
            Assert.Equal(RloReadStatus.NotReady, refreshing.Status);
            Assert.False(refreshing.MatchesPopulation(state));
            string line = RloPopulationKeyCheck.TryDescribe("activation-" + refreshing.Continuity(state), state, refreshing, "attempt=1");
            Assert.StartsWith("Population key check result=activation-Transient readiness={status=NotReady", line);
            Assert.Contains(" identities=unavailable/400 attempt=1", line);
            Assert.Contains(" seed=1000/unavailable count=400/unavailable key=" + Short(full.PopulationKey) + "/unavailable ", line);
            Assert.Contains(" ids=", line);
            Assert.Matches(" ids=[0-9a-f]{8}/unavailable", line);
            Assert.EndsWith(" differ=unavailable.", line);
            Assert.DoesNotContain("only_saved", line);

            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.True(retry.Refused(save, state.PopulationKey, 20, "RLO donor catalogue changed during initialization."));
            Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, refreshing.PopulationKey, 21));
            var changed = Read(1000, district: i => "district" + i % 4);
            Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, changed.PopulationKey, 22));
            var settled = Read(1000);
            Assert.Equal(PopulationKeyRetryDecision.Start, retry.Decide(save, settled.PopulationKey, 23));

            var again = SaveSession.Open(data, settled.PopulationKey).InitialReadResult;
            Assert.Equal(SaveReadStatus.Loaded, again.Status);
            Assert.True(settled.MatchesPopulation(again.State!));
            Assert.Same(payload, data[SaveStore.StateKey]);

            Assert.True(retry.Refused(save, state.PopulationKey, 24, "changed"));
            Assert.Equal(PopulationKeyRetryDecision.Refuse, retry.Decide(save, settled.PopulationKey, 20 + PopulationKeyRetry.WindowSeconds));
        }

        [Fact]
        public void ARefreshSeenAtActivationKeepsTheDependencyWindowForTheFirstRecheck()
        {
            var full = Read(1000);
            var data = Saved(full, out _);
            var state = SaveSession.Open(data, full.PopulationKey).InitialReadResult.State!;
            Serve(1000); CityApiHooks.CitizensStatus = 3;
            var refreshing = adapter.Read(StandIn.Build("1.0.35"));
            CityApiHooks.CitizensStatus = 0;
            Assert.Equal(RloReadStatus.NotReady, refreshing.Status);
            bool transient = StartupClockHold.DependencyStarting(refreshing.Reason);
            Assert.True(transient);

            double late = 20 + PopulationKeyRetry.WindowSeconds + 1;
            Assert.True(late < 20 + StartupClockHold.DependencyWaitSeconds);
            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.True(retry.Refused(save, state.PopulationKey, 20, "changed", state, dependencyStarting: transient));
            var settled = Read(1000);
            Assert.Equal(PopulationKeyRetryDecision.Start, RloPopulationKeyCheck.Recheck(retry, save, settled, late, "attempt=2", out _, out _));

            var other = new PopulationKeyRetry();
            Assert.True(other.Refused(save, state.PopulationKey, 20, "changed", state, dependencyStarting: transient));
            var changed = Read(1000, district: i => "district" + i % 4);
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(other, save, changed, late, "attempt=2", out _, out _));

            var plain = new PopulationKeyRetry();
            Assert.True(plain.Refused(save, state.PopulationKey, 20, "changed", state));
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(plain, save, settled, late, "attempt=2", out _, out _));
        }

        [Fact]
        public void RefreshingThenAStableDifferentReadyKeyIsDescribedAtTheDeadline()
        {
            var full = Read(1000);
            var data = Saved(full, out string payload);
            var state = SaveSession.Open(data, full.PopulationKey).InitialReadResult.State!;
            Serve(1000); CityApiHooks.CitizensStatus = 3;
            var refreshing = adapter.Read(StandIn.Build("1.0.35"));
            CityApiHooks.CitizensStatus = 0;

            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.True(retry.Refused(save, state.PopulationKey, 50, "RLO donor catalogue changed during initialization (Transient, " + refreshing.Reason + ").", state));
            var other = Read(1000, district: i => "district" + i % 4);
            for (double t = 51; t < 50 + PopulationKeyRetry.WindowSeconds; t += 1)
            {
                Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(retry, save, other, t, retry.AttemptField(deadline: true), out string waiting, out string none));
                Assert.Equal("", waiting);
                Assert.Equal("", none);
            }
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(retry, save, other, 50 + PopulationKeyRetry.WindowSeconds, retry.AttemptField(deadline: true), out string terminal, out string refusal));
            output.WriteLine(terminal);
            Assert.Contains(" identities=400/400 attempt=1}", terminal);
            Assert.DoesNotContain("attempt=2", terminal);
            Assert.Equal("attempt=2", retry.AttemptField(deadline: false));
            Assert.StartsWith("Population key check result=deadline-Different readiness={status=Ready", terminal);
            Assert.Contains(" key=" + Short(full.PopulationKey) + "/" + Short(other.PopulationKey) + " ", terminal);
            Assert.Contains("differ={seed=no only_saved=0 only_live=0 names=0 districts=", terminal);
            Assert.StartsWith("RLO donor catalogue changed during initialization (Transient", refusal);
            Assert.EndsWith(" Final RLO re-check read Ready (Different, Ready).", refusal);
            Assert.Same(payload, data[SaveStore.StateKey]);
        }

        [Fact]
        public void ARefreshAtActivationLongerThanTheKeyWindowStillAttachesTheMatchingCatalogue()
        {
            var full = Read(1000);
            var data = Saved(full, out string payload);
            var state = SaveSession.Open(data, full.PopulationKey).InitialReadResult.State!;
            Serve(1000); CityApiHooks.CitizensStatus = 3;
            var refreshing = adapter.Read(StandIn.Build("1.0.35"));
            CityApiHooks.CitizensStatus = 0;
            Assert.Equal(RloReadStatus.NotReady, refreshing.Status);
            Assert.True(StartupClockHold.DependencyStarting(refreshing.Reason));

            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.True(retry.Refused(save, state.PopulationKey, 50, "RLO donor catalogue changed during initialization.", state));
            for (double t = 51; t < 50 + PopulationKeyRetry.WindowSeconds + 30; t += 1)
                Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(retry, save, refreshing, t, "", out _, out _));
            var settled = Read(1000);
            Assert.Equal(PopulationKeyRetryDecision.Start, RloPopulationKeyCheck.Recheck(retry, save, settled, 50 + PopulationKeyRetry.WindowSeconds + 30, "", out _, out _));
            Assert.False(retry.Refused(save, state.PopulationKey, 50 + PopulationKeyRetry.WindowSeconds + 31, "changed", state));
            Assert.Same(payload, data[SaveStore.StateKey]);

            var bounded = new PopulationKeyRetry();
            Assert.True(bounded.Refused(save, state.PopulationKey, 0, "changed", state));
            Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(bounded, save, refreshing, 40, "", out _, out _));
            var other = Read(1000, district: i => "district" + i % 4);
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(bounded, save, other, 41, "", out _, out _));
            var early = new PopulationKeyRetry();
            Assert.True(early.Refused(save, state.PopulationKey, 0, "changed", state));
            Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(early, save, refreshing, 5, "", out _, out _));
            Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(early, save, other, 6, "", out _, out _));
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(early, save, settled, PopulationKeyRetry.WindowSeconds, "", out _, out _));

            var neverSettles = new PopulationKeyRetry();
            Assert.True(neverSettles.Refused(save, state.PopulationKey, 0, "changed", state));
            Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(neverSettles, save, refreshing, StartupClockHold.DependencyWaitSeconds - 1, "", out _, out _));
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(neverSettles, save, refreshing, StartupClockHold.DependencyWaitSeconds, "", out _, out string terminal));
            Assert.NotEqual("", terminal);
        }

        [Fact]
        public void ANewCityBuiltFromAnEarlierSnapshotIsRebuiltFromTheNextReadyPopulation()
        {
            var first = Read(1000, district: i => "district" + i % 4);
            var places = new[] { new Place { Id = "home", Name = "Home", Kind = PlaceKind.Home, Capacity = 1000 } };
            var provisional = Population.CreateFromHousing(first.Identities, places, first.PopulationKey, first.SourceVersion, first.CitySeed, 4680);
            var settled = Read(1000);
            Assert.False(settled.MatchesPopulation(provisional));

            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.True(retry.Refused(save, provisional.PopulationKey, 10, "RLO donor catalogue changed during initialization (Different, Ready).", provisional, provisional: true));
            Serve(1000); CityApiHooks.CitizensStatus = 3;
            var refreshing = adapter.Read(StandIn.Build("1.0.35"));
            CityApiHooks.CitizensStatus = 0;
            Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(retry, save, refreshing, 11, "", out _, out _));
            Assert.Equal(PopulationKeyRetryDecision.Start, RloPopulationKeyCheck.Recheck(retry, save, settled, 12, "", out string terminal, out _));
            Assert.Equal("", terminal);

            var empty = new Dictionary<string, string>(StringComparer.Ordinal);
            Assert.Equal(SaveReadStatus.Missing, SaveSession.Open(empty, settled.PopulationKey).InitialReadResult.Status);
            var rebuilt = Population.CreateFromHousing(settled.Identities, places, settled.PopulationKey, settled.SourceVersion, settled.CitySeed, 4680);
            Assert.True(settled.MatchesPopulation(rebuilt));
            Assert.Empty(empty);

            Assert.True(retry.Refused(save, rebuilt.PopulationKey, 13, "changed", rebuilt, provisional: true));
            Assert.Equal(PopulationKeyRetryDecision.Refuse, RloPopulationKeyCheck.Recheck(retry, save, first, 10 + PopulationKeyRetry.WindowSeconds, "", out terminal, out _));
            Assert.StartsWith("Population key check result=deadline-Different", terminal);

            var existing = new PopulationKeyRetry();
            Assert.True(existing.Refused(save, provisional.PopulationKey, 10, "changed", provisional));
            Assert.Equal(PopulationKeyRetryDecision.Wait, RloPopulationKeyCheck.Recheck(existing, save, settled, 12, "", out _, out _));
        }

        [Fact]
        public void TheDiagnosticNeverThrowsIntoTheAttachPath()
        {
            var original = Read(1000);
            var broken = new CityState { Seed = 1000, PopulationKey = original.PopulationKey };
            broken.SourceIdentities.Add(new CitizenIdentity { Id = null! });
            Assert.ThrowsAny<Exception>(() => RloPopulationKeyCheck.Describe("match", broken, original, "attempt=1"));
            string line = RloPopulationKeyCheck.TryDescribe("match", broken, original, "attempt=1");
            Assert.StartsWith("Population key check failed: ", line);
            Assert.EndsWith(" result=match.", line);
        }

        [Fact]
        public void RecheckingIsBoundedPerSaveAndStartsAgainForAnotherSave()
        {
            var save = new object();
            var retry = new PopulationKeyRetry();
            Assert.Equal(PopulationKeyRetryDecision.Start, retry.Decide(save, "k0", 0));
            Assert.False(retry.Refused(save, "", 0, "refused"));
            Assert.False(retry.Active);
            for (int attempt = 1; attempt < PopulationKeyRetry.MaximumAttempts; attempt++)
            {
                Assert.True(retry.Refused(save, "saved", attempt, "refused"));
                Assert.Equal(PopulationKeyRetryDecision.Wait, retry.Decide(save, "k" + attempt, attempt + 0.5));
                Assert.Equal(PopulationKeyRetryDecision.Start, retry.Decide(save, "saved", attempt + 0.5));
            }
            Assert.False(retry.Refused(save, "saved", 5, "refused"));
            Assert.Equal(PopulationKeyRetry.MaximumAttempts, retry.Attempts);
            var late = new PopulationKeyRetry();
            Assert.True(late.Refused(save, "a", 0, "refused"));
            Assert.False(late.Refused(save, "a", PopulationKeyRetry.WindowSeconds, "refused"));

            var next = new object();
            Assert.True(retry.ForSave(save));
            Assert.Equal(PopulationKeyRetryDecision.Start, retry.Decide(next, "k-last", 6));
            Assert.False(retry.Active);
            Assert.Equal(0, retry.Attempts);
        }

        [Fact]
        public void TheKeyCheckLineNamesSeedCountReadinessAndKeyPartsSavedAndLive()
        {
            var original = Read(1000);
            var data = Saved(original, out _);
            var districts = Read(1000, district: i => "district" + i % 4);
            var stored = SaveSession.Open(data, districts.PopulationKey).InitialReadResult.OtherPopulation!;

            var started = Stopwatch.GetTimestamp();
            string line = RloPopulationKeyCheck.Describe("refused", stored, districts, "attempt=1 rereading_s=0.0 reads=3 loading=False day=3");
            double milliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            output.WriteLine(line);
            started = Stopwatch.GetTimestamp();
            RloPopulationKeyCheck.Describe("refused", stored, districts, "attempt=2");
            double warm = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            output.WriteLine("describe_ms first=" + milliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                + " warm=" + warm.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " length=" + line.Length);

            Assert.StartsWith("Population key check result=refused readiness={status=Ready reason=Ready path=CityApi rlo=1.0.35 identities=400/400 attempt=1", line);
            Assert.Contains(" seed=1000/1000 count=400/400 ", line);
            Assert.Contains(" key=" + Short(original.PopulationKey) + "/" + Short(districts.PopulationKey) + " ", line);
            Assert.Contains(" saved_key_recomputed=" + Short(original.PopulationKey) + " ", line);
            foreach (var part in new[] { "ids", "names", "districts", "ages", "sexes", "personas", "looks" })
                Assert.Matches(" " + part + "=[0-9a-f]{8}/[0-9a-f]{8}", line);
            Assert.Matches(" districts=([0-9a-f]{8})/(?!\\1)[0-9a-f]{8}", line);
            Assert.Matches(" names=([0-9a-f]{8})/\\1", line);
            Assert.Contains("differ={seed=no only_saved=0 only_live=0 names=0 districts=", line);
            Assert.Contains(" ages=0 sexes=0 personas=0 looks=0 first=c10.district}", line);
            Assert.DoesNotContain("Given", line);
            Assert.DoesNotContain("Family", line);
            Assert.True(line.Length < 1200, line.Length.ToString());

            var seed = RloPopulationKeyCheck.Describe("refused", stored, Read(2000), "");
            Assert.Contains(" seed=1000/2000 ", seed);
            Assert.Contains("differ={seed=yes", seed);

            var match = RloPopulationKeyCheck.Describe("match", stored, original, "attempt=1");
            Assert.Contains("result=match", match);
            Assert.Contains(" key=" + Short(original.PopulationKey) + "/" + Short(original.PopulationKey) + " ", match);
            Assert.Contains("differ={seed=no only_saved=0 only_live=0 names=0 districts=0 ages=0 sexes=0 personas=0 looks=0 first=none}", match);

            var created = RloPopulationKeyCheck.Describe("new", null, original, "attempt=1");
            Assert.Contains(" seed=none/1000 count=none/400 key=none/", created);
            Assert.DoesNotContain("differ=", created);
        }

        private static string Short(string key) => key.Substring(0, key.LastIndexOf(':') + 1) + key.Substring(key.LastIndexOf(':') + 1, RloPopulationKeyCheck.KeyHex);
    }
}
