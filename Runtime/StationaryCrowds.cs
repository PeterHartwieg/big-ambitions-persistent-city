using System;
using System.Reflection;
using HarmonyLib;
using PersistentCity.Compatibility;
using PersistentCity.Core;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal sealed class StationaryCrowds : IDisposable
    {
        private const string Owner = "hart.persistentcity.stationarycrowds.v1";
        private static readonly Harmony harmony = new Harmony(Owner);
        private static bool hooked;
        private readonly MethodInfo? spawn = AccessTools.Method(typeof(StationaryAiSpawner), "Spawn", new[] { typeof(Vector3) });
        private readonly MethodInfo? spawnHomeless = AccessTools.Method(typeof(StationaryAiSpawner), "SpawnHomeless", new[] { typeof(Vector3) });
        private readonly FieldInfo? visible = AccessTools.Field(typeof(StationaryAiSpawner), "isVisible");
        private bool active;
        public string LastError { get; private set; } = "";
        internal static bool Overruling { get; private set; }

        internal static int RloZones()
        {
            int count = 0;
            foreach (var zone in StationaryAiSpawner.AllPedestrianSpawners)
                if (zone != null && zone.name == RloLivingPopulation.CrowdZoneName) count++;
            return count;
        }

        public void Activate()
        {
            if (active) return;
            try
            {
                if (spawn == null || spawn.ReturnType != typeof(void)
                    || spawnHomeless == null || spawnHomeless.ReturnType != typeof(void)
                    || visible == null || visible.FieldType != typeof(bool))
                    throw new InvalidOperationException("Unexpected native stationary spawner contract.");
                if (Overruling || !hooked && Harmony.HasAnyPatches(Owner)) throw new InvalidOperationException("Another stationary crowd hook owner is already registered.");
                if (!hooked)
                {
                    harmony.Patch(spawn, prefix: new HarmonyMethod(typeof(StationaryCrowds), nameof(SpawnPrefix)));
                    harmony.Patch(spawnHomeless, prefix: new HarmonyMethod(typeof(StationaryCrowds), nameof(SpawnHomelessPrefix)));
                    hooked = true;
                }
                active = Overruling = true;
                var result = StationaryCrowdPolicy.ClearAll<StationaryAiSpawner>(
                    StationaryAiSpawner.AllPedestrianSpawners,
                    UnityEngine.Object.FindObjectsOfType<StationaryAiSpawner>(false),
                    zone => zone != null,
                    zone => (bool)visible.GetValue(zone)!,
                    zone => zone.ClearPedestrians(),
                    zone => visible.SetValue(zone, false));
                UnityEngine.Debug.Log("[Persistent City] Stationary crowds: the game's anonymous standers and homeless are off ("
                    + result.Cleared + " zones cleared, " + result.InView + " were in view"
                    + (result.ExtraZones > 0 ? ", " + result.ExtraZones + " outside AllPedestrianSpawners" : "")
                    + ", " + RloZones() + " of them RLO's); street performers kept; RLO's own scene people untouched.");
            }
            catch (Exception error)
            {
                LastError = error.GetType().Name + ": " + error.Message;
                if (!hooked) harmony.UnpatchAll(Owner);
                active = Overruling = false;
                UnityEngine.Debug.LogWarning("[Persistent City] Stationary crowds left as the game has them: " + LastError);
            }
        }

        private static bool SpawnPrefix() => StationaryCrowdPolicy.AllowsSpawn(StationarySpawnKind.Ordinary, Overruling);

        private static bool SpawnHomelessPrefix() => StationaryCrowdPolicy.AllowsSpawn(StationarySpawnKind.Homeless, Overruling);

        public void Dispose()
        {
            if (!active) return;
            active = Overruling = false;
        }
    }
}
