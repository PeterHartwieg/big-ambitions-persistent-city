using System;
using System.Collections.Generic;

namespace PersistentCity.Tests;

internal static class LegacyMoneyWire
{
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OpeningBalance"] = "OpeningBalanceCents", ["Balance"] = "BalanceCents", ["IncomeReceived"] = "IncomeReceivedCents",
        ["EssentialsPaid"] = "EssentialsPaidCents", ["HomeFoodPaid"] = "HomeFoodPaidCents", ["PreparedFoodSpent"] = "PreparedFoodSpentCents",
        ["HeldPurchase"] = "HeldPurchaseCents", ["Arrears"] = "ArrearsCents", ["DayAllowanceUsed"] = "DayAllowanceUsedCents",
        ["Allowance"] = "AllowanceCents", ["DailyAllowance"] = "DailyAllowanceCents", ["Price"] = "PriceCents",
        ["Spent"] = "SpentCents", ["Revenue"] = "RevenueCents",
    };

}
