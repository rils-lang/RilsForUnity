#nullable enable
using System;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Piggybacks static C# binding synchronization onto user C# script modifications.
    /// Because `OnPostprocessAllAssets` runs immediately before Unity triggers Roslyn compilation
    /// for changed `.cs` files, flushing pending monomorphized generic specializations or
    /// demand-driven tree-shaken bindings here costs zero extra Domain Reloads.
    internal sealed class RilsBindingPiggybackSync : AssetPostprocessor
    {
        private static bool s_syncing;

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (s_syncing) return;

            RilsProjectSettings settings = RilsProjectSettings.instance;
            if (!settings.AutoSyncBindingsOnCSharpRecompile) return;

            string generatedPrefix = NormalizeDirectoryPrefix(settings.CSharpOutputDirectory);
            if (!HasUserCSharpChange(importedAssets, generatedPrefix)
                && !HasUserCSharpChange(deletedAssets, generatedPrefix)
                && !HasUserCSharpChange(movedAssets, generatedPrefix)
                && !HasUserCSharpChange(movedFromAssetPaths, generatedPrefix))
            {
                return;
            }

            RilsHostUsageReport usage = RilsHostUsageStore.AggregateEditorUsage();
            if (!RilsHostUsageStore.HasPendingStaticSync(usage))
            {
                return;
            }

            s_syncing = true;
            try
            {
                bool treeShake = settings.BindingEmissionMode == RilsBindingEmissionMode.DemandDriven;
                bool changed = UnityBindingGenerator.SyncCSharpBindingsFromUsage(
                    usage,
                    treeShakeNonGeneric: treeShake,
                    refreshAssetDatabase: false);
                if (changed)
                {
                    Debug.Log(
                        "[RilsBindings] Piggybacked static binding sync onto user C# recompile " +
                        $"(mode={settings.BindingEmissionMode}).");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RilsBindings] Piggyback static binding sync skipped: {ex.Message}");
            }
            finally
            {
                s_syncing = false;
            }
        }

        private static bool HasUserCSharpChange(string[]? paths, string generatedPrefix)
        {
            if (paths == null || paths.Length == 0) return false;
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string normalized = path.Replace('\\', '/');
                if (normalized.StartsWith(generatedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                return true;
            }
            return false;
        }

        private static string NormalizeDirectoryPrefix(string relativeDirectory)
        {
            string normalized = (relativeDirectory ?? string.Empty).Replace('\\', '/').Trim();
            if (!normalized.EndsWith("/", StringComparison.Ordinal))
            {
                normalized += "/";
            }
            return normalized;
        }
    }
}
