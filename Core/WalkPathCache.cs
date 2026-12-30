using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct WalkPathKey : IEquatable<WalkPathKey>
    {
        private readonly long ax, ay, az, bx, by, bz;
        public WalkPathKey(Position a, Position b)
        {
            ax = BitConverter.DoubleToInt64Bits(a.X); ay = BitConverter.DoubleToInt64Bits(a.Y); az = BitConverter.DoubleToInt64Bits(a.Z);
            bx = BitConverter.DoubleToInt64Bits(b.X); by = BitConverter.DoubleToInt64Bits(b.Y); bz = BitConverter.DoubleToInt64Bits(b.Z);
        }
        public bool Equals(WalkPathKey other) => ax == other.ax && ay == other.ay && az == other.az && bx == other.bx && by == other.by && bz == other.bz;
        public override bool Equals(object? obj) => obj is WalkPathKey other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                long hash = ax;
                hash = hash * 31 + ay; hash = hash * 31 + az; hash = hash * 31 + bx; hash = hash * 31 + by; hash = hash * 31 + bz;
                return (int)hash ^ (int)(hash >> 32);
            }
        }
    }

    public sealed class WalkPathCache<TPath> where TPath : class
    {
        public const int DefaultLimit = 16384;
        public const int RefreshEpochs = 10;
        public const int MaximumEpochs = 20;

        private sealed class Entry
        {
            public WalkPathKey Key;
            public TPath Path = null!;
            public bool Found, Used;
            public long Epoch;
        }

        private readonly int limit;
        private readonly Dictionary<WalkPathKey, Entry> entries = new Dictionary<WalkPathKey, Entry>();
        private readonly Queue<Entry> order = new Queue<Entry>();
        private long epoch;

        public WalkPathCache(int limit = DefaultLimit)
        {
            if (limit < 1) throw new ArgumentOutOfRangeException(nameof(limit));
            this.limit = limit;
        }

        public int Count => entries.Count;
        public int Limit => limit;
        public object Retained => entries;
        public long Evictions { get; private set; }

        public void BeginEpoch() => epoch++;
        public void Distrust() => epoch += RefreshEpochs;
        public void Clear() { entries.Clear(); order.Clear(); }

        public bool Contains(WalkPathKey key) => entries.TryGetValue(key, out var entry) && Usable(entry);

        public bool TryGet(WalkPathKey key, out TPath? path)
        {
            path = null;
            if (!entries.TryGetValue(key, out var entry) || !Usable(entry)) return false;
            entry.Used = true;
            path = entry.Path;
            return true;
        }

        public bool NeedsWork(WalkPathKey key)
            => !entries.TryGetValue(key, out var entry) || !Usable(entry) || epoch - entry.Epoch >= RefreshEpochs;

        public void Put(WalkPathKey key, TPath path, bool found)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (!entries.TryGetValue(key, out var entry))
            {
                if (entries.Count >= limit) Evict();
                entry = new Entry { Key = key };
                entries.Add(key, entry); order.Enqueue(entry);
            }
            entry.Path = path; entry.Found = found; entry.Epoch = epoch;
        }

        public void Replace(WalkPathKey key, TPath path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (entries.TryGetValue(key, out var entry)) entry.Path = path;
        }

        private bool Usable(Entry entry) => epoch - entry.Epoch < (entry.Found ? MaximumEpochs : 1);

        private void Evict()
        {
            while (true)
            {
                var oldest = order.Dequeue();
                if (oldest.Used && Usable(oldest)) { oldest.Used = false; order.Enqueue(oldest); continue; }
                entries.Remove(oldest.Key); Evictions++;
                return;
            }
        }
    }
}
