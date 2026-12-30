using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public readonly struct ParkingSpot
    {
        public ParkingSpot(Position at, double yawDegrees, int lane) { At = at; YawDegrees = yawDegrees; Lane = lane; }
        public Position At { get; }
        public double YawDegrees { get; }
        public int Lane { get; }
    }

    public sealed class ParkingSpotMap
    {
        public const double MaximumRiseMetres = 1.5;
        private const double CellMetres = 16;
        private readonly List<ParkingSpot> spots = new List<ParkingSpot>();
        private readonly Dictionary<(int X, int Z), List<int>> cells = new Dictionary<(int, int), List<int>>();

        public ParkingSpotMap(IEnumerable<ParkingSpot> source)
        {
            foreach (var spot in source)
            {
                if (!spot.At.IsFinite || !Position.Finite(spot.YawDegrees)) continue;
                var key = (Cell(spot.At.X), Cell(spot.At.Z));
                if (!cells.TryGetValue(key, out var list)) cells.Add(key, list = new List<int>());
                list.Add(spots.Count);
                spots.Add(spot);
            }
        }

        public int Count => spots.Count;
        public ParkingSpot this[int index] => spots[index];

        public int Nearest(Position from, double radius)
        {
            int best = -1;
            double nearest = double.PositiveInfinity;
            if (!from.IsFinite) return best;
            for (int x = Cell(from.X - radius); x <= Cell(from.X + radius); x++)
                for (int z = Cell(from.Z - radius); z <= Cell(from.Z + radius); z++)
                {
                    if (!cells.TryGetValue((x, z), out var list)) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!InReach(from, list[i], radius, out double distance) || distance >= nearest) continue;
                        nearest = distance; best = list[i];
                    }
                }
            return best;
        }

        public void Within(Position from, double radius, List<int> found)
        {
            found.Clear();
            if (!from.IsFinite) return;
            for (int x = Cell(from.X - radius); x <= Cell(from.X + radius); x++)
                for (int z = Cell(from.Z - radius); z <= Cell(from.Z + radius); z++)
                {
                    if (!cells.TryGetValue((x, z), out var list)) continue;
                    for (int i = 0; i < list.Count; i++) if (InReach(from, list[i], radius, out _)) found.Add(list[i]);
                }
            found.Sort((a, b) =>
            {
                int order = Position.Distance(from, spots[a].At).CompareTo(Position.Distance(from, spots[b].At));
                return order != 0 ? order : a.CompareTo(b);
            });
        }

        private bool InReach(Position from, int index, double radius, out double distance)
        {
            var at = spots[index].At;
            distance = Position.Distance(from, at);
            return distance <= radius && Math.Abs(from.Y - at.Y) <= MaximumRiseMetres;
        }

        private static int Cell(double value) => (int)Math.Floor(value / CellMetres);
    }
}
