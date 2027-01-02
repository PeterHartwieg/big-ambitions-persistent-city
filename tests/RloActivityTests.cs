using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using PersistentCity.Compatibility;
using PersistentCity.Core;
using Xunit;

namespace PersistentCity.Tests
{
    [Collection(RloCompatibilityTests.SharedFlareState)]
    public sealed class RloActivityTests
    {
        private sealed class HostModEntry { }

        private sealed class FakeModLoader
        {
            public Assembly Assembly { get; }
            public Type ScopeType { get; }
            public Type EntryType { get; }
            public object InitializationScope { get; }
            public object CityScope { get; }
            private readonly FieldInfo scopeLoadedField;
            private readonly FieldInfo activeByScopeField;
            private readonly FieldInfo entriesByScopeField;

            public FakeModLoader(bool useGetEntriesMethod = true, bool activeAsProperty = false, bool entriesAsProperty = false, bool throwOnCheck = false)
            {
                var name = new AssemblyName("BigAmbitions.ModsInternal") { Version = new Version(1, 0, 0, 0) };
                var assembly = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.Run);
                var module = assembly.DefineDynamicModule("BigAmbitions.ModsInternal");

                var scopeEnum = module.DefineEnum("BigAmbitions.ModsInternal.ModActivationScope", TypeAttributes.Public, typeof(int));
                scopeEnum.DefineLiteral("Initialization", 0);
                scopeEnum.DefineLiteral("City", 1);
                ScopeType = scopeEnum.CreateType()!;
                InitializationScope = Enum.Parse(ScopeType, "Initialization");
                CityScope = Enum.Parse(ScopeType, "City");

                var entry = module.DefineType("BigAmbitions.ModsInternal.DiscoveredModEntry", TypeAttributes.Public | TypeAttributes.Sealed);
                var modIdField = entry.DefineField("_modId", typeof(string), FieldAttributes.Private);
                var entryTypeField = entry.DefineField("_entryType", typeof(Type), FieldAttributes.Private);
                DefineAutoProp(entry, "ModId", typeof(string), modIdField);
                DefineAutoProp(entry, "EntryType", typeof(Type), entryTypeField);
                EntryType = entry.CreateType()!;

                var activeDictType = typeof(Dictionary<,>).MakeGenericType(ScopeType, typeof(HashSet<string>));
                var entryListType = typeof(List<>).MakeGenericType(EntryType);
                var entriesDictType = typeof(Dictionary<,>).MakeGenericType(ScopeType, entryListType);

                var loader = module.DefineType("BigAmbitions.ModsInternal.ModLifecycleLoader", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
                var loadedField = loader.DefineField("CityLoaded", typeof(bool), FieldAttributes.Public | FieldAttributes.Static);
                var activeField = loader.DefineField(activeAsProperty ? "_active" : "ActiveModIdsByScope", activeDictType, FieldAttributes.Public | FieldAttributes.Static);
                if (activeAsProperty) DefineStaticGetter(loader, "ActiveModIdsByScope", activeDictType, activeField);
                var isScopeLoaded = loader.DefineMethod("IsScopeLoaded", MethodAttributes.Public | MethodAttributes.Static, typeof(bool), new[] { ScopeType });
                var il = isScopeLoaded.GetILGenerator();
                if (throwOnCheck)
                {
                    il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(Type.EmptyTypes)!);
                    il.Emit(OpCodes.Throw);
                }
                else
                {
                    var isCity = il.DefineLabel();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Beq_S, isCity);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Ret);
                    il.MarkLabel(isCity);
                    il.Emit(OpCodes.Ldsfld, loadedField);
                    il.Emit(OpCodes.Ret);
                }
                var loaderBuilt = loader.CreateType()!;
                scopeLoadedField = loaderBuilt.GetField("CityLoaded", BindingFlags.Public | BindingFlags.Static)!;
                activeByScopeField = loaderBuilt.GetField(activeAsProperty ? "_active" : "ActiveModIdsByScope", BindingFlags.Public | BindingFlags.Static)!;
                activeByScopeField.SetValue(null, Activator.CreateInstance(activeDictType));

