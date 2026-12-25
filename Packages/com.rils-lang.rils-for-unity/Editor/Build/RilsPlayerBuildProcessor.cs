#nullable enable
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Stages per-crate pruned `.rilsbc` artifacts and one shared `host.rilshm` into
    /// `Assets/StreamingAssets/RilsBuild/` during Player builds and cleans them up afterward.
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

            RilsBuildAllSummary summary = RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                RilsProjectSettings.instance.PlayerPruneMode,
                logSummary: true,
                outputRoot: stagedRoot);

            if (summary.FailedCount > 0)
            {
                CleanupStagedOutput();
                throw new BuildFailedException(
                    $"Player build aborted because {summary.FailedCount} Rils crate(s) failed to compile.");
            }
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
