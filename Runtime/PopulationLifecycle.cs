using System.Threading.Tasks;

namespace PersistentCity.Runtime
{
    public sealed partial class PopulationRuntime
    {
        private void Fail(string message)
        {
            failed = true;
            status = message;
            log?.Warn("Persistent City stopped: " + message);
            Detach();
        }

        private void ResetPopulationForSaveChange()
        {
            physical?.Dispose(); physical = null; physicalFailed = false;
            inspector.Reset(); inspectorFailed = false;
            Detach();
            if (initialization != null)
                _ = initialization.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            initialization = null; initializingSave = null; initializingPayload = null; initializingHadPayload = false;
            startupHold.Reset();
            loggedInactiveRlo = false;
            loggedRoadChangeArrivals = 0;
            simulation = null; saveSession = null; stopEnvironment = null; retimeDriver.Cancel(); retimeAllocation.Reset(); retimeFrames.Reset(); retimedRoutes = null; routeRebuild = null; retimeReport = null;
            routes = null; clockRetimingRoutes = false; saveIdentity = null; RoadRoutes.ForgetSnapshot(); RloOverrules.ForgetCity();
            accountingText = ""; nextAccountingText = 0;
            economyRefresh.Reset();
        }
    }
}
