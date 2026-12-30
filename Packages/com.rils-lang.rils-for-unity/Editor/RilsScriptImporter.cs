#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Lightweight importer for `.rils` source files.
    /// - Files owned by an `Assets/**/rils.toml` crate are imported as metadata-only source assets.
    /// - Standalone `.rils` scripts discover `RilsBehaviour` entries via fast source scanning and
    ///   build incrementally into `Library/RilsBuild/` through `RilsCrateBuildPipeline`.
    [ScriptedImporter(8, "rils")]
    internal sealed class RilsScriptImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext context)
        {
            string? owningManifest = RilsProjectManifest.FindOwningAssetManifestPath(context.assetPath);
            if (!string.IsNullOrEmpty(owningManifest))
            {
                var crateOwned = ScriptableObject.CreateInstance<RilsScriptAsset>();
                crateOwned.name = Path.GetFileNameWithoutExtension(context.assetPath);
                crateOwned.Initialize(
                    sourceName: context.assetPath,
                    artifactKey: string.Empty,
                    owningCrateManifestPath: owningManifest!,
                    hasEntries: false);
                context.AddObjectToAsset("script", crateOwned);
                context.SetMainObject(crateOwned);
                return;
            }

            try
            {
                string fullPath = Path.GetFullPath(context.assetPath);
                IReadOnlyList<RilsBehaviourScannedEntry> scannedEntries =
                    RilsBehaviourSourceScanner.DiscoverStandaloneScriptMetadata(fullPath);
                bool hasEntries = scannedEntries.Count > 0;
                string artifactKey = hasEntries
                    ? RilsBehaviourSourceScanner.ComputeScriptArtifactKey(context.assetPath)
                    : string.Empty;

                var script = ScriptableObject.CreateInstance<RilsScriptAsset>();
                script.name = Path.GetFileNameWithoutExtension(context.assetPath);
                script.Initialize(
                    sourceName: context.assetPath,
                    artifactKey: artifactKey,
                    owningCrateManifestPath: string.Empty,
                    hasEntries: hasEntries);
                context.AddObjectToAsset("script", script);
                context.SetMainObject(script);

                foreach (RilsBehaviourScannedEntry scanned in scannedEntries)
                {
                    var entry = ScriptableObject.CreateInstance<RilsEntryAsset>();
                    entry.name = GetEntryDisplayName(scanned.EntryId);
                    entry.Initialize(
                        script,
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
                    $"Failed to import Rils script '{context.assetPath}': {exception}");
            }
        }

        internal static string GetEntryDisplayName(string entryId)
        {
            int separatorIndex = entryId.LastIndexOf("::", StringComparison.Ordinal);
            return separatorIndex >= 0 && separatorIndex + 2 < entryId.Length
                ? entryId.Substring(separatorIndex + 2)
                : entryId;
        }
    }
}
