using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public sealed class RoadStretches
    {
        internal const int MaximumEdges = 64;
        private enum PointKind : byte { Unseen, Between, Divider, Decision }
        private readonly int[] firstFrom, stretchOf, placeOf, firstPoint, points, firstShare, shareLinks;
        private readonly double[] shares;
        public int Count => firstPoint.Length - 1;
        public int Decisions { get; }

        internal static RoadStretches? Build(int edgeCount, int[] from, int[] to, int[] link, Func<int, double> linkShare)
        {
            int highest = -1;
            for (int i = 0; i < edgeCount; i++) highest = Math.Max(highest, Math.Max(from[i], to[i]));
            if (highest < 0 || highest > 1024L + edgeCount * 8L) return null;
            return new RoadStretches(highest + 1, edgeCount, from, to, link, linkShare);
        }

        private RoadStretches(int nodes, int edgeCount, int[] from, int[] to, int[] link, Func<int, double> linkShare)
        {
            var first = new int[nodes + 1];
            var incoming = new int[nodes];
            for (int i = 0; i < edgeCount; i++) { first[from[i] + 1]++; incoming[to[i]]++; }
            for (int i = 0; i < nodes; i++) first[i + 1] += first[i];
            var edges = new int[edgeCount];
            var next = new int[nodes];
            for (int i = 0; i < edgeCount; i++) edges[first[from[i]] + next[from[i]]++] = i;

            var kind = new PointKind[nodes];
            for (int i = 0; i < nodes; i++) if (incoming[i] != 1 || first[i + 1] - first[i] != 1) kind[i] = PointKind.Decision;
            void Divide(int node)
            {
                for (int k = first[node]; k < first[node + 1]; k++)
                {
                    int at = to[edges[k]];
                    for (int length = 1; kind[at] == PointKind.Unseen; length++)
                    {
                        kind[at] = PointKind.Between;
                        if (length == MaximumEdges) { kind[at] = PointKind.Divider; length = 0; }
                        at = to[edges[first[at]]];
                    }
                }
            }
            for (int i = 0; i < nodes; i++) if (kind[i] == PointKind.Decision) Divide(i);
            for (int i = 0; i < nodes; i++) if (kind[i] == PointKind.Unseen) { kind[i] = PointKind.Decision; Divide(i); }

            firstFrom = new int[nodes + 1];
            for (int i = 0; i < nodes; i++)
            {
                firstFrom[i + 1] = firstFrom[i] + (kind[i] >= PointKind.Divider ? first[i + 1] - first[i] : 0);
                if (kind[i] >= PointKind.Divider) Decisions++;
            }
            int count = firstFrom[nodes];
            firstPoint = new int[count + 1]; firstShare = new int[count + 1];
            points = new int[edgeCount + count];
            stretchOf = incoming; placeOf = next;
            var links = new int[edgeCount]; var parts = new double[edgeCount];
            int stretch = 0, point = 0, share = 0;
            for (int node = 0; node < nodes; node++)
            {
                if (kind[node] < PointKind.Divider) continue;
                stretchOf[node] = -1;
                for (int k = first[node]; k < first[node + 1]; k++)
                {
                    points[point++] = node;
                    int edge = edges[k], start = firstPoint[stretch];
                    while (true)
                    {
                        if (share == firstShare[stretch] || links[share - 1] != link[edge]) links[share++] = link[edge];
                        parts[share - 1] += linkShare(edge);
                        int at = to[edge];
                        points[point++] = at;
                        if (kind[at] >= PointKind.Divider) break;
                        stretchOf[at] = stretch; placeOf[at] = point - 1 - start;
                        edge = edges[first[at]];
                    }
                    stretch++;
                    firstPoint[stretch] = point; firstShare[stretch] = share;
                }
            }
            shareLinks = links; shares = parts;
        }

        internal bool Contains(int node) => node < stretchOf.Length;
        internal int StretchOf(int node) => stretchOf[node];
        internal int PlaceOf(int node) => placeOf[node];
        internal int FirstFrom(int node) => firstFrom[node];
        internal int EndFrom(int node) => firstFrom[node + 1];
        internal ReadOnlySpan<int> Points(int stretch) => points.AsSpan(firstPoint[stretch], firstPoint[stretch + 1] - firstPoint[stretch]);
        internal int Tail(int stretch) => points[firstPoint[stretch + 1] - 1];

        internal double Delay(int stretch, Func<int, double> linkDelay)
        {
            double total = 0;
            for (int i = firstShare[stretch]; i < firstShare[stretch + 1]; i++) total += linkDelay(shareLinks[i]) * shares[i];
            return total;
        }
    }

    public sealed class RoadStretchPrices
    {
        private readonly double[] minutes;
        private readonly int[] pricedAt;
        private readonly List<int> blocked = new List<int>();
        private int epoch = 1;
        public RoadStretches Stretches { get; }
        public long Priced { get; private set; }

        public RoadStretchPrices(RoadStretches stretches)
        {
            Stretches = stretches ?? throw new ArgumentNullException(nameof(stretches));
            minutes = new double[stretches.Count]; pricedAt = new int[stretches.Count];
        }

        public void Expire()
        {
            if (epoch == int.MaxValue) { Array.Clear(pricedAt, 0, pricedAt.Length); epoch = 0; }
            epoch++;
            blocked.Clear();
        }

        public void ExpireBlocked()
        {
            foreach (int stretch in blocked) pricedAt[stretch] = 0;
            blocked.Clear();
        }

        internal void ExpireEdge(int from, int to)
        {
            int stretch = Stretches.StretchOf(to) >= 0 ? Stretches.StretchOf(to) : Stretches.StretchOf(from);
            if (stretch >= 0) { pricedAt[stretch] = 0; return; }
            for (stretch = Stretches.FirstFrom(from); stretch < Stretches.EndFrom(from); stretch++)
                if (Stretches.Points(stretch)[1] == to) pricedAt[stretch] = 0;
        }

        internal bool TryGet(int stretch, out double price) { price = minutes[stretch]; return pricedAt[stretch] == epoch; }
        internal void Set(int stretch, double price)
        {
            minutes[stretch] = price; pricedAt[stretch] = epoch; Priced++;
            if (double.IsInfinity(price)) blocked.Add(stretch);
        }
    }
}