                var registry = module.DefineType("BigAmbitions.ModsInternal.ModDiscoveryRegistry", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
                var entriesField = registry.DefineField(entriesAsProperty ? "_entries" : "EntriesByScope", entriesDictType, FieldAttributes.Public | FieldAttributes.Static);
                if (entriesAsProperty) DefineStaticGetter(registry, "Entries", entriesDictType, entriesField);
                if (useGetEntriesMethod)
                {
                    var getEntries = registry.DefineMethod("GetEntries", MethodAttributes.Public | MethodAttributes.Static, entryListType, new[] { ScopeType });
                    var gil = getEntries.GetILGenerator();
                    var found = gil.DefineLabel();
                    var local = gil.DeclareLocal(entryListType);
                    gil.Emit(OpCodes.Ldsfld, entriesField);
                    gil.Emit(OpCodes.Ldarg_0);
                    gil.Emit(OpCodes.Ldloca_S, local);
                    gil.Emit(OpCodes.Callvirt, entriesDictType.GetMethod("TryGetValue", new[] { ScopeType, entryListType.MakeByRefType() })!);
                    gil.Emit(OpCodes.Brtrue_S, found);
                    gil.Emit(OpCodes.Newobj, entryListType.GetConstructor(Type.EmptyTypes)!);
                    gil.Emit(OpCodes.Ret);
                    gil.MarkLabel(found);
                    gil.Emit(OpCodes.Ldloc_0);
                    gil.Emit(OpCodes.Ret);
                }
                var registryBuilt = registry.CreateType()!;
                entriesByScopeField = registryBuilt.GetField(entriesAsProperty ? "_entries" : "EntriesByScope", BindingFlags.Public | BindingFlags.Static)!;
                entriesByScopeField.SetValue(null, Activator.CreateInstance(entriesDictType));
                Assembly = assembly;
            }

            public void SetCityLoaded(bool loaded) => scopeLoadedField.SetValue(null, loaded);

            public void SetActive(object scope, params string[] ids)
            {
                var dict = (IDictionary)activeByScopeField.GetValue(null)!;
                dict[scope] = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            }

            public void AddEntry(object scope, string modId, Type entryType)
            {
                var dict = (IDictionary)entriesByScopeField.GetValue(null)!;
                if (!dict.Contains(scope))
                    dict[scope] = Activator.CreateInstance(typeof(List<>).MakeGenericType(EntryType))!;
                var item = Activator.CreateInstance(EntryType)!;
                EntryType.GetProperty("ModId")!.SetValue(item, modId);
                EntryType.GetProperty("EntryType")!.SetValue(item, entryType);
                ((IList)dict[scope]!).Add(item);
            }

            public void ClearEntries()
            {
                var dict = (IDictionary)entriesByScopeField.GetValue(null)!;
                dict.Clear();
            }

            private static void DefineAutoProp(TypeBuilder type, string name, Type propType, FieldInfo field)
            {
                var getter = type.DefineMethod("get_" + name, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, propType, Type.EmptyTypes);
                var gil = getter.GetILGenerator();
                gil.Emit(OpCodes.Ldarg_0); gil.Emit(OpCodes.Ldfld, field); gil.Emit(OpCodes.Ret);
                var setter = type.DefineMethod("set_" + name, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(void), new[] { propType });
                var sil = setter.GetILGenerator();
                sil.Emit(OpCodes.Ldarg_0); sil.Emit(OpCodes.Ldarg_1); sil.Emit(OpCodes.Stfld, field); sil.Emit(OpCodes.Ret);
                var prop = type.DefineProperty(name, PropertyAttributes.None, propType, null);
                prop.SetGetMethod(getter);
                prop.SetSetMethod(setter);
            }

