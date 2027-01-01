using System;
using System.Collections.Generic;
using PersistentCity.Core;
using UI.Notification;

namespace PersistentCity.Runtime
{
    internal static class NativeRivalNews
    {
        private const int DailyNotices = 2;
        private static int day = -1, shown;

        internal static void Attach(CitySimulator simulation, Action<string>? warn)
        {
            day = -1; shown = 0;
            simulation.RivalObserver = move =>
            {
                try { Tell(simulation, move); }
                catch (Exception error) { warn?.Invoke("Rival announcement failed: " + error.Message); }
            };
        }

        private static void Tell(CitySimulator simulation, RivalMove move)
        {
            if (RivalNews.Key(move) is not { } key) return;
            int today = (int)(simulation.State.Minute / 1440);
            if (today != day) { day = today; shown = 0; }
            if (shown >= DailyNotices) return;
            foreach (var reg in SaveGameManager.Current.BuildingRegistrations)
            {
                if (reg == null || string.IsNullOrEmpty(reg.BusinessName) || string.IsNullOrEmpty(reg.StreetName)
                    || PurchaseContract.Building(NativeFoodMarket.PlaceId(reg)) != PurchaseContract.Building(move.PlaceId)) continue;
                shown++;
                Notifications.Show(NotificationType.Info, key, new Dictionary<string, string>(StringComparer.Ordinal) { ["business"] = reg.BusinessName }, 12, key + move.PlaceId);
                return;
            }
        }
    }
}
