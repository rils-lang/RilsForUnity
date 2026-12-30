#nullable enable
using System;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Watches `.rils` and `rils.toml` asset changes in Edit Mode and runs a debounced
    /// incremental build so compile errors surface immediately as sticky Unity import errors
    /// (persisting across Console `Clear` clicks) and clear automatically once fixed.
    [InitializeOnLoad]
    internal sealed class RilsEditModeAutoCompiler : AssetPostprocessor
    {
        private const double DebounceSeconds = 0.25;

        private static bool _pendingBuild;
        private static double _pendingSince;
        private static bool _isBuilding;

        static RilsEditModeAutoCompiler()
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (HasRilsSourcePath(deletedAssets) || HasRilsSourcePath(movedFromAssetPaths))
            {
                RilsCompileErrorStore.PruneMissingAssets();
            }

            if (Application.isBatchMode
                || EditorApplication.isPlaying
                || EditorApplication.isPlayingOrWillChangePlaymode
                || !RilsProjectSettings.instance.AutoCompileInEditMode)
            {
                return;
            }

            bool hasExternalRilsChange = HasExternalRilsChange(importedAssets)
                || HasRilsSourcePath(deletedAssets)
                || HasRilsSourcePath(movedAssets)
                || HasRilsSourcePath(movedFromAssetPaths);

            if (hasExternalRilsChange)
            {
                ScheduleBuild();
            }
        }

        internal static void ScheduleBuild()
        {
            _pendingBuild = true;
            _pendingSince = EditorApplication.timeSinceStartup;
        }

        internal static RilsBuildAllSummary RunEditModeCompileAndSyncNow()
        {
            _pendingBuild = false;
            RilsBuildAllSummary summary = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                RilsProjectSettings.instance.EditorPruneMode,
                logSummary: false);
            RilsCompileErrorStore.EnsureActiveErrorsPresentInConsole();
            return summary;
        }

        private static void OnEditorUpdate()
        {
            if (!_pendingBuild || _isBuilding) return;
            if (EditorApplication.isPlaying
                || EditorApplication.isPlayingOrWillChangePlaymode
                || EditorApplication.isCompiling
                || EditorApplication.isUpdating)
            {
                return;
            }
            if (EditorApplication.timeSinceStartup - _pendingSince < DebounceSeconds) return;

            _pendingBuild = false;
            _isBuilding = true;
            try
            {
                RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                    RilsProjectSettings.instance.EditorPruneMode,
                    logSummary: false);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            finally
            {
                _isBuilding = false;
            }
        }

        private static bool HasExternalRilsChange(string[]? paths) => HasRilsSourcePath(paths);

        private static bool HasRilsSourcePath(string[]? paths)
        {
            if (paths == null || paths.Length == 0) return false;
            for (int i = 0; i < paths.Length; i++)
            {
                if (IsRilsAssetPath(paths[i])) return true;
            }
            return false;
        }

        private static bool IsRilsAssetPath(string? path) =>
            !string.IsNullOrEmpty(path)
            && (path!.EndsWith(".rils", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("rils.toml", StringComparison.OrdinalIgnoreCase));
    }
}
