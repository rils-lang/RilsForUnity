#nullable enable
using System.Collections.Generic;
using System.IO;
using Rils.CSharp;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Stages per-crate pruned & stripped `.rilsbc` artifacts and `host.rilshm`, packs them
    /// into a single chunk-deduplicated Deflate archive (`StreamingAssets/RilsBuild/rils_bundle.rilspak`)
    /// during Player builds, and cleans them up afterward.
    internal sealed class RilsPlayerBuildProcessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private static bool _createdStreamingAssetsFolder;

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            string streamingAssetsRoot = Path.Combine(Application.dataPath, "StreamingAssets");
            _createdStreamingAssetsFolder = !Directory.Exists(streamingAssetsRoot);

            string stagedRoot = Path.Combine(streamingAssetsRoot, StreamingAssetsRilsArtifactProvider.BuildFolderName);
            if (Directory.Exists(stagedRoot))
            {
                Directory.Delete(stagedRoot, recursive: true);
            }

            RilsProjectSettings settings = RilsProjectSettings.instance;
            RilsBuildAllSummary summary = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                settings.PlayerPruneMode,
                logSummary: true,
                outputRoot: stagedRoot,
                stripSymbols: true,
                genericPolicy: RilsGenericPolicy.ForceMonomorphized);

            if (summary.FailedCount > 0)
            {
                CleanupStagedOutput();
                throw new BuildFailedException(
                    $"Player build aborted because {summary.FailedCount} Rils crate(s) failed to compile.");
            }

            // Enforce 100% static monomorphized + tree-shaken bindings for Player/IL2CPP builds
            // (zero reflection, zero u64 type-erased lookup overhead).
            bool bindingsChanged = UnityBindingGenerator.SyncCSharpBindingsFromUsage(
                summary.AggregatedUsage,
                treeShakeNonGeneric: settings.PlayerBuildTreeShakeBindings,
                refreshAssetDatabase: true);
            if (bindingsChanged)
            {
                CleanupStagedOutput();
                throw new BuildFailedException(
                    "RilsPlayerBuildProcessor updated static monomorphized/tree-shaken C# bindings in " +
                    $"'{settings.CSharpOutputDirectory}'. Wait for Unity to finish compiling scripts, " +
                    "then run the Player build again.");
            }

            PackStagedDirectory(stagedRoot);
        }

        internal static RilsArtifactArchiveStats PackStagedDirectory(string stagedRoot)
        {
            var entries = new List<(string Key, byte[] Data)>();
            var filesToDelete = new List<string>();
            foreach (string file in Directory.GetFiles(stagedRoot, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals(RilsArtifactArchive.DefaultFileName, System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string relative = Path.GetRelativePath(stagedRoot, file).Replace('\\', '/');
                entries.Add((relative, File.ReadAllBytes(file)));
                filesToDelete.Add(file);
            }

            string archivePath = Path.Combine(stagedRoot, RilsArtifactArchive.DefaultFileName);
            RilsArtifactArchiveStats stats = RilsArtifactArchive.Write(archivePath, entries);

            foreach (string file in filesToDelete)
            {
                File.Delete(file);
            }
            foreach (string dir in Directory.GetDirectories(stagedRoot, "*", SearchOption.AllDirectories))
            {
                if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                {
                    Directory.Delete(dir, recursive: true);
                }
            }

            Debug.Log(
                $"[RilsBuild] Packed {stats.EntryCount} Player artifacts into '{RilsArtifactArchive.DefaultFileName}': " +
                $"raw={stats.RawBytes:N0} B -> dedup={stats.DeduplicatedUncompressedBytes:N0} B " +
                $"({stats.UniqueChunkCount}/{stats.TotalChunkRefs} unique chunks) -> " +
                $"compressed={stats.ArchiveBytes:N0} B " +
                $"({(stats.RawBytes > 0 ? 100.0 * stats.ArchiveBytes / stats.RawBytes : 0.0):F1}%).");
            return stats;
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            CleanupStagedOutput();
        }

        private static void CleanupStagedOutput()
        {
            string streamingAssetsRoot = Path.Combine(Application.dataPath, "StreamingAssets");
            string stagedRoot = Path.Combine(streamingAssetsRoot, StreamingAssetsRilsArtifactProvider.BuildFolderName);
            if (Directory.Exists(stagedRoot))
            {
                Directory.Delete(stagedRoot, recursive: true);
            }
            string stagedMeta = stagedRoot + ".meta";
            if (File.Exists(stagedMeta))
            {
                File.Delete(stagedMeta);
            }
            if (_createdStreamingAssetsFolder
                && Directory.Exists(streamingAssetsRoot)
                && Directory.GetFileSystemEntries(streamingAssetsRoot).Length == 0)
            {
                Directory.Delete(streamingAssetsRoot);
                string rootMeta = streamingAssetsRoot + ".meta";
                if (File.Exists(rootMeta))
                {
                    File.Delete(rootMeta);
                }
            }
            _createdStreamingAssetsFolder = false;
        }
    }
}
