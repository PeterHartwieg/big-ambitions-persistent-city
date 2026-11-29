using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PersistentCity.Core;

namespace PersistentCity.Compatibility
{
    public static class RloPopulationKeyCheck
    {
        public const int DigestHex = 8;
        public const int KeyHex = 12;
        public const string Unavailable = "unavailable";
        private static readonly string[] Parts = { "ids", "names", "districts", "ages", "sexes", "personas", "looks" };
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static string TryDescribe(string result, CityState? saved, RloReadResult live, string readiness)
        {
            try { return Describe(result, saved, live, readiness); }
            catch (Exception error) { return "Population key check failed: " + error.GetType().Name + " result=" + Token(result) + "."; }
        }

        public static PopulationKeyRetryDecision Recheck(PopulationKeyRetry retry, object? current, RloReadResult live, double now, string readiness, out string terminal, out string refusal)
        {
            if (retry == null) throw new ArgumentNullException(nameof(retry));
            if (live == null) throw new ArgumentNullException(nameof(live));
            terminal = refusal = "";
            var expected = retry.Expected;
            var decision = retry.Decide(current, live.Status == RloReadStatus.Ready ? live.PopulationKey : null, now,
                live.Status == RloReadStatus.NotReady && DonorReads.Transient(live.Reason));
            if (decision != PopulationKeyRetryDecision.Refuse) return decision;
            string continuity = expected == null ? "none" : live.Continuity(expected).ToString();
            terminal = TryDescribe("deadline-" + continuity, expected, live, readiness);
            refusal = retry.Refusal + " Final RLO re-check read " + live.Status + " (" + continuity + ", " + live.Reason + ").";
            return decision;
        }

        public static string Describe(string result, CityState? saved, RloReadResult live, string readiness)
        {
            if (live == null) throw new ArgumentNullException(nameof(live));
            var savedIdentities = saved == null ? null : Sorted(saved.SourceIdentities);
            bool ready = live.Status == RloReadStatus.Ready;
            var liveIdentities = Sorted(live.Identities);
            var line = new StringBuilder(768);
            line.Append("Population key check result=").Append(Token(result))
                .Append(" readiness={status=").Append(live.Status).Append(" reason=").Append(live.Reason)
                .Append(" path=").Append(Path(live)).Append(" rlo=").Append(Token(live.SourceVersion))
                .Append(" identities=").Append(ready || liveIdentities.Count > 0 ? liveIdentities.Count.ToString(Invariant) : Unavailable).Append('/').Append(RloIdentityAdapter.ReviewedPopulation.ToString(Invariant));
            if (!string.IsNullOrEmpty(readiness)) line.Append(' ').Append(readiness);
            line.Append("} saved/live seed=").Append(saved == null ? "none" : saved.Seed.ToString(Invariant)).Append('/').Append(ready ? live.CitySeed.ToString(Invariant) : Unavailable)
                .Append(" count=").Append(savedIdentities == null ? "none" : savedIdentities.Count.ToString(Invariant)).Append('/').Append(ready ? liveIdentities.Count.ToString(Invariant) : Unavailable)
                .Append(" key=").Append(saved == null ? "none" : ShortKey(saved.PopulationKey)).Append('/').Append(ready ? ShortKey(live.PopulationKey) : Unavailable);
            if (saved != null && savedIdentities != null)
                line.Append(" saved_key_recomputed=").Append(ShortKey(RloIdentityAdapter.PopulationHash(saved.Seed, savedIdentities)))
                    .Append(" saved_rlo=").Append(Token(saved.RloVersion));
            line.Append(" parts");
            using (var hash = SHA256.Create())
            {
                var text = new StringBuilder(liveIdentities.Count * 16);
                for (int part = 0; part < Parts.Length; part++)
                    line.Append(' ').Append(Parts[part]).Append('=').Append(savedIdentities == null ? "none" : Digest(hash, text, savedIdentities, part))
                        .Append('/').Append(ready ? Digest(hash, text, liveIdentities, part) : Unavailable);
            }
            if (saved != null && savedIdentities != null)
            {
                if (ready) Differences(line, saved.Seed != live.CitySeed, savedIdentities, liveIdentities);
                else line.Append(" differ=").Append(Unavailable);
            }
            return line.Append('.').ToString();
        }

