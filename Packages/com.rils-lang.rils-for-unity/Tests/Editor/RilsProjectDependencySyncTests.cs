#nullable enable
using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using Rils.Unity;
using Rils.Unity.Editor;
using UnityEditor;

namespace RilsForUnity.Tests
{
    public sealed class RilsProjectDependencySyncTests
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private string _tempRootAssetDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            string unique = $"_TmpRilsDepSync_{Guid.NewGuid():N}";
            _tempRootAssetDir = $"Assets/{unique}";
            AssetDatabase.CreateFolder("Assets", unique);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_tempRootAssetDir) && AssetDatabase.IsValidFolder(_tempRootAssetDir))
            {
                AssetDatabase.DeleteAsset(_tempRootAssetDir);
                AssetDatabase.Refresh();
            }
        }

        [Test]
        public void MovingSelfOrTargetCrate_RewritesRelativePathsViaGuidAndPreservesNameOnTargetRename()
        {
            // Create two peer crates under _tempRootAssetDir: lib_a and app_b (depending on lib_a + rils_for_unity).
            string libDir = $"{_tempRootAssetDir}/lib_a";
            string appDir = $"{_tempRootAssetDir}/app_b";
            Directory.CreateDirectory(RilsProjectManifest.ResolveAssetFullPath($"{libDir}/src"));
            Directory.CreateDirectory(RilsProjectManifest.ResolveAssetFullPath($"{appDir}/src"));

            string libManifestPath = $"{libDir}/rils.toml";
            string appManifestPath = $"{appDir}/rils.toml";
            string libManifestFull = RilsProjectManifest.ResolveAssetFullPath(libManifestPath);
            string appManifestFull = RilsProjectManifest.ResolveAssetFullPath(appManifestPath);

            File.WriteAllText(libManifestFull, "[project]\nname = \"lib_a\"\nsrc = [\"src\"]\n", Utf8NoBom);
            File.WriteAllText(RilsProjectManifest.ResolveAssetFullPath($"{libDir}/src/lib.rils"), "pub fn v() -> i32 { 1 }\n", Utf8NoBom);

            Assert.IsTrue(RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull));
            string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(appManifestFull, builtInFull);
            string relLib = RilsProjectManifest.ComputeRelativeDirectoryPath(appManifestFull, libManifestFull);
            File.WriteAllText(
                appManifestFull,
                $"[project]\nname = \"app_b\"\nsrc = [\"src\"]\n\n" +
                $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n\n" +
                $"[dependencies.lib_a]\npath = \"{relLib}\"\n",
                Utf8NoBom);
            File.WriteAllText(RilsProjectManifest.ResolveAssetFullPath($"{appDir}/src/lib.rils"), "pub fn run() -> i32 { lib_a::v() }\n", Utf8NoBom);

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            // 1. Backfill GUID links into app_b's .meta.
            RilsProjectDependencySync.SyncCrateAtPath(appManifestPath);
            var appImporter = AssetImporter.GetAtPath(appManifestPath) as RilsProjectImporter;
            Assert.IsNotNull(appImporter);
            string libGuid = AssetDatabase.AssetPathToGUID(libManifestPath);
            Assert.AreEqual(libGuid, appImporter!.FindDependencyGuid("lib_a"));

            // 2. Move app_b into a deeper folder: its outgoing relative paths to both rils_for_unity and lib_a must update.
            AssetDatabase.CreateFolder(_tempRootAssetDir, "nested");
            string movedAppDir = $"{_tempRootAssetDir}/nested/app_b";
            Assert.AreEqual(string.Empty, AssetDatabase.MoveAsset(appDir, movedAppDir));
            string movedAppManifestPath = $"{movedAppDir}/rils.toml";
            RilsProjectDependencySync.SyncCrateAtPath(movedAppManifestPath);

            RilsProjectManifest afterSelfMove = RilsProjectManifest.Parse(
                File.ReadAllText(RilsProjectManifest.ResolveAssetFullPath(movedAppManifestPath)));
            Assert.AreEqual("../../lib_a", afterSelfMove.Dependencies.Find(d => d.Name == "lib_a")!.Path);
            string expectedDeepBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(
                RilsProjectManifest.ResolveAssetFullPath(movedAppManifestPath),
                builtInFull);
            Assert.AreEqual(expectedDeepBuiltIn, afterSelfMove.Dependencies.Find(d => d.Name == "rils_for_unity")!.Path);

            // 3. Move target lib_a into another nested folder: app_b's dependency path must automatically follow lib_a.
            AssetDatabase.CreateFolder(_tempRootAssetDir, "libs");
            string movedLibDir = $"{_tempRootAssetDir}/libs/lib_a";
            Assert.AreEqual(string.Empty, AssetDatabase.MoveAsset(libDir, movedLibDir));
            string movedLibManifestPath = $"{movedLibDir}/rils.toml";
            RilsProjectDependencySync.SyncAllCrates();

            RilsProjectManifest afterTargetMove = RilsProjectManifest.Parse(
                File.ReadAllText(RilsProjectManifest.ResolveAssetFullPath(movedAppManifestPath)));
            Assert.AreEqual("../../libs/lib_a", afterTargetMove.Dependencies.Find(d => d.Name == "lib_a")!.Path);

            // 4. Rename target lib_a -> core_lib: GUID link still resolves, and dep.Name is NOT silently overwritten.
            string movedLibFull = RilsProjectManifest.ResolveAssetFullPath(movedLibManifestPath);
            File.WriteAllText(movedLibFull, "[project]\nname = \"core_lib\"\nsrc = [\"src\"]\n", Utf8NoBom);
            AssetDatabase.ImportAsset(movedLibManifestPath, ImportAssetOptions.ForceUpdate);
            RilsProjectDependencySync.SyncAllCrates();

            RilsProjectManifest afterRename = RilsProjectManifest.Parse(
                File.ReadAllText(RilsProjectManifest.ResolveAssetFullPath(movedAppManifestPath)));
            RilsDependencySpec? libDep = afterRename.Dependencies.Find(d => d.Name == "lib_a");
            Assert.IsNotNull(libDep, "Renaming target crate must not silently rewrite [dependencies.<name>].");
            var movedAppImporter = AssetImporter.GetAtPath(movedAppManifestPath) as RilsProjectImporter;
            libDep!.Guid = movedAppImporter!.FindDependencyGuid("lib_a");
            Assert.IsTrue(
                RilsProjectDependencySync.TryResolveDependencyAsset(
                    RilsProjectManifest.ResolveAssetFullPath(movedAppManifestPath),
                    libDep,
                    out RilsProjectAsset? resolvedLib,
                    out _,
                    out _));
            Assert.IsNotNull(resolvedLib);
            Assert.AreEqual("core_lib", resolvedLib!.ProjectName);
        }

        [Test]
        public void BrokenBuiltInRilsForUnityRelativePath_AutoHealsAndBackfillsGuid()
        {
            string crateDir = $"{_tempRootAssetDir}/legacy_moved_crate";
            Directory.CreateDirectory(RilsProjectManifest.ResolveAssetFullPath($"{crateDir}/src"));
            string manifestPath = $"{crateDir}/rils.toml";
            string manifestFull = RilsProjectManifest.ResolveAssetFullPath(manifestPath);

            // Simulate a legacy crate that had no GUID in .meta and was moved, breaking its rils_for_unity path.
            File.WriteAllText(
                manifestFull,
                "[project]\nname = \"legacy_moved_crate\"\nsrc = [\"src\"]\n\n" +
                "[dependencies.rils_for_unity]\npath = \"../../../../../../Packages/com.rils-lang.rils-for-unity/Runtime/Rils\"\nprelude = true\n",
                Utf8NoBom);
            File.WriteAllText(RilsProjectManifest.ResolveAssetFullPath($"{crateDir}/src/lib.rils"), "pub fn v() -> i32 { 1 }\n", Utf8NoBom);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            Assert.IsTrue(RilsProjectDependencySync.SyncCrateAtPath(manifestPath));

            Assert.IsTrue(RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out string builtInAssetPath, out string builtInFull));
            string expectedRel = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);
            RilsProjectManifest healed = RilsProjectManifest.Parse(File.ReadAllText(manifestFull));
            Assert.AreEqual(expectedRel, healed.Dependencies.Find(d => d.Name == "rils_for_unity")!.Path);

            var importer = AssetImporter.GetAtPath(manifestPath) as RilsProjectImporter;
            Assert.IsNotNull(importer);
            Assert.AreEqual(AssetDatabase.AssetPathToGUID(builtInAssetPath), importer!.FindDependencyGuid("rils_for_unity"));
        }
    }
}
