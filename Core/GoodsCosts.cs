using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class GoodsCosts
    {
        private static readonly Dictionary<string, double> dearer = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["ba:itemname_freshfood"] = 2.2, ["ba:itemname_frozenfood"] = 3.5, ["ba:itemname_icecream"] = 1.45,
            ["ba:itemname_classiccheapmaleclothing"] = 1.05, ["ba:itemname_classiccheapfemaleclothing"] = 1.05, ["ba:itemname_moderncheapmaleclothing"] = 1.05, ["ba:itemname_moderncheapfemaleclothing"] = 1.05,
            ["ba:itemname_classicexpensivemaleclothing"] = 1.3, ["ba:itemname_classicexpensivefemaleclothing"] = 1.3, ["ba:itemname_modernexpensivemaleclothing"] = 1.3, ["ba:itemname_modernexpensivefemaleclothing"] = 1.3,
            ["ba:itemname_smartphone1"] = 1.45, ["ba:itemname_smartphone2"] = 1.45, ["ba:itemname_smartwatch2"] = 1.3, ["ba:itemname_earbuds01"] = 1.25,
        };

        public static double Multiplier(string? itemId)
            => itemId != null && dearer.TryGetValue(itemId, out double factor) ? factor : 1;
    }
}
