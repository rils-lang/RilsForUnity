#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Lightweight importer for `rils.toml` crates (analogous to Unity `.asmdef`).
    /// Discovers `RilsBehaviour` entries in-crate via fast source scanning without running
    /// heavy bytecode compilation or serializing `.rilsbc` / `.rilshm` blobs into Unity assets.
    /// Actual incremental compilation runs in `RilsCrateBuildPipeline` into `Library/RilsBuild/`
    /// (Editor) and `StreamingAssets/RilsBuild/` (Player).
    /// Non-`rils.toml` `.toml` files are passed through as ordinary `TextAsset`s.
    [ScriptedImporter(6, "toml")]
    internal sealed class RilsProjectImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext context)
        {
            string fullPath = Path.GetFullPath(context.assetPath);
            if (!string.Equals(
                    Path.GetFileName(fullPath),
                    RilsProjectManifest.FileName,
                    StringComparison.OrdinalIgnoreCase))
            {
                var textAsset = new TextAsset(File.Exists(fullPath) ? File.ReadAllText(fullPath) : string.Empty);
                textAsset.name = Path.GetFileNameWithoutExtension(context.assetPath);
                context.AddObjectToAsset("text", textAsset);
                context.SetMainObject(textAsset);
                return;
            }

            try
            {
                string source = File.ReadAllText(fullPath);
                string folderName = Path.GetFileName(Path.GetDirectoryName(fullPath) ?? "rils_crate");
                RilsProjectManifest manifest = RilsProjectManifest.Parse(source, folderName);

                // Register source dependencies ONLY for this crate's own `.rils` files so
                // editing a library dependency never triggers cascading AssetDatabase reimports
                // of downstream crates.
                RegisterOwnSourceFiles(context, fullPath, manifest);
                List<string> dependencyAssetPaths = ResolveDirectDependencyAssetPaths(fullPath, manifest);

                string? entryFullPath = manifest.ResolveEntryFileFullPath(fullPath);
                string entryAssetPath = entryFullPath != null
                    ? RilsProjectManifest.ToProjectRelativeAssetPath(entryFullPath)
                    : string.Empty;

                IReadOnlyList<RilsBehaviourScannedEntry> scannedEntries =
                    entryFullPath != null && File.Exists(entryFullPath)
                        ? RilsBehaviourSourceScanner.DiscoverCrateBehaviourMetadata(entryFullPath, fullPath)
                        : Array.Empty<RilsBehaviourScannedEntry>();

                bool hasEntries = scannedEntries.Count > 0;
                string artifactKey = hasEntries
                    ? RilsBehaviourSourceScanner.ComputeCrateArtifactKey(manifest.Name)
                    : string.Empty;

                var projectAsset = ScriptableObject.CreateInstance<RilsProjectAsset>();
                projectAsset.name = manifest.Name;
                projectAsset.Initialize(
                    manifest.Name,
                    context.assetPath,
                    entryAssetPath,
                    artifactKey,
                    hasEntries,
                    manifest.SourceDirectories,
                    dependencyAssetPaths);
                context.AddObjectToAsset("project", projectAsset);
                context.SetMainObject(projectAsset);

                Dictionary<string, int> shortNameCounts = CountShortNames(scannedEntries);
                foreach (RilsBehaviourScannedEntry scanned in scannedEntries)
                {
                    var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
                    string shortName = RilsScriptImporter.GetEntryDisplayName(scanned.EntryId);
                    entry.name = shortNameCounts.TryGetValue(shortName, out int count) && count > 1
                        ? scanned.EntryId
                        : shortName;
                    entry.Initialize(
                        projectAsset,
                        scanned.EntryId,
                        scanned.LifecycleFlags,
                        serializedFields: scanned.SerializedFields,
                        nestedStructs: scanned.NestedStructs,
                        nestedEnums: scanned.NestedEnums);
                    context.AddObjectToAsset("entry:" + scanned.EntryId, entry);
                }
            }
            catch (Exception exception)
            {
                context.LogImportError(
                    $"Failed to import Rils crate '{context.assetPath}': {exception}");
            }
        }

        private static Dictionary<string, int> CountShortNames(IReadOnlyList<RilsBehaviourScannedEntry> entries)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (RilsBehaviourScannedEntry scanned in entries)
            {
                string shortName = RilsScriptImporter.GetEntryDisplayName(scanned.EntryId);
                counts[shortName] = counts.TryGetValue(shortName, out int current) ? current + 1 : 1;
            }
            return counts;
        }

        private static void RegisterOwnSourceFiles(
            AssetImportContext context,
            string manifestFullPath,
            RilsProjectManifest manifest)
        {
            string crateDir = Path.GetDirectoryName(manifestFullPath) ?? string.Empty;
            foreach (string relativeSourceDir in manifest.SourceDirectories)
            {
                string sourceRoot = Path.GetFullPath(Path.Combine(crateDir, relativeSourceDir));
                if (!Directory.Exists(sourceRoot)) continue;
                RegisterRilsFilesUnderDirectory(context, sourceRoot, crateDir);
            }
        }

        private static List<string> ResolveDirectDependencyAssetPaths(
            string manifestFullPath,
            RilsProjectManifest manifest)
        {
            var paths = new List<string>();
            string crateDir = Path.GetDirectoryName(manifestFullPath) ?? string.Empty;
            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Path)) continue;
                string depManifestFullPath = Path.GetFullPath(
                    Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                if (!File.Exists(depManifestFullPath)) continue;
                string depAssetPath = RilsProjectManifest.ToProjectRelativeAssetPath(depManifestFullPath);
                if (!string.IsNullOrEmpty(depAssetPath))
                {
                    paths.Add(depAssetPath);
                }
            }
            return paths;
        }

        private static void RegisterRilsFilesUnderDirectory(
            AssetImportContext context,
            string directory,
            string owningCrateDir)
        {
            foreach (string file in Directory.GetFiles(directory, "*.rils", SearchOption.TopDirectoryOnly))
            {
                string assetPath = RilsProjectManifest.ToProjectRelativeAssetPath(file);
                if (!string.IsNullOrEmpty(assetPath))
                {
                    context.DependsOnSourceAsset(assetPath);
                }
            }

            foreach (string subDir in Directory.GetDirectories(directory))
            {
                string name = Path.GetFileName(subDir);
                if (name is ".git" or ".rils" or "target" or "node_modules" or "dist" or "Library")
                {
                    continue;
                }
                if (!string.Equals(Path.GetFullPath(subDir), Path.GetFullPath(owningCrateDir), StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(subDir, RilsProjectManifest.FileName)))
                {
                    continue;
                }
                RegisterRilsFilesUnderDirectory(context, subDir, owningCrateDir);
            }
        }
    }
}