            private static void DefineStaticGetter(TypeBuilder type, string name, Type propType, FieldInfo field)
            {
                var getter = type.DefineMethod("get_" + name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName | MethodAttributes.HideBySig, propType, Type.EmptyTypes);
                var il = getter.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, field); il.Emit(OpCodes.Ret);
                var prop = type.DefineProperty(name, PropertyAttributes.None, propType, null);
                prop.SetGetMethod(getter);
            }
        }

        private static (Assembly Assembly, Type Entry) FakeRlo(string typeName = "RealLifeOverhaul.RealLifeOverhaulCity")
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("RealLifeOverhaul") { Version = new Version(1, 0, 0, 0) }, AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("RealLifeOverhaul");
            var entry = module.DefineType(typeName, TypeAttributes.Public | TypeAttributes.Sealed).CreateType()!;
            return (entry.Assembly, entry);
        }

        [Fact]
        public void ReturnsAbsentWhenRloAssemblyIsNotLoaded()
        {
            var loader = new FakeModLoader();
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.SetActive(loader.CityScope, "pc-mod");

            var result = RloActivity.Inspect(new[] { loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");

            Assert.Equal(RloActivityState.Absent, result.State);
            Assert.Null(result.Assembly);
        }

        [Fact]
        public void ReturnsInactiveWhenRloIsLoadedInAppDomainButDisabledForCityAndAvoidsStartupWait()
        {
            CityApiHooks.Reset();
            CityApiHooks.CitizensStatus = 2;
            var rlo = StandIn.Build("1.0.0");
            var loader = new FakeModLoader();
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.SetActive(loader.CityScope, "pc-mod");

            var activity = RloActivity.Inspect(new[] { rlo, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");

            Assert.Equal(RloActivityState.Inactive, activity.State);
            Assert.Null(activity.Assembly);
            Assert.Equal(RloActivity.InactiveMessage, activity.Message);

            var adapter = new RloIdentityAdapter();
            var read = adapter.Read(activity.Assembly);
            Assert.Equal(RloReadStatus.MissingDependency, read.Status);
            Assert.Equal(DonorReadReason.Missing, read.Reason);
            Assert.True(DonorReads.Continues(read.Reason));

            var hold = new StartupClockHold();
            Assert.True(hold.Begin());
            hold.ObserveDependency(read.Reason);
            Assert.False(hold.WaitsForPeople(read.Reason));
        }

        [Fact]
        public void ReturnsInactiveWhenRloEntryIsDiscoveredOrActiveOnlyInInitializationScope()
        {
            var (rloAssembly, rloEntry) = FakeRlo();
            var loader = new FakeModLoader();
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.InitializationScope, "rlo-workshop-id", rloEntry);
            loader.SetActive(loader.InitializationScope, "rlo-workshop-id");
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.AddEntry(loader.CityScope, "rlo-workshop-id", rloEntry);
            loader.SetActive(loader.CityScope, "pc-mod");

            var activity = RloActivity.Inspect(new[] { rloAssembly, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");

            Assert.Equal(RloActivityState.Inactive, activity.State);
            Assert.Null(activity.Assembly);
        }

        [Theory]
        [InlineData(2, DonorReadReason.NotYet)]
        [InlineData(3, DonorReadReason.Refreshing)]
        public void ReturnsActiveAndKeepsStartupWaitWhenRloIsActiveForCityAndStillStarting(int bridgeStatus, DonorReadReason expectedReason)
        {
            CityApiHooks.Reset();
            CityApiHooks.CitizensStatus = bridgeStatus;
            var rlo = StandIn.Build("1.0.0");
            var rloEntry = rlo.GetType("RealLifeOverhaul.ModApi.CityApi", true)!;
            var loader = new FakeModLoader();
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.AddEntry(loader.CityScope, "rlo-workshop-id", rloEntry);
            loader.SetActive(loader.CityScope, "pc-mod", "rlo-workshop-id");

            var activity = RloActivity.Inspect(new[] { rlo, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");

            Assert.Equal(RloActivityState.Active, activity.State);
            Assert.Equal(rloEntry.Assembly, activity.Assembly);

            var adapter = new RloIdentityAdapter();
            var read = adapter.Read(activity.Assembly);
            Assert.Equal(RloReadStatus.NotReady, read.Status);
            Assert.Equal(expectedReason, read.Reason);

            var hold = new StartupClockHold();
            Assert.True(hold.Begin());
            hold.ObserveDependency(read.Reason);
            Assert.True(hold.WaitsForPeople(read.Reason));
            Assert.Equal(StartupClockHold.DependencyWaitSeconds, hold.LimitSeconds);
        }

        [Fact]
        public void PicksTheActiveRloCopyWhenTwoRloAssembliesAreLoaded()
        {
            var (inactiveRlo, inactiveEntry) = FakeRlo("RealLifeOverhaul.InactiveCity");
            var (activeRlo, activeEntry) = FakeRlo("RealLifeOverhaul.ActiveCity");
            var loader = new FakeModLoader();
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.AddEntry(loader.CityScope, "rlo-old", inactiveEntry);
            loader.AddEntry(loader.CityScope, "C:\\ModsLocal\\RLO", activeEntry);
            loader.SetActive(loader.CityScope, "pc-mod", "c:\\modslocal\\rlo");

            var activity = RloActivity.Inspect(new[] { inactiveRlo, activeRlo, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly);

            Assert.Equal(RloActivityState.Active, activity.State);
            Assert.Same(activeRlo, activity.Assembly);
        }

        [Fact]
        public void ReturnsUnknownWithLoadedAssemblyWhileCityScopeIsStillLoadingOrRegistryIsMidRescan()
        {
            var (rloAssembly, _) = FakeRlo();
            var loader = new FakeModLoader();
            loader.SetCityLoaded(false);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.SetActive(loader.CityScope, "pc-mod");

            var loading = RloActivity.Inspect(new[] { rloAssembly, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");
            Assert.Equal(RloActivityState.Unknown, loading.State);
            Assert.Same(rloAssembly, loading.Assembly);

            loader.SetCityLoaded(true);
            loader.ClearEntries();
            var rescanning = RloActivity.Inspect(new[] { rloAssembly, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");
            Assert.Equal(RloActivityState.Unknown, rescanning.State);
            Assert.Same(rloAssembly, rescanning.Assembly);

            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.SetActive(loader.CityScope, "pc-mod", "rlo-workshop-id");
            var partialRescan = RloActivity.Inspect(new[] { rloAssembly, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly, "pc-mod");
            Assert.Equal(RloActivityState.Unknown, partialRescan.State);
            Assert.Same(rloAssembly, partialRescan.Assembly);
        }

        [Fact]
        public void TracksActiveInactiveActiveTransitionsAndHostModIdFallback()
        {
            var (rloAssembly, rloEntry) = FakeRlo();
            var loader = new FakeModLoader();
            var assemblies = new[] { rloAssembly, loader.Assembly, typeof(HostModEntry).Assembly };
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.AddEntry(loader.CityScope, "rlo-id", rloEntry);
            loader.SetActive(loader.CityScope, "pc-mod", "rlo-id");

            var first = RloActivity.Inspect(assemblies, typeof(HostModEntry).Assembly, "pc-mod");
            Assert.Equal(RloActivityState.Active, first.State);
            Assert.Same(rloAssembly, first.Assembly);

            loader.SetActive(loader.CityScope, "pc-mod");
            var disabled = RloActivity.Inspect(assemblies, typeof(object).Assembly, "PC-MOD");
            Assert.Equal(RloActivityState.Inactive, disabled.State);
            Assert.Null(disabled.Assembly);

            loader.SetActive(loader.CityScope, "pc-mod", "rlo-id");
            var reenabled = RloActivity.Inspect(assemblies, typeof(HostModEntry).Assembly, "pc-mod");
            Assert.Equal(RloActivityState.Active, reenabled.State);
            Assert.Same(rloAssembly, reenabled.Assembly);
        }

        [Fact]
        public void FallsBackToUnknownWhenModLoaderAssemblyIsMissingOrThrows()
        {
            var (rloAssembly, _) = FakeRlo();
            var missingLoader = RloActivity.Inspect(new[] { rloAssembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly);
            Assert.Equal(RloActivityState.Unknown, missingLoader.State);
            Assert.Same(rloAssembly, missingLoader.Assembly);

            var throwingLoader = new FakeModLoader(throwOnCheck: true);
            var failed = RloActivity.Inspect(new[] { rloAssembly, throwingLoader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly);
            Assert.Equal(RloActivityState.Unknown, failed.State);
            Assert.Same(rloAssembly, failed.Assembly);
        }

        [Theory]
        [InlineData(false, false, false)]
        [InlineData(false, true, true)]
        public void SupportsEntriesFieldOrPropertyAndActivePropertyFallbacks(bool useGetEntriesMethod, bool activeAsProperty, bool entriesAsProperty)
        {
            var (rloAssembly, _) = FakeRlo();
            var loader = new FakeModLoader(useGetEntriesMethod, activeAsProperty, entriesAsProperty);
            loader.SetCityLoaded(true);
            loader.AddEntry(loader.CityScope, "pc-mod", typeof(HostModEntry));
            loader.SetActive(loader.CityScope, "pc-mod");

            var activity = RloActivity.Inspect(new[] { rloAssembly, loader.Assembly, typeof(HostModEntry).Assembly }, typeof(HostModEntry).Assembly);

            Assert.Equal(RloActivityState.Inactive, activity.State);
            Assert.Null(activity.Assembly);
        }
    }
}
