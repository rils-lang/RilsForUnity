#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Stable Unity AssetDatabase GUID anchor for one `[dependencies.<packageName>]` entry.
    /// Persisted in `rils.toml.meta` by `RilsProjectImporter` so moving crate directories
    /// automatically updates relative paths in `rils.toml` without polluting the TOML schema.
    [Serializable]
    internal struct RilsDependencyGuidLink : IEquatable<RilsDependencyGuidLink>
    {
        public string packageName;
        public string guid;

        public RilsDependencyGuidLink(string packageName, string guid)
        {
            this.packageName = packageName ?? string.Empty;
            this.guid = guid ?? string.Empty;
        }

        public bool Equals(RilsDependencyGuidLink other) =>
            string.Equals(packageName, other.packageName, StringComparison.Ordinal)
            && string.Equals(guid, other.guid, StringComparison.OrdinalIgnoreCase);
    }

    /// Lightweight importer for `rils.toml` crates (analogous to Unity `.asmdef`).
    /// Discovers `RilsBehaviour` entries in-crate via fast source scanning without running
    /// heavy bytecode compilation or serializing `.rilsbc` / `.rilshm` blobs into Unity assets.
    /// Actual incremental compilation runs in `RilsCrateBuildPipeline` into `Library/RilsBuild/`
    /// (Editor) and `StreamingAssets/RilsBuild/` (Player).
    /// Non-`rils.toml` `.toml` files are passed through as ordinary `TextAsset`s.
    [ScriptedImporter(8, "toml")]
    internal sealed class RilsProjectImporter : ScriptedImporter
    {
        [SerializeField]
        private RilsDependencyGuidLink[] _dependencyLinks = Array.Empty<RilsDependencyGuidLink>();

        internal IReadOnlyList<RilsDependencyGuidLink> DependencyLinks => _dependencyLinks;

        internal string FindDependencyGuid(string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName) || _dependencyLinks == null)
            {
                return string.Empty;
            }
            for (int index = 0; index < _dependencyLinks.Length; index++)
            {
                if (string.Equals(_dependencyLinks[index].packageName, packageName, StringComparison.Ordinal))
                {
                    return _dependencyLinks[index].guid ?? string.Empty;
                }
            }
            return string.Empty;
        }

        internal bool ReferencesGuid(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid) || _dependencyLinks == null)
            {
                return false;
            }
            for (int index = 0; index < _dependencyLinks.Length; index++)
            {
                if (string.Equals(_dependencyLinks[index].guid, guid, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal bool SetDependencyLinks(IReadOnlyList<RilsDependencyGuidLink> nextLinks)
        {
            int nextCount = nextLinks?.Count ?? 0;
            bool same = _dependencyLinks != null && _dependencyLinks.Length == nextCount;
            if (same)
            {
                for (int index = 0; index < nextCount; index++)
                {
                    if (!_dependencyLinks![index].Equals(nextLinks![index]))
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (same)
            {
                return false;
            }

            if (nextCount == 0)
            {
                _dependencyLinks = Array.Empty<RilsDependencyGuidLink>();
            }
            else
            {
                _dependencyLinks = new RilsDependencyGuidLink[nextCount];
                for (int index = 0; index < nextCount; index++)
                {
                    _dependencyLinks[index] = nextLinks![index];
                }
            }
            return true;
        }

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
                string artifactKey = RilsBehaviourSourceScanner.ComputeCrateArtifactKey(manifest.Name);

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
                        nestedEnums: scanned.NestedEnums,
                        missingDefaultTypes: scanned.MissingDefaultTypes);
                    if (scanned.MissingDefaultTypes.Count > 0)
                    {
                        Debug.LogError(
                            $"[RilsSerialize] '{context.assetPath}' ({scanned.EntryId}): " +
                            $"#[unity(serializable)] type(s) missing `Default`: {string.Join(", ", scanned.MissingDefaultTypes)}. " +
                            "Add `#[derive(Default)]` or `impl Default for ...`.");
                    }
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

        private List<string> ResolveDirectDependencyAssetPaths(
            string manifestFullPath,
            RilsProjectManifest manifest)
        {
            var paths = new List<string>();
            string crateDir = Path.GetDirectoryName(manifestFullPath) ?? string.Empty;
            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                string depAssetPath = string.Empty;
                string storedGuid = FindDependencyGuid(dep.Name);
                if (!string.IsNullOrEmpty(storedGuid))
                {
                    string guidAssetPath = AssetDatabase.GUIDToAssetPath(storedGuid);
                    if (!string.IsNullOrEmpty(guidAssetPath)
                        && string.Equals(Path.GetFileName(guidAssetPath), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        string guidFullPath = RilsProjectManifest.ResolveAssetFullPath(guidAssetPath);
                        if (!string.IsNullOrEmpty(guidFullPath) && File.Exists(guidFullPath))
                        {
                            depAssetPath = guidAssetPath;
                        }
                    }
                }

                if (string.IsNullOrEmpty(depAssetPath) && !string.IsNullOrWhiteSpace(dep.Path))
                {
                    string depManifestFullPath = Path.GetFullPath(
                        Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                    if (File.Exists(depManifestFullPath))
                    {
                        depAssetPath = RilsProjectManifest.ToProjectRelativeAssetPath(depManifestFullPath);
                    }
                }

                if (!string.IsNullOrEmpty(depAssetPath) && !paths.Contains(depAssetPath))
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