        private static void Differences(StringBuilder line, bool seed, List<CitizenIdentity> saved, List<CitizenIdentity> live)
        {
            var byId = new Dictionary<string, CitizenIdentity>(live.Count, StringComparer.Ordinal);
            foreach (var identity in live) byId[identity.Id] = identity;
            var counts = new int[Parts.Length];
            string first = "none";
            int onlySaved = 0;
            foreach (var kept in saved)
            {
                if (!byId.TryGetValue(kept.Id, out var current)) { onlySaved++; if (first == "none") first = Token(kept.Id) + ".id"; continue; }
                byId.Remove(kept.Id);
                for (int part = 1; part < Parts.Length; part++)
                {
                    if (string.Equals(Field(kept, part), Field(current, part), StringComparison.Ordinal)) continue;
                    counts[part]++;
                    if (first == "none") first = Token(kept.Id) + "." + Parts[part].TrimEnd('s');
                }
            }
            line.Append(" differ={seed=").Append(seed ? "yes" : "no")
                .Append(" only_saved=").Append(onlySaved.ToString(Invariant)).Append(" only_live=").Append(byId.Count.ToString(Invariant));
            for (int part = 1; part < Parts.Length; part++) line.Append(' ').Append(Parts[part]).Append('=').Append(counts[part].ToString(Invariant));
            line.Append(" first=").Append(first).Append('}');
        }

        private static List<CitizenIdentity> Sorted(IReadOnlyList<CitizenIdentity>? identities)
        {
            var sorted = new List<CitizenIdentity>(identities?.Count ?? 0);
            if (identities != null) foreach (var identity in identities) if (identity != null) sorted.Add(identity);
            sorted.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            return sorted;
        }

        private static string Field(CitizenIdentity identity, int part) => part switch
        {
            0 => identity.Id ?? "",
            1 => identity.Name ?? "",
            2 => identity.District ?? "",
            3 => identity.Age.ToString(Invariant),
            4 => identity.Female ? "1" : "0",
            5 => ((int)identity.Persona).ToString(Invariant),
            _ => identity.AppearanceSeed.ToString(Invariant),
        };

        private static string Digest(SHA256 hash, StringBuilder text, List<CitizenIdentity> identities, int part)
        {
            text.Clear();
            foreach (var identity in identities) text.Append(Field(identity, part)).Append('\n');
            return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())), DigestHex);
        }

        private static string Hex(byte[] bytes, int characters)
        {
            var text = new StringBuilder(characters);
            for (int i = 0; i < bytes.Length && text.Length < characters; i++) text.Append(bytes[i].ToString("x2", Invariant));
            return text.ToString(0, Math.Min(characters, text.Length));
        }

        private static string ShortKey(string? key)
        {
            if (string.IsNullOrEmpty(key)) return "none";
            int cut = key!.LastIndexOf(':');
            string prefix = cut >= 0 ? key.Substring(0, cut + 1) : "";
            string digest = cut >= 0 ? key.Substring(cut + 1) : key;
            return Token(prefix.Length > 24 ? prefix.Substring(0, 24) : prefix) + Token(digest.Length > KeyHex ? digest.Substring(0, KeyHex) : digest);
        }

        private static string Path(RloReadResult live)
            => live.Message.IndexOf("CityApi", StringComparison.Ordinal) >= 0 ? "CityApi" : live.Message.IndexOf("reflection", StringComparison.Ordinal) >= 0 ? "reflection" : "none";

        private static string Token(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "none";
            var text = new StringBuilder(Math.Min(value!.Length, 40));
            for (int i = 0; i < value.Length && text.Length < 40; i++)
            {
                char c = value[i];
                text.Append(char.IsWhiteSpace(c) || c == '{' || c == '}' || c == '/' || c == '=' ? '_' : c);
            }
            return text.ToString();
        }
    }
}
