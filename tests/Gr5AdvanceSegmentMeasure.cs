using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using PersistentCity.Core;
using Xunit.Abstractions;

namespace PersistentCity.Tests;

public sealed class Gr5AdvanceSegmentMeasure
{
    private readonly ITestOutputHelper output;
    public Gr5AdvanceSegmentMeasure(ITestOutputHelper output) { this.output = output; }

    private sealed class Types : EventListener
    {
        public readonly Dictionary<(GcAllocationSegment, string), long> Bytes = new Dictionary<(GcAllocationSegment, string), long>();
        public GcAllocationSegment Segment = GcAllocationSegment.AdvanceOther;
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
        }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName == null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.Payload == null) return;
            int name = e.PayloadNames!.IndexOf("TypeName"), amount = e.PayloadNames.IndexOf("AllocationAmount64");
            if (name < 0) return;
            var key = (Segment, (string)e.Payload[name]!);
            long bytes = amount >= 0 ? Convert.ToInt64(e.Payload[amount]) : 100_000;
            lock (Bytes) Bytes[key] = (Bytes.TryGetValue(key, out long b) ? b : 0) + bytes;
        }
    }

    internal sealed class Straight : IResumableRoutePlanner, ICommuteTimingPlanner
    {
        public Route? Plan(Place from, Place to, double minute, TravelPreferences preferences)
        {
            var route = new Route();
            route.Legs.Add(new RouteLeg { From = from.Position, To = to.Position, Mode = TravelMode.Walk, Minutes = Math.Max(0.5, Position.Distance(from.Position, to.Position) / 80) });
            return route;
        }
        public IRoutePlanningJob Begin(RouteRequest request) => new Job(this, request);
        private sealed class Job : IRoutePlanningJob
        {
            private readonly Straight owner; private readonly RouteRequest request; private int slices;
            public Job(Straight owner, RouteRequest request) { this.owner = owner; this.request = request; }
            public Route? Result { get; private set; }
            public bool Continue(double budgetMilliseconds)
            {
                if (++slices < 2 && !double.IsPositiveInfinity(budgetMilliseconds)) return false;
                Result = owner.Plan(request.From, request.To, request.DepartureMinute, request.Preferences);
                return true;
            }
            public void Dispose() { }
        }
    }

}
