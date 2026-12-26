#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Keeps `rils.toml` relative dependency paths automatically synchronized with stable
    /// Unity AssetDatabase GUID anchors persisted in `rils.toml.meta` (`RilsProjectImporter`).
    ///
    /// Moving either a crate itself or any crate it depends on automatically recalculates
    /// relative paths in affected `Assets/**/rils.toml` files without polluting `rils.toml`
    /// with Unity-specific metadata.
    [InitializeOnLoad]
    internal sealed class RilsProjectDependencySync : AssetPostprocessor
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly HashSet<string> PendingMovedCrates =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> PendingImportedCrates =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool _syncScheduled;
        private static bool _startupSyncQueued;
        private static bool _isSyncing;

        static RilsProjectDependencySync()
        {
            if (!_startupSyncQueued)
            {
                _startupSyncQueued = true;
                EditorApplication.delayCall += TryRunStartupSync;
            }
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (_isSyncing)
            {
                return;
            }

            bool enqueued = false;
            foreach (string path in movedAssets)
            {
                if (IsRilsManifestAssetPath(path))
                {
                    PendingMovedCrates.Add(path);
                    enqueued = true;
                }
            }

            foreach (string path in importedAssets)
            {
                if (IsWritableAssetManifestPath(path))
                {
                    PendingImportedCrates.Add(path);
                    enqueued = true;
                }
            }

            if (enqueued && !_syncScheduled)
            {
                _syncScheduled = true;
                EditorApplication.delayCall += FlushPendingSync;
            }
        }

        /// Synchronizes all writable `Assets/**/rils.toml` crates: backfills missing GUID links
        /// into `.meta` and repairs any drifted relative paths from stored GUIDs.
        /// Returns the number of crates updated.
        internal static int SyncAllCrates(bool logSummary = false)
        {
            List<string> allManifestPaths = FindAllWritableManifestAssetPaths();
            int updatedCount = SyncCratePaths(allManifestPaths);
            if (logSummary)
            {
                Debug.Log(
                    updatedCount > 0
                        ? $"[RilsProject] Synchronized dependency paths/GUIDs for {updatedCount} crate(s)."
                        : $"[RilsProject] All {allManifestPaths.Count} Rils crate(s) are already in sync.");
            }
            return updatedCount;
        }

        /// Synchronizes a single writable `Assets/**/rils.toml` crate (backfilling GUID links
        /// and repairing relative paths from stored GUIDs). Returns true if `.toml` or `.meta` changed.
        internal static bool SyncCrateAtPath(string assetPath)
        {
            if (!IsWritableAssetManifestPath(assetPath))
            {
                return false;
            }
            return SyncCratePaths(new[] { assetPath }) > 0;
        }

        /// Resolves a dependency's target `RilsProjectAsset` using its stable GUID first,
        /// falling back to relative path and the built-in `rils_for_unity` package path.
        internal static bool TryResolveDependencyAsset(
            string manifestFullPath,
            RilsDependencySpec dep,
            out RilsProjectAsset? asset,
            out string resolvedAssetPath,
            out string resolvedGuid)
        {
            asset = null;
            resolvedAssetPath = string.Empty;
            resolvedGuid = dep.Guid ?? string.Empty;

            if (!string.IsNullOrEmpty(resolvedGuid)
                && TryResolveManifestByGuid(resolvedGuid, out string guidAssetPath, out _))
            {
                resolvedAssetPath = guidAssetPath;
                asset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(guidAssetPath);
                if (asset != null)
                {
                    return true;
                }
            }

            if (TryResolveManifestByRelativePath(manifestFullPath, dep.Path, out string pathAssetPath, out _))
            {
                resolvedAssetPath = pathAssetPath;
                string guidFromPath = AssetDatabase.AssetPathToGUID(pathAssetPath);
                if (!string.IsNullOrEmpty(guidFromPath))
                {
                    resolvedGuid = guidFromPath;
                }
                asset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(pathAssetPath);
                if (asset != null)
                {
                    return true;
                }
            }

            if (string.Equals(dep.Name, "rils_for_unity", StringComparison.Ordinal)
                && RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out string builtInAssetPath, out _))
            {
                resolvedAssetPath = builtInAssetPath;
                string builtInGuid = AssetDatabase.AssetPathToGUID(builtInAssetPath);
                if (!string.IsNullOrEmpty(builtInGuid))
                {
                    resolvedGuid = builtInGuid;
                }
                asset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(builtInAssetPath);
                if (asset != null)
                {
                    return true;
                }
            }

            return false;
        }

        private static void TryRunStartupSync()
        {
            if (EditorApplication.isCompiling
                || EditorApplication.isUpdating
                || BuildPipeline.isBuildingPlayer)
            {
                EditorApplication.delayCall += TryRunStartupSync;
                return;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            SyncAllCrates(logSummary: false);
        }

        private static void FlushPendingSync()
        {
            if (EditorApplication.isCompiling
                || EditorApplication.isUpdating
                || BuildPipeline.isBuildingPlayer)
            {
                EditorApplication.delayCall += FlushPendingSync;
                return;
            }

            _syncScheduled = false;
            var moved = new List<string>(PendingMovedCrates);
            var imported = new List<string>(PendingImportedCrates);
            PendingMovedCrates.Clear();
            PendingImportedCrates.Clear();

            var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var movedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string movedPath in moved)
            {
                if (IsWritableAssetManifestPath(movedPath))
                {
                    candidates.Add(movedPath);
                }
                string guid = AssetDatabase.AssetPathToGUID(movedPath);
                if (!string.IsNullOrEmpty(guid))
                {
                    movedGuids.Add(guid);
                }
            }

            foreach (string importedPath in imported)
            {
                if (IsWritableAssetManifestPath(importedPath))
                {
                    candidates.Add(importedPath);
                }
            }

            // When a crate moves, also find every downstream crate whose `.meta` references its GUID.
            if (movedGuids.Count > 0)
            {
                foreach (string manifestPath in FindAllWritableManifestAssetPaths())
                {
                    if (candidates.Contains(manifestPath)) continue;
                    var importer = AssetImporter.GetAtPath(manifestPath) as RilsProjectImporter;
                    if (importer == null) continue;
                    foreach (string movedGuid in movedGuids)
                    {
                        if (importer.ReferencesGuid(movedGuid))
                        {
                            candidates.Add(manifestPath);
                            break;
                        }
                    }
                }
            }

            if (candidates.Count > 0)
            {
                SyncCratePaths(candidates);
            }
        }

        private static int SyncCratePaths(IEnumerable<string> manifestAssetPaths)
        {
            if (_isSyncing)
            {
                return 0;
            }

            int updatedCount = 0;
            _isSyncing = true;
            try
            {
                foreach (string assetPath in manifestAssetPaths)
                {
                    if (SyncSingleCrateInternal(assetPath))
                    {
                        updatedCount++;
                    }
                }
            }
            finally
            {
                _isSyncing = false;
            }

            return updatedCount;
        }

        private static bool SyncSingleCrateInternal(string assetPath)
        {
            if (!IsWritableAssetManifestPath(assetPath))
            {
                return false;
            }

            string manifestFullPath = RilsProjectManifest.ResolveAssetFullPath(assetPath);
            if (string.IsNullOrEmpty(manifestFullPath) || !File.Exists(manifestFullPath))
            {
                return false;
            }

            var importer = AssetImporter.GetAtPath(assetPath) as RilsProjectImporter;
            if (importer == null)
            {
                return false;
            }

            string folderName = Path.GetFileName(Path.GetDirectoryName(manifestFullPath) ?? "rils_crate");
            RilsProjectManifest manifest = RilsProjectManifest.Parse(File.ReadAllText(manifestFullPath), folderName);

            bool manifestChanged = false;
            var nextLinks = new List<RilsDependencyGuidLink>(manifest.Dependencies.Count);

            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                string storedGuid = importer.FindDependencyGuid(dep.Name);
                string resolvedGuid = string.Empty;

                if (!string.IsNullOrEmpty(storedGuid)
                    && TryResolveManifestByGuid(storedGuid, out _, out string targetFullPath))
                {
                    resolvedGuid = storedGuid;
                    string expectedRel = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFullPath, targetFullPath);
                    if (!RilsProjectManifest.AreRelativePathsEqual(dep.Path, expectedRel))
                    {
                        dep.Path = expectedRel;
                        manifestChanged = true;
                    }
                }
                else if (TryResolveManifestByRelativePath(manifestFullPath, dep.Path, out string pathAssetPath, out _))
                {
                    resolvedGuid = AssetDatabase.AssetPathToGUID(pathAssetPath);
                }
                else if (string.Equals(dep.Name, "rils_for_unity", StringComparison.Ordinal)
                         && RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(
                             out string builtInAssetPath,
                             out string builtInFullPath))
                {
                    resolvedGuid = AssetDatabase.AssetPathToGUID(builtInAssetPath);
                    string expectedRel = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFullPath, builtInFullPath);
                    if (!RilsProjectManifest.AreRelativePathsEqual(dep.Path, expectedRel))
                    {
                        dep.Path = expectedRel;
                        manifestChanged = true;
                    }
                }
                else if (!string.IsNullOrEmpty(storedGuid))
                {
                    // Preserve the stored GUID if the target is temporarily unavailable.
                    resolvedGuid = storedGuid;
                }

                if (!string.IsNullOrEmpty(resolvedGuid))
                {
                    nextLinks.Add(new RilsDependencyGuidLink(dep.Name, resolvedGuid));
                }
            }

            bool linksChanged = importer.SetDependencyLinks(nextLinks);
            if (!manifestChanged && !linksChanged)
            {
                return false;
            }

            if (manifestChanged)
            {
                File.WriteAllText(manifestFullPath, manifest.Serialize(), Utf8NoBom);
            }

            if (linksChanged)
            {
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
            }
            else
            {
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }

            return true;
        }

        private static bool TryResolveManifestByGuid(
            string guid,
            out string assetPath,
            out string fullPath)
        {
            assetPath = string.Empty;
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(guid))
            {
                return false;
            }

            string candidateAssetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(candidateAssetPath) || !IsRilsManifestAssetPath(candidateAssetPath))
            {
                return false;
            }

            string candidateFullPath = RilsProjectManifest.ResolveAssetFullPath(candidateAssetPath);
            if (string.IsNullOrEmpty(candidateFullPath) || !File.Exists(candidateFullPath))
            {
                return false;
            }

            assetPath = candidateAssetPath;
            fullPath = candidateFullPath;
            return true;
        }

        private static bool TryResolveManifestByRelativePath(
            string fromManifestFullPath,
            string relativeDepDir,
            out string assetPath,
            out string fullPath)
        {
            assetPath = string.Empty;
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(relativeDepDir))
            {
                return false;
            }

            string crateDir = Path.GetDirectoryName(fromManifestFullPath) ?? string.Empty;
            string candidateFullPath = Path.GetFullPath(
                Path.Combine(crateDir, relativeDepDir, RilsProjectManifest.FileName));
            if (!File.Exists(candidateFullPath))
            {
                return false;
            }

            string candidateAssetPath = RilsProjectManifest.ToProjectRelativeAssetPath(candidateFullPath);
            if (string.IsNullOrEmpty(candidateAssetPath))
            {
                return false;
            }

            assetPath = candidateAssetPath;
            fullPath = candidateFullPath;
            return true;
        }

        private static List<string> FindAllWritableManifestAssetPaths()
        {
            var results = new List<string>();
            string[] guids = AssetDatabase.FindAssets("t:RilsProjectAsset", new[] { "Assets" });
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsWritableAssetManifestPath(path) && seen.Add(path))
                {
                    results.Add(path);
                }
            }
            return results;
        }

        private static bool IsRilsManifestAssetPath(string? assetPath) =>
            !string.IsNullOrWhiteSpace(assetPath)
            && string.Equals(Path.GetFileName(assetPath), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase);

        private static bool IsWritableAssetManifestPath(string? assetPath) =>
            IsRilsManifestAssetPath(assetPath)
            && assetPath!.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase);
    }
}
