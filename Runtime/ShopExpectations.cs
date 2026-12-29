using System.Collections.Generic;
using System.Linq;
using Entities;
using Helpers;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    internal static class ShopExpectations
    {
        internal static List<string> For(BuildingRegistration reg)
        {
            var sets = BusinessTypeHelper.GetData(reg)?.customerDemandSets;
            var save = SaveGameManager.Current;
            var district = NeighborhoodHelper.GetData(reg.Neighborhood);
            if (sets == null || save == null || district == null) return new List<string>();
            return ShopQuality.Expects(sets.Select(s => new KeyValuePair<string, double>(s.type, s.weight)), district.customerDemandsWeight,
                reg.StreetName + ":" + reg.StreetNumber, save.Day * 24L + save.Hour, reg.unprocessedCompletedOrders.Count, 0);
        }
    }
}
