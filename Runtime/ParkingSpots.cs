using System;
using System.Collections.Generic;
using System.Reflection;
using GleyUrbanAssets;
using HarmonyLib;
using Helpers;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal static class ParkingSpots
    {
        private static readonly FieldInfo Initialized = AccessTools.Field(typeof(ParkingLaneGenerator), "_initialized"),
            SpotLength = AccessTools.Field(typeof(ParkingLaneGenerator), "parkingSpotDistance"),
            ClearedForTenant = AccessTools.Field(typeof(ParkingLaneGenerator), "removeVehiclesIfRentedByPlayer");
        private static readonly MethodInfo Span = AccessTools.PropertyGetter(typeof(ParkingLaneGenerator), "SlotSpan"),
            Pose = AccessTools.Method(typeof(ParkingLaneGenerator), "GetPlayerSpotPose");
        private static ParkingLaneGenerator[] lanes = Array.Empty<ParkingLaneGenerator>();
        private static ParkingSpotMap? map;
        private static CurrentSceneData? builtFor;
        private static float retryAt;

        internal static ParkingSpotMap? Map => map;
        internal static int Lanes => lanes.Length;
        internal static double BuildMilliseconds { get; private set; }

        internal static bool Prepare(CurrentSceneData? scene)
        {
            if (scene == null) return false;
            if (map != null && ReferenceEquals(builtFor, scene)) return true;
            if (ReferenceEquals(builtFor, scene) && Time.unscaledTime < retryAt) return false;
            map = null; builtFor = scene; retryAt = Time.unscaledTime + 1;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var found = UnityEngine.Object.FindObjectsOfType<ParkingLaneGenerator>();
            foreach (var lane in found) if (lane.isActiveAndEnabled && !(bool)Initialized.GetValue(lane)!) return false;
            lanes = found;
            var spots = new List<ParkingSpot>();
            var arguments = new object[3];
            for (int i = 0; i < lanes.Length; i++)
            {
                var lane = lanes[i];
                if (!(bool)Initialized.GetValue(lane)! || lane.isHandicapParking || lane.designatedDeliveryVanSpot || lane.preventUseByPrivateDriver) continue;
                int count = Mathf.FloorToInt((float)Span.Invoke(lane, null)! / (float)SpotLength.GetValue(lane)!);
                for (int slot = 0; slot < count; slot++)
                {
                    arguments[0] = slot;
                    Pose.Invoke(lane, arguments);
                    var at = (Vector3)arguments[1] - lane.transform.up * 0.1f;
                    spots.Add(new ParkingSpot(PhysicalVehicles.Point(at), ((Quaternion)arguments[2]).eulerAngles.y, i));
                }
            }
            map = new ParkingSpotMap(spots);
            BuildMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return true;
        }

        private const string PatchOwner = "hart.persistentcity.parkedcars.v1";
        private static Harmony? patches;
        private static PhysicalVehicles? cars;

        internal static void Guard(PhysicalVehicles owner)
        {
            cars = owner;
            if (patches != null) return;
            patches = new Harmony(PatchOwner);
            patches.Patch(AccessTools.Method(typeof(ParkingSimulator), nameof(ParkingSimulator.ReleaseParkedVehicle)),
                prefix: new HarmonyMethod(typeof(ParkingSpots), nameof(ReleaseOwn)));
        }

        internal static void Unguard()
        {
            patches?.UnpatchAll(PatchOwner);
            patches = null; cars = null;
        }

        private static bool ReleaseOwn(GameObject vehicle) => cars == null || vehicle == null || !cars.RemoveParked(vehicle.transform);

        internal static bool Usable(int spot)
        {
            var lane = lanes[map![spot].Lane];
            if (lane == null || !lane.isActiveAndEnabled || lane.ContainsDeliveryVehicle()) return false;
            return lane.building == null || !(bool)ClearedForTenant.GetValue(lane)!
                || !BuildingHelper.GetBuildingRegistration(lane.building.Address).RentedByPlayer;
        }
    }
}
