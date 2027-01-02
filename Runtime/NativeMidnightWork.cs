using System;
using System.Collections.Generic;
using BigAmbitions.Characters;
using Character.Customization;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PersistentCity.Runtime
{
    internal static class NativeMidnightWork
    {
        private static object? save;
        private static Action? portrait;
        private static bool unload;
        public static long Deferred { get; private set; }

        public static void Install(Harmony harmony)
            => harmony.Patch(AccessTools.Method(typeof(GameManager), "NewDay") ?? throw new MissingMethodException("GameManager.NewDay()"),
                transpiler: new HarmonyMethod(typeof(NativeMidnightWork), nameof(Redirect)));

        private static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions)
        {
            var create = AccessTools.Method(typeof(PortraitGenerator), nameof(PortraitGenerator.Create),
                new[] { typeof(CharacterData), typeof(string), typeof(Image), typeof(Action<Sprite>) });
            var clean = AccessTools.Method(typeof(Resources), nameof(Resources.UnloadUnusedAssets));
            foreach (var instruction in instructions)
            {
                if (create != null && instruction.Calls(create)) instruction.operand = AccessTools.Method(typeof(NativeMidnightWork), nameof(Portrait));
                else if (clean != null && instruction.Calls(clean)) instruction.operand = AccessTools.Method(typeof(NativeMidnightWork), nameof(Unload));
                yield return instruction;
            }
        }

        private static void Portrait(CharacterData data, string path, Image image, Action<Sprite> created)
        {
            if (!NativeCityClock.ProcessingEconomySkip) { PortraitGenerator.Create(data, path, image, created); return; }
            Defer();
            portrait = () => { if (image != null) PortraitGenerator.Create(data, path, image, created); };
        }

        private static AsyncOperation? Unload()
        {
            if (!NativeCityClock.ProcessingEconomySkip) return Resources.UnloadUnusedAssets();
            Defer();
            unload = true;
            return null;
        }

        private static void Defer()
        {
            if (!ReferenceEquals(save, SaveGameManager.Current)) { portrait = null; unload = false; }
            save = SaveGameManager.Current;
            Deferred++;
        }

        public static void ForgetCity() { save = null; portrait = null; unload = false; }

        public static void Settle()
        {
            if (save == null || NativeCityClock.ProcessingEconomySkip || UI.Load.LoadScene.isLoading) return;
            var draw = portrait; bool clean = unload, current = ReferenceEquals(save, SaveGameManager.Current);
            ForgetCity();
            if (!current) return;
            draw?.Invoke();
            if (clean) Resources.UnloadUnusedAssets();
        }
    }
}
