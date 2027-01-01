using System;
using System.Collections.Generic;

namespace PersistentCity.Core
{
    public static class GoodsCosts
    {
        private static readonly Dictionary<string, double> dearer = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["freshfood"] = 2.2, ["frozenfood"] = 3.5, ["icecream"] = 1.45,
            ["classiccheapmaleclothing"] = 1.35, ["classiccheapfemaleclothing"] = 1.35, ["moderncheapmaleclothing"] = 1.35, ["moderncheapfemaleclothing"] = 1.35,
            ["classicexpensivemaleclothing"] = 1.7, ["classicexpensivefemaleclothing"] = 1.7, ["modernexpensivemaleclothing"] = 1.7, ["modernexpensivefemaleclothing"] = 1.7,
            ["smartphone1"] = 1.45, ["smartphone2"] = 1.45, ["smartwatch2"] = 1.3, ["earbuds01"] = 1.25,
        };
        private const string Prefix = "ba:itemname_";

        public static double Multiplier(string? itemId)
            => itemId != null && itemId.StartsWith(Prefix, StringComparison.Ordinal) && dearer.TryGetValue(itemId.Substring(Prefix.Length), out double factor) ? factor : 1;
    }
}
