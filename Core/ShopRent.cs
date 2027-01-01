using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public sealed class ShopRent
    {
        public const double ReachMetres = 250, WorkerWeight = .5, TouristWeight = 2;
        public const double TypicalRent = 100, TypicalSquareMetres = 75, QuietShare = .3, BusyGrowth = 1.3, SizeGrowth = .6;
        private readonly Dictionary<string, double> index = new Dictionary<string, double>(StringComparer.Ordinal);

        public ShopRent(IEnumerable<Place> places, VisitorAreas? areas)
        {
            if (places == null) throw new ArgumentNullException(nameof(places));
            var shops = new List<Place>(); var crowds = new List<(Position At, double People)>();
            var shopsIn = new Dictionary<string, int>(StringComparer.Ordinal);
            var all = new List<Place>(places);
            long beds = 0;
            foreach (var place in all)
            {
                if (PortalPlaces.Is(place)) continue;
                if (place.Kind == PlaceKind.Home) beds += place.Capacity;
                if (Retail(place)) { shops.Add(place); shopsIn[place.District] = shopsIn.TryGetValue(place.District, out int n) ? n + 1 : 1; }
            }
            if (shops.Count == 0) return;
            foreach (var place in all)
                if (!PortalPlaces.Is(place) && place.Capacity > 0)
                    if (place.Kind == PlaceKind.Home) crowds.Add((place.Position, (double)place.Capacity * CityBalance.CityResidentTotal / beds));
                    else if (place.Kind == PlaceKind.Work) crowds.Add((place.Position, WorkerWeight * place.Capacity));
            if (areas != null)
            {
                var tourists = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var area in areas.In(all).Areas)
                    if (shopsIn.TryGetValue(area.District, out int count)) tourists[area.District] = TouristWeight * area.Tourists / count;
                foreach (var shop in shops) if (tourists.TryGetValue(shop.District, out double people)) crowds.Add((shop.Position, people));
            }
            var near = new double[shops.Count];
            for (int i = 0; i < near.Length; i++)
                foreach (var crowd in crowds) near[i] += crowd.People * Math.Exp(-Position.Distance(shops[i].Position, crowd.At) / ReachMetres);
            var sorted = (double[])near.Clone();
            Array.Sort(sorted);
            double typical = (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
            if (!(typical > 0)) return;
            for (int i = 0; i < near.Length; i++) index[shops[i].Id] = near[i] / typical;
        }

        public int Shops => index.Count;
        public double? Footfall(string placeId) => index.TryGetValue(placeId, out double value) ? value : (double?)null;
        public double? Daily(string placeId, double squareMetres) => squareMetres > 0 && index.TryGetValue(placeId, out double value) ? Daily(value, squareMetres) : (double?)null;
        public static double Daily(double footfall, double squareMetres)
            => TypicalRent * (QuietShare + (1 - QuietShare) * Math.Pow(Math.Max(0, footfall), BusyGrowth)) * Math.Pow(squareMetres / TypicalSquareMetres, SizeGrowth);

        private static bool Retail(Place place) => place.Kind == PlaceKind.Shop || place.Kind == PlaceKind.Leisure && place.Id.EndsWith(":shop", StringComparison.Ordinal);
    }
}
