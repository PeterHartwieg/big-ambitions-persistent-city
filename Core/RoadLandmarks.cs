using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public sealed class RoadLandmarks
    {
        private const int PerDistrict = 4, MaximumDistricts = 4, SmallestDistrict = 500;
        private readonly int nodes, columns;
        private readonly double[] minutes;
        public int Count => columns / 2;

        private RoadLandmarks(int nodes, int columns, double[] minutes) { this.nodes = nodes; this.columns = columns; this.minutes = minutes; }

        internal static RoadLandmarks? Build(int edgeCount, int[] from, int[] to, Func<int, double> edgeMinutes)
        {
            int highest = -1;
            for (int i = 0; i < edgeCount; i++) highest = Math.Max(highest, Math.Max(from[i], to[i]));
            if (highest < 0 || highest > 1024L + edgeCount * 8L) return null;
            int nodes = highest + 1;
            var cost = new double[edgeCount];
            for (int i = 0; i < edgeCount; i++) cost[i] = edgeMinutes(i);
            var ahead = new Links(nodes, edgeCount, from, to, cost);
            var back = new Links(nodes, edgeCount, to, from, cost);
            var members = Districts(nodes, ahead, back, out var districts);
            int columns = 0;
            foreach (var (_, count) in districts) columns += 2 * Math.Min(PerDistrict, count);
            var table = new double[nodes * columns];
            var search = new RoadSearchWorkspace();
            var nearest = new double[nodes];
            int column = 0;
            foreach (var (first, count) in districts)
            {
                for (int i = 0; i < count; i++) nearest[members[first + i]] = double.PositiveInfinity;
                Distances(ahead, nodes, members[first], table, columns, column, search);
                int landmark = members[first];
                for (int i = 1; i < count; i++)
                    if (table[members[first + i] * columns + column] > table[landmark * columns + column]) landmark = members[first + i];
                for (int k = 0; k < PerDistrict && k < count; k++)
                {
                    Distances(ahead, nodes, landmark, table, columns, column, search);
                    Distances(back, nodes, landmark, table, columns, column + 1, search);
                    landmark = members[first];
                    for (int i = 0; i < count; i++)
                    {
                        int node = members[first + i], row = node * columns + column;
                        nearest[node] = Math.Min(nearest[node], table[row] + table[row + 1]);
                        if (nearest[node] > nearest[landmark]) landmark = node;
                    }
                    column += 2;
                }
            }
            return new RoadLandmarks(nodes, columns, table);
        }

        internal bool Begin(int start, int goal, Guide guide)
        {
            guide.Count = 0;
            if (start >= nodes || goal >= nodes) return false;
            guide.EnsureCapacity(columns);
            int startRow = start * columns, goalRow = goal * columns;
            for (int column = 0; column < columns; column++)
            {
                double atStart = minutes[startRow + column], atGoal = minutes[goalRow + column];
                bool startKnown = !double.IsInfinity(atStart), goalKnown = !double.IsInfinity(atGoal);
                if ((column & 1) == 0 ? startKnown && !goalKnown : goalKnown && !startKnown) return false;
                if (startKnown && goalKnown) { guide.Columns[guide.Count] = column; guide.AtGoal[guide.Count++] = atGoal; }
            }
            return true;
        }

        internal double Remaining(int node, Guide guide)
        {
            if (node >= nodes) return double.PositiveInfinity;
            double best = 0;
            int row = node * columns;
            for (int i = 0; i < guide.Count; i++)
            {
                int column = guide.Columns[i];
                double here = minutes[row + column];
                if ((column & 1) == 0)
                {
                    if (!double.IsInfinity(here)) best = Math.Max(best, guide.AtGoal[i] - here);
                }
                else if (double.IsInfinity(here)) return double.PositiveInfinity;
                else best = Math.Max(best, here - guide.AtGoal[i]);
            }
            return best;
        }

        internal sealed class Guide
        {
            internal int[] Columns = Array.Empty<int>();
            internal double[] AtGoal = Array.Empty<double>();
            internal int Count;
            internal void EnsureCapacity(int columns)
            {
                if (Columns.Length >= columns) return;
                Columns = new int[columns]; AtGoal = new double[columns];
            }
        }

        private sealed class Links
        {
            internal readonly int[] First, Target;
            internal readonly double[] Cost;
            internal Links(int nodes, int count, int[] from, int[] to, double[] cost)
            {
                First = new int[nodes + 1]; Target = new int[count]; Cost = new double[count];
                for (int i = 0; i < count; i++) First[from[i] + 1]++;
                for (int i = 0; i < nodes; i++) First[i + 1] += First[i];
                var next = (int[])First.Clone();
                for (int i = 0; i < count; i++) { int slot = next[from[i]]++; Target[slot] = to[i]; Cost[slot] = cost[i]; }
            }
        }

        private static int[] Districts(int nodes, Links ahead, Links back, out List<(int First, int Count)> districts)
        {
            var order = new int[nodes];
            var cursor = new int[nodes];
            var seen = new bool[nodes];
            var stack = new int[nodes];
            int ordered = 0, depth = 0;
            for (int root = 0; root < nodes; root++)
            {
                if (seen[root]) continue;
                seen[root] = true; cursor[root] = ahead.First[root]; stack[depth++] = root;
                while (depth != 0)
                {
                    int node = stack[depth - 1];
                    if (cursor[node] == ahead.First[node + 1]) { order[ordered++] = node; depth--; continue; }
                    int next = ahead.Target[cursor[node]++];
                    if (seen[next]) continue;
                    seen[next] = true; cursor[next] = ahead.First[next]; stack[depth++] = next;
                }
            }
            districts = new List<(int First, int Count)>(MaximumDistricts + 1);
            Array.Clear(seen, 0, nodes);
            var members = cursor;
            int placed = 0;
            for (int i = nodes - 1; i >= 0; i--)
            {
                if (seen[order[i]]) continue;
                int first = placed;
                seen[order[i]] = true; stack[depth++] = order[i];
                while (depth != 0)
                {
                    int node = stack[--depth];
                    members[placed++] = node;
                    for (int k = back.First[node]; k < back.First[node + 1]; k++)
                        if (!seen[back.Target[k]]) { seen[back.Target[k]] = true; stack[depth++] = back.Target[k]; }
                }
                Keep(districts, first, placed - first);
            }
            return members;
        }

        private static void Keep(List<(int First, int Count)> districts, int first, int count)
        {
            int at = districts.Count;
            while (at > 0 && districts[at - 1].Count < count) at--;
            if (at == MaximumDistricts) return;
            districts.Insert(at, (first, count));
            while (districts.Count > MaximumDistricts || districts.Count > 1 && districts[districts.Count - 1].Count < SmallestDistrict)
                districts.RemoveAt(districts.Count - 1);
        }

        private static void Distances(Links links, int nodes, int source, double[] table, int columns, int column, RoadSearchWorkspace search)
        {
            for (int node = 0; node < nodes; node++) table[node * columns + column] = double.PositiveInfinity;
            table[source * columns + column] = 0;
            search.Begin(nodes);
            search.SetDistance(source, 0, -1); search.Add((0, 0, source));
            while (search.Count != 0)
            {
                var current = search.Pop();
                for (int k = links.First[current.Node]; k < links.First[current.Node + 1]; k++)
                {
                    int next = links.Target[k], cell = next * columns + column;
                    double cost = current.Cost + links.Cost[k], old = table[cell];
                    if (old <= cost) continue;
                    if (!double.IsInfinity(old)) search.Remove((old, old, next));
                    table[cell] = cost; search.SetDistance(next, cost, current.Node); search.Add((cost, cost, next));
                }
            }
        }
    }
}
