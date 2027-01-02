using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace PersistentCity.Compatibility
{
    public enum RloActivityState { Absent, Active, Inactive, Unknown }

    public sealed class RloActivityResult
    {
        public RloActivityResult(RloActivityState state, Assembly? assembly, string message = "")
        {
            State = state;
            Assembly = assembly;
            Message = message;
        }

        public RloActivityState State { get; }
        public Assembly? Assembly { get; }
        public string Message { get; }
    }

    public static class RloActivity
    {
        public const string AssemblyName = "RealLifeOverhaul";
        public const string InactiveMessage = "RLO assembly is loaded in the AppDomain but not active in this city; Persistent City uses its own people.";
        private const string ModsInternalAssemblyName = "BigAmbitions.ModsInternal";
        private const string LoaderTypeName = "BigAmbitions.ModsInternal.ModLifecycleLoader";
        private const string RegistryTypeName = "BigAmbitions.ModsInternal.ModDiscoveryRegistry";
        private const string ScopeTypeName = "BigAmbitions.ModsInternal.ModActivationScope";
        private const BindingFlags StaticAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags InstanceAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        public static Assembly? FindActive(IEnumerable<Assembly> assemblies, Assembly hostAssembly, string? hostModId = null)
            => Inspect(assemblies, hostAssembly, hostModId).Assembly;

        public static RloActivityResult Inspect(IEnumerable<Assembly> assemblies, Assembly hostAssembly, string? hostModId = null)
        {
            if (assemblies == null) throw new ArgumentNullException(nameof(assemblies));
            if (hostAssembly == null) throw new ArgumentNullException(nameof(hostAssembly));

            Assembly? loadedRlo = null;
            Assembly? modsInternal = null;
            var all = new List<Assembly>();
            foreach (var assembly in assemblies)
            {
                if (assembly == null) continue;
                all.Add(assembly);
                string? name = SafeAssemblyName(assembly);
                if (loadedRlo == null && string.Equals(name, AssemblyName, StringComparison.Ordinal)) loadedRlo = assembly;
                if (modsInternal == null && string.Equals(name, ModsInternalAssemblyName, StringComparison.Ordinal)) modsInternal = assembly;
            }
            if (loadedRlo == null) return new RloActivityResult(RloActivityState.Absent, null);

            try
            {
                Type? loaderType = modsInternal?.GetType(LoaderTypeName, false) ?? FindType(all, LoaderTypeName);
                Type? registryType = loaderType?.Assembly.GetType(RegistryTypeName, false) ?? modsInternal?.GetType(RegistryTypeName, false) ?? FindType(all, RegistryTypeName);
                Type? scopeType = loaderType?.Assembly.GetType(ScopeTypeName, false) ?? modsInternal?.GetType(ScopeTypeName, false) ?? FindType(all, ScopeTypeName);
                if (loaderType == null || registryType == null || scopeType == null || !scopeType.IsEnum || !Enum.IsDefined(scopeType, "City"))
                    return new RloActivityResult(RloActivityState.Unknown, loadedRlo, "Game mod loader types are unavailable.");

                object cityScope = Enum.Parse(scopeType, "City");
                MethodInfo? isScopeLoaded = loaderType.GetMethod("IsScopeLoaded", StaticAny, null, new[] { scopeType }, null);
                if (isScopeLoaded == null || isScopeLoaded.ReturnType != typeof(bool))
                    return new RloActivityResult(RloActivityState.Unknown, loadedRlo, "ModLifecycleLoader.IsScopeLoaded is unavailable.");
                if (!(bool)isScopeLoaded.Invoke(null, new[] { cityScope })!)
                    return new RloActivityResult(RloActivityState.Unknown, loadedRlo, "City mod scope is not loaded yet.");

                HashSet<string>? activeIds = ReadActiveIds(loaderType, cityScope);
                if (activeIds == null)
                    return new RloActivityResult(RloActivityState.Unknown, loadedRlo, "ModLifecycleLoader.ActiveModIdsByScope is unavailable.");

                IEnumerable? cityEntries = ReadCityEntries(registryType, scopeType, cityScope);
                if (cityEntries == null)
                    return new RloActivityResult(RloActivityState.Unknown, loadedRlo, "ModDiscoveryRegistry city entries are unavailable.");

                bool hostVerified = false;
                Assembly? activeRlo = null;
                var resolvedActiveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (object? entry in cityEntries)
                {
                    if (entry == null) continue;
                    string? modId = ReadInstanceValue<string>(entry, "ModId");
                    Type? entryType = ReadInstanceValue<Type>(entry, "EntryType");
                    if (string.IsNullOrEmpty(modId) || entryType == null) continue;
                    if (!activeIds.Contains(modId!)) continue;

                    resolvedActiveIds.Add(modId!);
                    Assembly entryAssembly = entryType.Assembly;
                    if (Equals(entryAssembly, hostAssembly)
                        || !string.IsNullOrEmpty(hostModId) && string.Equals(modId, hostModId, StringComparison.OrdinalIgnoreCase))
                        hostVerified = true;
                    if (activeRlo == null && string.Equals(SafeAssemblyName(entryAssembly), AssemblyName, StringComparison.Ordinal))
                        activeRlo = entryAssembly;
                }

                if (activeRlo != null) return new RloActivityResult(RloActivityState.Active, activeRlo);
                if (hostVerified && resolvedActiveIds.Count == activeIds.Count)
                    return new RloActivityResult(RloActivityState.Inactive, null, InactiveMessage);
                return new RloActivityResult(RloActivityState.Unknown, loadedRlo,
                    hostVerified ? "Not all active city mods were resolved in ModDiscoveryRegistry." : "Host mod was not verified in the city mod scope.");
            }
            catch (Exception error)
            {
                return new RloActivityResult(RloActivityState.Unknown, loadedRlo, "Game mod loader inspection failed: " + error.Message);
            }
        }

        private static HashSet<string>? ReadActiveIds(Type loaderType, object cityScope)
        {
            if (!(ReadStaticValue(loaderType, "ActiveModIdsByScope") is IDictionary byScope)) return null;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!byScope.Contains(cityScope)) return ids;
            if (!(byScope[cityScope] is IEnumerable raw)) return null;
            foreach (object? item in raw)
                if (item is string id && id.Length > 0) ids.Add(id);
            return ids;
        }

        private static IEnumerable? ReadCityEntries(Type registryType, Type scopeType, object cityScope)
        {
            MethodInfo? getEntries = registryType.GetMethod("GetEntries", StaticAny, null, new[] { scopeType }, null);
            if (getEntries != null) return getEntries.Invoke(null, new[] { cityScope }) as IEnumerable;
            object? entries = ReadStaticValue(registryType, "Entries") ?? ReadStaticValue(registryType, "EntriesByScope");
            if (entries is IDictionary byScope)
                return byScope.Contains(cityScope) ? byScope[cityScope] as IEnumerable : Array.Empty<object>();
            return null;
        }

        private static object? ReadStaticValue(Type type, string name)
        {
            PropertyInfo? property = type.GetProperty(name, StaticAny);
            if (property != null && property.GetIndexParameters().Length == 0) return property.GetValue(null);
            FieldInfo? field = type.GetField(name, StaticAny);
            return field?.GetValue(null);
        }

        private static T? ReadInstanceValue<T>(object instance, string name) where T : class
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(name, InstanceAny);
            if (property != null && property.GetIndexParameters().Length == 0) return property.GetValue(instance) as T;
            FieldInfo? field = type.GetField(name, InstanceAny);
            return field?.GetValue(instance) as T;
        }

        private static Type? FindType(List<Assembly> assemblies, string fullName)
        {
            foreach (var assembly in assemblies)
            {
                try
                {
                    Type? type = assembly.GetType(fullName, false);
                    if (type != null) return type;
                }
                catch (Exception) { }
            }
            return null;
        }

        private static string? SafeAssemblyName(Assembly assembly)
        {
            try { return assembly.GetName().Name; }
            catch (Exception) { return null; }
        }
    }
}
