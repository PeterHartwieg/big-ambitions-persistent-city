using System;
using System.Reflection;
using GleyTrafficSystem;
using UnityEngine;

namespace PersistentCity.Runtime
{
    internal static class FastForwardLights
    {
        private static readonly FieldInfo? intersections = typeof(TrafficManager).GetField("intersectionManager", BindingFlags.NonPublic | BindingFlags.Instance);
        private static TrafficManager? owner;
        private static IntersectionManager? manager;
        public static long Frames { get; private set; }
        public static string LastError { get; private set; } = "";

        public static void Step()
        {
            if (LastError != "" || Time.deltaTime <= 0 || !TrafficManager.HasInstance || !TrafficManager.IsInitialized) return;
            var traffic = TrafficManager.Instance;
            if (traffic == null || traffic.enabled) return;
            try
            {
                if (!ReferenceEquals(traffic, owner) || manager == null)
                {
                    owner = traffic;
                    manager = intersections?.GetValue(traffic) as IntersectionManager;
                }
                if (manager == null) return;
                manager.UpdateIntersections(); Frames++;
            }
            catch (Exception error)
            {
                LastError = error.GetType().Name + ": " + error.Message;
                Debug.LogWarning("[Persistent City] The traffic lights stay still on fast forward: " + LastError);
            }
        }
    }
}
