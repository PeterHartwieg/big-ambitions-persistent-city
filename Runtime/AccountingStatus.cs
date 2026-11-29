using System.Globalization;
using PersistentCity.Core;

namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        private float nextAccountingText;
        private string accountingText = "";
        private bool accountingStopped = false;
        internal const string PreparingAccountingText = "Preparing Persistent City. Calendar held until population and routes are ready.";
        internal const string BoundaryAccountingText = "Calendar boundary caps apply. Ctrl+F8: pacing details.";
        internal const string AccountingRecoveryText = "Load a synchronized pre-failure checkpoint or another city to restart Persistent City. This stopped save stays refused; native time continues.";
        public object AccountingDiagnostics => new {
            policy = "minute-epoch-drain-v1", configuredCalendarFactor = NativeCityClock.Factor,
            nativeMinute = SaveGameManager.Current == null ? 0 : Now(), logicalMinute = simulation?.View.Minute,
            caughtUpToTarget = simulation != null && SaveGameManager.Current != null && simulation.IsCaughtUpTo(AccountingClock.Target(Now())),
            lagMinutes = simulation == null || SaveGameManager.Current == null ? 0
                : System.Math.Max(0, AccountingClock.Target(Now()) - simulation.View.Minute),
            maxLagMinutes = NativeCityClock.MaximumLagMinutes,
            supportedMaxLagMinutes = AccountingClock.MaximumLagMinutes,
            heldOrdinaryTicks = NativeCityClock.HeldOrdinaryTicks, heldSkipTicks = NativeCityClock.HeldEconomySkipTicks,
            boundaryClips = NativeCityClock.BoundaryClips, withheldGameMinutes = NativeCityClock.WithheldMinutes,
            waitingSeconds = NativeCityClock.WaitingSeconds, maxRecoverySeconds = NativeCityClock.MaximumRecoverySeconds,
            refused = NativeCityClock.Refused, pacingAffected = NativeCityClock.PacingAffected,
            stoppedAfterAccountingFailure = accountingStopped,
            historicalClockMisses = simulation?.HistoricalClockMisses ?? 0,
            heldLine = !NativeCityClock.Refused && NativeCityClock.WaitingSeconds > 0 ? CalendarHold.ActiveLine(HoldFacts()) : "",
            heldLineVisible = HudCityShown() && !showEconomy && HeldLineDue(),
            accountingDetail = AccountingDetailLine(fresh: true)
        };
        private bool HudPreparing() => SaveGameManager.Current != null && (simulation == null
            || !ReferenceEquals(saveIdentity, SaveGameManager.Current) || routes == null || !routes.ReadyForPopulation);
        private bool HudCityShown() => !failed && !HudPreparing() && simulation != null && ReferenceEquals(saveIdentity, SaveGameManager.Current);
        private static bool HeldLineDue() => !NativeCityClock.Refused && NativeCityClock.PacingAffected;
        private string AccountingDetailLine(bool fresh)
            => NativeCityClock.Refused ? RefusedAccountingText
                : NativeCityClock.PacingAffected ? (fresh ? ComposeAccountingDetail() : AccountingDetailText()) : "";
        internal const string HeldAccountingText = "Persistent City: calendar held while residents catch up. Ctrl+F8: details.";
        internal const string RefusedAccountingText = AccountingRecoveryText + " Persistent City is stopping: accounting epoch changed. Historical purchases are not replayed.";
        private float nextHeldLine;
        private string heldLine = HeldAccountingText;
        private CalendarHoldFacts HoldFacts()
        {
            var city = simulation;
            double native = SaveGameManager.Current == null ? 0 : Now();
            double target = city == null || SaveGameManager.Current == null ? 0 : AccountingClock.Target(native);
            return new CalendarHoldFacts(retimeDriver.Holding, routeRebuild != null, routeRebuild?.Units ?? 0, routes?.ReadyForPopulation == true,
                city == null ? 0 : System.Math.Max(0, target - city.View.Minute), city == null ? 0 : city.DueResidentsThrough(target),
                city?.PlanningPending == true, native, NativeCityClock.WaitingSeconds);
        }
        private string HeldLine()
        {
            if (UnityEngine.Time.unscaledTime < nextHeldLine) return heldLine;
            nextHeldLine = UnityEngine.Time.unscaledTime + (float)CalendarHold.TextRefreshSeconds;
            heldLine = CalendarHold.Line(HoldFacts());
            return heldLine;
        }
        private string AccountingDetailText()
        {
            if (UnityEngine.Time.unscaledTime < nextAccountingText) return accountingText;
            nextAccountingText = UnityEngine.Time.unscaledTime + .25f;
            return accountingText = ComposeAccountingDetail();
        }
        private string ComposeAccountingDetail()
            => CalendarHold.Detail(HoldFacts()) + " Longest recovery " + NativeCityClock.MaximumRecoverySeconds.ToString("F1", CultureInfo.InvariantCulture) + " s.";
    }
}
