using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using PersistentCity.Core;

namespace PersistentCity.Tests;

internal sealed class GraphAudit
{
    private static readonly HashSet<string> Transient = new(StringComparer.Ordinal)
    { "counters", "visitorEndowment", "OpeningCache", "cachedView", "cachedDay", "activeCampaign", "SnapshotSynchronizer", "SnapshotSteps", "TrafficSource", "TrafficSourceState", "RetimeSnapshotSteps", "RetimeSource", "PendingRetimedTraffic", "LiveTraffic", "estimatedMinutes", "HourCounts", "HoursHash" };

    private readonly HashSet<(object, object)> visited = new(PairComparer.Instance);
    public readonly List<object> Shared = new();
    public readonly List<string> Differences = new();

    public static GraphAudit Compare(object live, object copy)
    {
        var audit = new GraphAudit();
        audit.Walk(live, copy, "state");
        return audit;
    }

    private void Walk(object? a, object? b, string path)
    {
        if (Differences.Count > 20) return;
        if (a == null || b == null) { if (a != null || b != null) Differences.Add(path + ": null differs"); return; }
        var type = a.GetType();
        if (type != b.GetType()) { Differences.Add(path + ": type " + type.Name + " vs " + b.GetType().Name); return; }
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(BigInteger))
        { if (!a.Equals(b)) Differences.Add(path + ": " + a + " vs " + b); return; }
        if (!type.IsValueType)
        {
            if (ReferenceEquals(a, b)) { Shared.Add(a); return; }
            if (!visited.Add((a, b))) return;
        }
        if (a is Delegate) { Differences.Add(path + ": delegate in a saved graph"); return; }
        if (a is RivalMoves moves)
        { if (moves.ToWire() != ((RivalMoves)b).ToWire()) Differences.Add(path + ": rival moves differ"); return; }
        if (a is LabourMarketState labour)
        { if (labour.ToWire() != ((LabourMarketState)b).ToWire()) Differences.Add(path + ": labour market differs"); return; }
        if (a is IList left)
        {
            var right = (IList)b;
            if (left.Count != right.Count) { Differences.Add(path + ": count " + left.Count + " vs " + right.Count); return; }
            for (int i = 0; i < left.Count; i++) Walk(left[i], right[i], path + "[" + i + "]");
            return;
        }
        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
            foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                string name = field.Name.StartsWith("<", StringComparison.Ordinal) ? field.Name.Substring(1, field.Name.IndexOf('>') - 1) : field.Name;
                if (Transient.Contains(name) || t == typeof(VendorTable) && name == "byPlace") continue;
                Walk(field.GetValue(a), field.GetValue(b), path + "." + name);
            }
    }

    private sealed class PairComparer : IEqualityComparer<(object, object)>
    {
        public static readonly PairComparer Instance = new();
        public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);
        public int GetHashCode((object, object) p) => RuntimeHelpers.GetHashCode(p.Item1) * 31 + RuntimeHelpers.GetHashCode(p.Item2);
    }

    public static bool Immutable(object shared) => shared is WeatherCommitment || shared is FoodOfferMetadata || shared is FoodDecisionTuning
        || shared is FoodCampaignImage || shared is MarketResearchReport || shared is ResearchProduct || shared is RoutineKeys
        || shared is Route route && route.IsCommitted
        || shared is PlanItem[] || shared is PlanItem;
}

internal sealed class GraphFill
{
    private int next = 1;
    public readonly List<string> Unknown = new();

    public CityState City()
    {
        var state = new CityState();
        Fill(state, 0);
        var meal = state.Food!.Residents[0]; var person = state.Citizens[0];
        meal.ResidentId = person.Identity.Id; meal.Budget = person.Wallet;
        return state;
    }

    private void Fill(object target, int depth)
    {
        foreach (var property in target.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (property.GetSetMethod() == null || property.GetIndexParameters().Length != 0) continue;
            object? value = Value(property.PropertyType, depth, target.GetType().Name + "." + property.Name);
            if (value != null) property.SetValue(target, value);
        }
        if (target is ResidentMeal meal) meal.AssignHost("host:" + next++, 1);
    }

