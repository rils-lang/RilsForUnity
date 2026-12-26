#nullable enable
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Editor menus for creating peer Rils crates (`rils.toml` + `src/lib.rils`)
    /// and running incremental crate builds / cache cleanup.
    internal static class RilsProjectCreationMenu
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        [MenuItem("Rils/Build All Entry Crates", priority = 10)]
        private static void BuildAllEntryCratesMenu()
        {
            RilsCrateBuildPipeline.BuildAllEntryArtifacts(
                RilsProjectSettings.instance.EditorPruneMode,
                logSummary: true);
        }

        [MenuItem("Rils/Clear Rils Build Cache", priority = 11)]
        private static void ClearRilsBuildCacheMenu()
        {
            RilsCrateBuildPipeline.ClearBuildCache();
        }

        [MenuItem("Rils/Sync Crate Dependency Paths", priority = 12)]
        private static void SyncCrateDependencyPathsMenu()
        {
            RilsProjectDependencySync.SyncAllCrates(logSummary: true);
        }

        [MenuItem("Assets/Create/Rils/Rils Crate (rils.toml + lib.rils)", priority = 80, secondaryPriority = 0)]
        private static void CreateCrateInSelectedFolder()
        {
            string baseAssetDir = GetSelectedAssetDirectory();
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string baseFullDir = Path.GetFullPath(Path.Combine(projectRoot, baseAssetDir));

            string crateName = "rils_crate";
            string crateDir = Path.Combine(baseFullDir, crateName);
            int suffix = 1;
            while (Directory.Exists(crateDir))
            {
                crateName = $"rils_crate_{suffix++}";
                crateDir = Path.Combine(baseFullDir, crateName);
            }

            CreateCrateAt(crateDir, crateName, includeBehaviourStub: false);
        }

        internal static RilsProjectAsset? CreateCrateAt(
            string crateDirectoryFullPath,
            string crateName,
            bool includeBehaviourStub)
        {
            string srcDir = Path.Combine(crateDirectoryFullPath, "src");
            Directory.CreateDirectory(srcDir);

            string manifestFullPath = Path.Combine(crateDirectoryFullPath, RilsProjectManifest.FileName);
            if (!File.Exists(manifestFullPath))
            {
                var manifest = new RilsProjectManifest { Name = RilsProjectManifest.SanitizeIdentifier(crateName) };
                manifest.SourceDirectories.Add("src");

                if (RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInManifest))
                {
                    string rel = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFullPath, builtInManifest);
                    manifest.Dependencies.Add(new RilsDependencySpec("rils_for_unity", rel, prelude: true));
                }

                File.WriteAllText(manifestFullPath, manifest.Serialize(), Utf8);
            }

            string libFullPath = Path.Combine(srcDir, "lib.rils");
            if (!File.Exists(libFullPath))
            {
                string libSource = includeBehaviourStub
                    ? "use unity_engine::GameObject;\n" +
                      "use rils_for_unity::behaviour::RilsBehaviour;\n\n" +
                      "#[derive(Default)]\n" +
                      "pub struct SampleBehaviour {}\n\n" +
                      "impl RilsBehaviour for SampleBehaviour {\n" +
                      "    fn awake(&mut self, host: GameObject) {\n" +
                      "        println!(\"[rils] awake on {}\", host.name());\n" +
                      "    }\n\n" +
                      "    fn start(&mut self, _host: GameObject) {}\n\n" +
                      "    fn update(&mut self, _host: GameObject, _delta_seconds: f32) {}\n\n" +
                      "    fn on_destroy(&mut self, _host: GameObject) {}\n" +
                      "}\n"
                    : "/// Crate entry module. Add `impl RilsBehaviour` here or in submodules to expose Unity entries.\n" +
                      "pub fn version() -> i32 {\n" +
                      "    1\n" +
                      "}\n";
                File.WriteAllText(libFullPath, libSource, Utf8);
            }

            AssetDatabase.Refresh();
            string manifestAssetPath = RilsProjectManifest.ToProjectRelativeAssetPath(manifestFullPath);
            RilsProjectDependencySync.SyncCrateAtPath(manifestAssetPath);
            RilsProjectAsset? asset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(manifestAssetPath);
            if (asset != null)
            {
                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            }
            return asset;
        }

        private static string GetSelectedAssetDirectory()
        {
            string selected = Selection.activeObject != null
                ? AssetDatabase.GetAssetPath(Selection.activeObject)
                : string.Empty;
            if (string.IsNullOrEmpty(selected)) return "Assets";
            if (AssetDatabase.IsValidFolder(selected)) return selected;
            return Path.GetDirectoryName(selected)?.Replace('\\', '/') ?? "Assets";
        }
    }
}
