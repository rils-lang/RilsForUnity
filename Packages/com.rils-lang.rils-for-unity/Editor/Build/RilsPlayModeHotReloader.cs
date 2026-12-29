#nullable enable
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Watches `.rils` and `rils.toml` edits during Unity Play Mode (both via a background
    /// `FileSystemWatcher` for external IDE saves without window focus and via `AssetPostprocessor`),
    /// incrementally recompiles dirty crates, and hot-reloads the live Rils VM in-place while
    /// preserving every active `RilsBehaviour`'s runtime field state.
    [InitializeOnLoad]
    internal sealed class RilsPlayModeHotReloader : AssetPostprocessor
    {
        private const double DebounceSeconds = 0.25;

        private static FileSystemWatcher? _watcher;
        private static readonly object WatchLock = new object();
        private static bool _pendingReload;
        private static double _pendingSince;
        private static bool _isReloading;

        internal static DateTime? LastReloadTimeUtc { get; private set; }
        internal static RilsHotReloadResult? LastReloadResult { get; private set; }
        internal static event Action? ReloadCompleted;

        static RilsPlayModeHotReloader()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;

            if (EditorApplication.isPlaying)
            {
                StartWatcher();
            }
        }

        [MenuItem("Rils/Hot Reload Scripts %#r", priority = 20)]
        private static void HotReloadFromMenu()
        {
            TriggerHotReload(force: true);
        }

        [MenuItem("Rils/Hot Reload Scripts %#r", validate = true, priority = 20)]
        private static bool ValidateHotReloadFromMenu() => EditorApplication.isPlaying;

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                StartWatcher();
            }
            else if (change == PlayModeStateChange.ExitingPlayMode || change == PlayModeStateChange.EnteredEditMode)
            {
                StopWatcher();
                lock (WatchLock)
                {
                    _pendingReload = false;
                }
            }
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (!EditorApplication.isPlaying || !RilsProjectSettings.instance.AutoHotReloadInPlayMode)
            {
                return;
            }
            if (HasRilsSourceChange(importedAssets)
                || HasRilsSourceChange(deletedAssets)
                || HasRilsSourceChange(movedAssets)
                || HasRilsSourceChange(movedFromAssetPaths))
            {
                ScheduleReload();
            }
        }

        private static bool HasRilsSourceChange(string[] paths)
        {
            for (int i = 0; i < paths.Length; i++)
            {
                string p = paths[i];
                if (p.EndsWith(".rils", StringComparison.OrdinalIgnoreCase)
                    || p.EndsWith("rils.toml", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static void StartWatcher()
        {
            StopWatcher();
            try
            {
                string assetsFull = Path.GetFullPath(Application.dataPath);
                if (!Directory.Exists(assetsFull)) return;

                var watcher = new FileSystemWatcher(assetsFull)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true,
                };
                watcher.Changed += OnFsEvent;
                watcher.Created += OnFsEvent;
                watcher.Renamed += OnFsRenamed;
                _watcher = watcher;
            }
            catch
            {
                // Fall back silently to AssetPostprocessor if OS watcher limits are exceeded.
            }
        }

        private static void StopWatcher()
        {
            FileSystemWatcher? w = _watcher;
            _watcher = null;
            if (w != null)
            {
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Changed -= OnFsEvent;
                    w.Created -= OnFsEvent;
                    w.Renamed -= OnFsRenamed;
                    w.Dispose();
                }
                catch
                {
                    // Ignore disposal races.
                }
            }
        }

        private static void OnFsEvent(object sender, FileSystemEventArgs e)
        {
            if (IsWatchedPath(e.FullPath))
            {
                ScheduleReload();
            }
        }

        private static void OnFsRenamed(object sender, RenamedEventArgs e)
        {
            if (IsWatchedPath(e.FullPath) || IsWatchedPath(e.OldFullPath))
            {
                ScheduleReload();
            }
        }

        private static bool IsWatchedPath(string? fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return false;
            return fullPath!.EndsWith(".rils", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(fullPath), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase);
        }

        private static void ScheduleReload()
        {
            lock (WatchLock)
            {
                _pendingReload = true;
                _pendingSince = -1.0;
            }
        }

        private static void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying || _isReloading)
            {
                return;
            }
            if (!RilsProjectSettings.instance.AutoHotReloadInPlayMode)
            {
                return;
            }

            bool ready = false;
            lock (WatchLock)
            {
                if (_pendingReload)
                {
                    double now = EditorApplication.timeSinceStartup;
                    if (_pendingSince < 0.0)
                    {
                        _pendingSince = now;
                    }
                    else if (now - _pendingSince >= DebounceSeconds)
                    {
                        _pendingReload = false;
                        _pendingSince = -1.0;
                        ready = true;
                    }
                }
            }

            if (ready)
            {
                TriggerHotReload(force: false);
            }
        }

        internal static RilsHotReloadResult TriggerHotReload(bool force)
        {
            if (!EditorApplication.isPlaying)
            {
                return new RilsHotReloadResult(0, 0, 0, 0, "Hot Reload is only available in Play Mode.");
            }
            if (_isReloading)
            {
                return new RilsHotReloadResult(0, 0, 0, 0, "Hot Reload is already in progress.");
            }

            _isReloading = true;
            try
            {
                RilsBytecodePruneSetting prune = RilsProjectSettings.instance.EditorPruneMode;
                RilsBuildAllSummary build = RilsCrateBuildPipeline.BuildAllEntryArtifacts(prune, logSummary: false);
                if (build.FailedCount > 0)
                {
                    Debug.LogWarning(
                        $"[RilsHotReload] Skipped hot reload because {build.FailedCount} crate(s) failed to compile. Live Play Mode state was preserved.");
                    var failed = new RilsHotReloadResult(0, 0, build.FailedCount, build.ElapsedMilliseconds, "Compilation failed.");
                    LastReloadResult = failed;
                    LastReloadTimeUtc = DateTime.UtcNow;
                    ReloadCompleted?.Invoke();
                    return failed;
                }

                bool anyRebuilt = (build.EntryCrateCount + build.StandaloneScriptCount) > build.CacheHitCount;
                if (!force && !anyRebuilt)
                {
                    return new RilsHotReloadResult(0, 0, 0, build.ElapsedMilliseconds, string.Empty);
                }

                RilsHotReloadResult result = RilsUnityRuntime.HotReloadInPlace();
                LastReloadResult = result;
                LastReloadTimeUtc = DateTime.UtcNow;
                ReloadCompleted?.Invoke();

                long totalMs = build.ElapsedMilliseconds + result.ElapsedMilliseconds;
                if (result.FailedCount == 0)
                {
                    Debug.Log(
                        $"[RilsHotReload] Reloaded {result.ReloadedCount} behaviour(s) ({result.PreservedStateCount} with preserved state) " +
                        $"in {totalMs} ms (compile={build.ElapsedMilliseconds} ms, swap={result.ElapsedMilliseconds} ms, gen #{RilsUnityRuntime.HotReloadGeneration}).");
                }
                else
                {
                    Debug.LogWarning(
                        $"[RilsHotReload] Reloaded {result.ReloadedCount} behaviour(s), {result.FailedCount} failed in {totalMs} ms: {result.ErrorMessage}");
                }
                return result;
            }
            finally
            {
                _isReloading = false;
            }
        }
    }
}