    private object? Value(Type type, int depth, string where)
    {
        int n = next++;
        var nullable = Nullable.GetUnderlyingType(type);
        if (nullable != null) return Value(nullable, depth, where);
        if (type == typeof(string)) return "s" + n;
        if (type == typeof(int)) return n;
        if (type == typeof(long)) return (long)n;
        if (type == typeof(double)) return n + 0.5;
        if (type == typeof(bool)) return true;
        if (type.IsEnum) { var values = Enum.GetValues(type); return values.GetValue(Math.Min(1, values.Length - 1)); }
        if (type == typeof(BigInteger)) return new BigInteger(n);
        if (type == typeof(ShopObservedOffer[])) return new[] { new ShopObservedOffer { ProductId = "s" + n, PriceUnits = n + 1, Stock = n + 2 } };
        if (type == typeof(int[])) return new int[] { n, n + 1 };
        if (type == typeof(Money)) return Money.FromUnits(n);
        if (type == typeof(Position)) return new Position(n, n + 0.25, n + 0.5);
        if (type == typeof(long[])) return new long[] { n, n + 1 };
        if (type == typeof(ResearchLedger)) return ResearchSaveTests.AllStates();
        if (type == typeof(LabourMarketState))
        {
            var labour = new LabourMarketState();
            labour.Employer.RecordBonus(n, 1.0);
            labour.Employer.SetHealthInsuranceCoverage(0.2, 0.3, 0.4);
            var skill = labour.GetOrCreateSkill("r" + n, "CustomerService", 50.0, n, true);
            LabourSkills.ApplyTraining(skill, n, 1.0);
            labour.RecordPlayerHire("r" + n, "CustomerService", 50.0, n, "shop-" + n);
            labour.RecordHouseholdSentiment("h" + n, 0.5, n);
            labour.MarkPendingCandidate("r" + (n + 1), n + 7);
            labour.SetStandbyEmployee("emp-" + n, true);
            labour.RecordAutoTrainingDay("emp-" + n, n);
            return labour;
        }
        if (type == typeof(PersonNeeds))
        {
            var needs = new PersonNeeds(n, "s" + n);
            needs.Add(new NeedState("s" + n, n + 1, "s" + (n + 2), 2));
            return needs;
        }
        if (type == typeof(DayPlan))
        {
            var plan = new DayPlan(n, (uint)n + 1, ShiftType.Late, n % 128, "s" + n, new[] {
                new PlanItem(PlanItemKind.Work, Activity.Work, "s" + n, n, n + 1, n + 2, PlanPriority.Fixed),
                new PlanItem(PlanItemKind.Meal, Activity.Home, "", n + 3, n + 4, n + 4, PlanPriority.Wanted, MealKind.Dinner) });
            plan.Restore(0, PlanItemState.Missed, PlanMissCause.NoRoute); plan.Restore(1, PlanItemState.Active, PlanMissCause.None);
            return plan;
        }
        if (type == typeof(RivalOutflowHistory))
        {
            var history = new RivalOutflowHistory { StartDay = n, ThroughDay = n + 1, PartialStart = true, Baseline = n, ExpiredUnits = n + 1, ExpiredCount = n + 2 };
            history.Rows.Add(new RivalOutflowHistory.Row { Day = n, Units = n + 3, Count = n + 4 });
            return history;
        }
        if (type == typeof(WeatherCommitment) || type == typeof(FoodOfferMetadata) || type == typeof(FoodDecisionTuning) || type == typeof(FoodCampaignImage))
            return null;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (IList)Activator.CreateInstance(type)!;
            var item = Value(type.GetGenericArguments()[0], depth + 1, where + "[]");
            if (item != null) list.Add(item);
            return list;
        }
        if (type.Namespace == "PersistentCity.Core" && (type.IsValueType || type.IsClass && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null))
        {
            if (depth > 6) return null;
            var value = Activator.CreateInstance(type)!;
            Fill(value, depth + 1);
            if (value is FoodProductSales sales) sales.PreserveOpaqueIdentity();
            return value;
        }
        Unknown.Add(where + ": " + type.Name);
        return null;
    }
}
