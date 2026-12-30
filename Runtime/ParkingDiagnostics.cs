using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using GleyTrafficSystem;
using HarmonyLib;
using Helpers;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal static class ParkingDiagnostics
    {
        private static readonly FieldInfo Obstacles = AccessTools.Field(typeof(VehicleComponent), "obstacleList");

        internal static void Report()
        {
            var lines = new List<string>();
            var holder = PhysicalVehicles.OwnHolder;
            int parked = 0, inLane = 0, driving = 0;
            if (holder != null)
                foreach (Transform car in holder)
                {
                    if (!car.gameObject.activeSelf) continue;
                    bool lane = Physics.CheckBox(car.position, new Vector3(0.3f, 1, 0.3f), car.rotation, LayerHelper.parkingAreaLayerMask, QueryTriggerInteraction.Collide);
                    if (IsParked(car)) { parked++; if (lane) inLane++; } else driving++;
                    lines.Add((IsParked(car) ? "parked " : "driving ") + car.name + " " + At(car.position) + " yaw=" + car.eulerAngles.y.ToString("0", CultureInfo.InvariantCulture) + " lane=" + lane);
                }
            int waiting = 0, forOwn = 0, forGone = 0;
            foreach (var vehicle in Manager.GetVehicleList())
            {
                if (vehicle == null || !vehicle.gameObject.activeInHierarchy) continue;
                var blocked = (Obstacles.GetValue(vehicle) as List<Collider>)?.ToList() ?? new List<Collider>();
                if (blocked.Count > 0) waiting++;
                if (blocked.Any(PhysicalVehicles.IsOwnCar)) forOwn++;
                if (blocked.Any(c => c == null || !c.enabled || !c.gameObject.activeInHierarchy)) forGone++;
                lines.Add("native " + vehicle.GetIndex() + " " + vehicle.name + " " + At(vehicle.transform.position) + " speed="
                    + vehicle.GetCurrentSpeed().ToString("0.0", CultureInfo.InvariantCulture) + " waitsFor=" + string.Join("|", blocked.Select(c => c == null ? "destroyed"
                        : c.transform.root.name + "/" + c.name + ":" + LayerMask.LayerToName(c.gameObject.layer) + (c.gameObject.activeInHierarchy ? "" : ":gone"))));
            }
            Debug.Log("[Persistent City] parking: parked=" + parked + " inLane=" + inLane + " driving=" + driving + " lanes=" + ParkingSpots.Lanes
                + " spots=" + (ParkingSpots.Map?.Count ?? 0) + " built_ms=" + ParkingSpots.BuildMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " nativeWaiting=" + waiting + " forOwnCars=" + forOwn + " forGone=" + forGone
                + " stopsFor=" + Layers("obstacleLayers") + "/" + Layers("buildingLayers") + "/" + Layers("playerLayers") + "\n" + string.Join("\n", lines));
        }

        private static string Layers(string field)
        {
            var vehicle = Manager.GetVehicleList().FirstOrDefault(v => v != null);
            if (vehicle == null) return "";
            int mask = (LayerMask)AccessTools.Field(typeof(VehicleComponent), field).GetValue(vehicle);
            return string.Join("|", Enumerable.Range(0, 32).Where(i => (mask & 1 << i) != 0).Select(LayerMask.LayerToName));
        }

        private static bool IsParked(Transform car) => car.GetComponentInChildren<Collider>()?.gameObject.layer == LayerHelper.ParkedVehiclesLayerIndex;

        private static string At(Vector3 p) => p.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + p.y.ToString("0.0", CultureInfo.InvariantCulture) + "," + p.z.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
