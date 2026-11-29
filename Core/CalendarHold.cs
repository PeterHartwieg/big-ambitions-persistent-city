using System;
using System.Globalization;

namespace PersistentCity.Core
{
    public enum CalendarHoldReason { None, Retime, RouteRebuild, Routes, CatchingUp, MinuteWork }

    public enum HudStatus { None, Paused, Preparing, Refused, Held, Boundary }

    public readonly struct CalendarHoldFacts
    {
        public CalendarHoldFacts(bool retime, bool routeRebuild, int rebuiltRoutes, bool routesReady, double lagMinutes,
            int dueResidents, bool planningPending, double nativeMinute, double waitingSeconds)
        {
            Retime = retime; RouteRebuild = routeRebuild; RebuiltRoutes = rebuiltRoutes; RoutesReady = routesReady; LagMinutes = lagMinutes;
            DueResidents = dueResidents; PlanningPending = planningPending; NativeMinute = nativeMinute; WaitingSeconds = waitingSeconds;
        }
        public bool Retime { get; }
        public bool RouteRebuild { get; }
        public int RebuiltRoutes { get; }
        public bool RoutesReady { get; }
        public double LagMinutes { get; }
        public int DueResidents { get; }
        public bool PlanningPending { get; }
        public double NativeMinute { get; }
        public double WaitingSeconds { get; }
    }

    public static class CalendarHold
    {
        public const int MaximumCountedResidents = 9999;
        public const double LagShownMinutes = .005;
        public const double TextRefreshSeconds = .5;

        public static bool Shown(bool refused, double waitingSeconds)
            => !refused && Position.Finite(waitingSeconds) && waitingSeconds > 0;

        public static CalendarHoldReason Phase(bool retime, bool routeRebuild, bool routesReady)
            => retime ? CalendarHoldReason.Retime : routeRebuild ? CalendarHoldReason.RouteRebuild
                : !routesReady ? CalendarHoldReason.Routes : CalendarHoldReason.MinuteWork;

        public static bool RefreshText(double now, double nextRefresh, double waitingSeconds, double cachedWaitingSeconds,
            CalendarHoldReason phase, CalendarHoldReason cachedPhase)
            => now >= nextRefresh || phase != cachedPhase
                || waitingSeconds < cachedWaitingSeconds && cachedWaitingSeconds >= TextRefreshSeconds;

        public static bool HoldOwner(bool cityAttached, bool clockBoundToSave) => cityAttached || clockBoundToSave;

        public static HudStatus Hud(bool failed, bool preparing, bool ours, bool refused, double waitingSeconds, bool boundaryClipped, bool economyOpen)
        {
            if (failed) return HudStatus.Paused;
            if (preparing) return ours && !economyOpen && Shown(refused, waitingSeconds) ? HudStatus.Held : HudStatus.Preparing;
            if (!ours || economyOpen) return HudStatus.None;
            if (refused) return HudStatus.Refused;
            if (Shown(refused, waitingSeconds)) return HudStatus.Held;
            return boundaryClipped ? HudStatus.Boundary : HudStatus.None;
        }

        public static CalendarHoldReason Classify(in CalendarHoldFacts facts)
            => facts.Retime ? CalendarHoldReason.Retime
                : facts.RouteRebuild ? CalendarHoldReason.RouteRebuild
                : !facts.RoutesReady ? CalendarHoldReason.Routes
                : facts.LagMinutes >= LagShownMinutes ? CalendarHoldReason.CatchingUp
                : CalendarHoldReason.MinuteWork;

        public static string Clock(double minute)
        {
            if (!Position.Finite(minute) || minute < 0) return "--:--";
            int ofDay = (int)Math.Floor(minute % 1440);
            return (ofDay / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (ofDay % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        public static string Cause(in CalendarHoldFacts facts)
        {
            var culture = CultureInfo.InvariantCulture;
            switch (Classify(facts))
            {
                case CalendarHoldReason.Retime: return "journeys adjust to the new game speed";
                case CalendarHoldReason.RouteRebuild:
                    return "resident routes are rebuilt for the new game speed (" + facts.RebuiltRoutes.ToString(culture) + " done)";
                case CalendarHoldReason.Routes: return "the road network is prepared";
                case CalendarHoldReason.CatchingUp:
                    return "residents catch up (" + facts.LagMinutes.ToString("F1", culture) + " game min behind)";
                default:
                    string clock = Clock(facts.NativeMinute);
                    if (facts.DueResidents > 0)
                        return (facts.DueResidents >= MaximumCountedResidents ? MaximumCountedResidents.ToString(culture) + "+" : facts.DueResidents.ToString(culture))
                            + (facts.DueResidents == 1 ? " resident starts" : " residents start") + " the " + clock + " plans"
                            + (facts.PlanningPending ? "; routes are being planned" : "");
                    return facts.PlanningPending ? "resident routes are planned for " + clock : "the " + clock + " city events finish";
            }
        }

        public static string Line(in CalendarHoldFacts facts)
            => "Persistent City: calendar held " + Seconds(facts.WaitingSeconds) + " while " + Cause(facts) + ". Ctrl+F8: details.";

        public static string ActiveLine(in CalendarHoldFacts facts)
            => Shown(false, facts.WaitingSeconds) ? Line(facts) : "";

        public static string Detail(in CalendarHoldFacts facts)
            => "Calendar held now for " + facts.WaitingSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s while " + Cause(facts) + ".";

        private static string Seconds(double seconds)
            => (Position.Finite(seconds) && seconds > 0 ? Math.Floor(seconds) : 0).ToString("0", CultureInfo.InvariantCulture) + " s";
    }

    public sealed partial class CitySimulator
    {
        public int DueResidentsThrough(double targetMinute, int maximum = CalendarHold.MaximumCountedResidents)
        {
            int count = 0;
            if (due.Count == 0 || due.Min!.Minute > targetMinute) return 0;
            foreach (var item in due)
            {
                if (item.Minute > targetMinute || count >= maximum) break;
                count++;
            }
            return count;
        }
    }
}
